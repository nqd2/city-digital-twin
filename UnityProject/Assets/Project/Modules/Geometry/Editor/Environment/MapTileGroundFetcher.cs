using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Project.Configuration.Hanoi;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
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
    /// Downloads and caches free public slippy-map ground imagery (Esri World Imagery, Esri Clarity, or OSM Raster),
    /// stitches crisp multi-chunk unscaled textures, and persists URP materials in the Editor.
    /// Pure Web Mercator math lives in <see cref="SlippyTileMath"/> (<c>Project.Geometry.Core.Environment</c>).
    /// </summary>
    public static class MapTileGroundFetcher
    {
        private const int TileSizePx = 256;
        private const int MaxTilesPerChunk = 8;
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
            var res = new GroundImageryResult { Attribution = GetAttribution(provider) };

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
                                        stitched.SetPixels32(dstX, dstY, TileSizePx, TileSizePx, ResamplePixels(tempTile, TileSizePx, TileSizePx));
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

                if (persistAsset) AssetDatabase.SaveAssets();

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
            GroundImageryProvider provider, double originLat, double originLon, int preferredZoom, int minZoom)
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
                        if (!SlippyTileMath.IsLikelyEsriPlaceholderTile(bytes, px)) return z;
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
            => Path.Combine(Application.dataPath, "Project", "Cache", "Tiles", provider.ToString(), zoom.ToString());

        private static async Task<byte[]> FetchTileBytesCachedAsync(
            GroundImageryProvider provider, int z, int x, int y, string cacheDir)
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
            catch { }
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
            if (isNew) mat = new Material(shader) { name = matName };
            else if (mat.shader != shader) mat.shader = shader;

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
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureAssetFolder(parent);
            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf)) AssetDatabase.CreateFolder(parent, leaf);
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

    /// <summary>
    /// Editor implementation of <see cref="IGroundImagerySceneBuilder"/> wiring satellite tile chunks,
    /// OSM RGBA mask persistence, and horizon backdrop material saving.
    /// </summary>
    public sealed class EditorSatelliteGroundSceneBuilder : IGroundImagerySceneBuilder
    {
        public static readonly EditorSatelliteGroundSceneBuilder Instance = new EditorSatelliteGroundSceneBuilder();

        public bool TryBuildSatelliteGround(
            RoadNetworkData data,
            Transform envRoot,
            GroundImageryProvider provider,
            HanoiLightingPreset lightingPreset,
            bool persistAssets,
            bool generateColliders)
        {
            float radius = data.Metadata != null && data.Metadata.RadiusMeters > 20f ? data.Metadata.RadiusMeters : 350f;
            float fetchExtent = Mathf.Clamp(radius + 85f, 220f, 1200f);

            var imagery = MapTileGroundFetcher.FetchAndBuildGround(
                data.Metadata.OriginLatitude,
                data.Metadata.OriginLongitude,
                fetchExtent,
                provider,
                persistAssets);

            if (imagery == null || !imagery.Success || imagery.Chunks == null || imagery.Chunks.Count == 0)
                return false;

            Texture2D osmMaskTex = OsmGroundMaskGenerator.Generate(data, imagery.SouthWestLocal, imagery.NorthEastLocal, persistAssets);
            Vector4 maskBounds = OsmGroundMaskGenerator.ComputeMaskBoundsVector(imagery.SouthWestLocal, imagery.NorthEastLocal);

            float maxAvailableRadius = Mathf.Min(
                Mathf.Min(Mathf.Abs(imagery.SouthWestLocal.x), Mathf.Abs(imagery.NorthEastLocal.x)),
                Mathf.Min(Mathf.Abs(imagery.SouthWestLocal.z), Mathf.Abs(imagery.NorthEastLocal.z))) - 6f;
            float outerR = Mathf.Clamp(radius * 1.08f, 120f, Mathf.Max(140f, maxAvailableRadius));
            float innerR = Mathf.Clamp(radius * 0.92f, 80f, outerR - 25f);
            Vector4 centerRadius = new Vector4(0f, 0f, innerR, outerR);

            Texture2D backdropTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Project/Hanoi/Textures/Environment/ground_albedo.jpg");
            Color backdropColor = HanoiLighting.GetHorizonBackdropColor(lightingPreset);
            const float backdropTiling = 0.008f;

            var satRoot = new GameObject("BaseGroundPlane_Satellite");
            satRoot.transform.SetParent(envRoot, false);

            foreach (var chunk in imagery.Chunks)
            {
                if (chunk?.Material == null) continue;
                Material mat = chunk.Material;
                if (osmMaskTex != null && mat.HasProperty("_OsmMaskMap")) mat.SetTexture("_OsmMaskMap", osmMaskTex);
                if (mat.HasProperty("_MaskBounds")) mat.SetVector("_MaskBounds", maskBounds);
                if (mat.HasProperty("_MaskCenterRadius")) mat.SetVector("_MaskCenterRadius", centerRadius);
                if (backdropTex != null && mat.HasProperty("_BackdropMap")) mat.SetTexture("_BackdropMap", backdropTex);
                if (mat.HasProperty("_BackdropColor")) mat.SetColor("_BackdropColor", backdropColor);
                if (mat.HasProperty("_BackdropTiling")) mat.SetFloat("_BackdropTiling", backdropTiling);
                if (persistAssets) EditorUtility.SetDirty(mat);

                var bp = EnvironmentSceneBuilder.BuildGridPlaneBlueprint(
                    $"SatelliteChunk_{chunk.Row}_{chunk.Col}_Mesh",
                    chunk.SouthWestLocal.x, chunk.NorthEastLocal.x,
                    chunk.SouthWestLocal.z, chunk.NorthEastLocal.z,
                    EnvironmentSceneBuilder.SatelliteGroundElevationY,
                    grid: 4, worldSpaceUvs: false);

                UnityMeshFactory.CreateMeshObject(
                    $"SatelliteChunk_{chunk.Row}_{chunk.Col}",
                    satRoot.transform,
                    bp,
                    mat,
                    addCollider: generateColliders,
                    castShadows: false,
                    receiveShadows: true);
            }

            if (persistAssets) AssetDatabase.SaveAssets();

            BuildHorizonBackdropPlane(envRoot, backdropTex, backdropColor, backdropTiling, persistAssets);
            return true;
        }

        private static void BuildHorizonBackdropPlane(
            Transform envRoot, Texture2D backdropTex, Color backdropColor, float worldTiling, bool persistAssets)
        {
            const string backdropMatPath = "Assets/Project/Hanoi/Materials/M_SatelliteBackdrop.mat";
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Standard");

            Material mat = persistAssets ? AssetDatabase.LoadAssetAtPath<Material>(backdropMatPath) : null;
            bool isNew = mat == null;
            if (isNew) mat = new Material(shader) { name = "M_SatelliteBackdrop" };
            else if (mat.shader != shader) mat.shader = shader;

            if (backdropTex != null)
            {
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", backdropTex);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", backdropTex);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", backdropColor);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", backdropColor);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.04f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);

            if (persistAssets)
            {
                if (isNew) AssetDatabase.CreateAsset(mat, backdropMatPath);
                else EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
            }

            const float extent = 4500f;
            const float backdropY = -0.34f;
            var bp = EnvironmentSceneBuilder.BuildGridPlaneBlueprint(
                "BaseGroundBackdrop_Mesh", -extent, extent, -extent, extent, backdropY, grid: 8, worldSpaceUvs: true, uvScale: worldTiling);

            UnityMeshFactory.CreateMeshObject(
                "BaseGroundBackdrop",
                envRoot,
                bp,
                mat,
                addCollider: false,
                castShadows: false,
                receiveShadows: false);
        }
    }
}
