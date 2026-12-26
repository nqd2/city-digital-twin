using System.Collections.Generic;
using Project.Traffic;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor
{
    internal static class LaneTopologyAnalyzer
    {
        internal struct TransitionAudit
        {
            public int TransitionIndex;
            public int JunctionIndex;
            public int FromLane;
            public int ToLane;
            public TurnKind TurnType;
            public float Chord;
            public float CurveLength;
            public float ForwardProj;
            public float TargetProj;
            public float ExpectedTurnDeg;
            public float EntrySnapDeg;
            public float ExitSnapDeg;
            public float CumAbsYawDeg;
            public float SignedYawDeg;
            public float3 MidPos;
            public int JunctionIncomingCount;
            public int JunctionOutgoingCount;
            public string Reason;
        }

        internal struct DynamicSpinEvent
        {
            public int VehicleId;
            public int TransitionIndex;
            public int JunctionIndex;
            public int FromLane;
            public int ToLane;
            public TurnKind TurnType;
            public float CumAbsYawDeg;
            public float NetSignedYawDeg;
            public float ExpectedTurnDeg;
            public List<float2> TrailXZ;
            public float3 JunctionPos;
        }

        internal sealed class Analysis
        {
            private readonly HashSet<int> _anomalousTransitionIndices;

            internal IReadOnlyList<TransitionAudit> Anomalies { get; }
            internal IReadOnlyList<DynamicSpinEvent> SpinEvents { get; }
            internal IReadOnlyList<(int juncIdx, float2 center, string tag)> FocusJunctions { get; }

            internal Analysis(List<TransitionAudit> anomalies, HashSet<int> anomalousTransitionIndices,
                List<DynamicSpinEvent> spinEvents, List<(int juncIdx, float2 center, string tag)> focusJunctions)
            {
                Anomalies = anomalies;
                _anomalousTransitionIndices = anomalousTransitionIndices;
                SpinEvents = spinEvents;
                FocusJunctions = focusJunctions;
            }

            internal bool IsAnomalousTransition(int transitionIndex) => _anomalousTransitionIndices.Contains(transitionIndex);
        }

        internal static Analysis Analyze(TrafficSimulationEngine engine, TrafficMapDescriptor desc)
        {
            TrafficGraphData graph = engine.Graph;
            var anomalies = AuditTransitions(graph, desc, out var anomalousTransitionSet);
            var spinEvents = DetectDynamicSpins(engine, graph);

            // Sort anomalies by worst cumulative yaw / excess yaw first
            anomalies.Sort((a, b) => (b.CumAbsYawDeg - math.abs(b.ExpectedTurnDeg)).CompareTo(a.CumAbsYawDeg - math.abs(a.ExpectedTurnDeg)));
            spinEvents.Sort((a, b) => b.CumAbsYawDeg.CompareTo(a.CumAbsYawDeg));
            var focusJunctions = SelectFocusJunctions(graph, anomalies, spinEvents);
            return new Analysis(anomalies, anomalousTransitionSet, spinEvents, focusJunctions);
        }

        private static List<TransitionAudit> AuditTransitions(TrafficGraphData graph, TrafficMapDescriptor desc,
            out HashSet<int> anomalousTransitionSet)
        {
            var anomalies = new List<TransitionAudit>();
            anomalousTransitionSet = new HashSet<int>();
            int totalTransitions = graph.Transitions.Length;

            for (int t = 0; t < totalTransitions; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.FromLaneIndex < 0 || tr.ToLaneIndex < 0 || tr.CurvePointCount < 2) continue;

                LaneData src = graph.Lanes[tr.FromLaneIndex];
                LaneData dst = graph.Lanes[tr.ToLaneIndex];

                float3 p0 = graph.TransitionCurvePoints[tr.CurvePointStart];
                float3 p3 = graph.TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1];
                float3 f0 = math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z), new float3(0f, 0f, 1f));
                float3 f1 = math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z), new float3(0f, 0f, 1f));
                float3 delta = p3 - p0;
                delta.y = 0f;
                float chord = math.length(delta);
                float fwdProj = math.dot(delta, f0);
                float tgtProj = math.dot(delta, f1);
                float expectedSigned = SignedAngleXZDeg(f0, f1);

                float cumAbs = 0f;
                float signedSum = 0f;
                float entrySnap = 0f;
                float exitSnap = 0f;
                float3 prevDir = f0;
                bool firstSeg = true;

                for (int p = 0; p < tr.CurvePointCount - 1; p++)
                {
                    float3 seg = graph.TransitionCurvePoints[tr.CurvePointStart + p + 1] - graph.TransitionCurvePoints[tr.CurvePointStart + p];
                    seg.y = 0f;
                    if (math.lengthsq(seg) < 1e-4f) continue;
                    float3 dir = math.normalize(seg);
                    float stepSigned = SignedAngleXZDeg(prevDir, dir);
                    if (firstSeg)
                    {
                        entrySnap = math.abs(stepSigned);
                        firstSeg = false;
                    }
                    cumAbs += math.abs(stepSigned);
                    signedSum += stepSigned;
                    prevDir = dir;
                }

                float finalSigned = SignedAngleXZDeg(prevDir, f1);
                exitSnap = math.abs(finalSigned);
                cumAbs += exitSnap;
                signedSum += finalSigned;

                // Flag anomalies: large excess rotation (> 45 deg above expected), wrong-way entry/exit snap (> 75 deg),
                // backtracking (fwdProj < -0.5 or tgtProj < -0.5 with non-trivial chord), or unexpected U-turn
                float excessYaw = cumAbs - math.abs(expectedSigned);
                var reasons = new List<string>();
                if (cumAbs > 150f && (TurnKind)tr.TurnType != TurnKind.UTurn) reasons.Add($"cumYaw={cumAbs:F0}deg");
                if (excessYaw > 55f) reasons.Add($"excessYaw={excessYaw:F0}deg");
                if (entrySnap > 75f) reasons.Add($"entrySnap={entrySnap:F0}deg");
                if (exitSnap > 75f) reasons.Add($"exitSnap={exitSnap:F0}deg");
                if (fwdProj < -0.75f) reasons.Add($"fwdProj={fwdProj:F1}m");
                if (tgtProj < -0.75f) reasons.Add($"tgtProj={tgtProj:F1}m");
                if ((TurnKind)tr.TurnType == TurnKind.UTurn) reasons.Add("UTurn");

                if (reasons.Count > 0)
                {
                    int incCount = 0;
                    int outCount = 0;
                    if (tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length)
                    {
                        incCount = graph.Junctions[tr.JunctionIndex].IncomingLaneCount;
                        outCount = desc.Junctions[tr.JunctionIndex].OutgoingLaneIds.Count;
                    }
                    float3 mid = (p0 + p3) * 0.5f;
                    anomalies.Add(new TransitionAudit
                    {
                        TransitionIndex = t,
                        JunctionIndex = tr.JunctionIndex,
                        FromLane = tr.FromLaneIndex,
                        ToLane = tr.ToLaneIndex,
                        TurnType = (TurnKind)tr.TurnType,
                        Chord = chord,
                        CurveLength = tr.CurveLength,
                        ForwardProj = fwdProj,
                        TargetProj = tgtProj,
                        ExpectedTurnDeg = expectedSigned,
                        EntrySnapDeg = entrySnap,
                        ExitSnapDeg = exitSnap,
                        CumAbsYawDeg = cumAbs,
                        SignedYawDeg = signedSum,
                        MidPos = mid,
                        JunctionIncomingCount = incCount,
                        JunctionOutgoingCount = outCount,
                        Reason = string.Join(", ", reasons)
                    });
                    anomalousTransitionSet.Add(t);
                }
            }

            return anomalies;
        }

        private static List<DynamicSpinEvent> DetectDynamicSpins(TrafficSimulationEngine engine, TrafficGraphData graph)
        {
            // 600 steps at 30 Hz capture rotations during actual vehicle transitions.
            int cap = engine.State.Capacity;
            var prevActive = new bool[cap];
            var prevTr = new int[cap];
            var prevFwd = new float3[cap];
            var trCumAbs = new float[cap];
            var trSigned = new float[cap];
            var trTrails = new List<float2>[cap];
            var spinEvents = new List<DynamicSpinEvent>();

            for (int v = 0; v < cap; v++)
            {
                prevTr[v] = -1;
                trTrails[v] = new List<float2>(32);
            }

            for (int step = 0; step < 600; step++)
            {
                engine.Step(1f / 30f);
                var st = engine.State;
                for (int v = 0; v < cap; v++)
                {
                    bool act = st.Active[v] != 0;
                    if (!act)
                    {
                        prevActive[v] = false;
                        prevTr[v] = -1;
                        trTrails[v].Clear();
                        continue;
                    }

                    var kin = st.Kinematics[v];
                    float3 curFwd = math.normalizesafe(new float3(kin.Forward.x, 0f, kin.Forward.z), new float3(0f, 0f, 1f));

                    if (prevActive[v])
                    {
                        if (kin.TransitionIndex >= 0)
                        {
                            if (prevTr[v] != kin.TransitionIndex)
                            {
                                trCumAbs[v] = 0f;
                                trSigned[v] = 0f;
                                trTrails[v].Clear();
                                trTrails[v].Add(kin.Position.xz);
                            }
                            else
                            {
                                float dYaw = SignedAngleXZDeg(prevFwd[v], curFwd);
                                trCumAbs[v] += math.abs(dYaw);
                                trSigned[v] += dYaw;
                                trTrails[v].Add(kin.Position.xz);
                            }
                        }
                        else if (prevTr[v] >= 0)
                        {
                            // Finished a junction transition; also include final alignment step
                            float dYaw = SignedAngleXZDeg(prevFwd[v], curFwd);
                            trCumAbs[v] += math.abs(dYaw);
                            trSigned[v] += dYaw;
                            trTrails[v].Add(kin.Position.xz);

                            int finishedTr = prevTr[v];
                            LaneTransition tr = graph.Transitions[finishedTr];
                            LaneData src = graph.Lanes[tr.FromLaneIndex];
                            LaneData dst = graph.Lanes[tr.ToLaneIndex];
                            float expDeg = SignedAngleXZDeg(
                                math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z)),
                                math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z)));

                            if (trCumAbs[v] > 155f || (trCumAbs[v] - math.abs(expDeg)) > 65f)
                            {
                                float3 jp = tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length
                                    ? graph.Junctions[tr.JunctionIndex].Position
                                    : kin.Position;
                                spinEvents.Add(new DynamicSpinEvent
                                {
                                    VehicleId = v,
                                    TransitionIndex = finishedTr,
                                    JunctionIndex = tr.JunctionIndex,
                                    FromLane = tr.FromLaneIndex,
                                    ToLane = tr.ToLaneIndex,
                                    TurnType = (TurnKind)tr.TurnType,
                                    CumAbsYawDeg = trCumAbs[v],
                                    NetSignedYawDeg = trSigned[v],
                                    ExpectedTurnDeg = expDeg,
                                    TrailXZ = new List<float2>(trTrails[v]),
                                    JunctionPos = jp
                                });
                            }
                            trTrails[v].Clear();
                        }
                    }

                    prevActive[v] = true;
                    prevTr[v] = kin.TransitionIndex;
                    prevFwd[v] = curFwd;
                }
            }

            return spinEvents;
        }

        private static List<(int juncIdx, float2 center, string tag)> SelectFocusJunctions(
            TrafficGraphData graph, List<TransitionAudit> anomalies, List<DynamicSpinEvent> spinEvents)
        {
            var focusJunctions = new List<(int juncIdx, float2 center, string tag)>();
            var seenJunc = new HashSet<int>();
            foreach (var ev in spinEvents)
            {
                if (ev.JunctionIndex >= 0 && seenJunc.Add(ev.JunctionIndex))
                {
                    focusJunctions.Add((ev.JunctionIndex, ev.JunctionPos.xz, $"SPIN_{ev.CumAbsYawDeg:F0}deg_tr{ev.TransitionIndex}"));
                    if (focusJunctions.Count >= 6) break;
                }
            }
            foreach (var an in anomalies)
            {
                if (an.JunctionIndex >= 0 && seenJunc.Add(an.JunctionIndex))
                {
                    focusJunctions.Add((an.JunctionIndex, graph.Junctions[an.JunctionIndex].Position.xz, $"STATIC_{an.CumAbsYawDeg:F0}deg_tr{an.TransitionIndex}"));
                    if (focusJunctions.Count >= 6) break;
                }
            }

            return focusJunctions;
        }

        private static float SignedAngleXZDeg(float3 a, float3 b)
        {
            float dot = math.clamp(a.x * b.x + a.z * b.z, -1f, 1f);
            float crossY = a.x * b.z - a.z * b.x;
            return math.degrees(math.atan2(crossY, dot));
        }
    }
}
