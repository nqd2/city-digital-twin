using System.Collections.Generic;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;
using AuditReport = Project.Diagnostics.Editor.TrafficAuditRecorder.AuditReport;

namespace Project.Diagnostics.Editor
{
    internal sealed class TrafficBehaviorAuditor
    {
        private readonly TrafficSimulationEngine engine;
        private readonly TrafficGraphData graph;
        private readonly AuditReport report;
        private readonly float outlierThreshSq;
        private readonly float deadlockTimeoutSec;
        private readonly byte[] prevActive;
        private readonly uint[] prevTripId;
        private readonly int[] prevLane;
        private readonly int[] prevTrans;
        private readonly float3[] prevPos;
        private readonly float3[] prevFwd;
        private readonly byte[] prevLightColor;
        private readonly int[] prevLightPhase;
        private readonly float[] prevBlockTimer;
        private readonly bool[] stuckNotAtSignalFlagged;
        private readonly List<int> activeIds;
        private readonly List<float> allSpeedsKmh;
        private readonly long[] stateCounts = new long[6];
        private long totalActiveSamples;
        private long totalOutsideSamples;
        private long totalSingleLaneRouteSamples;
        private double sumStepMs;
        private int stuckNotAtSignalCount;

        internal TrafficBehaviorAuditor(TrafficSimulationEngine engine, AuditReport report, float deadlockTimeoutSec)
        {
            this.engine = engine;
            graph = engine.Graph;
            this.report = report;
            this.deadlockTimeoutSec = deadlockTimeoutSec;
            float outlierRadius = report.RequestRadiusMeters * 1.2f;
            outlierThreshSq = outlierRadius * outlierRadius;
            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                float3 mid = (graph.Lanes[l].EntryPosition + graph.Lanes[l].ExitPosition) * 0.5f;
                if (mid.x * mid.x + mid.z * mid.z > outlierThreshSq) report.OutlierLanesOutsideRadius++;
            }

            int cap = engine.State.Capacity;
            prevActive = new byte[cap];
            prevTripId = new uint[cap];
            prevLane = new int[cap];
            prevTrans = new int[cap];
            prevPos = new float3[cap];
            prevFwd = new float3[cap];
            prevLightColor = new byte[math.max(1, graph.SignaledJunctionCount)];
            prevLightPhase = new int[math.max(1, graph.SignaledJunctionCount)];
            prevBlockTimer = new float[cap];
            stuckNotAtSignalFlagged = new bool[cap];
            activeIds = new List<int>(report.TargetVehicles + 32);
            allSpeedsKmh = new List<float>(report.AuditedTicks * report.TargetVehicles);
            SnapshotPreviousFrame();
        }

