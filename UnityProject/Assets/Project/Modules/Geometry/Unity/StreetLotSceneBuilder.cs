using System;
using System.Collections.Generic;
using System.Linq;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for roadside and interior-block tube-house infill.
    /// Uses an injectable prefab instantiator callback (UnityEngine.Object.Instantiate at runtime;
    /// PrefabUtility.InstantiatePrefab in Editor to preserve prefab asset links).
    /// </summary>
    public sealed class StreetLotSceneBuilder
    {
        private readonly IBuildingVariantCatalog _variantCatalog;
        private readonly IBuildingPrefabProvider _prefabProvider;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;

        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public List<Vector3> PocketGreenSpots { get; private set; } = new List<Vector3>();

        public StreetLotSceneBuilder(
            IBuildingVariantCatalog variantCatalog,
            IBuildingPrefabProvider prefabProvider,
            Func<GameObject, Transform, GameObject> prefabInstantiator = null)
        {
            _variantCatalog = variantCatalog;
            _prefabProvider = prefabProvider;
            _prefabInstantiator = prefabInstantiator ?? DefaultRuntimeInstantiate;
        }

        private static GameObject DefaultRuntimeInstantiate(GameObject prefab, Transform parent)
        {
            return UnityEngine.Object.Instantiate(prefab, parent);
        }

        public GameObject Build(
            RoadNetworkData data,
            Transform parent,
            float baseElevationY,
            bool hasSidewalks,
            GeometryResourceOwner owner = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || parent == null || _variantCatalog == null || _prefabProvider == null)
                return null;

            var refs = new BuildingSceneReferences();
            return BuildCore(data, parent, baseElevationY, hasSidewalks, owner, refs);
        }

        public IBuildingGeometryInstance BuildInstance(
            RoadNetworkData data,
            float baseElevationY,
            bool hasSidewalks,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || _variantCatalog == null || _prefabProvider == null)
                return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var refs = new BuildingSceneReferences();
                GameObject infillRoot = BuildCore(data, parent, baseElevationY, hasSidewalks, owner, refs);
                if (infillRoot == null)
                {
                    owner.Dispose();
                    return null;
                }
                owner.SetRoot(infillRoot);
                return new BuildingGeometryInstance(infillRoot, refs, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        private GameObject BuildCore(
            RoadNetworkData data,
            Transform parent,
            float baseElevationY,
            bool hasSidewalks,
            GeometryResourceOwner owner,
            BuildingSceneReferences refs)
        {
            var allSpecs = _variantCatalog.GetBuildingVariants();
            if (allSpecs == null || allSpecs.Count == 0) return null;

            var tubeSpecs = allSpecs.Where(s => s.IsValid && s.Type == "tube").ToList();
            if (tubeSpecs.Count == 0) return null;

            var midTubeSpecs = tubeSpecs.Where(s => s.Floors <= 4).ToList();
            if (midTubeSpecs.Count == 0) midTubeSpecs = tubeSpecs;

            var infillRoot = new GameObject("StreetBuildings");
            if (parent != null) infillRoot.transform.SetParent(parent, false);
            owner?.TrackOwnedGameObject(infillRoot);
            refs.Root = infillRoot;

            var plan = StreetLotPlanner.Plan(data, hasSidewalks, EnableServiceAlleyInfill, EnableInteriorBlockInfill);
            PocketGreenSpots = new List<Vector3>(plan.PocketGreenSpots);
            refs.SetPocketGreenSpots(PocketGreenSpots);

            for (int r = 0; r < plan.RoadsideRows.Count; r++)
            {
                InstantiateRow(plan.RoadsideRows[r], tubeSpecs, infillRoot.transform, baseElevationY, owner, refs);
            }

            if (plan.InteriorRows.Count > 0)
            {
                var interiorGroup = new GameObject("InteriorBlockBuildings");
                interiorGroup.transform.SetParent(infillRoot.transform, false);
                refs.InteriorBlockGroup = interiorGroup.transform;
                for (int r = 0; r < plan.InteriorRows.Count; r++)
                {
                    InstantiateRow(plan.InteriorRows[r], midTubeSpecs, interiorGroup.transform, baseElevationY, owner, refs);
                }
            }

            return infillRoot;
        }

        private void InstantiateRow(
            PlannedLotRow row,
            List<BuildingVariantSpec> specs,
            Transform parent,
            float baseElevationY,
            GeometryResourceOwner owner,
            BuildingSceneReferences refs)
        {
            if (row?.Lots == null || row.Lots.Count == 0) return;

            var pickerLots = new List<TubeHousePicker.Lot>(row.Lots.Count);
            for (int i = 0; i < row.Lots.Count; i++)
            {
                pickerLots.Add(new TubeHousePicker.Lot
                {
                    depth = row.Lots[i].Depth,
                    openLeft = (i == 0),
                    openRight = (i == row.Lots.Count - 1)
                });
            }

            var picks = TubeHousePicker.PickRow(specs, pickerLots, true, true, row.Seed);

            for (int i = 0; i < row.Lots.Count; i++)
            {
                var pick = picks[i];
                if (!pick.hasVariant) continue;

                int libIdx = pick.variant.LibraryIndex;
                GameObject prefab = _prefabProvider.GetBuildingVariantPrefab(libIdx);
                if (prefab == null) continue;

                var lot = row.Lots[i];
                var go = _prefabInstantiator(prefab, parent);
                if (go == null) continue;

                go.name = $"TubeHouse_{pick.variant.VariantId}_{i:D2}";
                Vector3 pos = new Vector3(lot.FacadePos.x, baseElevationY, lot.FacadePos.z);
                Quaternion rot = Quaternion.LookRotation(lot.FacadeDir, Vector3.up);
                go.transform.SetPositionAndRotation(pos, rot);

                float targetW = lot.Width > 0.1f ? lot.Width : StreetLotPlanner.DefaultLotWidth;
                float desiredDepthScale = lot.Depth / Mathf.Max(pick.variant.Depth, 0.1f);
                float depthScale = Mathf.Clamp(Mathf.Min(pick.depthScale, desiredDepthScale), 0.52f, 1.15f);
                go.transform.localScale = new Vector3(
                    targetW / Mathf.Max(pick.variant.Frontage, 0.1f),
                    1.0f,
                    depthScale);

                // Prefab meshes and materials are Shared/Persistent assets, never Owned by the scene instance.
                owner?.RegisterSharedHierarchyAssets(go);
                refs.AddBuildingObject(go);
            }
        }
    }
}
