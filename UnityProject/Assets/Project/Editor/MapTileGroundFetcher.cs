using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Project.Runtime.MapData;
using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    public enum GroundImageryProvider
    {
        EsriWorldImagery = 0,
        EsriClarity = 1,
        OsmStandardRaster = 2,
        ProceduralOnly = 3
    }

    public readonly struct TileChunkSpec
    {
        public readonly int Row;
        public readonly int Col;
        public readonly int MinTileX;
        public readonly int MaxTileX;
        public readonly int MinTileY;
        public readonly int MaxTileY;

        public int Cols => MaxTileX - MinTileX + 1;
        public int Rows => MaxTileY - MinTileY + 1;

        public TileChunkSpec(int row, int col, int minTileX, int maxTileX, int minTileY, int maxTileY)
        {
            Row = row;
            Col = col;
            MinTileX = minTileX;
            MaxTileX = maxTileX;
            MinTileY = minTileY;
            MaxTileY = maxTileY;
        }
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
        /// Chooses the highest zoom level (up to maxZoom, typically 19) whose tile grid covering
        /// (originLat, originLon, extentMeters) stays within maxTilesPerAxis and maxTotalTiles.
        /// </summary>
        public static int ChooseZoomForExtent(
            double originLat,
            double originLon,
            float extentMeters,
            int maxZoom = 19,
            int minZoom = 14,
            int maxTilesPerAxis = 18,
            int maxTotalTiles = 324)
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
                if (cols <= maxTilesPerAxis && rows <= maxTilesPerAxis && cols * rows <= maxTotalTiles)
                {
                    return z;
                }
            }
            return minZoom;
        }

        /// <summary>
        /// Partitions a tile rectangle into balanced chunks of at most maxTilesPerChunk per axis
        /// (e.g., 14x14 tiles -> 2x2 chunks of 7x7 tiles = 1792x1792px each, <= 2048px).
        /// </summary>
        public static List<TileChunkSpec> ComputeChunkGrid(
            int minTileX,
            int maxTileX,
            int minTileY,
            int maxTileY,
            int maxTilesPerChunk = 8)
        {
            var chunks = new List<TileChunkSpec>();
            if (maxTileX < minTileX || maxTileY < minTileY) return chunks;
            maxTilesPerChunk = Math.Max(1, maxTilesPerChunk);

            int totalCols = maxTileX - minTileX + 1;
            int totalRows = maxTileY - minTileY + 1;
            int chunkCols = (totalCols + maxTilesPerChunk - 1) / maxTilesPerChunk;
            int chunkRows = (totalRows + maxTilesPerChunk - 1) / maxTilesPerChunk;

            for (int cr = 0; cr < chunkRows; cr++)
            {
                int yStart = minTileY + (cr * totalRows) / chunkRows;
                int yEnd = minTileY + ((cr + 1) * totalRows) / chunkRows - 1;
                for (int cc = 0; cc < chunkCols; cc++)
                {
                    int xStart = minTileX + (cc * totalCols) / chunkCols;
                    int xEnd = minTileX + ((cc + 1) * totalCols) / chunkCols - 1;
                    chunks.Add(new TileChunkSpec(cr, cc, xStart, xEnd, yStart, yEnd));
                }
            }
            return chunks;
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

        /// <summary>
        /// Detects Esri's "Map data not yet available" grey placeholder tile (~2.5KB JPEG with very low color variance).
        /// </summary>
        public static bool IsLikelyEsriPlaceholderTile(byte[] rawBytes, Color32[] decodedPixels)
        {
            if (rawBytes == null || rawBytes.Length < 100) return true;
            if (rawBytes.Length >= 4200) return false;
            if (decodedPixels == null || decodedPixels.Length == 0) return rawBytes.Length < 3000;

            int step = Math.Max(1, decodedPixels.Length / 256);
            double sumR = 0, sumG = 0, sumB = 0;
            double sumR2 = 0, sumG2 = 0, sumB2 = 0;
            int count = 0;

            for (int i = 0; i < decodedPixels.Length; i += step)
            {
                var p = decodedPixels[i];
                sumR += p.r; sumG += p.g; sumB += p.b;
                sumR2 += p.r * p.r; sumG2 += p.g * p.g; sumB2 += p.b * p.b;
                count++;
            }

            if (count == 0) return true;
            double inv = 1.0 / count;
            double varR = sumR2 * inv - (sumR * inv) * (sumR * inv);
            double varG = sumG2 * inv - (sumG * inv) * (sumG * inv);
            double varB = sumB2 * inv - (sumB * inv) * (sumB * inv);
            double avgStd = Math.Sqrt(Math.Max(0.0, (varR + varG + varB) / 3.0));

            double meanR = sumR * inv;
            double meanG = sumG * inv;
            double meanB = sumB * inv;
            double maxChDiff = Math.Max(Math.Abs(meanR - meanG), Math.Max(Math.Abs(meanG - meanB), Math.Abs(meanR - meanB)));

            // Esri placeholder is pale neutral grey (~200-235) with low color spread and small JPEG byte size
            return avgStd < 22.0 && maxChDiff < 12.0;
        }
    }

    public sealed class GroundImageryChunk
    {
        public int Row;
        public int Col;
        public int Cols;
        public int Rows;
        public Texture2D Texture;
        public Material Material;
        public Vector3 SouthWestLocal;
        public Vector3 NorthEastLocal;
    }

    public sealed class GroundImageryResult
    {
        public bool Success;
        public Texture2D Texture;
        public Material Material;
        public List<GroundImageryChunk> Chunks = new List<GroundImageryChunk>();
        public Vector3 SouthWestLocal;
        public Vector3 NorthEastLocal;
        public int Zoom;
        public int TileCount;
        public int ChunkRows;
        public int ChunkCols;
        public string Attribution;
        public string ErrorMessage;
    }

    /// <summary>
    /// Downloads and caches free public slippy-map ground imagery (Esri World Imagery, Esri Clarity, or OSM Raster)
    /// without any API key, probes native z19 availability with automatic fallback, stitches into crisp multi-chunk
    /// unscaled textures (npotScale=None, Trilinear, Aniso 16, Uncompressed), and persists URP materials.
    /// </summary>
    public static class MapTileGroundFetcher
    {
        private const int TileSizePx = 256;
        private const int MaxTilesPerChunk = 8; // <= 2048px per chunk (no Unity maxTextureSize downscale)
        private const int MaxConcurrentDownloads = 12;
        private const string ChunkTexDir = "Assets/Project/Hanoi/Textures/SatelliteChunks";
        private const string ChunkMatDir = "Assets/Project/Hanoi/Materials/SatelliteChunks";

        private static readonly HttpClient SharedHttp = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "OSM2Unity-UrbanRealism/2.0 (Unity Editor Map Tool; +https://github.com/rwth-irt/osm2unity)");
            return client;
        }

        public static string GetAttribution(GroundImageryProvider provider)
        {
            switch (provider)
            {
                case GroundImageryProvider.EsriWorldImagery:
                    return "Imagery © Esri, Maxar, Earthstar Geographics, and the GIS User Community";
                case GroundImageryProvider.EsriClarity:
                    return "Imagery © Esri World Imagery (Clarity), Maxar, Earthstar Geographics";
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
                case GroundImageryProvider.EsriClarity:
                    return $"https://clarity.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}";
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

            if (Math.Abs(originLat) < 0.001 && Math.Abs(originLon) < 0.001)
            {
                res.ErrorMessage = "Origin is (0,0) synthetic fixture; skipping satellite imagery.";
                return res;
            }

            try
            {
                float clampedExtent = Mathf.Clamp(extentMeters, 180f, 1200f);
                int maxProviderZoom = provider == GroundImageryProvider.OsmStandardRaster ? 18 : 19;
                int zoom = SlippyTileMath.ChooseZoomForExtent(
                    originLat, originLon, clampedExtent,
                    maxZoom: maxProviderZoom, minZoom: 14,
                    maxTilesPerAxis: 18, maxTotalTiles: 324);

                // Probe center tile to avoid Esri "Map data not yet available" placeholder at z19 in sparse regions
                if (provider == GroundImageryProvider.EsriWorldImagery || provider == GroundImageryProvider.EsriClarity)
                {
                    zoom = ResolveAvailableEsriZoom(provider, originLat, originLon, zoom, minZoom: 15);
                }

                var ct = new CoordinateTransform(originLat, originLon);
                ct.Inverse(new Vector3(-clampedExtent, 0f, -clampedExtent), out double southLat, out double westLon);
                ct.Inverse(new Vector3(clampedExtent, 0f, clampedExtent), out double northLat, out double eastLon);

                SlippyTileMath.LatLonToTile(northLat, westLon, zoom, out int minX, out int minY);
                SlippyTileMath.LatLonToTile(southLat, eastLon, zoom, out int maxX, out int maxY);

                int cols = maxX - minX + 1;
                int rows = maxY - minY + 1;
                if (cols <= 0 || rows <= 0 || cols > 20 || rows > 20)
                {
                    res.ErrorMessage = $"Tile grid out of bounds ({cols}x{rows}).";
                    return res;
                }

                string cacheDir = GetCacheDir(provider, zoom);
                Directory.CreateDirectory(cacheDir);

                byte[][] tileBytes = new byte[cols * rows][];
                var tasks = new Task[cols * rows];
                using (var gate = new SemaphoreSlim(MaxConcurrentDownloads))
                {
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
                                await gate.WaitAsync().ConfigureAwait(false);
                                try
                                {
                                    tileBytes[capturedIdx] = await FetchTileBytesCachedAsync(provider, zoom, cx, cy, cacheDir).ConfigureAwait(false);
                                }
                                finally
                                {
                                    gate.Release();
                                }
                            });
                        }
                    }

                    Task.WaitAll(tasks, TimeSpan.FromSeconds(45));
                }

                List<TileChunkSpec> chunkSpecs = SlippyTileMath.ComputeChunkGrid(minX, maxX, minY, maxY, MaxTilesPerChunk);
                int maxChunkRow = 0, maxChunkCol = 0;
                foreach (var c in chunkSpecs)
                {
                    if (c.Row > maxChunkRow) maxChunkRow = c.Row;
                    if (c.Col > maxChunkCol) maxChunkCol = c.Col;
                }
                res.ChunkRows = maxChunkRow + 1;
                res.ChunkCols = maxChunkCol + 1;

                if (persistAsset)
                {
                    EnsureAssetFolder(ChunkTexDir);
                    EnsureAssetFolder(ChunkMatDir);
                    CleanupStaleChunkAssets(res.ChunkRows, res.ChunkCols);
                }

                var tempTile = new Texture2D(2, 2, TextureFormat.RGB24, mipChain: false);
                Color32[] fallbackPixels = new Color32[TileSizePx * TileSizePx];
                for (int p = 0; p < fallbackPixels.Length; p++) fallbackPixels[p] = new Color32(72, 76, 82, 255);

                int totalLoaded = 0;
                try
                {
                    foreach (var spec in chunkSpecs)
                    {
                        int stitchedW = spec.Cols * TileSizePx;
                        int stitchedH = spec.Rows * TileSizePx;
                        var stitched = new Texture2D(stitchedW, stitchedH, TextureFormat.RGB24, mipChain: true);

                        for (int ty = spec.MinTileY; ty <= spec.MaxTileY; ty++)
                        {
                            for (int tx = spec.MinTileX; tx <= spec.MaxTileX; tx++)
                            {
                                int gridIdx = (ty - minY) * cols + (tx - minX);
                                byte[] bytes = tileBytes[gridIdx];
                                int dstX = (tx - spec.MinTileX) * TileSizePx;
                                int dstY = (spec.MaxTileY - ty) * TileSizePx;

                                if (bytes != null && bytes.Length > 100 && tempTile.LoadImage(bytes))
                                {
                                    if (tempTile.width == TileSizePx && tempTile.height == TileSizePx)
                                    {
                                        stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, tempTile.GetPixels32());
                                    }
                                    else
                                    {
                                        Color32[] sampled = ResamplePixels(tempTile, TileSizePx, TileSizePx);
                                        stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, sampled);
                                    }
                                    totalLoaded++;
                                }
                                else
                                {
                                    stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, fallbackPixels);
                                }
                            }
                        }

                        stitched.wrapMode = TextureWrapMode.Clamp;
                        stitched.filterMode = FilterMode.Trilinear;
                        stitched.anisoLevel = 16;
                        stitched.mipMapBias = -0.5f;
                        stitched.Apply(updateMipmaps: true, makeNoLongerReadable: false);

                        Texture2D finalTex = stitched;
                        Material finalMat;

                        if (persistAsset)
                        {
                            string texAssetPath = $"{ChunkTexDir}/T_SatChunk_{spec.Row}_{spec.Col}.png";
                            string matAssetPath = $"{ChunkMatDir}/M_SatChunk_{spec.Row}_{spec.Col}.mat";
                            string texAbs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", texAssetPath));
                            Directory.CreateDirectory(Path.GetDirectoryName(texAbs));
                            File.WriteAllBytes(texAbs, stitched.EncodeToPNG());
                            UnityEngine.Object.DestroyImmediate(stitched);

                            AssetDatabase.ImportAsset(texAssetPath, ImportAssetOptions.ForceUpdate);
                            var importer = AssetImporter.GetAtPath(texAssetPath) as TextureImporter;
                            if (importer != null)
                            {
                                importer.textureType = TextureImporterType.Default;
                                importer.sRGBTexture = true;
                                importer.npotScale = TextureImporterNPOTScale.None;
                                importer.wrapMode = TextureWrapMode.Clamp;
                                importer.filterMode = FilterMode.Trilinear;
                                importer.anisoLevel = 16;
                                importer.mipMapBias = -0.5f;
                                importer.mipmapEnabled = true;
                                importer.maxTextureSize = 2048;
                                importer.textureCompression = TextureImporterCompression.Uncompressed;
                                importer.SaveAndReimport();
                            }

                            finalTex = AssetDatabase.LoadAssetAtPath<Texture2D>(texAssetPath);
                            finalMat = CreateOrUpdateChunkMaterial(finalTex, matAssetPath, $"M_SatChunk_{spec.Row}_{spec.Col}", persistAsset: true);
                        }
                        else
                        {
                            finalMat = CreateOrUpdateChunkMaterial(finalTex, null, $"M_SatChunk_{spec.Row}_{spec.Col}", persistAsset: false);
                        }

                        SlippyTileMath.ComputeTileGridLocalBounds(
                            originLat, originLon, zoom,
                            spec.MinTileX, spec.MaxTileX, spec.MinTileY, spec.MaxTileY,
                            out Vector3 chunkSw, out Vector3 chunkNe);

                        res.Chunks.Add(new GroundImageryChunk
                        {
                            Row = spec.Row,
                            Col = spec.Col,
                            Cols = spec.Cols,
                            Rows = spec.Rows,
                            Texture = finalTex,
                            Material = finalMat,
                            SouthWestLocal = chunkSw,
                            NorthEastLocal = chunkNe
                        });
                    }
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(tempTile);
                }

                if (totalLoaded == 0)
                {
                    res.ErrorMessage = $"Could not fetch any {provider} tiles (offline or blocked).";
                    return res;
                }

                SlippyTileMath.ComputeTileGridLocalBounds(
                    originLat, originLon, zoom, minX, maxX, minY, maxY,
                    out Vector3 swLocal, out Vector3 neLocal);

                res.Success = res.Chunks.Count > 0 && res.Chunks[0].Texture != null && res.Chunks[0].Material != null;
                res.Texture = res.Chunks[0].Texture;
                res.Material = res.Chunks[0].Material;
                res.SouthWestLocal = swLocal;
                res.NorthEastLocal = neLocal;
                res.Zoom = zoom;
                res.TileCount = totalLoaded;

                if (persistAsset)
                {
                    AssetDatabase.SaveAssets();
                }

                Debug.Log($"[MapTileGroundFetcher] Built {provider} ground ({cols}x{rows} tiles @ z{zoom} in {res.ChunkRows}x{res.ChunkCols} chunks, loaded={totalLoaded}/{cols * rows}). {res.Attribution}");
                return res;
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.Message;
                Debug.LogWarning($"[MapTileGroundFetcher] Failed to fetch {provider} imagery: {ex.Message}");
                return res;
            }
        }

        private static int ResolveAvailableEsriZoom(
            GroundImageryProvider provider,
            double originLat,
            double originLon,
            int preferredZoom,
            int minZoom)
        {
            var probeTex = new Texture2D(2, 2, TextureFormat.RGB24, mipChain: false);
            try
            {
                for (int z = preferredZoom; z >= minZoom; z--)
                {
                    SlippyTileMath.LatLonToTile(originLat, originLon, z, out int cx, out int cy);
                    string cacheDir = GetCacheDir(provider, z);
                    Directory.CreateDirectory(cacheDir);
                    byte[] bytes = FetchTileBytesCachedAsync(provider, z, cx, cy, cacheDir).GetAwaiter().GetResult();
                    if (bytes == null || bytes.Length < 100) continue;

                    if (probeTex.LoadImage(bytes))
                    {
                        Color32[] px = probeTex.GetPixels32();
                        if (!SlippyTileMath.IsLikelyEsriPlaceholderTile(bytes, px))
                        {
                            return z;
                        }
                        Debug.Log($"[MapTileGroundFetcher] {provider} z{z} center tile appears to be placeholder ({bytes.Length} B); stepping down to z{z - 1}.");
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(probeTex);
            }
            return minZoom;
        }

        private static string GetCacheDir(GroundImageryProvider provider, int zoom)
        {
            return Path.Combine(Application.dataPath, "Project", "Cache", "Tiles", provider.ToString(), zoom.ToString());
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

        private static Material CreateOrUpdateChunkMaterial(Texture2D tex, string assetPath, string matName, bool persistAsset)
        {
            Shader shader = Shader.Find("Hanoi/SatelliteGround")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Standard");

            Material mat = (persistAsset && !string.IsNullOrEmpty(assetPath))
                ? AssetDatabase.LoadAssetAtPath<Material>(assetPath)
                : null;
            bool isNew = mat == null;
            if (isNew)
            {
                mat = new Material(shader) { name = matName };
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }

            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.06f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);

            if (persistAsset && !string.IsNullOrEmpty(assetPath))
            {
                if (isNew) AssetDatabase.CreateAsset(mat, assetPath);
                else EditorUtility.SetDirty(mat);
            }

            return mat;
        }

        private static void CleanupStaleChunkAssets(int keepRows, int keepCols)
        {
            var validTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validMat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int r = 0; r < keepRows; r++)
            {
                for (int c = 0; c < keepCols; c++)
                {
                    validTex.Add($"T_SatChunk_{r}_{c}.png");
                    validMat.Add($"M_SatChunk_{r}_{c}.mat");
                }
            }

            DeleteStaleFiles(ChunkTexDir, "T_SatChunk_*.png", validTex);
            DeleteStaleFiles(ChunkMatDir, "M_SatChunk_*.mat", validMat);
        }

        private static void DeleteStaleFiles(string assetDir, string pattern, HashSet<string> keepNames)
        {
            string absDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetDir));
            if (!Directory.Exists(absDir)) return;
            foreach (string file in Directory.GetFiles(absDir, pattern))
            {
                string fileName = Path.GetFileName(file);
                if (!keepNames.Contains(fileName))
                {
                    AssetDatabase.DeleteAsset($"{assetDir}/{fileName}");
                }
            }
        }

        private static void EnsureAssetFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            string leaf = Path.GetFileName(assetPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureAssetFolder(parent);
            }
            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf))
            {
                AssetDatabase.CreateFolder(parent, leaf);
            }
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
