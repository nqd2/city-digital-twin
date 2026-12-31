using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Diagnostics.Editor.Recording
{
    internal static class TrafficCameraTargetPicker
    {
        internal static int PickBusiestSignaledJunction(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            // Pass 1: Prefer a true multi-way signaled intersection in the core area
            // (SignalIndex >= 0, PhaseCount >= 2, IncomingLaneCount >= 3) with highest live traffic.
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0 || jd.PhaseCount < 2 || jd.IncomingLaneCount < 3) continue;
                float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                if (dSq > coreRSq) continue;

                float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = j;
                }
            }

            // Pass 2: Any multi-way signaled intersection anywhere on the map if none in core
            if (best < 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    if (jd.SignalIndex < 0 || jd.PhaseCount < 2 || jd.IncomingLaneCount < 3) continue;
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;

                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            // Pass 3: Any signaled junction in core
            if (best < 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    if (jd.SignalIndex < 0) continue;
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                    if (dSq > coreRSq) continue;

                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            // Pass 4: Fallback to busiest multi-lane junction of any type by live vehicle count
            if (best < 0 && graph.Junctions.Length > 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            return best;
        }

        private static float ScoreSignaledJunction(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int junctionIndex,
            in JunctionData jd,
            float distSqFromOrigin)
        {
            int incomingVeh = 0;
            int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
            for (int k = jd.IncomingLaneStart; k < incEnd; k++)
            {
                incomingVeh += state.LaneVehicleCount[graph.JunctionIncomingLanes[k]];
            }

            int traversingVeh = (junctionIndex >= 0 && junctionIndex < state.JunctionVehicleCount.Length)
                ? state.JunctionVehicleCount[junctionIndex]
                : 0;

            return (incomingVeh + traversingVeh * 2) * 12f
                + jd.PhaseCount * 12f
                + jd.IncomingLaneCount * 4f
                + jd.TransitionCount * 1.5f
                - Mathf.Sqrt(distSqFromOrigin) * 0.02f;
        }

        internal static int PickBusyMultiLaneInCore(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            for (int pass = 0; pass < 2 && best < 0; pass++)
            {
                float minLen = pass == 0 ? 35f : 15f;
                for (int l = 0; l < graph.Lanes.Length; l++)
                {
                    LaneData lane = graph.Lanes[l];
                    if (lane.AllowedVehicleMask == 0) continue;
                    if (pass == 0 && (lane.Layer != 0 || (lane.Flags & (byte)LaneFlags.MinorService) != 0)) continue;
                    if (lane.Length < minLen) continue;

                    float3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    float dSq = mid.x * mid.x + mid.z * mid.z;
                    if (pass == 0 && dSq > coreRSq) continue;

                    int parallelLanes = 1;
                    int corridorVehicles = state.LaneVehicleCount[l];

                    int leftIdx = lane.AdjacentLeftLaneIndex;
                    int guard = 0;
                    while (leftIdx >= 0 && leftIdx < graph.Lanes.Length && guard < 8)
                    {
                        parallelLanes++;
                        corridorVehicles += state.LaneVehicleCount[leftIdx];
                        leftIdx = graph.Lanes[leftIdx].AdjacentLeftLaneIndex;
                        guard++;
                    }

                    int rightIdx = lane.AdjacentRightLaneIndex;
                    guard = 0;
                    while (rightIdx >= 0 && rightIdx < graph.Lanes.Length && guard < 8)
                    {
                        parallelLanes++;
                        corridorVehicles += state.LaneVehicleCount[rightIdx];
                        rightIdx = graph.Lanes[rightIdx].AdjacentRightLaneIndex;
                        guard++;
                    }

                    bool isMiddleWideLane = lane.AdjacentLeftLaneIndex >= 0 && lane.AdjacentRightLaneIndex >= 0;
                    float widthBonus = isMiddleWideLane
                        ? 140f
                        : (parallelLanes >= 3 ? 90f : (parallelLanes == 2 ? 30f : 0f));

                    float score = widthBonus
                        + corridorVehicles * 12f
                        + Mathf.Min(lane.Length, 140f) * 0.35f
                        - Mathf.Sqrt(dSq) * 0.02f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = l;
                    }
                }
            }

            return best;
        }
    }
}
