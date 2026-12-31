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
    /// Runtime Unity scene builder for street and alley tube-house infill.
    /// Uses an injectable prefab instantiator callback (UnityEngine.Object.Instantiate at runtime;
    /// PrefabUtility.InstantiatePrefab in Editor to preserve prefab asset links).
    /// </summary>
    public sealed class StreetLotSceneBuilder
    {
        private static readonly ConditionalWeakTable<RoadNetworkData, Dictionary<int, StreetLotPlanResult>> PlanCache =
            new ConditionalWeakTable<RoadNetworkData, Dictionary<int, StreetLotPlanResult>>();

        private static readonly ConditionalWeakTable<StreetLotPlanResult, Dictionary<CatalogCacheKey, CachedPickedPlacements>> PickedCache =
            new ConditionalWeakTable<StreetLotPlanResult, Dictionary<CatalogCacheKey, CachedPickedPlacements>>();

        private readonly struct CatalogCacheKey : IEquatable<CatalogCacheKey>
        {
            private readonly BuildingVariantSpec[] _specs;
            private readonly int _hashCode;

            public CatalogCacheKey(IReadOnlyList<BuildingVariantSpec> specs)
            {
                int count = specs != null ? specs.Count : 0;
                _specs = new BuildingVariantSpec[count];
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + count;
                    for (int i = 0; i < count; i++)
                    {
                        BuildingVariantSpec s = specs[i];
                        _specs[i] = s;
                        hash = hash * 31 + s.LibraryIndex;
                        hash = hash * 31 + (s.VariantId != null ? StringComparer.Ordinal.GetHashCode(s.VariantId) : 0);
                        hash = hash * 31 + (s.Type != null ? StringComparer.Ordinal.GetHashCode(s.Type) : 0);
                        hash = hash * 31 + s.Floors;
                        hash = hash * 31 + s.Frontage.GetHashCode();
                        hash = hash * 31 + s.Depth.GetHashCode();
                        hash = hash * 31 + s.Height.GetHashCode();
                        hash = hash * 31 + (s.Exposed != null ? StringComparer.Ordinal.GetHashCode(s.Exposed) : 0);
                        hash = hash * 31 + s.DepthScale.x.GetHashCode();
                        hash = hash * 31 + s.DepthScale.y.GetHashCode();
                        hash = hash * 31 + (s.IsValid ? 1 : 0);
                    }
                    _hashCode = hash;
                }
            }

            public bool Equals(CatalogCacheKey other)
            {
                if (_hashCode != other._hashCode) return false;
                int count = _specs != null ? _specs.Length : 0;
                int otherCount = other._specs != null ? other._specs.Length : 0;
                if (count != otherCount) return false;

                for (int i = 0; i < count; i++)
                {
                    BuildingVariantSpec a = _specs[i];
                    BuildingVariantSpec b = other._specs[i];
                    if (a.LibraryIndex != b.LibraryIndex ||
                        a.Floors != b.Floors ||
                        a.IsValid != b.IsValid ||
                        !a.Frontage.Equals(b.Frontage) ||
                        !a.Depth.Equals(b.Depth) ||
                        !a.Height.Equals(b.Height) ||
                        !a.DepthScale.x.Equals(b.DepthScale.x) ||
                        !a.DepthScale.y.Equals(b.DepthScale.y) ||
                        !string.Equals(a.VariantId, b.VariantId, StringComparison.Ordinal) ||
                        !string.Equals(a.Type, b.Type, StringComparison.Ordinal) ||
                        !string.Equals(a.Exposed, b.Exposed, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                return true;
            }

            public override bool Equals(object obj) => obj is CatalogCacheKey other && Equals(other);

            public override int GetHashCode() => _hashCode;
        }

        private sealed class CachedPickedPlacements
        {
            public List<PendingPrefabPlacement> Placements;
            public List<Vector3> PocketGreenSpots;
        }

        private readonly IBuildingVariantCatalog _variantCatalog;
        private readonly IBuildingPrefabProvider _prefabProvider;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;

        public bool EnableServiceAlleyInfill = true;
        [Obsolete("Interior block infill is no longer generated; street frontage is required.")]
        public bool EnableInteriorBlockInfill;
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
            bool enableInteriorBlockInfill = false)
        {
            if (data?.Segments == null || data.Segments.Count == 0) return;
            GetOrBuildPlan(data, hasSidewalks, enableServiceAlleyInfill);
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
            Func<Vector3, bool> acceptFacadePos = null,
            StreetLotPlanResult plan = null)
        {
            using var cursor = BeginIncrementalBuild(data, baseElevationY, hasSidewalks, parent, isPersistentAsset, acceptFacadePos, plan);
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
            Func<Vector3, bool> acceptFacadePos = null,
            StreetLotPlanResult plan = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || _variantCatalog == null || _prefabProvider == null)
                return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var cursor = BeginIncrementalBuildCore(data, baseElevationY, hasSidewalks, parent, owner, acceptFacadePos, plan);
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
            Func<Vector3, bool> acceptFacadePos,
            StreetLotPlanResult plan = null)
        {
            var allSpecs = _variantCatalog.GetBuildingVariants();
            if (allSpecs == null || allSpecs.Count == 0) return null;

            CachedPickedPlacements cached = GetOrBuildPickedPlacements(
                plan ?? GetOrBuildPlan(data, hasSidewalks, EnableServiceAlleyInfill), allSpecs);
            if (cached == null) return null;

            PocketGreenSpots = new List<Vector3>(cached.PocketGreenSpots);

            var pending = new List<PendingPrefabPlacement>(64);
            var all = cached.Placements;
            for (int i = 0; i < all.Count; i++)
            {
                var item = all[i];
                Vector3 pos = new Vector3(item.Position.x, baseElevationY, item.Position.z);
                if (acceptFacadePos != null && !acceptFacadePos(pos)) continue;
                item.Position = pos;
                pending.Add(item);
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

            return new StreetLotBuildCursor(
                pending,
                _prefabProvider,
                _prefabInstantiator,
                infillRoot,
                owner,
                refs,
                GenerateColliders);
        }

        private static CachedPickedPlacements GetOrBuildPickedPlacements(
            StreetLotPlanResult plan,
            IReadOnlyList<BuildingVariantSpec> allSpecs)
        {
            var key = new CatalogCacheKey(allSpecs);
            lock (PickedCache)
            {
                if (!PickedCache.TryGetValue(plan, out var byKey))
                {
                    byKey = new Dictionary<CatalogCacheKey, CachedPickedPlacements>();
                    PickedCache.Add(plan, byKey);
                }
                if (byKey.TryGetValue(key, out var hit)) return hit;

                var tubeSpecs = allSpecs.Where(s => s.IsValid && s.Type == "tube").ToList();
                if (tubeSpecs.Count == 0) return null;

                var placements = new List<PendingPrefabPlacement>(256);

                for (int r = 0; r < plan.RoadsideRows.Count; r++)
                {
                    CollectRowPlacements(plan.RoadsideRows[r], tubeSpecs, 0f, acceptFacadePos: null, placements);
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
                // Keep the facade anchor even on short lots; a lower clamp can push the rear through a road.
                float depthScale = Mathf.Min(desiredDepthScale, 2.25f);

                output.Add(new PendingPrefabPlacement
                {
                    LibraryIndex = pick.variant.LibraryIndex,
                    ObjectName = $"TubeHouse_{pick.variant.VariantId}_{i:D2}",
                    Position = pos,
                    Rotation = Quaternion.LookRotation(lot.FacadeDir, Vector3.up),
                    Scale = new Vector3(targetW / Mathf.Max(pick.variant.Frontage, 0.1f), 1.0f, depthScale),
                    Frontage = Mathf.Max(pick.variant.Frontage, 1.0f),
                    Depth = Mathf.Max(pick.variant.Depth, 1.0f),
                    Height = Mathf.Max(pick.variant.Height, 3.5f)
                });
            }
        }

        private static StreetLotPlanResult GetOrBuildPlan(
            RoadNetworkData data,
            bool hasSidewalks,
            bool enableServiceAlleyInfill)
        {
            int key = (hasSidewalks ? 1 : 0) | (enableServiceAlleyInfill ? 2 : 0);
            lock (PlanCache)
            {
                if (!PlanCache.TryGetValue(data, out var byFlags))
                {
                    byFlags = new Dictionary<int, StreetLotPlanResult>();
                    PlanCache.Add(data, byFlags);
                }
                if (byFlags.TryGetValue(key, out var cached)) return cached;

                var built = StreetLotPlanner.Plan(data, hasSidewalks, enableServiceAlleyInfill);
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
            GeometryResourceOwner owner,
            BuildingSceneReferences refs,
            bool generateColliders = false)
        {
            _pending = pending;
            _prefabProvider = prefabProvider;
            _prefabInstantiator = prefabInstantiator;
            _infillRoot = infillRoot;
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

                var go = _prefabInstantiator(prefab, _infillRoot.transform);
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
