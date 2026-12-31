using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Project.Traffic;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor.Video
{
    public readonly struct PopulationRecoveryVerdict
    {
        public readonly bool Passed;
        public readonly int MinVehicleCount;
        public readonly int MaxConsecutiveBelowThreshold;
        public readonly int WorstRecoverySteps;
        public readonly int DipEpisodeCount;
        public readonly string FailureReason;

        public PopulationRecoveryVerdict(
            bool passed,
            int minVehicleCount,
            int maxConsecutiveBelowThreshold,
            int worstRecoverySteps,
            int dipEpisodeCount,
            string failureReason)
        {
            Passed = passed;
            MinVehicleCount = minVehicleCount;
            MaxConsecutiveBelowThreshold = maxConsecutiveBelowThreshold;
            WorstRecoverySteps = worstRecoverySteps;
            DipEpisodeCount = dipEpisodeCount;
            FailureReason = failureReason ?? string.Empty;
        }
    }

    public struct StepChunkTelemetryCounters
    {
        public int NewChunkLoads;
        public int LodSwitches;
        public int Evictions;
        public int RetainedTraversalChunks;
        public int DeferredProtectedSpawns;
    }

    /// <summary>
    /// Post-job diagnostic trace writer and V5 acceptance verifier for World Streaming captures.
    /// Never invoked from Burst jobs; reads unmanaged buffers only on the main thread after job completion.
    /// </summary>
    public sealed class StreamingCaptureAudit : IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly Dictionary<uint, PrevVehicleTrace> _prevByTrip = new Dictionary<uint, PrevVehicleTrace>(256);
        private readonly HashSet<uint> _seenThisStep = new HashSet<uint>(256);
        private readonly List<int> _postWarmupCounts = new List<int>(600);
        private readonly StringBuilder _lineScratch = new StringBuilder(512);
        private int _lastEpoch = -1;

        private struct PrevVehicleTrace
        {
            public int Slot;
            public int Epoch;
            public float3 Position;
            public float3 Forward;
            public int ColorBucket;
        }

        public int MaxSlotRecolorViolations { get; private set; }
        public float MaxSameTripStepDisplacementMeters { get; private set; }
        public uint WorstDisplacementTripId { get; private set; }
        public int WorstDisplacementFrame { get; private set; }
        public int VisibleProtectedBirthViolations { get; private set; }
        public IReadOnlyList<int> PostWarmupVehicleCounts => _postWarmupCounts;

        public StreamingCaptureAudit(string jsonlOutputPath)
        {
            if (!string.IsNullOrEmpty(jsonlOutputPath))
            {
                string dir = Path.GetDirectoryName(jsonlOutputPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                _writer = new StreamWriter(
                    new FileStream(jsonlOutputPath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }

        public static int ResolveDefaultColorBucket(VehicleType type, uint tripId)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return 0;
                case VehicleType.Car: return (tripId & 1u) == 0u ? 1 : 2;
                case VehicleType.Truck: return 3;
                case VehicleType.Bus: return 4;
                default: return 1;
            }
        }

        public void RecordCompletedStep(
            int frameIndex,
            int simulationStep,
            int epochNumber,
            TrafficSimulationEngine engine,
            in StepChunkTelemetryCounters counters,
            Func<float3, VehicleSpec, bool> isInsideSpawnProtection = null,
            bool isPostWarmup = true)
        {
            if (engine == null || !engine.IsInitialized) return;

            var graph = engine.Graph;
            var state = engine.State;
            int activeCount = engine.ActiveVehicleCount;

            if (isPostWarmup)
            {
                _postWarmupCounts.Add(activeCount);
            }

            bool epochChanged = _lastEpoch >= 0 && epochNumber != _lastEpoch;
            _seenThisStep.Clear();

            if (_writer != null)
            {
                _lineScratch.Clear();
                _lineScratch.Append("{\"record\":\"step\",\"frame\":").Append(frameIndex)
                    .Append(",\"step\":").Append(simulationStep)
                    .Append(",\"epoch\":").Append(epochNumber)
                    .Append(",\"activeVehicles\":").Append(activeCount)
                    .Append(",\"newLoads\":").Append(counters.NewChunkLoads)
                    .Append(",\"lodSwitches\":").Append(counters.LodSwitches)
                    .Append(",\"evictions\":").Append(counters.Evictions)
                    .Append(",\"retainedChunks\":").Append(counters.RetainedTraversalChunks)
                    .Append(",\"deferredSpawns\":").Append(counters.DeferredProtectedSpawns)
                    .Append('}');
                _writer.WriteLine(_lineScratch.ToString());
            }

            int cap = state.Capacity;
            for (int slot = 0; slot < cap; slot++)
            {
                if (state.Active[slot] == 0) continue;

                VehicleType vType = state.Types[slot];
                VehicleKinematics kin = state.Kinematics[slot];
                VehicleBehaviorState beh = state.Behavior[slot];
                uint tripId = beh.TripId;
                _seenThisStep.Add(tripId);

                VehicleSpec spec = VehicleSpec.Get(vType, engine.Config.Profile);
                bool inProtectedView = isInsideSpawnProtection != null && isInsideSpawnProtection(kin.Position, spec);
                int bucket = ResolveDefaultColorBucket(vType, tripId);

                bool hadPrev = _prevByTrip.TryGetValue(tripId, out PrevVehicleTrace prev);
                string reason;
                if (!hadPrev)
                {
                    reason = "spawned";
                    if (isPostWarmup && inProtectedView && frameIndex > 0)
                    {
                        VisibleProtectedBirthViolations++;
                    }
                }
                else
                {
                    reason = epochChanged ? "migrated" : "survived";
                    float disp = math.distance(prev.Position, kin.Position);
                    if (isPostWarmup && disp > MaxSameTripStepDisplacementMeters)
                    {
                        MaxSameTripStepDisplacementMeters = disp;
                        WorstDisplacementTripId = tripId;
                        WorstDisplacementFrame = frameIndex;
                    }
                    if (prev.ColorBucket != bucket)
                    {
                        MaxSlotRecolorViolations++;
                    }
                }

                _prevByTrip[tripId] = new PrevVehicleTrace
                {
                    Slot = slot,
                    Epoch = epochNumber,
                    Position = kin.Position,
                    Forward = kin.Forward,
                    ColorBucket = bucket
                };

                if (_writer != null)
                {
                    long segId = (kin.LaneIndex >= 0 && kin.LaneIndex < graph.Lanes.Length)
                        ? graph.Lanes[kin.LaneIndex].ParentSegmentId
                        : -1L;
                    int travelDir = (kin.LaneIndex >= 0 && kin.LaneIndex < graph.Lanes.Length)
                        ? graph.Lanes[kin.LaneIndex].TravelDirection
                        : 0;
                    int relLane = (kin.LaneIndex >= 0 && kin.LaneIndex < graph.Lanes.Length)
                        ? graph.Lanes[kin.LaneIndex].RelativeLaneIndex
                        : -1;
                    ulong juncId = 0UL;
                    if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
                    {
                        int jIdx = graph.Transitions[kin.TransitionIndex].JunctionIndex;
                        if (jIdx >= 0 && jIdx < graph.Junctions.Length)
                            juncId = graph.Junctions[jIdx].JunctionId;
                    }

                    _lineScratch.Clear();
                    _lineScratch.Append("{\"record\":\"vehicle\",\"frame\":").Append(frameIndex)
                        .Append(",\"step\":").Append(simulationStep)
                        .Append(",\"epoch\":").Append(epochNumber)
                        .Append(",\"tripId\":").Append(tripId)
                        .Append(",\"slot\":").Append(slot)
                        .Append(",\"lane\":").Append(kin.LaneIndex)
                        .Append(",\"segId\":").Append(segId)
                        .Append(",\"dir\":").Append(travelDir)
                        .Append(",\"relLane\":").Append(relLane)
                        .Append(",\"juncId\":").Append(juncId)
                        .Append(",\"tr\":").Append(kin.TransitionIndex)
                        .Append(",\"laneDist\":").Append(kin.DistanceAlongLane.ToString("F3", CultureInfo.InvariantCulture))
                        .Append(",\"curveDist\":").Append(kin.DistanceAlongCurve.ToString("F3", CultureInfo.InvariantCulture))
                        .Append(",\"pos\":[").Append(kin.Position.x.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                        .Append(kin.Position.y.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                        .Append(kin.Position.z.ToString("F3", CultureInfo.InvariantCulture)).Append(']')
                        .Append(",\"fwd\":[").Append(kin.Forward.x.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                        .Append(kin.Forward.z.ToString("F3", CultureInfo.InvariantCulture)).Append(']')
                        .Append(",\"spd\":").Append(kin.Speed.ToString("F2", CultureInfo.InvariantCulture))
                        .Append(",\"bucket\":").Append(bucket)
                        .Append(",\"protected\":").Append(inProtectedView ? "true" : "false")
                        .Append(",\"reason\":\"").Append(reason).Append("\"}");
                    _writer.WriteLine(_lineScratch.ToString());
                }
            }

            // Clean up trips that completed or retired on this step
            var vanished = new List<uint>();
            foreach (var kv in _prevByTrip)
            {
                if (!_seenThisStep.Contains(kv.Key)) vanished.Add(kv.Key);
            }
            for (int i = 0; i < vanished.Count; i++)
            {
                uint tid = vanished[i];
                _prevByTrip.Remove(tid);
                if (_writer != null)
                {
                    string retireKind = epochChanged ? "retired_window" : "completed_or_despawned";
                    _writer.WriteLine(
                        $"{{\"record\":\"vanished\",\"frame\":{frameIndex},\"step\":{simulationStep},\"epoch\":{epochNumber},\"tripId\":{tid},\"reason\":\"{retireKind}\"}}");
                }
            }

            _lastEpoch = epochNumber;
        }

        /// <summary>
        /// Evaluates V5 vehicle population recovery gate after warm-up:
        /// - Timer starts on first step dropping below <paramref name="belowThreshold"/> (144).
        /// - At most <paramref name="maxConsecutiveBelow"/> (30) consecutive steps strictly below 144.
        /// - Must recover to at least <paramref name="recoverTarget"/> (152) within <paramref name="maxRecoverySteps"/> (60)
        ///   steps from the initial drop below 144 (climbing only into 144..151 does NOT reset the 60-step clock!).
        /// </summary>
        public static PopulationRecoveryVerdict EvaluatePopulationRecoveryGate(
            IReadOnlyList<int> postWarmupCounts,
            int belowThreshold = 144,
            int maxConsecutiveBelow = 30,
            int recoverTarget = 152,
            int maxRecoverySteps = 60)
        {
            if (postWarmupCounts == null || postWarmupCounts.Count == 0)
            {
                return new PopulationRecoveryVerdict(false, 0, 0, 0, 0, "No post-warmup step counts recorded.");
            }

            int minSeen = int.MaxValue;
            int curConsecutiveBelow = 0;
            int maxConsecutiveSeen = 0;
            int activeDipStartIndex = -1;
            int worstRecovery = 0;
            int dipEpisodes = 0;
            string failure = null;

            for (int i = 0; i < postWarmupCounts.Count; i++)
            {
                int c = postWarmupCounts[i];
                if (c < minSeen) minSeen = c;

                if (c < belowThreshold)
                {
                    curConsecutiveBelow++;
                    if (curConsecutiveBelow > maxConsecutiveSeen)
                    {
                        maxConsecutiveSeen = curConsecutiveBelow;
                    }
                    if (activeDipStartIndex < 0)
                    {
                        activeDipStartIndex = i;
                        dipEpisodes++;
                    }
                    if (curConsecutiveBelow > maxConsecutiveBelow && failure == null)
                    {
                        failure = $"Population stayed below {belowThreshold} for {curConsecutiveBelow} consecutive steps (> {maxConsecutiveBelow}) at step {i}.";
                    }
                }
                else
                {
                    curConsecutiveBelow = 0;
                }

                if (activeDipStartIndex >= 0)
                {
                    int elapsedInDip = i - activeDipStartIndex + 1;
                    if (c >= recoverTarget)
                    {
                        if (elapsedInDip - 1 > worstRecovery) worstRecovery = elapsedInDip - 1;
                        activeDipStartIndex = -1;
                    }
                    else if (elapsedInDip > maxRecoverySteps && failure == null)
                    {
                        failure = $"Population dropped below {belowThreshold} at step {activeDipStartIndex} and did not recover to >={recoverTarget} within {maxRecoverySteps} steps.";
                    }
                }
            }

            if (activeDipStartIndex >= 0)
            {
                int tailDuration = postWarmupCounts.Count - activeDipStartIndex;
                if (tailDuration > worstRecovery) worstRecovery = tailDuration;
                if (failure == null)
                {
                    failure = $"Clip ended with unresolved population dip started at post-warmup step {activeDipStartIndex} (duration {tailDuration} steps without reaching {recoverTarget}).";
                }
            }

            return new PopulationRecoveryVerdict(
                passed: failure == null,
                minVehicleCount: minSeen == int.MaxValue ? 0 : minSeen,
                maxConsecutiveBelowThreshold: maxConsecutiveSeen,
                worstRecoverySteps: worstRecovery,
                dipEpisodeCount: dipEpisodes,
                failureReason: failure);
        }

        public void Dispose()
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
    }
}
