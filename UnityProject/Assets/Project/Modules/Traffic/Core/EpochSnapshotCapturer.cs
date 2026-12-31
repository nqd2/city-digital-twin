using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    internal struct VehicleEpochSnapshot
    {
        public VehicleType Type;
        public VehicleKinematics Kinematics;
        public VehicleBehaviorState Behavior;
        public VehicleControlOverride ControlOverride;
        public float DecisionCooldown;

        public CanonicalLaneKey CurrentLaneKey;
        public float OldLaneLength;

        public bool IsTraversingJunction;
        public CanonicalLaneKey FromLaneKey;
        public CanonicalLaneKey ToLaneKey;
        public ulong ActiveJunctionId;
        public float OldCurveLength;
        public float OldCurveDistance;

        public bool HasPlannedTransition;
        public CanonicalLaneKey PlannedToLaneKey;

        public bool HasDestKey;
        public CanonicalLaneKey DestKey;
        public CanonicalLaneKey[] RemainingRouteKeys;
    }

    internal struct SignalEpochSnapshot
    {
        public int PhaseCount;
        public int ActivePhase;
        public byte CurrentColor;
        public float PhaseElapsed;
        public float WaitFlowBalance;
        public float LastGreenFlow;
        public float LastRedWait;
    }

    /// <summary>
    /// Captures and restores signal timing and active vehicle epoch snapshots
    /// across step-boundary traffic graph swaps.
    /// </summary>
    internal static class EpochSnapshotCapturer
    {
        public static Dictionary<ulong, SignalEpochSnapshot> CaptureSignals(
            TrafficGraphData graph,
            TrafficSimulationState state)
        {
            var dict = new Dictionary<ulong, SignalEpochSnapshot>(graph.SignaledJunctionCount);
            if (graph.SignaledJunctionCount <= 0 || !state.JunctionLights.IsCreated)
                return dict;

            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0 || jd.SignalIndex >= state.JunctionLights.Length || jd.JunctionId == 0UL)
                    continue;

                JunctionLightState ls = state.JunctionLights[jd.SignalIndex];
                dict[jd.JunctionId] = new SignalEpochSnapshot
                {
                    PhaseCount = ls.PhaseCount,
                    ActivePhase = ls.ActivePhase,
                    CurrentColor = ls.CurrentColor,
                    PhaseElapsed = ls.PhaseElapsed,
                    WaitFlowBalance = ls.WaitFlowBalance,
                    LastGreenFlow = ls.LastGreenFlow,
                    LastRedWait = ls.LastRedWait
                };
            }
            return dict;
        }

        public static void RestoreSignals(
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<ulong, SignalEpochSnapshot> savedSignals)
        {
            if (savedSignals == null || savedSignals.Count == 0 || newGraph.SignaledJunctionCount <= 0)
                return;

            for (int j = 0; j < newGraph.Junctions.Length; j++)
            {
                JunctionData jd = newGraph.Junctions[j];
                if (jd.SignalIndex < 0 || jd.SignalIndex >= newState.JunctionLights.Length || jd.JunctionId == 0UL)
                    continue;

                if (savedSignals.TryGetValue(jd.JunctionId, out SignalEpochSnapshot snap))
                {
                    JunctionLightState cur = newState.JunctionLights[jd.SignalIndex];
                    if (cur.PhaseCount == snap.PhaseCount && cur.PhaseCount > 0)
                    {
                        cur.ActivePhase = math.clamp(snap.ActivePhase, 0, cur.PhaseCount - 1);
                        cur.CurrentColor = snap.CurrentColor;
                        cur.PhaseElapsed = snap.PhaseElapsed;
                        cur.WaitFlowBalance = snap.WaitFlowBalance;
                        cur.LastGreenFlow = snap.LastGreenFlow;
                        cur.LastRedWait = snap.LastRedWait;
                        newState.JunctionLights[jd.SignalIndex] = cur;
                    }
                }
            }
        }

        public static List<VehicleEpochSnapshot> CaptureVehicles(
            TrafficGraphData oldGraph,
            TrafficSimulationState oldState)
        {
            int cap = oldState.Capacity;
            int laneCount = oldGraph.Lanes.Length;
            int trCount = oldGraph.Transitions.Length;
            int juncCount = oldGraph.Junctions.Length;
            var list = new List<VehicleEpochSnapshot>(math.min(cap, 256));

            for (int v = 0; v < cap; v++)
            {
                if (oldState.Active[v] == 0) continue;

                VehicleKinematics kin = oldState.Kinematics[v];
                if (kin.LaneIndex < 0 || kin.LaneIndex >= laneCount) continue;

                VehicleBehaviorState beh = oldState.Behavior[v];
                VehicleRouteHeader hdr = oldState.RouteHeaders[v];
                LaneData curLane = oldGraph.Lanes[kin.LaneIndex];

                bool hasDest = hdr.DestinationLaneIndex >= 0 && hdr.DestinationLaneIndex < laneCount;
                var snap = new VehicleEpochSnapshot
                {
                    Type = oldState.Types[v],
                    Kinematics = kin,
                    Behavior = beh,
                    ControlOverride = oldState.ControlOverrides[v],
                    DecisionCooldown = oldState.DecisionCooldowns[v],
                    CurrentLaneKey = new CanonicalLaneKey(curLane),
                    OldLaneLength = curLane.Length,
                    HasDestKey = hasDest,
                    DestKey = hasDest ? new CanonicalLaneKey(oldGraph.Lanes[hdr.DestinationLaneIndex]) : default
                };

                if (kin.TransitionIndex >= 0 && kin.TransitionIndex < trCount)
                {
                    LaneTransition tr = oldGraph.Transitions[kin.TransitionIndex];
                    if (tr.FromLaneIndex >= 0 && tr.FromLaneIndex < laneCount &&
                        tr.ToLaneIndex >= 0 && tr.ToLaneIndex < laneCount)
                    {
                        snap.IsTraversingJunction = true;
                        snap.FromLaneKey = new CanonicalLaneKey(oldGraph.Lanes[tr.FromLaneIndex]);
                        snap.ToLaneKey = new CanonicalLaneKey(oldGraph.Lanes[tr.ToLaneIndex]);
                        snap.OldCurveLength = tr.CurveLength;
                        snap.OldCurveDistance = kin.DistanceAlongCurve;
                        if (tr.JunctionIndex >= 0 && tr.JunctionIndex < juncCount)
                        {
                            snap.ActiveJunctionId = oldGraph.Junctions[tr.JunctionIndex].JunctionId;
                        }
                    }
                }
                else if (beh.PlannedTransitionIndex >= 0 && beh.PlannedTransitionIndex < trCount)
                {
                    LaneTransition ptr = oldGraph.Transitions[beh.PlannedTransitionIndex];
                    if (ptr.ToLaneIndex >= 0 && ptr.ToLaneIndex < laneCount)
                    {
                        snap.HasPlannedTransition = true;
                        snap.PlannedToLaneKey = new CanonicalLaneKey(oldGraph.Lanes[ptr.ToLaneIndex]);
                    }
                }

                // Capture remaining valid route lane keys starting at CurrentStep
                if (hdr.RouteLength > 0 && hdr.CurrentStep >= 0 && hdr.CurrentStep < hdr.RouteLength)
                {
                    int routeBase = v * TrafficSimulationState.MaxRouteLength;
                    int remCount = math.min(
                        hdr.RouteLength - hdr.CurrentStep,
                        TrafficSimulationState.MaxRouteLength - hdr.CurrentStep);
                    var keys = new List<CanonicalLaneKey>(remCount);
                    for (int s = 0; s < remCount; s++)
                    {
                        int rLane = oldState.RouteLaneBuffer[routeBase + hdr.CurrentStep + s];
                        if (rLane < 0 || rLane >= laneCount) break;
                        keys.Add(new CanonicalLaneKey(oldGraph.Lanes[rLane]));
                    }
                    if (keys.Count > 0)
                    {
                        snap.RemainingRouteKeys = keys.ToArray();
                    }
                }

                list.Add(snap);
            }

            return list;
        }
    }
}
