using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Project.Runtime.MapData;
using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    public enum GroundImageryProvider
    {
        EsriWorldImagery = 0,
        OsmStandardRaster = 1,
        ProceduralOnly = 2
    }

    /// <summary>
    /// Pure Web Mercator (EPSG:3857) slippy-map tile coordinate math matching CoordinateTransform.
    /// Exposed publicly for deterministic EditMode unit testing.
    /// </summary>
    public static class SlippyTileMath
    {
        public static void LatLonToTile(double latDeg, double lonDeg, int zoom, out int tileX, out int tileY)
        {
            latDeg = Math.Max(-85.05112878, Math.Min(85.05112878, latDeg));
            double n = Math.Pow(2.0, zoom);
            tileX = (int)Math.Floor((lonDeg + 180.0) / 360.0 * n);
            double latRad = latDeg * Math.PI / 180.0;
            tileY = (int)Math.Floor((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) * 0.5 * n);

            int maxIdx = (int)n - 1;
            tileX = Math.Max(0, Math.Min(maxIdx, tileX));
            tileY = Math.Max(0, Math.Min(maxIdx, tileY));
        }

        public static double TileXToLon(int tileX, int zoom)
        {
            double n = Math.Pow(2.0, zoom);
            return tileX / n * 360.0 - 180.0;
        }

        public static double TileYToLat(int tileY, int zoom)
        {
            double n = Math.Pow(2.0, zoom);
            double rad = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * tileY / n)));
            return rad * 180.0 / Math.PI;
        }

        /// <summary>
        /// Chooses the highest zoom level (up to maxZoom, typically 18) whose tile grid covering
        /// (originLat, originLon, extentMeters) stays within maxTilesPerAxis (e.g., 8 -> 2048px).
        /// </summary>
        public static int ChooseZoomForExtent(
            double originLat,
            double originLon,
            float extentMeters,
            int maxZoom = 18,
            int minZoom = 14,
            int maxTilesPerAxis = 8)
        {
            CoordinateTransform ct = new CoordinateTransform(originLat, originLon);
            ct.Inverse(new Vector3(-extentMeters, 0f, -extentMeters), out double southLat, out double westLon);
            ct.Inverse(new Vector3(extentMeters, 0f, extentMeters), out double northLat, out double eastLon);

            for (int z = maxZoom; z >= minZoom; z--)
            {
                LatLonToTile(northLat, westLon, z, out int x0, out int y0);
                LatLonToTile(southLat, eastLon, z, out int x1, out int y1);
                int cols = Math.Abs(x1 - x0) + 1;
                int rows = Math.Abs(y1 - y0) + 1;
                if (cols <= maxTilesPerAxis && rows <= maxTilesPerAxis)
                {
                    return z;
                }
            }
            return minZoom;
        }

        public static void ComputeTileGridLocalBounds(
            double originLat,
            double originLon,
            int zoom,
            int minTileX,
            int maxTileX,
            int minTileY,
            int maxTileY,
            out Vector3 southWestLocal,
            out Vector3 northEastLocal)
        {
            double westLon = TileXToLon(minTileX, zoom);
            double eastLon = TileXToLon(maxTileX + 1, zoom);
            double northLat = TileYToLat(minTileY, zoom);
            double southLat = TileYToLat(maxTileY + 1, zoom);

            var ct = new CoordinateTransform(originLat, originLon);
            southWestLocal = ct.Forward(southLat, westLon);
            northEastLocal = ct.Forward(northLat, eastLon);
        }
    }

    public sealed class GroundImageryResult
    {
        public bool Success;
        public Texture2D Texture;
        public Material Material;
        public Vector3 SouthWestLocal;
        public Vector3 NorthEastLocal;
        public int Zoom;
        public int TileCount;
        public string Attribution;
        public string ErrorMessage;
    }

    /// <summary>
    /// Downloads and caches free public slippy-map ground imagery (Esri World Imagery or OSM Standard Raster)
    /// without any API key, stitches tiles into a Web-Mercator-aligned Texture2D, and persists a URP Material
    /// so generated scenes retain crisp satellite ground across Unity restarts.
    /// </summary>
    public static class MapTileGroundFetcher
    {
        private const int TileSizePx = 256;
        private const string SavedGroundTexAssetPath = "Assets/Project/Hanoi/Textures/T_SatelliteGround_Active.png";
        private const string SavedGroundMatAssetPath = "Assets/Project/Hanoi/Materials/M_SatelliteGround_Active.mat";

        private static readonly HttpClient SharedHttp = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "OSM2Unity-UrbanRealism/1.0 (Unity Editor Map Tool; +https://github.com/rwth-irt/osm2unity)");
            return client;
        }

        public static string GetAttribution(GroundImageryProvider provider)
        {
            switch (provider)
            {
                case GroundImageryProvider.EsriWorldImagery:
                    return "Imagery © Esri, Maxar, Earthstar Geographics, and the GIS User Community";
                case GroundImageryProvider.OsmStandardRaster:
                    return "Map tiles © OpenStreetMap contributors (ODbL)";
                default:
                    return "Procedural ground";
            }
        }

        public static string BuildTileUrl(GroundImageryProvider provider, int z, int x, int y)
        {
            switch (provider)
            {
                case GroundImageryProvider.EsriWorldImagery:
                    return $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}";
                case GroundImageryProvider.OsmStandardRaster:
                    return $"https://tile.openstreetmap.org/{z}/{x}/{y}.png";
                default:
                    return string.Empty;
            }
        }

        public static GroundImageryResult FetchAndBuildGround(
            double originLat,
            double originLon,
            float extentMeters,
            GroundImageryProvider provider,
            bool persistAsset = true)
        {
            var res = new GroundImageryResult
            {
                Attribution = GetAttribution(provider)
            };

            if (provider == GroundImageryProvider.ProceduralOnly)
            {
                res.Success = false;
                return res;
            }

            // Skip synthetic local fixtures around (0,0)
            if (Math.Abs(originLat) < 0.001 && Math.Abs(originLon) < 0.001)
            {
                res.ErrorMessage = "Origin is (0,0) synthetic fixture; skipping satellite imagery.";
                return res;
            }

            try
            {
                float clampedExtent = Mathf.Clamp(extentMeters, 180f, 1800f);
                int zoom = SlippyTileMath.ChooseZoomForExtent(originLat, originLon, clampedExtent, maxZoom: 18, minZoom: 14, maxTilesPerAxis: 8);

                var ct = new CoordinateTransform(originLat, originLon);
                ct.Inverse(new Vector3(-clampedExtent, 0f, -clampedExtent), out double southLat, out double westLon);
                ct.Inverse(new Vector3(clampedExtent, 0f, clampedExtent), out double northLat, out double eastLon);

                SlippyTileMath.LatLonToTile(northLat, westLon, zoom, out int minX, out int minY);
                SlippyTileMath.LatLonToTile(southLat, eastLon, zoom, out int maxX, out int maxY);

                int cols = maxX - minX + 1;
                int rows = maxY - minY + 1;
                if (cols <= 0 || rows <= 0 || cols > 10 || rows > 10)
                {
                    res.ErrorMessage = $"Tile grid out of bounds ({cols}x{rows}).";
                    return res;
                }

                string cacheDir = Path.Combine(Application.dataPath, "Project", "Cache", "Tiles", provider.ToString(), zoom.ToString());
                Directory.CreateDirectory(cacheDir);

                byte[][] tileBytes = new byte[cols * rows][];
                var tasks = new Task[cols * rows];
                int idx = 0;

                for (int ty = minY; ty <= maxY; ty++)
                {
                    for (int tx = minX; tx <= maxX; tx++)
                    {
                        int capturedIdx = idx++;
                        int cx = tx;
                        int cy = ty;
                        tasks[capturedIdx] = Task.Run(async () =>
                        {
                            tileBytes[capturedIdx] = await FetchTileBytesCachedAsync(provider, zoom, cx, cy, cacheDir).ConfigureAwait(false);
                        });
                    }
                }

                Task.WaitAll(tasks, TimeSpan.FromSeconds(30));

                int stitchedW = cols * TileSizePx;
                int stitchedH = rows * TileSizePx;
                var stitched = new Texture2D(stitchedW, stitchedH, TextureFormat.RGB24, mipChain: true);
                var tempTile = new Texture2D(2, 2, TextureFormat.RGB24, mipChain: false);

                Color32[] fallbackPixels = new Color32[TileSizePx * TileSizePx];
                for (int p = 0; p < fallbackPixels.Length; p++) fallbackPixels[p] = new Color32(72, 76, 82, 255);

                int loadedCount = 0;
                idx = 0;
                for (int ty = minY; ty <= maxY; ty++)
                {
                    for (int tx = minX; tx <= maxX; tx++)
                    {
                        byte[] bytes = tileBytes[idx++];
                        int dstX = (tx - minX) * TileSizePx;
                        int dstY = (maxY - ty) * TileSizePx;

                        if (bytes != null && bytes.Length > 100 && tempTile.LoadImage(bytes))
                        {
                            if (tempTile.width == TileSizePx && tempTile.height == TileSizePx)
                            {
                                stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, tempTile.GetPixels32());
                            }
                            else
                            {
                                // Nearest/bilinear resample if server returned 512px tile
                                Color32[] sampled = ResamplePixels(tempTile, TileSizePx, TileSizePx);
                                stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, sampled);
                            }
                            loadedCount++;
                        }
                        else
                        {
                            stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, fallbackPixels);
                        }
                    }
                }

                UnityEngine.Object.DestroyImmediate(tempTile);

                if (loadedCount == 0)
                {
                    UnityEngine.Object.DestroyImmediate(stitched);
                    res.ErrorMessage = $"Could not fetch any {provider} tiles (offline or blocked).";
                    return res;
                }

                stitched.wrapMode = TextureWrapMode.Clamp;
                stitched.filterMode = FilterMode.Bilinear;
                stitched.anisoLevel = 8;
                stitched.Apply(updateMipmaps: true, makeNoLongerReadable: false);

                Texture2D finalTex = stitched;
                Material finalMat;

                if (persistAsset)
                {
                    string texAbs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", SavedGroundTexAssetPath));
                    Directory.CreateDirectory(Path.GetDirectoryName(texAbs));
                    File.WriteAllBytes(texAbs, stitched.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(stitched);

                    AssetDatabase.ImportAsset(SavedGroundTexAssetPath, ImportAssetOptions.ForceUpdate);
                    var importer = AssetImporter.GetAtPath(SavedGroundTexAssetPath) as TextureImporter;
                    if (importer != null)
                    {
                        importer.textureType = TextureImporterType.Default;
                        importer.wrapMode = TextureWrapMode.Clamp;
                        importer.filterMode = FilterMode.Bilinear;
                        importer.anisoLevel = 8;
                        importer.maxTextureSize = 2048;
                        importer.textureCompression = TextureImporterCompression.CompressedHQ;
                        importer.SaveAndReimport();
                    }

                    finalTex = AssetDatabase.LoadAssetAtPath<Texture2D>(SavedGroundTexAssetPath);
                    finalMat = CreateOrUpdateGroundMaterial(finalTex, persistAsset: true);
                }
                else
                {
                    finalMat = CreateOrUpdateGroundMaterial(finalTex, persistAsset: false);
                }

                SlippyTileMath.ComputeTileGridLocalBounds(
                    originLat, originLon, zoom, minX, maxX, minY, maxY,
                    out Vector3 swLocal, out Vector3 neLocal);

                res.Success = finalTex != null && finalMat != null;
                res.Texture = finalTex;
                res.Material = finalMat;
                res.SouthWestLocal = swLocal;
                res.NorthEastLocal = neLocal;
                res.Zoom = zoom;
                res.TileCount = loadedCount;

                Debug.Log($"[MapTileGroundFetcher] Built {provider} ground ({cols}x{rows} tiles @ z{zoom}, loaded={loadedCount}/{cols * rows}). {res.Attribution}");
                return res;
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.Message;
                Debug.LogWarning($"[MapTileGroundFetcher] Failed to fetch {provider} imagery: {ex.Message}");
                return res;
            }
        }

        private static async Task<byte[]> FetchTileBytesCachedAsync(
            GroundImageryProvider provider,
            int z,
            int x,
            int y,
            string cacheDir)
        {
            string cachePath = Path.Combine(cacheDir, $"{x}_{y}.tile");
            if (File.Exists(cachePath))
            {
                try
                {
                    byte[] cached = File.ReadAllBytes(cachePath);
                    if (cached != null && cached.Length > 100) return cached;
                }
                catch { }
            }

            string url = BuildTileUrl(provider, z, x, y);
            try
            {
                using (var resp = await SharedHttp.GetAsync(url).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes != null && bytes.Length > 100)
                    {
                        try { File.WriteAllBytes(cachePath, bytes); } catch { }
                        return bytes;
                    }
                }
            }
            catch
            {
                // Individual tile failure falls back gracefully
            }
            return null;
        }

        private static Material CreateOrUpdateGroundMaterial(Texture2D tex, bool persistAsset)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Standard");

            Material mat = persistAsset ? AssetDatabase.LoadAssetAtPath<Material>(SavedGroundMatAssetPath) : null;
            bool isNew = mat == null;
            if (isNew)
            {
                mat = new Material(shader) { name = "M_SatelliteGround_Active" };
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }

            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.05f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);

            if (persistAsset)
            {
                string matDir = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(Application.dataPath, "..", SavedGroundMatAssetPath)));
                Directory.CreateDirectory(matDir);
                if (isNew) AssetDatabase.CreateAsset(mat, SavedGroundMatAssetPath);
                else EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
            }

            return mat;
        }

        private static Color32[] ResamplePixels(Texture2D src, int dstW, int dstH)
        {
            Color32[] outPx = new Color32[dstW * dstH];
            for (int y = 0; y < dstH; y++)
            {
                float v = (y + 0.5f) / dstH;
                for (int x = 0; x < dstW; x++)
                {
                    float u = (x + 0.5f) / dstW;
                    outPx[y * dstW + x] = src.GetPixelBilinear(u, v);
                }
            }
            return outPx;
        }
    }
}
