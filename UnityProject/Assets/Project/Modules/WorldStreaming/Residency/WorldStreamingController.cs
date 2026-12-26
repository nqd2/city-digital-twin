using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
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
    /// worker-thread async blueprint builds, time-sliced main-thread mesh uploads, LRU resource
    /// budgeting, and <see cref="CrossChunkTopologyGraph"/> synchronization.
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
            public CancellationTokenSource Cts;
            public Task<ChunkBuildArtifact> Task;
        }

        private readonly IChunkDataSource _dataSource;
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
        private readonly Queue<ChunkUploadJob> _uploadQueue = new Queue<ChunkUploadJob>();
        private readonly HashSet<ChunkCoord> _queuedUploadCoords = new HashSet<ChunkCoord>();
        private readonly Queue<ChunkGeometryInstance> _disposeQueue = new Queue<ChunkGeometryInstance>();
        private readonly List<ChunkCoord> _scratchCoords = new List<ChunkCoord>();

        private ChunkUploadJob _activeUpload;
        private long _tickCounter;
        private long _estimatedResidentBytes;
        private int _totalLoadsCompleted;
        private int _totalEvictionsCompleted;
        private float _lastFrameUploadMs;
        private bool _disposed;

        public WorldChunkGrid Grid => _dataSource.Grid;
        public CrossChunkTopologyGraph Topology { get; } = new CrossChunkTopologyGraph();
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
                _materialProviders.BuildingVariantMeshes);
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
        /// Advances scheduling, worker harvesting, budgeted main-thread mesh uploads, and LRU eviction.
        /// Must be called on the Unity main thread.
        /// </summary>
        public void Tick(StreamingAnchorState anchor)
        {
            if (_disposed) return;
            _tickCounter++;

            Policy.Validate();
            Budget.Validate();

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

            // 2. Harvest completed worker tasks and cancel obsolete in-flight tasks
            HarvestAndCancelWorkers(desiredMap);

            // 3. Dispatch new background worker builds up to concurrency cap
            DispatchWorkers(_plan.DesiredActive);

            // 4. Execute main-thread time-sliced upload queue within FrameUploadBudgetMs
            ProcessUploadQueue();

            // 5. Unload out-of-range chunks
            for (int i = 0; i < _plan.ToUnload.Count; i++)
            {
                EvictResidentChunk(_plan.ToUnload[i]);
            }

            // 6. Enforce LRU residency chunk & memory caps
            ChunkCoord anchorChunk = Grid.WorldToChunk(anchor.Position);
            EnforceLruBudget(anchorChunk);

            // 7. Drain budgeted main-thread disposals
            DrainDisposeQueue(Budget.MaxDisposalsPerFrame);

            RefreshTelemetry();
        }

        private void HarvestAndCancelWorkers(Dictionary<ChunkCoord, ChunkLodLevel> desiredMap)
        {
            _scratchCoords.Clear();
            foreach (var kv in _inFlight) _scratchCoords.Add(kv.Key);

            for (int i = 0; i < _scratchCoords.Count; i++)
            {
                ChunkCoord coord = _scratchCoords[i];
                InFlightEntry entry = _inFlight[coord];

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

                // Register payload into cross-chunk topology immediately when worker completes
                Topology.RegisterChunk(artifact.Payload);

                if (_queuedUploadCoords.Add(coord))
                {
                    _uploadQueue.Enqueue(new ChunkUploadJob(
                        artifact,
                        _worldRoot,
                        _materialProviders,
                        _sharedBuildingBuilder,
                        GenerateColliders));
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
                if (_activeUpload != null && _activeUpload.Artifact.Payload.Coord == req.Coord &&
                    _activeUpload.Artifact.TargetLod == req.TargetLod) continue;
                if (_resident.TryGetValue(req.Coord, out var res) && res.Lod == req.TargetLod) continue;

                var cts = new CancellationTokenSource();
                ChunkCoord coord = req.Coord;
                ChunkLodLevel targetLod = req.TargetLod;

                Task<ChunkBuildArtifact> task = LoadAndBuildWorkerAsync(coord, targetLod, cts.Token);
                _inFlight[coord] = new InFlightEntry
                {
                    Coord = coord,
                    TargetLod = targetLod,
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
            ChunkPayload payload = await _dataSource.LoadChunkAsync(coord, ct).ConfigureAwait(false);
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
                    _activeUpload = _uploadQueue.Dequeue();
                    _queuedUploadCoords.Remove(_activeUpload.Artifact.Payload.Coord);
                }

                bool done = _activeUpload.StepOnce();
                if (done)
                {
                    ChunkGeometryInstance newInstance = _activeUpload.Result;
                    _activeUpload.Dispose();
                    _activeUpload = null;

                    if (newInstance != null)
                    {
                        CommitResidentInstance(newInstance);
                    }
                }
            }

            _frameWatch.Stop();
            _lastFrameUploadMs = (float)_frameWatch.Elapsed.TotalMilliseconds;
        }

        private void CommitResidentInstance(ChunkGeometryInstance newInstance)
        {
            ChunkCoord coord = newInstance.Coord;
            if (_resident.TryGetValue(coord, out var existing))
            {
                _estimatedResidentBytes = Math.Max(0L, _estimatedResidentBytes - existing.EstimatedBytes);
                _disposeQueue.Enqueue(existing.Instance);
            }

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
        }

        private void EvictResidentChunk(ChunkCoord coord)
        {
            if (!_resident.TryGetValue(coord, out var entry)) return;

            _resident.Remove(coord);
            _lodStateView.Remove(coord);
            _estimatedResidentBytes = Math.Max(0L, _estimatedResidentBytes - entry.EstimatedBytes);
            _disposeQueue.Enqueue(entry.Instance);
            Topology.UnregisterChunk(coord);
            _totalEvictionsCompleted++;
        }

        private void EnforceLruBudget(ChunkCoord protectedAnchorChunk)
        {
            while ((_resident.Count > Budget.MaxResidentChunks || _estimatedResidentBytes > Budget.MaxResidentMeshBytes) &&
                   _resident.Count > 1)
            {
                ResidentEntry oldest = null;
                foreach (var kv in _resident)
                {
                    if (kv.Key == protectedAnchorChunk) continue;
                    if (oldest == null ||
                        kv.Value.LastTouchedTick < oldest.LastTouchedTick ||
                        (kv.Value.LastTouchedTick == oldest.LastTouchedTick && kv.Key.CompareTo(oldest.Coord) < 0))
                    {
                        oldest = kv.Value;
                    }
                }

                if (oldest == null) break;
                EvictResidentChunk(oldest.Coord);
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
            Telemetry = new StreamingTelemetrySnapshot(
                lod0,
                lod1,
                _inFlight.Count,
                pendingUploads,
                _estimatedResidentBytes,
                _lastFrameUploadMs,
                _totalLoadsCompleted,
                _totalEvictionsCompleted,
                Topology.TopologyRevision);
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

            _activeUpload?.Dispose();
            _activeUpload = null;

            while (_uploadQueue.Count > 0)
            {
                _uploadQueue.Dequeue()?.Dispose();
            }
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
