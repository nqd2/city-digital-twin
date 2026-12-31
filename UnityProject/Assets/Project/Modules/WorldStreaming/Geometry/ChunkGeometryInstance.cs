using System;
using System.Collections.Generic;
using Project.Foundation.Rendering;
using Project.Geometry.Unity.Rendering;
using Project.Geometry.Unity.Resources;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Self-contained <see cref="IGeometryInstance"/> owning all Unity scene objects, generated meshes,
    /// and child geometry instances for a single streamed chunk at a specific <see cref="ChunkLodLevel"/>.
    /// Supports O(1) chunk-level 6-plane frustum/shadow-frustum gating and 64m building-cluster Hi-Z culling
    /// without disabling physics colliders on the player's standing chunk.
    /// </summary>
    public sealed class ChunkGeometryInstance : IGeometryInstance
    {
        private struct CachedRenderer
        {
            public Renderer Renderer;
            public ShadowCastingMode OriginalShadowMode;
        }

        private readonly GeometryResourceOwner _owner;
        private readonly List<IGeometryInstance> _childInstances = new List<IGeometryInstance>();
        private readonly List<CachedRenderer> _chunkRenderers = new List<CachedRenderer>();
        private List<Transform> _pendingBuildingRoots;
        private SubChunkBuildingHiZCuller.ChunkCellGroup _buildingCells;
        private ChunkVisibilityState _visibilityState = ChunkVisibilityState.Visible;
        private bool _cullingIndexed;
        private bool _disposed;

        public ChunkCoord Coord { get; }
        public ChunkLodLevel LodLevel { get; }
        public long EstimatedMemoryBytes { get; internal set; }
        public GameObject Root { get; }
        public Bounds WorldBounds { get; private set; }
        public ChunkVisibilityState VisibilityState => _visibilityState;
        public bool IsDisposed => _disposed;

        internal GeometryResourceOwner ResourceOwner => _owner;
        public int OwnedMeshCount => _owner.OwnedMeshCount;
        public int OwnedMaterialCount => _owner.OwnedMaterialCount;

        internal ChunkGeometryInstance(
            ChunkCoord coord,
            ChunkLodLevel lodLevel,
            GameObject root,
            GeometryResourceOwner owner,
            long estimatedMemoryBytes,
            ChunkBounds2D bounds2D)
        {
            Coord = coord;
            LodLevel = lodLevel;
            Root = root;
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            EstimatedMemoryBytes = estimatedMemoryBytes;
            WorldBounds = new Bounds(
                new Vector3((bounds2D.MinX + bounds2D.MaxX) * 0.5f, 35f, (bounds2D.MinZ + bounds2D.MaxZ) * 0.5f),
                new Vector3(Mathf.Abs(bounds2D.MaxX - bounds2D.MinX) + 8f, 95f, Mathf.Abs(bounds2D.MaxZ - bounds2D.MinZ) + 8f));
        }

        internal void AddChildInstance(IGeometryInstance child)
        {
            if (child != null)
            {
                _childInstances.Add(child);
            }
        }

        internal void SetPendingBuildingRoots(IReadOnlyList<Transform> buildingRoots)
        {
            if (_disposed || _cullingIndexed) return;
            if (buildingRoots == null || buildingRoots.Count == 0)
            {
                _pendingBuildingRoots = null;
                return;
            }

            if (_pendingBuildingRoots == null)
                _pendingBuildingRoots = new List<Transform>(buildingRoots.Count);
            else
                _pendingBuildingRoots.Clear();

            for (int i = 0; i < buildingRoots.Count; i++)
            {
                if (buildingRoots[i] != null) _pendingBuildingRoots.Add(buildingRoots[i]);
            }
        }

        /// <summary>
        /// Indexes non-building renderers and registers LOD0 building roots recorded during upload.
        /// Must be called after <see cref="Root"/> is activated so <see cref="Renderer.bounds"/> are valid.
        /// </summary>
        internal void FinalizeCullingIndex()
        {
            var pending = _pendingBuildingRoots;
            _pendingBuildingRoots = null;
            FinalizeCullingIndex(pending);
        }

        /// <summary>
        /// Indexes non-building renderers for O(1) chunk frustum/shadow gating and registers LOD0
        /// building roots into the 64m sub-chunk GPU Hi-Z culler.
        /// </summary>
        internal void FinalizeCullingIndex(IReadOnlyList<Transform> buildingRoots)
        {
            if (_disposed || _cullingIndexed || Root == null) return;
            _cullingIndexed = true;
            _pendingBuildingRoots = null;

            HashSet<Renderer> buildingRendererSet = null;
            if (LodLevel == ChunkLodLevel.Lod0 && buildingRoots != null && buildingRoots.Count > 0)
            {
                _buildingCells = SubChunkBuildingHiZCuller.Current.RegisterChunkBuildings(buildingRoots);
                buildingRendererSet = new HashSet<Renderer>();
                for (int r = 0; r < buildingRoots.Count; r++)
                {
                    if (buildingRoots[r] == null) continue;
                    var brens = buildingRoots[r].GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < brens.Length; i++)
                    {
                        if (brens[i] != null) buildingRendererSet.Add(brens[i]);
                    }
                }
            }

            Bounds tightBounds = WorldBounds;
            var allRenderers = Root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                Renderer ren = allRenderers[i];
                if (ren == null) continue;
                tightBounds.Encapsulate(ren.bounds);
                if (buildingRendererSet != null && buildingRendererSet.Contains(ren)) continue;
                // Pedestrians manage their own tight per-actor FOV/distance culling in Ps2PedestrianActor
                if (ren.gameObject.layer == RenderCullingLayers.PedestrianLayer) continue;

                _chunkRenderers.Add(new CachedRenderer
                {
                    Renderer = ren,
                    OriginalShadowMode = ren.shadowCastingMode
                });
            }

            WorldBounds = tightBounds;
            _visibilityState = ChunkVisibilityState.Visible;
        }

        /// <summary>
        /// Applies chunk-level visibility state in O(1) on unchanged frames.
        /// Colliders remain untouched so physics and walking stay intact even on ShadowOnly/Culled edges.
        /// </summary>
        public void ApplyVisibility(ChunkVisibilityState state)
        {
            if (_disposed || _visibilityState == state) return;
            _visibilityState = state;

            for (int i = 0; i < _chunkRenderers.Count; i++)
            {
                var cr = _chunkRenderers[i];
                if (cr.Renderer == null) continue;

                switch (state)
                {
                    case ChunkVisibilityState.Culled:
                        cr.Renderer.enabled = false;
                        break;

                    case ChunkVisibilityState.ShadowOnly:
                        if (cr.OriginalShadowMode == ShadowCastingMode.Off)
                        {
                            cr.Renderer.enabled = false;
                        }
                        else
                        {
                            cr.Renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                            cr.Renderer.enabled = true;
                        }
                        break;

                    default: // Visible
                        cr.Renderer.shadowCastingMode = cr.OriginalShadowMode;
                        cr.Renderer.enabled = true;
                        break;
                }
            }

            _buildingCells?.SetParentChunkVisibility(state);
        }

        /// <summary>
        /// Immediately hides scene objects and detaches GPU culling/indirect registrations while
        /// leaving heavy Mesh/GameObject destruction to the budgeted disposal queue.
        /// </summary>
        public void DeactivateForDisposal()
        {
            if (_disposed) return;

            if (Root != null && Root.activeSelf)
            {
                Root.SetActive(false);
            }

            _buildingCells?.Dispose();
            _buildingCells = null;
            _pendingBuildingRoots = null;

            for (int i = _childInstances.Count - 1; i >= 0; i--)
            {
                if (_childInstances[i] is IIndirectRenderResourceOwner indirectOwner)
                {
                    indirectOwner.ReleaseIndirectResources();
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _buildingCells?.Dispose();
            _buildingCells = null;
            _pendingBuildingRoots = null;
            _chunkRenderers.Clear();

            for (int i = _childInstances.Count - 1; i >= 0; i--)
            {
                _childInstances[i]?.Dispose();
            }
            _childInstances.Clear();

            _owner.Dispose();
        }
    }
}
