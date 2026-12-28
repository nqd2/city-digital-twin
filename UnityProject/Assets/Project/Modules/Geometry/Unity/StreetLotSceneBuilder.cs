using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
        private static readonly ConditionalWeakTable<RoadNetworkData, Dictionary<int, StreetLotPlanResult>> PlanCache =
            new ConditionalWeakTable<RoadNetworkData, Dictionary<int, StreetLotPlanResult>>();

        private static readonly ConditionalWeakTable<RoadNetworkData, Dictionary<int, CachedPickedPlacements>> PickedCache =
            new ConditionalWeakTable<RoadNetworkData, Dictionary<int, CachedPickedPlacements>>();

        private sealed class CachedPickedPlacements
        {
            public List<PendingPrefabPlacement> Placements;
            public List<Vector3> PocketGreenSpots;
        }

        private readonly IBuildingVariantCatalog _variantCatalog;
        private readonly IBuildingPrefabProvider _prefabProvider;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;

        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public bool GenerateColliders = false;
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

        /// <summary>
        /// Pre-computes and caches the pure-C# street lot plan ahead of frame-budgeted streaming uploads.
        /// </summary>
        public static void PrewarmPlan(
            RoadNetworkData data,
            bool hasSidewalks,
            bool enableServiceAlleyInfill = true,
            bool enableInteriorBlockInfill = true)
        {
            if (data?.Segments == null || data.Segments.Count == 0) return;
            GetOrBuildPlan(data, hasSidewalks, enableServiceAlleyInfill, enableInteriorBlockInfill);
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

            using var cursor = BeginIncrementalBuildCore(data, baseElevationY, hasSidewalks, parent, owner, acceptFacadePos: null);
            if (cursor == null) return null;
            cursor.Step(int.MaxValue);
            return cursor.FinishRootOnly();
        }

        public IBuildingGeometryInstance BuildInstance(
            RoadNetworkData data,
            float baseElevationY,
            bool hasSidewalks,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null,
            Func<Vector3, bool> acceptFacadePos = null)
        {
            using var cursor = BeginIncrementalBuild(data, baseElevationY, hasSidewalks, parent, isPersistentAsset, acceptFacadePos);
            if (cursor == null) return null;
            cursor.Step(int.MaxValue);
            return cursor.Finish();
        }

        /// <summary>
        /// Prepares a frame-sliced build cursor over the cached street-lot plan so callers (such as
        /// chunk streaming uploaders) can instantiate prefabs in small per-frame batches.
        /// </summary>
        public StreetLotBuildCursor BeginIncrementalBuild(
            RoadNetworkData data,
            float baseElevationY,
            bool hasSidewalks,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null,
            Func<Vector3, bool> acceptFacadePos = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || _variantCatalog == null || _prefabProvider == null)
                return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var cursor = BeginIncrementalBuildCore(data, baseElevationY, hasSidewalks, parent, owner, acceptFacadePos);
                if (cursor == null)
                {
                    owner.Dispose();
                    return null;
                }
                return cursor;
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        private StreetLotBuildCursor BeginIncrementalBuildCore(
            RoadNetworkData data,
            float baseElevationY,
            bool hasSidewalks,
            Transform parent,
            GeometryResourceOwner owner,
            Func<Vector3, bool> acceptFacadePos)
        {
            var allSpecs = _variantCatalog.GetBuildingVariants();
            if (allSpecs == null || allSpecs.Count == 0) return null;

            CachedPickedPlacements cached = GetOrBuildPickedPlacements(
                data, allSpecs, hasSidewalks, EnableServiceAlleyInfill, EnableInteriorBlockInfill);
            if (cached == null) return null;

            PocketGreenSpots = new List<Vector3>(cached.PocketGreenSpots);

            var pending = new List<PendingPrefabPlacement>(64);
            bool hasInterior = false;
            var all = cached.Placements;
            for (int i = 0; i < all.Count; i++)
            {
                var item = all[i];
                Vector3 pos = new Vector3(item.Position.x, baseElevationY, item.Position.z);
                if (acceptFacadePos != null && !acceptFacadePos(pos)) continue;
                item.Position = pos;
                pending.Add(item);
                if (item.IsInterior) hasInterior = true;
            }

            if (pending.Count == 0 && acceptFacadePos != null)
            {
                return null;
            }

            var infillRoot = new GameObject("StreetBuildings");
            if (parent != null) infillRoot.transform.SetParent(parent, false);
            owner?.SetRoot(infillRoot);

            var refs = new BuildingSceneReferences { Root = infillRoot };
            refs.SetPocketGreenSpots(PocketGreenSpots);

            Transform interiorGroup = null;
            if (hasInterior)
            {
                var interiorGo = new GameObject("InteriorBlockBuildings");
                interiorGo.transform.SetParent(infillRoot.transform, false);
                interiorGroup = interiorGo.transform;
                refs.InteriorBlockGroup = interiorGroup;
            }

            return new StreetLotBuildCursor(
                pending,
                _prefabProvider,
                _prefabInstantiator,
                infillRoot,
                interiorGroup,
                owner,
                refs,
                GenerateColliders);
        }

        private static CachedPickedPlacements GetOrBuildPickedPlacements(
            RoadNetworkData data,
            IReadOnlyList<BuildingVariantSpec> allSpecs,
            bool hasSidewalks,
            bool enableServiceAlleyInfill,
            bool enableInteriorBlockInfill)
        {
            int key = ((hasSidewalks ? 1 : 0) | (enableServiceAlleyInfill ? 2 : 0) | (enableInteriorBlockInfill ? 4 : 0))
                      ^ (allSpecs.Count << 4)
                      ^ ((allSpecs[0].VariantId != null ? allSpecs[0].VariantId.GetHashCode() : 0) << 12);
            lock (PickedCache)
            {
                if (!PickedCache.TryGetValue(data, out var byKey))
                {
                    byKey = new Dictionary<int, CachedPickedPlacements>();
                    PickedCache.Add(data, byKey);
                }
                if (byKey.TryGetValue(key, out var hit)) return hit;

                var tubeSpecs = allSpecs.Where(s => s.IsValid && s.Type == "tube").ToList();
                if (tubeSpecs.Count == 0) return null;

                var midTubeSpecs = tubeSpecs.Where(s => s.Floors <= 4).ToList();
                if (midTubeSpecs.Count == 0) midTubeSpecs = tubeSpecs;

                var plan = GetOrBuildPlan(data, hasSidewalks, enableServiceAlleyInfill, enableInteriorBlockInfill);
                var placements = new List<PendingPrefabPlacement>(256);

                for (int r = 0; r < plan.RoadsideRows.Count; r++)
                {
                    CollectRowPlacements(plan.RoadsideRows[r], tubeSpecs, 0f, isInterior: false, acceptFacadePos: null, placements);
                }
                for (int r = 0; r < plan.InteriorRows.Count; r++)
                {
                    CollectRowPlacements(plan.InteriorRows[r], midTubeSpecs, 0f, isInterior: true, acceptFacadePos: null, placements);
                }

                var entry = new CachedPickedPlacements
                {
                    Placements = placements,
                    PocketGreenSpots = plan.PocketGreenSpots
                };
                byKey[key] = entry;
                return entry;
            }
        }

        private static void CollectRowPlacements(
            PlannedLotRow row,
            List<BuildingVariantSpec> specs,
            float baseElevationY,
            bool isInterior,
            Func<Vector3, bool> acceptFacadePos,
            List<PendingPrefabPlacement> output)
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

                var lot = row.Lots[i];
                Vector3 pos = new Vector3(lot.FacadePos.x, baseElevationY, lot.FacadePos.z);
                if (acceptFacadePos != null && !acceptFacadePos(pos)) continue;

                float targetW = lot.Width > 0.1f ? lot.Width : StreetLotPlanner.DefaultLotWidth;
                float desiredDepthScale = lot.Depth / Mathf.Max(pick.variant.Depth, 0.1f);
                if (desiredDepthScale < 0.42f) continue; // Never stretch a deep prefab past its lot onto adjacent asphalt.
                float depthScale = Mathf.Clamp(desiredDepthScale, 0.42f, 2.25f);

                output.Add(new PendingPrefabPlacement
                {
                    LibraryIndex = pick.variant.LibraryIndex,
                    ObjectName = $"TubeHouse_{pick.variant.VariantId}_{i:D2}",
                    Position = pos,
                    Rotation = Quaternion.LookRotation(lot.FacadeDir, Vector3.up),
                    Scale = new Vector3(targetW / Mathf.Max(pick.variant.Frontage, 0.1f), 1.0f, depthScale),
                    Frontage = Mathf.Max(pick.variant.Frontage, 1.0f),
                    Depth = Mathf.Max(pick.variant.Depth, 1.0f),
                    Height = Mathf.Max(pick.variant.Height, 3.5f),
                    IsInterior = isInterior
                });
            }
        }

        private static StreetLotPlanResult GetOrBuildPlan(
            RoadNetworkData data,
            bool hasSidewalks,
            bool enableServiceAlleyInfill,
            bool enableInteriorBlockInfill)
        {
            int key = (hasSidewalks ? 1 : 0) | (enableServiceAlleyInfill ? 2 : 0) | (enableInteriorBlockInfill ? 4 : 0);
            lock (PlanCache)
            {
                if (!PlanCache.TryGetValue(data, out var byFlags))
                {
                    byFlags = new Dictionary<int, StreetLotPlanResult>();
                    PlanCache.Add(data, byFlags);
                }
                if (byFlags.TryGetValue(key, out var cached)) return cached;

                var built = StreetLotPlanner.Plan(data, hasSidewalks, enableServiceAlleyInfill, enableInteriorBlockInfill);
                byFlags[key] = built;
                return built;
            }
        }

        internal struct PendingPrefabPlacement
        {
            public int LibraryIndex;
            public string ObjectName;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            public float Frontage;
            public float Depth;
            public float Height;
            public bool IsInterior;
        }
    }

    /// <summary>
    /// Frame-budgeted cursor for instantiating street-lot tube-house prefabs incrementally across frames.
    /// Disposing before <see cref="Finish"/> cleanly destroys any partially created hierarchy.
    /// </summary>
    public sealed class StreetLotBuildCursor : IDisposable
    {
        private readonly List<StreetLotSceneBuilder.PendingPrefabPlacement> _pending;
        private readonly IBuildingPrefabProvider _prefabProvider;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;
        private readonly GameObject _infillRoot;
        private readonly Transform _interiorGroup;
        private readonly GeometryResourceOwner _owner;
        private readonly BuildingSceneReferences _refs;
        private readonly bool _generateColliders;

        private int _index;
        private bool _finished;
        private bool _disposed;

        public int TotalPendingCount => _pending.Count;
        public int InstantiatedCount => _index;
        public bool IsComplete => _index >= _pending.Count;

        internal StreetLotBuildCursor(
            List<StreetLotSceneBuilder.PendingPrefabPlacement> pending,
            IBuildingPrefabProvider prefabProvider,
            Func<GameObject, Transform, GameObject> prefabInstantiator,
            GameObject infillRoot,
            Transform interiorGroup,
            GeometryResourceOwner owner,
            BuildingSceneReferences refs,
            bool generateColliders = false)
        {
            _pending = pending;
            _prefabProvider = prefabProvider;
            _prefabInstantiator = prefabInstantiator;
            _infillRoot = infillRoot;
            _interiorGroup = interiorGroup;
            _owner = owner;
            _refs = refs;
            _generateColliders = generateColliders;
        }

        /// <summary>
        /// Instantiates up to <paramref name="maxPrefabsPerStep"/> prefabs.
        /// Returns true when all pending prefabs have been placed.
        /// </summary>
        public bool Step(int maxPrefabsPerStep)
        {
            if (_disposed || _finished) return true;

            int budget = Mathf.Max(1, maxPrefabsPerStep);
            int limit = Mathf.Min(_pending.Count, _index + budget);
            while (_index < limit)
            {
                var item = _pending[_index++];
                GameObject prefab = _prefabProvider.GetBuildingVariantPrefab(item.LibraryIndex);
                if (prefab == null) continue;

                Transform targetParent = item.IsInterior && _interiorGroup != null
                    ? _interiorGroup
                    : _infillRoot.transform;
                var go = _prefabInstantiator(prefab, targetParent);
                if (go == null) continue;

                go.name = item.ObjectName;
                go.transform.SetPositionAndRotation(item.Position, item.Rotation);
                go.transform.localScale = item.Scale;

                if (_generateColliders && go.GetComponent<Collider>() == null)
                {
                    var box = go.AddComponent<BoxCollider>();
                    // Building extends backward along -Z from FacadePos (local +Z faces the street)
                    box.center = new Vector3(0f, item.Height * 0.5f, -item.Depth * 0.5f);
                    box.size = new Vector3(item.Frontage, item.Height, item.Depth);
                }

                // Prefab meshes and materials are Shared/Persistent assets, never Owned by the scene instance.
                _owner?.RegisterSharedHierarchyAssets(go);
                _refs.AddBuildingObject(go);
            }

            return _index >= _pending.Count;
        }

        public IBuildingGeometryInstance Finish()
        {
            if (_disposed || _finished) return null;
            _finished = true;
            return new BuildingGeometryInstance(_infillRoot, _refs, _owner);
        }

        internal GameObject FinishRootOnly()
        {
            if (_disposed || _finished) return null;
            _finished = true;
            return _infillRoot;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_finished)
            {
                if (_owner != null)
                {
                    _owner.Dispose();
                }
                else if (_infillRoot != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(_infillRoot);
                    else UnityEngine.Object.DestroyImmediate(_infillRoot);
                }
            }
        }
    }
}