        internal void ObserveFrame(int tick)
        {
            var st = engine.State;
            float stepMs = engine.Metrics.LastStepDurationMs;
            sumStepMs += stepMs;
            if (stepMs > report.MaxStepMs) report.MaxStepMs = stepMs;

            // Check signal phase switches
            for (int s = 0; s < graph.SignaledJunctionCount; s++)
            {
                var l = st.JunctionLights[s];
                if (l.CurrentColor != prevLightColor[s] || l.ActivePhase != prevLightPhase[s])
                {
                    report.SignalPhaseTransitions++;
                }
            }

            // Per-vehicle telemetry & anomaly checks
            activeIds.Clear();
            for (int v = 0; v < st.Capacity; v++)
            {
                if (st.Active[v] == 0) continue;
                activeIds.Add(v);
                totalActiveSamples++;

                var kin = st.Kinematics[v];
                var beh = st.Behavior[v];
                var hdr = st.RouteHeaders[v];

                if (hdr.RouteLength <= 1) totalSingleLaneRouteSamples++;
                if (kin.Position.x * kin.Position.x + kin.Position.z * kin.Position.z > outlierThreshSq)
                    totalOutsideSamples++;

                if (beh.TransitState < 6) stateCounts[beh.TransitState]++;

                float kmh = kin.Speed * 3.6f;
                allSpeedsKmh.Add(kmh);
                if (kmh > report.MaxSpeedKmh) report.MaxSpeedKmh = kmh;

                if (beh.BlockTimer >= deadlockTimeoutSec - 0.05f && prevBlockTimer[v] < deadlockTimeoutSec - 0.05f)
                {
                    report.DeadlockTimeoutHits++;
                }

                if (!stuckNotAtSignalFlagged[v] && beh.WaitTimer >= 15.0f &&
                    beh.TransitState != (byte)VehicleTransitState.WaitingSignal)
                {
                    stuckNotAtSignalFlagged[v] = true;
                    stuckNotAtSignalCount++;
                    if (report.SampleAnomalies.Count < 25)
                    {
                        report.SampleAnomalies.Add($"[Tick {tick}] Stuck >15s (non-signal): veh={v} type={st.Types[v]} state={(VehicleTransitState)beh.TransitState} lane={kin.LaneIndex} pos=({kin.Position.x:F1},{kin.Position.z:F1})");
                    }
                }

                if (prevActive[v] != 0 && prevTripId[v] == beh.TripId)
                {
                    // Detect DLS mid-lane switch (same segment, no junction traversal)
                    if (prevTrans[v] < 0 && kin.TransitionIndex < 0 && prevLane[v] != kin.LaneIndex &&
                        prevLane[v] >= 0 && kin.LaneIndex >= 0 &&
                        graph.Lanes[prevLane[v]].SegmentIndex == graph.Lanes[kin.LaneIndex].SegmentIndex)
                    {
                        report.DlsLaneChanges++;
                    }

                    // Detect teleport / position jump (> 1.5m in 1/30s = >162 km/h)
                    float disp = math.distance(prevPos[v], kin.Position);
                    if (disp > 1.5f)
                    {
                        report.PositionJumpEvents++;
                        if (disp > report.MaxPositionJumpMeters) report.MaxPositionJumpMeters = disp;
                        if (report.SampleAnomalies.Count < 25)
                        {
                            report.SampleAnomalies.Add($"[Tick {tick}] Position jump {disp:F2}m: veh={v} prevLane={prevLane[v]}(tr={prevTrans[v]}) -> lane={kin.LaneIndex}(tr={kin.TransitionIndex})");
                        }
                    }

                    // Detect sudden heading snap (> 35 deg in 1/30s)
                    float dot = math.clamp(math.dot(math.normalizesafe(prevFwd[v]), math.normalizesafe(kin.Forward)), -1f, 1f);
                    float angleDeg = math.degrees(math.acos(dot));
                    if (angleDeg > 35f && disp < 1.5f)
                    {
                        report.HeadingSnapEvents++;
                        if (angleDeg > report.MaxHeadingSnapDeg) report.MaxHeadingSnapDeg = angleDeg;
                        if (report.SampleAnomalies.Count < 25)
                        {
                            report.SampleAnomalies.Add($"[Tick {tick}] Heading snap {angleDeg:F1}deg: veh={v} lane={kin.LaneIndex}(tr={kin.TransitionIndex})");
                        }
                    }

                    // Detect junction entry & audit Traffic Signal compliance
                    if (prevTrans[v] < 0 && kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
                    {
                        var tr = graph.Transitions[kin.TransitionIndex];
                        if (tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length)
                        {
                            var jd = graph.Junctions[tr.JunctionIndex];
                            if (jd.ControlKind == TrafficControlKind.TrafficSignal &&
                                jd.SignalIndex >= 0 && jd.SignalIndex < st.JunctionLights.Length)
                            {
                                SignalColor sig = TrafficGraphQueries.GetSignalColorForApproach(st.JunctionLights[jd.SignalIndex], tr.ApproachGroup);
                                if (sig == SignalColor.Green) report.JunctionEntriesGreen++;
                                else if (sig == SignalColor.Yellow) report.JunctionEntriesYellow++;
                                else if (sig == SignalColor.AllRed) report.AllRedViolations++;
                                else
                                {
                                    if (beh.RecklessFlag != 0) report.RedLightViolationsReckless++;
                                    else
                                    {
                                        report.RedLightViolationsNormal++;
                                        if (report.SampleAnomalies.Count < 25)
                                        {
                                            report.SampleAnomalies.Add($"[Tick {tick}] Red-light entry: veh={v} junc={tr.JunctionIndex} speed={kin.Speed:F1}m/s");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // Same-lane rear-end overlap & parallel motorbike sub-lane audit
            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                int count = st.LaneVehicleCount[l];
                if (count < 2) continue;
                int start = st.LaneVehicleStart[l];
                for (int a = 0; a < count - 1; a++)
                {
                    var ea = st.SortedLaneVehicles[start + a];
                    for (int b = a + 1; b < count; b++)
                    {
                        var eb = st.SortedLaneVehicles[start + b];
                        float centerDiff = eb.DistanceAlongLane - ea.DistanceAlongLane;
                        if (centerDiff > 14f) break;

                        if ((ea.SubLaneMask & eb.SubLaneMask) != 0)
                        {
                            float bumperGap = centerDiff - 0.5f * (ea.Length + eb.Length);
                            if (bumperGap < -0.15f)
                            {
                                report.SameLaneRearEndOverlapTicks++;
                                if (-bumperGap > report.WorstSameLanePenetrationMeters)
                                    report.WorstSameLanePenetrationMeters = -bumperGap;
                            }
                            break;
                        }
                        else if (centerDiff < 2.2f)
                        {
                            report.ParallelMotorbikeSubLaneEvents++;
                        }
                    }
                }
            }

            // Cross-vehicle 3D proximity overlap audit (inside junctions + adjacent/opposing lanes)
            int actN = activeIds.Count;
            for (int ia = 0; ia < actN; ia++)
            {
                int va = activeIds[ia];
                var ka = st.Kinematics[va];
                var sa = VehicleSpec.Get(st.Types[va], engine.Config.Profile);
                for (int ib = ia + 1; ib < actN; ib++)
                {
                    int vb = activeIds[ib];
                    var kb = st.Kinematics[vb];
                    if (math.abs(ka.Position.y - kb.Position.y) > 2.5f) continue;

                    float dx = ka.Position.x - kb.Position.x;
                    float dz = ka.Position.z - kb.Position.z;
                    float dSq = dx * dx + dz * dz;
                    if (dSq > 16f) continue;

                    var sb = VehicleSpec.Get(st.Types[vb], engine.Config.Profile);
                    float minRadius = 0.42f * (math.min(sa.Width, sa.Length) + math.min(sb.Width, sb.Length));
                    if (dSq < minRadius * minRadius)
                    {
                        if (ka.TransitionIndex >= 0 || kb.TransitionIndex >= 0)
                        {
                            report.JunctionCrossOverlapTicks++;
                        }
                        else if (ka.LaneIndex != kb.LaneIndex)
                        {
                            report.CrossLaneProximityOverlapTicks++;
                        }
                    }
                }
            }

            SnapshotPreviousFrame();
        }

        internal void Complete()
        {
            // Finalize aggregate audit stats
            report.AvgActiveVehicles = totalActiveSamples / (float)report.AuditedTicks;
            report.AvgVehiclesOutsideRadiusPercent = totalActiveSamples > 0 ? (100f * totalOutsideSamples / totalActiveSamples) : 0f;
            report.AvgSingleLaneRoutePercent = totalActiveSamples > 0 ? (100f * totalSingleLaneRouteSamples / totalActiveSamples) : 0f;
            report.TotalCompletedTrips = engine.Metrics.TotalCompletedTrips;
            report.VehiclesStuckOver15sNotAtSignal = stuckNotAtSignalCount;
            report.MeanStepMs = (float)(sumStepMs / report.AuditedTicks);

            if (totalActiveSamples > 0)
            {
                report.PctCruising = 100f * stateCounts[0] / totalActiveSamples;
                report.PctApproaching = 100f * stateCounts[1] / totalActiveSamples;
                report.PctWaitingSignal = 100f * stateCounts[2] / totalActiveSamples;
                report.PctWaitingPriority = 100f * stateCounts[3] / totalActiveSamples;
                report.PctBlockedJunction = 100f * stateCounts[4] / totalActiveSamples;
                report.PctTraversingJunction = 100f * stateCounts[5] / totalActiveSamples;
            }

            if (allSpeedsKmh.Count > 0)
            {
                allSpeedsKmh.Sort();
                double sumSpd = 0;
                for (int i = 0; i < allSpeedsKmh.Count; i++) sumSpd += allSpeedsKmh[i];
                report.MeanSpeedKmh = (float)(sumSpd / allSpeedsKmh.Count);
                report.P95SpeedKmh = allSpeedsKmh[Mathf.Clamp((int)(allSpeedsKmh.Count * 0.95f), 0, allSpeedsKmh.Count - 1)];
            }
        }

        private void SnapshotPreviousFrame()
        {
            var st = engine.State;
            for (int v = 0; v < st.Capacity; v++)
            {
                prevActive[v] = st.Active[v];
                prevTripId[v] = st.Behavior[v].TripId;
                var k = st.Kinematics[v];
                prevLane[v] = k.LaneIndex;
                prevTrans[v] = k.TransitionIndex;
                prevPos[v] = k.Position;
                prevFwd[v] = k.Forward;
                prevBlockTimer[v] = st.Behavior[v].BlockTimer;
            }
            for (int s = 0; s < graph.SignaledJunctionCount; s++)
            {
                prevLightColor[s] = st.JunctionLights[s].CurrentColor;
                prevLightPhase[s] = st.JunctionLights[s].ActivePhase;
            }
        }
    }
}
