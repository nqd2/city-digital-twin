using System.IO;
using Project.Geometry.Core.Environment;
using Project.RoadNetwork;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade persisting <see cref="OsmGroundMaskRasterizer"/> output to PNG asset with linear RGBA TextureImporter settings.
    /// </summary>
    public static class OsmGroundMaskGenerator
    {
        public const string SavedMaskAssetPath = "Assets/Project/Hanoi/Textures/T_OsmGroundMask_Active.png";
        public const int DefaultResolution = OsmGroundMaskRasterizer.DefaultResolution;

        public static Vector2 WorldToMaskUV(Vector3 worldPos, Vector3 southWestLocal, Vector3 northEastLocal)
            => OsmGroundMaskRasterizer.WorldToMaskUV(worldPos, southWestLocal, northEastLocal);

        public static Vector4 ComputeMaskBoundsVector(Vector3 southWestLocal, Vector3 northEastLocal)
            => OsmGroundMaskRasterizer.ComputeMaskBoundsVector(southWestLocal, northEastLocal);

        public static Texture2D Generate(
            RoadNetworkData data,
            Vector3 southWestLocal,
            Vector3 northEastLocal,
            bool persistAsset = true,
            int resolution = DefaultResolution)
        {
            Color32[] pixels = OsmGroundMaskRasterizer.Rasterize(data, southWestLocal, northEastLocal, resolution, out int res);

            var tex = new Texture2D(res, res, TextureFormat.RGBA32, mipChain: false, linear: true);
            tex.SetPixels32(pixels);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);

            if (!persistAsset)
            {
                return tex;
            }

            string absPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", SavedMaskAssetPath));
            Directory.CreateDirectory(Path.GetDirectoryName(absPath));
            File.WriteAllBytes(absPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(SavedMaskAssetPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(SavedMaskAssetPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.alphaIsTransparency = false;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.mipmapEnabled = false;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.maxTextureSize = res;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(SavedMaskAssetPath);
        }
    }
}
