using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Imports, caches, and loads the Hanoi V2 building library prefabs.
    /// </summary>
    internal static class HanoiBuildingLibraryImporter
    {
        [Serializable]
        private class LibraryV2Manifest
        {
            public int version;
            public VariantV2Entry[] variants;
        }

        [Serializable]
        private class VariantV2Entry
        {
            public string id, type, archetype, file;
            public int floors, lods;
            public float frontage, depth, height;
            public string exposed, top, ground;
            public float[] depth_scale;
        }

        private static List<BuildingVariant> _cachedLibrary;

        internal static void ClearLibraryCache()
        {
            _cachedLibrary = null;
        }

        internal static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true)
        {
            if (_cachedLibrary != null && _cachedLibrary.Count > 0)
            {
                bool valid = true;
                for (int i = 0; i < _cachedLibrary.Count; i++)
                {
                    if (_cachedLibrary[i] == null) { valid = false; break; }
                }
                if (valid) return _cachedLibrary;
            }

            _cachedLibrary = LoadPrefabsInFolder<BuildingVariant>(HanoiAssetPaths.PrefabsDir);
            if ((_cachedLibrary == null || _cachedLibrary.Count == 0) && ensureImported)
            {
                HanoiAssetImporter.ImportAllV2(forceReimport: false);
                _cachedLibrary = LoadPrefabsInFolder<BuildingVariant>(HanoiAssetPaths.PrefabsDir);
            }
            return _cachedLibrary ?? new List<BuildingVariant>();
        }

        internal static void ImportLibraryV2Shophouses(Dictionary<string, Material> mats, bool forceReimport)
        {
            string manifestPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", HanoiAssetPaths.LibraryDir, "library.json"));
            if (!File.Exists(manifestPath))
            {
                Debug.LogWarning($"[HanoiAssetImporter] Missing manifest: {manifestPath}");
                return;
            }
            var manifest = JsonUtility.FromJson<LibraryV2Manifest>(File.ReadAllText(manifestPath));
            if (manifest?.variants == null || manifest.variants.Length == 0) return;

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var v in manifest.variants)
                {
                    HanoiAssetImporter.RemapFbxMaterials($"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx", mats, forceReimport);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (var v in manifest.variants)
            {
                string fbxPath = $"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx";
                string prefabPath = $"{HanoiAssetPaths.PrefabsDir}/{v.id}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;

                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    HanoiAssetImporter.SetupLods(go, HanoiAssetPaths.TubeLodHeights);
                    var info = go.GetComponent<BuildingVariant>() ?? go.AddComponent<BuildingVariant>();
                    info.variantId = v.id;
                    info.type = v.type;
                    info.archetype = v.archetype;
                    info.floors = v.floors;
                    info.frontage = v.frontage;
                    info.depth = v.depth;
                    info.height = v.height;
                    info.exposed = v.exposed ?? "";
                    info.top = v.top ?? "";
                    info.ground = v.ground ?? "";
                    if (v.depth_scale != null && v.depth_scale.Length == 2)
                        info.depthScale = new Vector2(v.depth_scale[0], v.depth_scale[1]);

                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        private static List<T> LoadPrefabsInFolder<T>(string folder) where T : Component
        {
            var list = new List<T>();
            if (!AssetDatabase.IsValidFolder(folder)) return list;
            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { folder });
            Array.Sort(guids, StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null && go.TryGetComponent<T>(out var comp))
                {
                    list.Add(comp);
                }
            }
            list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return list;
        }
    }
}
