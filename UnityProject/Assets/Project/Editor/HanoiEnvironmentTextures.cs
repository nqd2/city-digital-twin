using System.IO;
using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Ensures CC0 environment textures under Assets/Project/Hanoi/Textures/Environment/
    /// exist and are imported with optimal URP settings, generating seamless C# procedural
    /// PNG fallbacks (water wave normals, grass, bark, foliage alpha atlas) whenever a file is absent.
    /// </summary>
    public static class HanoiEnvironmentTextures
    {
        public const string EnvTexturesDir = HanoiMaterialManager.TexturesDir + "/Environment";

        public static void EnsureAllTextures()
        {
            EnsureFolder();
            EnsureWaterNormalMap();
            EnsureGrassFallbackIfMissing();
            EnsureBarkFallbackIfMissing();
            EnsureGroundFallbackIfMissing();
            EnsurePlazaFallbackIfMissing();
            EnsureFoliageAtlasFallbackIfMissing();
        }

        public static Texture2D LoadEnvTexture(string baseName, bool normalMap = false, bool alphaCoverage = false)
        {
            EnsureAllTextures();

            string path = ResolveExistingPath(baseName);
            if (string.IsNullOrEmpty(path)) return null;

            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }

            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp != null)
            {
                var wantType = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
                bool dirty = imp.textureType != wantType
                             || (!normalMap && !imp.sRGBTexture)
                             || imp.maxTextureSize != 1024
                             || imp.anisoLevel != 8
                             || !imp.mipmapEnabled
                             || imp.alphaIsTransparency != alphaCoverage
                             || imp.mipMapsPreserveCoverage != alphaCoverage;

                if (dirty)
                {
                    imp.textureType = wantType;
                    if (!normalMap) imp.sRGBTexture = true;
                    imp.maxTextureSize = 1024;
                    imp.anisoLevel = 8;
                    imp.mipmapEnabled = true;
                    imp.wrapMode = TextureWrapMode.Repeat;
                    imp.filterMode = FilterMode.Trilinear;
                    imp.alphaIsTransparency = alphaCoverage;
                    imp.mipMapsPreserveCoverage = alphaCoverage;
                    if (alphaCoverage) imp.alphaTestReferenceValue = 0.42f;
                    var ps = imp.GetDefaultPlatformTextureSettings();
                    ps.textureCompression = TextureImporterCompression.CompressedHQ;
                    imp.SetPlatformTextureSettings(ps);
                    imp.SaveAndReimport();
                    tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                }
            }

            return tex;
        }

        private static string ResolveExistingPath(string baseName)
        {
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".tga" })
            {
                string candidate = $"{EnvTexturesDir}/{baseName}{ext}";
                if (File.Exists(ToDiskPath(candidate)))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static void EnsureFolder()
        {
            if (!AssetDatabase.IsValidFolder(HanoiMaterialManager.TexturesDir))
            {
                AssetDatabase.CreateFolder(HanoiMaterialManager.HanoiRoot, "Textures");
            }
            if (!AssetDatabase.IsValidFolder(EnvTexturesDir))
            {
                AssetDatabase.CreateFolder(HanoiMaterialManager.TexturesDir, "Environment");
            }
        }

        private static string ToDiskPath(string assetPath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private static void EnsureWaterNormalMap()
        {
            if (ResolveExistingPath("water_normal") != null) return;

            const int size = 256;
            var heights = new float[size, size];
            for (int y = 0; y < size; y++)
            {
                float v = (float)y / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (float)x / size;
                    heights[x, y] =
                        0.45f * TileWave(u, v, 3f, 2f, 0.4f) +
                        0.30f * TileWave(u, v, -5f, 4f, 1.2f) +
                        0.15f * TileWave(u, v, 8f, 9f, 2.5f) +
                        0.10f * TileWave(u, v, -13f, 11f, 0.9f);
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, linear: true);
            const float strength = 2.6f;
            for (int y = 0; y < size; y++)
            {
                int ym = (y - 1 + size) % size;
                int yp = (y + 1) % size;
                for (int x = 0; x < size; x++)
                {
                    int xm = (x - 1 + size) % size;
                    int xp = (x + 1) % size;

                    float dx = (heights[xp, y] - heights[xm, y]) * strength;
                    float dy = (heights[x, yp] - heights[x, ym]) * strength;
                    Vector3 n = new Vector3(-dx, -dy, 1f).normalized;
                    tex.SetPixel(x, y, new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f));
                }
            }
            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/water_normal.png");
            Object.DestroyImmediate(tex);
        }

        private static float TileWave(float u, float v, float fx, float fy, float phase)
        {
            float a = Mathf.PI * 2f * (u * fx + v * fy) + phase;
            return Mathf.Sin(a) + 0.4f * Mathf.Cos(a * 2.0f + 0.7f);
        }

        private static void EnsureGrassFallbackIfMissing()
        {
            if (ResolveExistingPath("grass_albedo") != null) return;

            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float n = SeamlessNoise(x / (float)size, y / (float)size, 6f);
                    float fine = SeamlessNoise(x / (float)size, y / (float)size, 24f);
                    Color c = Color.Lerp(new Color(0.24f, 0.39f, 0.16f), new Color(0.37f, 0.52f, 0.22f), n * 0.7f + fine * 0.3f);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/grass_albedo.png");
            Object.DestroyImmediate(tex);
        }

        private static void EnsureBarkFallbackIfMissing()
        {
            if (ResolveExistingPath("bark_albedo") != null) return;

            const int size = 128;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float furrow = Mathf.Sin((x / (float)size) * Mathf.PI * 16f + SeamlessNoise(x / (float)size, y / (float)size, 4f) * 3f) * 0.5f + 0.5f;
                    Color c = Color.Lerp(new Color(0.20f, 0.15f, 0.11f), new Color(0.36f, 0.29f, 0.22f), furrow);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/bark_albedo.png");
            Object.DestroyImmediate(tex);
        }

        private static void EnsureGroundFallbackIfMissing()
        {
            if (ResolveExistingPath("ground_albedo") != null) return;

            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float n = SeamlessNoise(x / (float)size, y / (float)size, 8f);
                    Color c = Color.Lerp(new Color(0.31f, 0.30f, 0.27f), new Color(0.42f, 0.40f, 0.36f), n);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/ground_albedo.png");
            Object.DestroyImmediate(tex);
        }

        private static void EnsurePlazaFallbackIfMissing()
        {
            if (ResolveExistingPath("plaza_albedo") != null) return;

            const int size = 128;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool mortar = (x % 32 == 0) || (y % 32 == 0);
                    float n = SeamlessNoise(x / (float)size, y / (float)size, 10f);
                    Color c = mortar
                        ? new Color(0.44f, 0.43f, 0.41f)
                        : Color.Lerp(new Color(0.64f, 0.62f, 0.58f), new Color(0.74f, 0.71f, 0.66f), n);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/plaza_albedo.png");
            Object.DestroyImmediate(tex);
        }

        private static void EnsureFoliageAtlasFallbackIfMissing()
        {
            if (ResolveExistingPath("foliage_leaf_atlas") != null) return;

            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    tex.SetPixel(x, y, new Color(0.18f, 0.34f, 0.14f, 0f));
                }
            }

            // Stamp organic overlapping elliptical leaves around center stem so cards form realistic silhouettes
            var rng = new System.Random(1337);
            for (int i = 0; i < 42; i++)
            {
                float angle = (float)(rng.NextDouble() * Mathf.PI * 2.0);
                float dist = (float)(rng.NextDouble() * 0.34f);
                Vector2 center = new Vector2(0.5f + Mathf.Cos(angle) * dist, 0.5f + Mathf.Sin(angle) * dist);
                float rx = 0.08f + (float)rng.NextDouble() * 0.07f;
                float ry = rx * 0.52f;
                float rot = angle + (float)(rng.NextDouble() - 0.5) * 0.8f;
                Color leafCol = Color.Lerp(new Color(0.24f, 0.46f, 0.18f, 1f), new Color(0.46f, 0.68f, 0.25f, 1f), (float)rng.NextDouble());

                DrawLeafEllipse(tex, size, center, rx, ry, rot, leafCol);
            }

            tex.Apply();
            WriteTexturePng(tex, $"{EnvTexturesDir}/foliage_leaf_atlas.png");
            Object.DestroyImmediate(tex);
        }

        private static void DrawLeafEllipse(Texture2D tex, int size, Vector2 center, float rx, float ry, float rot, Color col)
        {
            float ca = Mathf.Cos(rot), sa = Mathf.Sin(rot);
            int pad = Mathf.CeilToInt(Mathf.Max(rx, ry) * size) + 2;
            int cx = Mathf.RoundToInt(center.x * size);
            int cy = Mathf.RoundToInt(center.y * size);

            for (int py = Mathf.Max(0, cy - pad); py < Mathf.Min(size, cy + pad); py++)
            {
                for (int px = Mathf.Max(0, cx - pad); px < Mathf.Min(size, cx + pad); px++)
                {
                    float dx = (px / (float)size) - center.x;
                    float dy = (py / (float)size) - center.y;
                    float lx = dx * ca + dy * sa;
                    float ly = -dx * sa + dy * ca;
                    float d = (lx * lx) / (rx * rx) + (ly * ly) / (ry * ry);
                    if (d <= 1.0f)
                    {
                        float shade = 1.0f - 0.22f * Mathf.Abs(ly / ry);
                        Color outC = new Color(col.r * shade, col.g * shade, col.b * shade, 1f);
                        tex.SetPixel(px, py, outC);
                    }
                }
            }
        }

        private static float SeamlessNoise(float u, float v, float freq)
        {
            float a = Mathf.Sin(u * Mathf.PI * 2f * freq) * Mathf.Cos(v * Mathf.PI * 2f * freq);
            float b = Mathf.Cos((u + v) * Mathf.PI * 2f * freq * 0.5f);
            return Mathf.Clamp01(0.5f + 0.3f * a + 0.2f * b);
        }

        private static void WriteTexturePng(Texture2D tex, string assetPath)
        {
            byte[] png = tex.EncodeToPNG();
            string diskPath = ToDiskPath(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(diskPath));
            File.WriteAllBytes(diskPath, png);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
