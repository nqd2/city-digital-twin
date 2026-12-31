using System.Collections.Generic;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Imports Hanoi V2 trees, street furniture props, and vehicle meshes and wires them into the catalog.
    /// </summary>
    internal static class HanoiStreetPropsImporter
    {
        private static readonly string[] TreeModelNames =
        {
            "Tree_XaCu_01", "Tree_BangLang_02", "Tree_Phuong_03", "Tree_SaoDen_04"
        };

        private static readonly string[] SinglePropModelNames =
        {
            "Pole_StreetLamp_Arterial",
            "Pole_Utility_Alley",
            "Prop_Scooter_Parked_A",
            "Prop_Scooter_Parked_B",
            "Prop_Umbrella_Stall",
            "Prop_PlasticStools_Cluster",
            "Prop_TrashBin_VN",
            "Prop_TrafficSign_VN",
            "Prop_PlanterBox"
        };

        private static readonly string[] ScooterModelNames =
        {
            "Prop_Scooter_Parked_A", "Prop_Scooter_Parked_B"
        };

        private static readonly string[] SidewalkClutterModelNames =
        {
            "Prop_Umbrella_Stall",
            "Prop_PlasticStools_Cluster",
            "Prop_TrashBin_VN",
            "Prop_TrafficSign_VN"
        };

        private static readonly string[] VehicleModelNames =
        {
            "Veh_Motorbike", "Veh_Sedan", "Veh_Truck", "Veh_Bus"
        };

        internal static void ImportStreetPropsV2(Dictionary<string, Material> mats, bool forceReimport)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string name in TreeModelNames)
                    HanoiAssetImporter.RemapFbxMaterials($"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx", mats, forceReimport);
                foreach (string name in SinglePropModelNames)
                    HanoiAssetImporter.RemapFbxMaterials($"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx", mats, forceReimport);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (string name in TreeModelNames)
            {
                string fbxPath = $"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx";
                string prefabPath = $"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    HanoiAssetImporter.SetupLods(go, HanoiAssetPaths.TreeLodHeights);
                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }

            foreach (string name in SinglePropModelNames)
            {
                string fbxPath = $"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx";
                string prefabPath = $"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        internal static void ImportVehiclesV2(Dictionary<string, Material> mats, bool forceReimport)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string name in VehicleModelNames)
                    HanoiAssetImporter.RemapFbxMaterials($"{HanoiAssetPaths.VehiclesDir}/{name}.fbx", mats, forceReimport);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        internal static void PopulateStreetPropsAndVehicles(HanoiMaterialCatalog catalog)
        {
            catalog.TreePrefabs = new List<GameObject>();
            foreach (string name in TreeModelNames)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab");
                if (go != null) catalog.TreePrefabs.Add(go);
            }

            catalog.StreetLampArterialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Pole_StreetLamp_Arterial.prefab");
            catalog.UtilityPoleAlleyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Pole_Utility_Alley.prefab");
            catalog.PlanterBoxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Prop_PlanterBox.prefab");

            catalog.ScooterPrefabs = new List<GameObject>();
            foreach (string sc in ScooterModelNames)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{sc}.prefab");
                if (go != null) catalog.ScooterPrefabs.Add(go);
            }

            catalog.SidewalkClutterPrefabs = new List<GameObject>();
            foreach (string pr in SidewalkClutterModelNames)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{pr}.prefab");
                if (go != null) catalog.SidewalkClutterPrefabs.Add(go);
            }

            catalog.PowerlineMaterial = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Powerline.mat");

            // Load normalized 3D traffic vehicle meshes
            catalog.MotorbikeMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Motorbike.fbx");
            catalog.SedanMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Sedan.fbx");
            catalog.TruckMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Truck.fbx");
            catalog.BusMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Bus.fbx");
        }

        private static Mesh LoadFirstMesh(string fbxPath)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
            if (assets == null) return null;
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is Mesh m) return m;
            }
            return null;
        }
    }
}
