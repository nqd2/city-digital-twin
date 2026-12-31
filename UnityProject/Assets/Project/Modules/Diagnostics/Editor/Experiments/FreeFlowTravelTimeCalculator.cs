using System;
using System.Collections.Generic;
using Project.Traffic;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor.Experiments
{
    internal static class FreeFlowTravelTimeCalculator
    {
        internal static double ComputeFreeFlowTravelTimeSec(
            TrafficGraphData graph,
            ScheduledTripSpec trip,
            TrafficProfile profile,
            float globalMaxSpeedMps)
        {
            if (graph == null || !graph.IsCreated || trip == null)
                return 0.0;

            int[] route = trip.ExplicitRoute;
            if (route == null || route.Length == 0)
            {
                route = FindFastestFreeFlowRoute(graph, trip.OriginLaneIndex, trip.DestinationLaneIndex, profile, trip.VehicleType, globalMaxSpeedMps, trip.SpeedPreference, trip.RecklessFlag);
            }
            if (route == null || route.Length == 0)
                return 0.0;

            VehicleSpec vSpec = VehicleSpec.Get(trip.VehicleType, profile);
            double totalTime = 0.0;

            for (int i = 0; i < route.Length; i++)
            {
                int laneIdx = route[i];
                if (laneIdx < 0 || laneIdx >= graph.Lanes.Length) continue;
                LaneData lane = graph.Lanes[laneIdx];

                float speedCap = math.min(lane.SpeedLimitMps, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                float cruise = math.max(2.0f, speedCap * vSpec.SpeedLimitFactor * math.clamp(trip.SpeedPreference, 0.5f, 1.5f));
                if (trip.RecklessFlag != 0) cruise *= 1.18f;

                float effectiveLen = i == 0
                    ? math.max(0.1f, lane.Length - math.min(2.0f, lane.Length * 0.1f))
                    : math.max(0.1f, lane.Length);
                totalTime += effectiveLen / cruise;

                if (i + 1 < route.Length)
                {
                    int nextLaneIdx = route[i + 1];
                    int trIdx = TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneIdx, nextLaneIdx);
                    if (trIdx >= 0)
                    {
                        LaneTransition tr = graph.Transitions[trIdx];
                        LaneData nextLane = graph.Lanes[nextLaneIdx];
                        float turnCap = tr.TurnType == (byte)TurnKind.Straight
                            ? nextLane.SpeedLimitMps
                            : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                        float turnSpeedCap = math.min(turnCap, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                        float turnSpeed = math.max(2.5f, turnSpeedCap * vSpec.SpeedLimitFactor * math.clamp(trip.SpeedPreference, 0.5f, 1.5f));
                        totalTime += math.max(0.1f, tr.CurveLength) / turnSpeed;
                    }
                }
            }

            return totalTime;
        }

        private static int[] FindFastestFreeFlowRoute(
            TrafficGraphData graph,
            int startLane,
            int goalLane,
            TrafficProfile profile,
            VehicleType vehicleType,
            float globalMaxSpeedMps,
            float speedPreference,
            byte recklessFlag)
        {
            if (startLane < 0 || startLane >= graph.Lanes.Length) return Array.Empty<int>();
            if (startLane == goalLane || goalLane < 0 || goalLane >= graph.Lanes.Length)
                return new[] { startLane };

            VehicleSpec vSpec = VehicleSpec.Get(vehicleType, profile);
            byte typeMask = (byte)VehicleSpec.ToMask(vehicleType);
            float pref = math.clamp(speedPreference, 0.5f, 1.5f);

            int laneCount = graph.Lanes.Length;
            var dist = new double[laneCount];
            var prev = new int[laneCount];
            var visited = new bool[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                dist[i] = double.PositiveInfinity;
                prev[i] = -1;
            }

            dist[startLane] = 0.0;
            for (int iter = 0; iter < laneCount; iter++)
            {
                int cur = -1;
                double best = double.PositiveInfinity;
                for (int i = 0; i < laneCount; i++)
                {
                    if (!visited[i] && dist[i] < best)
                    {
                        best = dist[i];
                        cur = i;
                    }
                }
                if (cur < 0 || cur == goalLane) break;
                visited[cur] = true;

                LaneData lane = graph.Lanes[cur];
                float speedCap = math.min(lane.SpeedLimitMps, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                float cruise = math.max(2.0f, speedCap * vSpec.SpeedLimitFactor * pref * (recklessFlag != 0 ? 1.18f : 1.0f));
                double laneCost = math.max(0.1f, lane.Length) / cruise;

                int end = lane.TransitionStart + lane.TransitionCount;
                for (int t = lane.TransitionStart; t < end; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    int next = tr.ToLaneIndex;
                    if (next < 0 || next >= laneCount || visited[next]) continue;
                    LaneData nextLane = graph.Lanes[next];
                    if ((nextLane.AllowedVehicleMask & typeMask) == 0) continue;

                    float turnCap = tr.TurnType == (byte)TurnKind.Straight
                        ? nextLane.SpeedLimitMps
                        : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                    float turnSpeed = math.max(2.5f, math.min(turnCap, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps)) * vSpec.SpeedLimitFactor * pref);
                    double edgeCost = laneCost + math.max(0.1f, tr.CurveLength) / turnSpeed;
                    double cand = best + edgeCost;
                    if (cand < dist[next])
                    {
                        dist[next] = cand;
                        prev[next] = cur;
                    }
                }
            }

            if (double.IsInfinity(dist[goalLane]))
                return new[] { startLane };

            var path = new List<int>();
            for (int step = goalLane; step >= 0; step = prev[step])
            {
                path.Add(step);
                if (step == startLane) break;
            }
            path.Reverse();
            return path.ToArray();
        }
    }
}
