using System;
using System.Collections.Generic;
using System.Linq;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for roadside and interior-block Hanoi tube-house infill.
    /// Uses an injectable prefab instantiator callback (UnityEngine.Object.Instantiate at runtime;
    /// PrefabUtility.InstantiatePrefab in Editor to preserve prefab asset links).
    /// </summary>
    public sealed class StreetLotSceneBuilder
    {
        private readonly IHanoiMaterialProvider _materials;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;

        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public List<Vector3> PocketGreenSpots { get; private set; } = new List<Vector3>();

        public StreetLotSceneBuilder(
            IHanoiMaterialProvider materials,
            Func<GameObject, Transform, GameObject> prefabInstantiator = null)
        {
            _materials = materials;
            _prefabInstantiator = prefabInstantiator ?? DefaultRuntimeInstantiate;
        }

        private static GameObject DefaultRuntimeInstantiate(GameObject prefab, Transform parent)
        {
            return UnityEngine.Object.Instantiate(prefab, parent);
        }

        public GameObject Build(RoadNetworkData data, Transform parent, float baseElevationY, bool hasSidewalks)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || parent == null || _materials == null)
                return null;

            var library = _materials.LoadBuildingLibrary();
            if (library == null || library.Count == 0) return null;

            var allSpecs = HanoiTrimAtlasAdapter.ToVariantSpecs(library);
            var tubeSpecs = allSpecs.Where(s => s.Type == "tube").ToList();
            if (tubeSpecs.Count == 0) return null;

            var midTubeSpecs = tubeSpecs.Where(s => s.Floors <= 4).ToList();
            if (midTubeSpecs.Count == 0) midTubeSpecs = tubeSpecs;

            var infillRoot = new GameObject("StreetBuildings");
            infillRoot.transform.SetParent(parent, false);

            var plan = StreetLotPlanner.Plan(data, hasSidewalks, EnableServiceAlleyInfill, EnableInteriorBlockInfill);
            PocketGreenSpots = new List<Vector3>(plan.PocketGreenSpots);

            for (int r = 0; r < plan.RoadsideRows.Count; r++)
            {
                InstantiateRow(plan.RoadsideRows[r], tubeSpecs, library, infillRoot.transform, baseElevationY);
            }

            if (plan.InteriorRows.Count > 0)
            {
                var interiorGroup = new GameObject("InteriorBlockBuildings");
                interiorGroup.transform.SetParent(infillRoot.transform, false);
                for (int r = 0; r < plan.InteriorRows.Count; r++)
                {
                    InstantiateRow(plan.InteriorRows[r], midTubeSpecs, library, interiorGroup.transform, baseElevationY);
                }
            }

            return infillRoot;
        }

        private void InstantiateRow(
            PlannedLotRow row,
            List<BuildingVariantSpec> specs,
            IReadOnlyList<BuildingVariant> library,
            Transform parent,
            float baseElevationY)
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
                if (libIdx < 0 || libIdx >= library.Count) continue;
                var variant = library[libIdx];
                if (variant == null) continue;

                var lot = row.Lots[i];
                var go = _prefabInstantiator(variant.gameObject, parent);
                if (go == null) continue;

                go.name = $"TubeHouse_{variant.variantId}_{i:D2}";
                Vector3 pos = new Vector3(lot.FacadePos.x, baseElevationY, lot.FacadePos.z);
                Quaternion rot = Quaternion.LookRotation(lot.FacadeDir, Vector3.up);
                go.transform.SetPositionAndRotation(pos, rot);

                float targetW = lot.Width > 0.1f ? lot.Width : StreetLotPlanner.DefaultLotWidth;
                float desiredDepthScale = lot.Depth / Mathf.Max(variant.depth, 0.1f);
                float depthScale = Mathf.Clamp(Mathf.Min(pick.depthScale, desiredDepthScale), 0.52f, 1.15f);
                go.transform.localScale = new Vector3(
                    targetW / Mathf.Max(variant.frontage, 0.1f),
                    1.0f,
                    depthScale);
            }
        }
    }
}
