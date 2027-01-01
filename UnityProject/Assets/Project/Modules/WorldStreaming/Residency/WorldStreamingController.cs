using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Project.Foundation.Rendering;
using Project.Geometry.Unity;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.WorldStreaming.Residency
{
    /// <summary>
    /// Core World Streaming orchestrator coordinating spatial scheduling, predictive prefetch,
    /// generation-fenced worker-thread async blueprint builds, time-sliced main-thread mesh uploads,
    /// LRU resource budgeting, cross-chunk owner dependency pinning, and <see cref="CrossChunkTopologyGraph"/> synchronization.
    /// </summary>
    public sealed class WorldStreamingController : IDisposable
    {
        private sealed class ResidentEntry
        {
            public ChunkCoord Coord;
            public ChunkLodLevel Lod;
            public ChunkGeometryInstance Instance;
            public long LastTouchedTick;
            public long EstimatedBytes;
        }

        private sealed class InFlightEntry
        {
            public ChunkCoord Coord;
            public ChunkLodLevel TargetLod;
            public int Generation;
            public CancellationTokenSource Cts;
            public Task<ChunkBuildArtifact> Task;
        }

        private sealed class InFlightTopologyEntry
        {
            public ChunkCoord Coord;
            public int Generation;
            public CancellationTokenSource Cts;
            public Task<ChunkPayload> Task;
        }

        private readonly IChunkDataSource _dataSource;
        private readonly OfflineChunkStore _offlineStore;
        private readonly Transform _worldRoot;
        private readonly ChunkMaterialProviders _materialProviders;
        private readonly AsyncChunkBlueprintBuilder _blueprintBuilder;
        private readonly BuildingSceneBuilder _sharedBuildingBuilder;
        private readonly ChunkPriorityScheduler _scheduler = new ChunkPriorityScheduler();
        private readonly ChunkSchedulePlan _plan = new ChunkSchedulePlan();
        private readonly Stopwatch _frameWatch = new Stopwatch();

        private readonly Dictionary<ChunkCoord, ResidentEntry> _resident = new Dictionary<ChunkCoord, ResidentEntry>();
        private readonly Dictionary<ChunkCoord, ChunkLodLevel> _lodStateView = new Dictionary<ChunkCoord, ChunkLodLevel>();
        private readonly Dictionary<ChunkCoord, InFlightEntry> _inFlight = new Dictionary<ChunkCoord, InFlightEntry>();
        private readonly Dictionary<ChunkCoord, InFlightTopologyEntry> _inFlightTopology = new Dictionary<ChunkCoord, InFlightTopologyEntry>();
        private readonly Queue<ChunkUploadJob> _uploadQueue = new Queue<ChunkUploadJob>();
        private readonly Queue<int> _uploadGenerations = new Queue<int>();
        private readonly HashSet<ChunkCoord> _queuedUploadCoords = new HashSet<ChunkCoord>();
        private readonly Queue<ChunkGeometryInstance> _disposeQueue = new Queue<ChunkGeometryInstance>();
        private readonly List<ChunkCoord> _scratchCoords = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _harvestScratchCoords = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _simCandidateScratch = new List<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _activeSimWindowScratch = new HashSet<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _activeDependenciesScratch = new HashSet<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _externalPinnedTopology = new HashSet<ChunkCoord>();

        private ChunkUploadJob _activeUpload;
        private int _activeUploadGeneration;
        private long _tickCounter;
        private long _estimatedResidentBytes;
        private int _totalLoadsCompleted;
        private int _totalNewChunkLoads;
        private int _totalLodSwitches;
        private int _totalEvictionsCompleted;
        private float _lastFrameUploadMs;
        private readonly bool _hasPersistentOfflineTopology;
        private bool _disposed;

        public WorldChunkGrid Grid => _dataSource.Grid;
        public CrossChunkTopologyGraph Topology { get; } = new CrossChunkTopologyGraph();
        public int RequestGeneration { get; private set; } = 1;
        public ChunkResidencyPolicy Policy;
        public ChunkResourceBudget Budget;
        public bool GenerateColliders;
        public StreamingTelemetrySnapshot Telemetry { get; private set; }

        public WorldStreamingController(
            IChunkDataSource dataSource,
            Transform worldRoot,
            ChunkResidencyPolicy policy,
            ChunkResourceBudget budget,
            ChunkMaterialProviders materialProviders = null,
            bool generateColliders = false)
        {
            _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _offlineStore = _dataSource as OfflineChunkStore;
            _worldRoot = worldRoot;
            Policy = policy;
            Policy.Validate();
            Budget = budget;
            Budget.Validate();
            _materialProviders = materialProviders ?? new ChunkMaterialProviders();
            GenerateColliders = generateColliders;

            _blueprintBuilder = new AsyncChunkBlueprintBuilder(Budget.MaxConcurrentWorkerBuilds);
            _sharedBuildingBuilder = new BuildingSceneBuilder(
                _materialProviders.Buildings,
                _materialProviders.BuildingVariants,
                _materialProviders.BuildingVariantMeshes,
                prefabProvider: _materialProviders.BuildingPrefabs);

            // Pre-index immutable in-memory partition topology deterministically so simulation scheduling
            // never depends on background mesh worker completion timing or LOD switches.
            if (_dataSource is RoadNetworkPartitionSource partitionSource)
            {
                _hasPersistentOfflineTopology = true;
                var available = partitionSource.AvailableChunks;
                for (int i = 0; i < available.Count; i++)
                {
                    if (partitionSource.TryGetImmediatePayload(available[i], out ChunkPayload payload))
                    {
                        Topology.RegisterChunk(payload);
                    }
                }
            }
        }

        public bool TryGetResidentLod(ChunkCoord coord, out ChunkLodLevel lod)
        {
            if (_resident.TryGetValue(coord, out var entry))
            {
                lod = entry.Lod;
                return true;
            }
            lod = ChunkLodLevel.Unloaded;
            return false;
        }

        public void CopyResidentChunks(List<ChunkCoord> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            foreach (var kv in _resident) destination.Add(kv.Key);
            destination.Sort();
        }

        /// <summary>
        /// Applies O(residentCount) 6-plane camera frustum and sun-extruded directional shadow-caster
        /// gating across all resident chunks so chunks outside FOV/shadow range submit zero draw calls
        /// while remaining instant-ready in RAM when turning 180 degrees.
        /// </summary>
        public void ApplyCameraCulling(CameraCullingContext ctx)
        {
            if (_disposed || ctx == null || !ctx.IsValid) return;

            int visible = 0;
            int shadowOnly = 0;
            int total = 0;

            foreach (var kv in _resident)
            {
                var inst = kv.Value.Instance;
                if (inst == null || inst.IsDisposed) continue;
                total++;

                Bounds b = inst.WorldBounds;
                ChunkVisibilityState state = ctx.ClassifyAabb(b.center, b.extents, pad: 4f);
                inst.ApplyVisibility(state);

                if (state == ChunkVisibilityState.Visible) visible++;
                else if (state == ChunkVisibilityState.ShadowOnly) shadowOnly++;
            }

            ctx.Telemetry.ChunksVisible = visible;
            ctx.Telemetry.ChunksShadowOnly = shadowOnly;
            ctx.Telemetry.ChunksTotal = total;
        }

        /// <summary>
        /// Pins an external set of chunks (e.g. currently committed simulation window chunks)
        /// in <see cref="Topology"/> so they are not unregistered before a step-boundary epoch swap completes.
        /// </summary>
        public void SetExternalPinnedTopologyChunks(IReadOnlyList<ChunkCoord> chunks)
        {
            _externalPinnedTopology.Clear();
            if (chunks == null) return;
            for (int i = 0; i < chunks.Count; i++)
            {
                _externalPinnedTopology.Add(chunks[i]);
            }
        }

        /// <summary>
        /// Increments <see cref="RequestGeneration"/>, cancels all in-flight worker tasks and pending upload jobs
        /// from older generations, and optionally evicts all resident chunks immediately (used for far-jumps).
        /// </summary>
        public void CancelAllPendingAndAdvanceGeneration(bool evictDistantImmediately = false)
        {
            if (_disposed) return;

            RequestGeneration++;

            foreach (var kv in _inFlight)
            {
                kv.Value.Cts.Cancel();
                kv.Value.Cts.Dispose();
            }
            _inFlight.Clear();

            foreach (var kv in _inFlightTopology)
            {
                kv.Value.Cts.Cancel();
                kv.Value.Cts.Dispose();
            }
            _inFlightTopology.Clear();

            _activeUpload?.Dispose();
            _activeUpload = null;
            _activeUploadGeneration = 0;

            while (_uploadQueue.Count > 0)
            {
                _uploadQueue.Dequeue()?.Dispose();
            }
            _uploadGenerations.Clear();
            _queuedUploadCoords.Clear();

            if (evictDistantImmediately)
            {
                _scratchCoords.Clear();
                foreach (var kv in _resident) _scratchCoords.Add(kv.Key);
                for (int i = 0; i < _scratchCoords.Count; i++)
                {
                    EvictResidentChunk(_scratchCoords[i], forceUnregisterTopology: true);
                }

                if (!_hasPersistentOfflineTopology)
                {
                    Topology.Clear();
                }

                DrainDisposeQueue(int.MaxValue);
            }

            RefreshTelemetry();
        }

        /// <summary>
        /// Checks whether every chunk within <see cref="ChunkResidencyPolicy.SimEnterRadiusMeters"/> around
        /// <paramref name="anchor"/> (plus any <see cref="ChunkPayload.OwnerDependencies"/> of those chunks)
        /// has had its topology registered in <see cref="Topology"/>.
        /// Dispatches high-priority background topology loads for any missing simulation chunks immediately.
        /// </summary>
        public bool AreSimulationChunksReady(StreamingAnchorState anchor, in ChunkResidencyPolicy policy)
        {
            if (_disposed) return false;
            if (_hasPersistentOfflineTopology) return true;

            HarvestTopologyLoads();

            float enterRadius = Mathf.Max(32f, policy.SimEnterRadiusMeters);
            ChunkCoord anchorChunk = Grid.WorldToChunk(anchor.Position);
            int scanRadius = Mathf.Max(1, Mathf.CeilToInt((enterRadius + Grid.ChunkSizeMeters) / Grid.ChunkSizeMeters));
            Grid.CollectChunksInRadius(anchorChunk, scanRadius, _simCandidateScratch);

            bool allReady = true;

            for (int i = 0; i < _simCandidateScratch.Count; i++)
            {
                ChunkCoord coord = _simCandidateScratch[i];
                if (!_dataSource.CanProvideChunk(coord)) continue;

                float dist = Mathf.Sqrt(Grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist > enterRadius) continue;

                if (!EnsureChunkTopologyRegisteredOrDispatched(coord))
                {
                    allReady = false;
                    continue;
                }

                // Also ensure OwnerDependencies of this simulation chunk are loaded into Topology
                // so multi-chunk road segments/bridges crossing this chunk are present in CrossChunkTopologyGraph.
                if (Topology.TryGetPayload(coord, out ChunkPayload loaded) &&
                    loaded.OwnerDependencies != null && loaded.OwnerDependencies.Count > 0)
                {
                    for (int d = 0; d < loaded.OwnerDependencies.Count; d++)
                    {
                        ChunkCoord dep = loaded.OwnerDependencies[d];
                        if (_dataSource.CanProvideChunk(dep) && !EnsureChunkTopologyRegisteredOrDispatched(dep))
                        {
                            allReady = false;
                        }
                    }
                }
            }

            return allReady;
        }

        /// <summary>
        /// Collects all simulation window chunks within <paramref name="policy"/> around <paramref name="anchor"/>
        /// plus their registered <see cref="ChunkPayload.OwnerDependencies"/> in deterministic sorted order.
        /// </summary>
        public void CollectReadySimulationWindowChunks(
            StreamingAnchorState anchor,
            in ChunkResidencyPolicy policy,
            List<ChunkCoord> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();

            float enterRadius = Mathf.Max(32f, policy.SimEnterRadiusMeters);
            ChunkCoord anchorChunk = Grid.WorldToChunk(anchor.Position);
            int scanRadius = Mathf.Max(1, Mathf.CeilToInt((enterRadius + Grid.ChunkSizeMeters) / Grid.ChunkSizeMeters));
            Grid.CollectChunksInRadius(anchorChunk, scanRadius, _simCandidateScratch);

            var unique = new HashSet<ChunkCoord>();
            for (int i = 0; i < _simCandidateScratch.Count; i++)
            {
                ChunkCoord coord = _simCandidateScratch[i];
                if (!Topology.TryGetPayload(coord, out ChunkPayload payload)) continue;

                float dist = Mathf.Sqrt(Grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist > enterRadius) continue;

                unique.Add(coord);
                if (payload.OwnerDependencies != null)
                {
                    for (int d = 0; d < payload.OwnerDependencies.Count; d++)
                    {
                        ChunkCoord dep = payload.OwnerDependencies[d];
                        if (Topology.ContainsChunk(dep))
                        {
                            unique.Add(dep);
                        }
                    }
                }
            }

            results.AddRange(unique);
            results.Sort();
        }

        /// <summary>
        /// Advances scheduling, worker harvesting, budgeted main-thread mesh uploads, and LRU eviction.
        /// Must be called on the Unity main thread.
        /// </summary>
        public void Tick(StreamingAnchorState anchor)
        {
            if (_disposed) return;
            _tickCounter++;

            Policy.Validate();
            Budget.Validate();

            HarvestTopologyLoads();

            // 1. Build deterministic schedule plan with hysteresis and velocity prefetch
            _scheduler.BuildPlan(anchor, Grid, in Policy, _lodStateView, _dataSource.CanProvideChunk, _plan);

            var desiredMap = new Dictionary<ChunkCoord, ChunkLodLevel>(_plan.DesiredActive.Count);
            for (int i = 0; i < _plan.DesiredActive.Count; i++)
            {
                var req = _plan.DesiredActive[i];
                desiredMap[req.Coord] = req.TargetLod;
                if (_resident.TryGetValue(req.Coord, out var res))
                {
                    res.LastTouchedTick = _tickCounter;
                }
            }

            // Track active simulation window & owner dependencies so distant owners of long multi-chunk bridges stay pinned in Topology/LOD1.
            RefreshPinnedSimulationAndOwnerDependencies(anchor, desiredMap);

            // Cap visual residency requests to Budget.MaxResidentChunks by priority so distant owner dependencies
            // cannot thrash against LRU eviction (topology remains pinned via _activeDependenciesScratch).
            if (_plan.DesiredActive.Count > Budget.MaxResidentChunks)
            {
                _plan.DesiredActive.Sort();
                for (int i = Budget.MaxResidentChunks; i < _plan.DesiredActive.Count; i++)
                {
                    desiredMap.Remove(_plan.DesiredActive[i].Coord);
                }
                _plan.DesiredActive.RemoveRange(Budget.MaxResidentChunks, _plan.DesiredActive.Count - Budget.MaxResidentChunks);
            }

            // 2. Harvest completed worker tasks and cancel obsolete in-flight tasks
            HarvestAndCancelWorkers(desiredMap);

            // 3. Dispatch new background worker builds up to concurrency cap
            DispatchWorkers(_plan.DesiredActive);

            // 4. Execute main-thread time-sliced upload queue within FrameUploadBudgetMs
            ProcessUploadQueue();

            // 5. Unload out-of-range chunks (unless pinned as an OwnerDependency of an active chunk)
            for (int i = 0; i < _plan.ToUnload.Count; i++)
            {
                ChunkCoord unloadCoord = _plan.ToUnload[i];
                if (_activeDependenciesScratch.Contains(unloadCoord)) continue;
                EvictResidentChunk(unloadCoord, forceUnregisterTopology: false);
            }

            // Prune unreferenced topology-only chunks outside SimExitRadiusMeters & not in OwnerDependencies
            PruneStaleTopologyOnlyChunks();

            // 6. Enforce LRU residency chunk & memory caps
            ChunkCoord anchorChunk = Grid.WorldToChunk(anchor.Position);
            EnforceLruBudget(anchorChunk, desiredMap);

            // 7. Drain budgeted main-thread disposals (cap to 1 on frames that already uploaded geometry)
            int maxDisposals = _lastFrameUploadMs > 1.0f ? Math.Min(1, Budget.MaxDisposalsPerFrame) : Budget.MaxDisposalsPerFrame;
            DrainDisposeQueue(maxDisposals);

            RefreshTelemetry();
        }

        private bool EnsureChunkTopologyRegisteredOrDispatched(ChunkCoord coord)
        {
            if (Topology.ContainsChunk(coord))
            {
                return true;
            }

            // Roadless empty chunks inside an OfflineChunkStore have no disk entry and can register an empty payload immediately.
            if (_offlineStore != null && !_offlineStore.HasIndexedPayload(coord))
            {
                var emptyPayload = new ChunkPayload(coord, Grid.GetChunkBounds(coord), new Project.RoadNetwork.RoadNetworkData());
                Topology.RegisterChunk(emptyPayload);
                return true;
            }

            // If an active visual worker is already loading this chunk in the current generation, let it complete or run a fast traffic slice load.
            if (_inFlightTopology.TryGetValue(coord, out InFlightTopologyEntry existingTopo))
            {
                if (existingTopo.Generation == RequestGeneration && !existingTopo.Task.IsCanceled)
                {
                    if (existingTopo.Task.IsCompleted)
                    {
                        HarvestTopologyLoads();
                        return Topology.ContainsChunk(coord);
                    }
                    return false;
                }

                existingTopo.Cts.Cancel();
                existingTopo.Cts.Dispose();
                _inFlightTopology.Remove(coord);
            }

            var cts = new CancellationTokenSource();
            int gen = RequestGeneration;
            Task<ChunkPayload> loadTask = _offlineStore != null
                ? _offlineStore.LoadTrafficSliceAsync(coord, cts.Token)
                : _dataSource.LoadChunkAsync(coord, cts.Token);

            _inFlightTopology[coord] = new InFlightTopologyEntry
            {
                Coord = coord,
                Generation = gen,
                Cts = cts,
                Task = loadTask
            };

            if (loadTask.IsCompleted)
            {
                HarvestTopologyLoads();
                return Topology.ContainsChunk(coord);
            }

            return false;
        }

        private void HarvestTopologyLoads()
        {
            if (_inFlightTopology.Count == 0) return;

            _scratchCoords.Clear();
            foreach (var kv in _inFlightTopology) _scratchCoords.Add(kv.Key);

            for (int i = 0; i < _scratchCoords.Count; i++)
            {
                ChunkCoord coord = _scratchCoords[i];
                if (!_inFlightTopology.TryGetValue(coord, out InFlightTopologyEntry entry)) continue;

                if (entry.Generation != RequestGeneration)
                {
                    entry.Cts.Cancel();
                    entry.Cts.Dispose();
                    _inFlightTopology.Remove(coord);
                    continue;
                }

                if (!entry.Task.IsCompleted) continue;

                _inFlightTopology.Remove(coord);
                entry.Cts.Dispose();

                if (entry.Task.IsCanceled || entry.Task.IsFaulted)
                {
                    if (entry.Task.IsFaulted && entry.Task.Exception != null)
                    {
                        UnityEngine.Debug.LogWarning(
                            $"[WorldStreamingController] Chunk {coord} topology load failed: {entry.Task.Exception.GetBaseException().Message}");
                    }
                    continue;
                }

                ChunkPayload payload = entry.Task.Result;
                if (payload != null && !Topology.ContainsChunk(coord))
                {
                    Topology.RegisterChunk(payload);
                }
            }
        }

        private void RefreshPinnedSimulationAndOwnerDependencies(
            StreamingAnchorState anchor,
            Dictionary<ChunkCoord, ChunkLodLevel> desiredMap)
        {
            _activeSimWindowScratch.Clear();
            _activeDependenciesScratch.Clear();
            if (_hasPersistentOfflineTopology) return;

            float simExit = Mathf.Max(Policy.SimEnterRadiusMeters + Policy.HysteresisMarginMeters, Policy.SimExitRadiusMeters);
            ChunkCoord anchorChunk = Grid.WorldToChunk(anchor.Position);
            int scanRadius = Mathf.Max(1, Mathf.CeilToInt((simExit + Grid.ChunkSizeMeters) / Grid.ChunkSizeMeters));
            Grid.CollectChunksInRadius(anchorChunk, scanRadius, _simCandidateScratch);

            for (int i = 0; i < _simCandidateScratch.Count; i++)
            {
                ChunkCoord c = _simCandidateScratch[i];
                float dist = Mathf.Sqrt(Grid.GetChunkBounds(c).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist <= simExit && _dataSource.CanProvideChunk(c))
                {
                    _activeSimWindowScratch.Add(c);
                }
            }

            // Gather OwnerDependencies for all active visual chunks and active simulation chunks
            foreach (var kv in desiredMap)
            {
                CollectDependenciesForChunk(kv.Key);
            }

            foreach (ChunkCoord simChunk in _activeSimWindowScratch)
            {
                CollectDependenciesForChunk(simChunk);
            }

            // Ensure every OwnerDependency is registered in Topology AND scheduled for at least Lod1 visual residency
            // so long multi-chunk bridges/arterials owned outside Lod1Radius remain visible and topologically connected!
            foreach (ChunkCoord dep in _activeDependenciesScratch)
            {
                if (!_dataSource.CanProvideChunk(dep)) continue;

                EnsureChunkTopologyRegisteredOrDispatched(dep);

                if (!desiredMap.ContainsKey(dep))
                {
                    desiredMap[dep] = ChunkLodLevel.Lod1;
                    _plan.DesiredActive.Add(new ChunkScheduleRequest(dep, ChunkLodLevel.Lod1, 5000f));
                    if (_resident.TryGetValue(dep, out var res))
                    {
                        res.LastTouchedTick = _tickCounter;
                    }
                }
            }
        }

        private void CollectDependenciesForChunk(ChunkCoord coord)
        {
            if (Topology.TryGetPayload(coord, out ChunkPayload payload) && payload.OwnerDependencies != null)
            {
                for (int i = 0; i < payload.OwnerDependencies.Count; i++)
                {
                    _activeDependenciesScratch.Add(payload.OwnerDependencies[i]);
                }
                return;
            }

            if (_offlineStore != null && _offlineStore.TryGetIndexEntry(coord, out OfflineChunkIndexEntry entry) &&
                entry.OwnerDependencies != null)
            {
                for (int i = 0; i < entry.OwnerDependencies.Length; i++)
                {
                    _activeDependenciesScratch.Add(entry.OwnerDependencies[i]);
                }
            }
        }

        private void PruneStaleTopologyOnlyChunks()
        {
            if (_hasPersistentOfflineTopology) return;

            // Keep topology for resident chunks, in-flight chunks, active sim window chunks, and pinned OwnerDependencies.
            _scratchCoords.Clear();
            Topology.CopyLoadedChunks(_scratchCoords);

            for (int i = 0; i < _scratchCoords.Count; i++)
            {
                ChunkCoord c = _scratchCoords[i];
                if (_resident.ContainsKey(c) ||
                    _inFlight.ContainsKey(c) ||
                    _queuedUploadCoords.Contains(c) ||
                    (_activeUpload != null && _activeUpload.Artifact.Payload.Coord == c) ||
                    _activeSimWindowScratch.Contains(c) ||
                    _activeDependenciesScratch.Contains(c) ||
                    _externalPinnedTopology.Contains(c))
                {
                    continue;
                }

                Topology.UnregisterChunk(c);
            }
        }

        private void HarvestAndCancelWorkers(Dictionary<ChunkCoord, ChunkLodLevel> desiredMap)
        {
            _harvestScratchCoords.Clear();
            foreach (var kv in _inFlight) _harvestScratchCoords.Add(kv.Key);

            for (int i = 0; i < _harvestScratchCoords.Count; i++)
            {
                ChunkCoord coord = _harvestScratchCoords[i];
                if (!_inFlight.TryGetValue(coord, out InFlightEntry entry)) continue;

                if (entry.Generation != RequestGeneration)
                {
                    entry.Cts.Cancel();
                    entry.Cts.Dispose();
                    _inFlight.Remove(coord);
                    continue;
                }

                bool stillWanted = desiredMap.TryGetValue(coord, out ChunkLodLevel desiredLod) &&
                                   desiredLod == entry.TargetLod;

                if (!stillWanted)
                {
                    entry.Cts.Cancel();
                    if (entry.Task.IsCompleted)
                    {
                        entry.Cts.Dispose();
                        _inFlight.Remove(coord);
                    }
                    continue;
                }

                if (!entry.Task.IsCompleted) continue;

                _inFlight.Remove(coord);
                entry.Cts.Dispose();

                if (entry.Task.IsCanceled || entry.Task.IsFaulted)
                {
                    if (entry.Task.IsFaulted && entry.Task.Exception != null)
                    {
                        UnityEngine.Debug.LogWarning(
                            $"[WorldStreamingController] Chunk {coord} worker build failed: {entry.Task.Exception.GetBaseException().Message}");
                    }
                    continue;
                }

                ChunkBuildArtifact artifact = entry.Task.Result;
                if (artifact == null) continue;

                // Register full payload into cross-chunk topology immediately when worker completes
                Topology.RegisterChunk(artifact.Payload);

                // Also ensure any OwnerDependencies discovered on the loaded payload get queued for topology registration
                if (artifact.Payload.OwnerDependencies != null)
                {
                    for (int d = 0; d < artifact.Payload.OwnerDependencies.Count; d++)
                    {
                        ChunkCoord dep = artifact.Payload.OwnerDependencies[d];
                        if (_dataSource.CanProvideChunk(dep))
                        {
                            EnsureChunkTopologyRegisteredOrDispatched(dep);
                        }
                    }
                }

                if (_queuedUploadCoords.Add(coord))
                {
                    _uploadQueue.Enqueue(new ChunkUploadJob(
                        artifact,
                        _worldRoot,
                        _materialProviders,
                        _sharedBuildingBuilder,
                        GenerateColliders));
                    _uploadGenerations.Enqueue(entry.Generation);
                }
            }
        }

        private void DispatchWorkers(List<ChunkScheduleRequest> desiredRequests)
        {
            for (int i = 0; i < desiredRequests.Count; i++)
            {
                if (_inFlight.Count >= Budget.MaxConcurrentWorkerBuilds) break;

                ChunkScheduleRequest req = desiredRequests[i];
                if (_inFlight.ContainsKey(req.Coord) || _queuedUploadCoords.Contains(req.Coord)) continue;
                if (_activeUpload != null && _activeUploadGeneration == RequestGeneration &&
                    _activeUpload.Artifact.Payload.Coord == req.Coord &&
                    _activeUpload.Artifact.TargetLod == req.TargetLod) continue;
                if (_resident.TryGetValue(req.Coord, out var res) && res.Lod == req.TargetLod) continue;

                var cts = new CancellationTokenSource();
                ChunkCoord coord = req.Coord;
                ChunkLodLevel targetLod = req.TargetLod;
                int gen = RequestGeneration;

                Task<ChunkBuildArtifact> task = LoadAndBuildWorkerAsync(coord, targetLod, cts.Token);
                _inFlight[coord] = new InFlightEntry
                {
                    Coord = coord,
                    TargetLod = targetLod,
                    Generation = gen,
                    Cts = cts,
                    Task = task
                };
            }
        }

        private async Task<ChunkBuildArtifact> LoadAndBuildWorkerAsync(
            ChunkCoord coord,
            ChunkLodLevel targetLod,
            CancellationToken ct)
        {
            ChunkPayload payload = _offlineStore != null
                ? await _offlineStore.LoadVisualChunkAsync(coord, ct).ConfigureAwait(false)
                : await _dataSource.LoadChunkAsync(coord, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return await _blueprintBuilder.BuildAsync(payload, targetLod, ct).ConfigureAwait(false);
        }

        private void ProcessUploadQueue()
        {
            _frameWatch.Restart();

            while (_frameWatch.Elapsed.TotalMilliseconds < Budget.FrameUploadBudgetMs)
            {
                if (_activeUpload == null)
                {
                    if (_uploadQueue.Count == 0) break;
                    ChunkUploadJob job = _uploadQueue.Dequeue();
                    int gen = _uploadGenerations.Count > 0 ? _uploadGenerations.Dequeue() : RequestGeneration;
                    _queuedUploadCoords.Remove(job.Artifact.Payload.Coord);

                    if (gen != RequestGeneration)
                    {
                        job.Dispose();
                        continue;
                    }

                    _activeUpload = job;
                    _activeUploadGeneration = gen;
                }

                if (_activeUploadGeneration != RequestGeneration)
                {
                    _activeUpload.Dispose();
                    _activeUpload = null;
                    _activeUploadGeneration = 0;
                    continue;
                }

                bool done = _activeUpload.StepOnce();
                if (done)
                {
                    ChunkGeometryInstance newInstance = _activeUpload.Result;
                    int finishedGen = _activeUploadGeneration;
                    _activeUpload.Dispose();
                    _activeUpload = null;
                    _activeUploadGeneration = 0;

                    if (newInstance != null)
                    {
                        if (finishedGen == RequestGeneration)
                        {
                            CommitResidentInstance(newInstance);
                        }
                        else
                        {
                            newInstance.Dispose();
                        }
                    }
                }
            }

            _frameWatch.Stop();
            _lastFrameUploadMs = (float)_frameWatch.Elapsed.TotalMilliseconds;
        }

        private void CommitResidentInstance(ChunkGeometryInstance newInstance)
        {
            ChunkCoord coord = newInstance.Coord;
            bool isLodSwitch = false;
            if (_resident.TryGetValue(coord, out var existing))
            {
                isLodSwitch = existing.Lod != newInstance.LodLevel;
                _estimatedResidentBytes = Math.Max(0L, _estimatedResidentBytes - existing.EstimatedBytes);
                existing.Instance?.DeactivateForDisposal();
                _disposeQueue.Enqueue(existing.Instance);
            }

            if (newInstance.Root != null && !newInstance.Root.activeSelf)
            {
                newInstance.Root.SetActive(true);
            }
            newInstance.FinalizeCullingIndex();

            long bytes = Math.Max(0L, newInstance.EstimatedMemoryBytes);
            _resident[coord] = new ResidentEntry
            {
                Coord = coord,
                Lod = newInstance.LodLevel,
                Instance = newInstance,
                LastTouchedTick = _tickCounter,
                EstimatedBytes = bytes
            };
            _lodStateView[coord] = newInstance.LodLevel;
            _estimatedResidentBytes += bytes;
            _totalLoadsCompleted++;
            if (existing == null) _totalNewChunkLoads++;
            else if (isLodSwitch) _totalLodSwitches++;
        }

        private void EvictResidentChunk(ChunkCoord coord, bool forceUnregisterTopology)
        {
            if (!_resident.TryGetValue(coord, out var entry)) return;

            _resident.Remove(coord);
            _lodStateView.Remove(coord);
            _estimatedResidentBytes = Math.Max(0L, _estimatedResidentBytes - entry.EstimatedBytes);
            entry.Instance?.DeactivateForDisposal();
            _disposeQueue.Enqueue(entry.Instance);
            if (!_hasPersistentOfflineTopology &&
                (forceUnregisterTopology ||
                 (!_activeSimWindowScratch.Contains(coord) &&
                  !_activeDependenciesScratch.Contains(coord) &&
                  !_externalPinnedTopology.Contains(coord))))
            {
                Topology.UnregisterChunk(coord);
            }
            _totalEvictionsCompleted++;
        }

        private void EnforceLruBudget(ChunkCoord protectedAnchorChunk, Dictionary<ChunkCoord, ChunkLodLevel> desiredMap)
        {
            while (ChunkEvictionSelector.ExceedsBudget(_resident.Count, _estimatedResidentBytes, in Budget))
            {
                bool hasVictim = false;
                ChunkEvictionCandidate victim = default;
                foreach (var kv in _resident)
                {
                    if (kv.Key == protectedAnchorChunk) continue;
                    bool isDesired = desiredMap != null && desiredMap.ContainsKey(kv.Key);
                    bool isVisible = kv.Value.Instance == null || kv.Value.Instance.VisibilityState == ChunkVisibilityState.Visible;
                    var candidate = new ChunkEvictionCandidate(kv.Key, isDesired, isVisible, kv.Value.Lod, kv.Value.LastTouchedTick);
                    if (!hasVictim || ChunkEvictionSelector.ShouldEvictBefore(in candidate, in victim))
                    {
                        victim = candidate;
                        hasVictim = true;
                    }
                }

                if (!hasVictim) break;
                EvictResidentChunk(victim.Coord, forceUnregisterTopology: false);
            }
        }

        private void DrainDisposeQueue(int maxCount)
        {
            int count = 0;
            while (count < maxCount && _disposeQueue.Count > 0)
            {
                ChunkGeometryInstance inst = _disposeQueue.Dequeue();
                inst?.Dispose();
                count++;
            }
        }

        private void RefreshTelemetry()
        {
            int lod0 = 0;
            int lod1 = 0;
            foreach (var kv in _resident)
            {
                if (kv.Value.Lod == ChunkLodLevel.Lod0) lod0++;
                else if (kv.Value.Lod == ChunkLodLevel.Lod1) lod1++;
            }

            int pendingUploads = _uploadQueue.Count + (_activeUpload != null ? 1 : 0);
            int totalInFlight = _inFlight.Count + _inFlightTopology.Count;
            Telemetry = new StreamingTelemetrySnapshot(
                lod0,
                lod1,
                totalInFlight,
                pendingUploads,
                _estimatedResidentBytes,
                _lastFrameUploadMs,
                _totalLoadsCompleted,
                _totalEvictionsCompleted,
                Topology.TopologyRevision,
                _totalNewChunkLoads,
                _totalLodSwitches);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var kv in _inFlight)
            {
                kv.Value.Cts.Cancel();
                kv.Value.Cts.Dispose();
            }
            _inFlight.Clear();

            foreach (var kv in _inFlightTopology)
            {
                kv.Value.Cts.Cancel();
                kv.Value.Cts.Dispose();
            }
            _inFlightTopology.Clear();

            _activeUpload?.Dispose();
            _activeUpload = null;
            _activeUploadGeneration = 0;

            while (_uploadQueue.Count > 0)
            {
                _uploadQueue.Dequeue()?.Dispose();
            }
            _uploadGenerations.Clear();
            _queuedUploadCoords.Clear();

            foreach (var kv in _resident)
            {
                kv.Value.Instance?.Dispose();
            }
            _resident.Clear();
            _lodStateView.Clear();
            _estimatedResidentBytes = 0L;

            DrainDisposeQueue(int.MaxValue);
            Topology.Clear();
            _blueprintBuilder.Dispose();
            _sharedBuildingBuilder.Dispose();
            RefreshTelemetry();
        }
    }
}
