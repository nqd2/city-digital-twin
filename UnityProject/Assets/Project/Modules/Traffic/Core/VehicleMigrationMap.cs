using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    internal readonly struct CanonicalLaneKey : IEquatable<CanonicalLaneKey>
    {
        public readonly long ParentSegmentId;
        public readonly int TravelDirection;
        public readonly int RelativeLaneIndex;

        public CanonicalLaneKey(in LaneData lane)
        {
            ParentSegmentId = lane.ParentSegmentId;
            TravelDirection = lane.TravelDirection;
            RelativeLaneIndex = lane.RelativeLaneIndex;
        }

        public CanonicalLaneKey(long parentSegmentId, int travelDirection, int relativeLaneIndex)
        {
            ParentSegmentId = parentSegmentId;
            TravelDirection = travelDirection;
            RelativeLaneIndex = relativeLaneIndex;
        }

        public bool Equals(CanonicalLaneKey other) =>
            ParentSegmentId == other.ParentSegmentId &&
            TravelDirection == other.TravelDirection &&
            RelativeLaneIndex == other.RelativeLaneIndex;

        public override bool Equals(object obj) => obj is CanonicalLaneKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = ParentSegmentId.GetHashCode();
                h = (h * 397) ^ TravelDirection;
                h = (h * 397) ^ RelativeLaneIndex;
                return h;
            }
        }
    }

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
    /// Transactional state snapshot & pose-preserving restoration helper for step-boundary
    /// traffic graph epoch swaps. Restores both on-lane and mid-junction Bezier curve vehicles
    /// without resetting turn progress, mutating RNG for surviving traits, or snapping render matrices.
    /// </summary>
    internal static class VehicleMigrationMap
    {
        private const float IdenticalGeometryToleranceMeters = 0.02f;
        private const float MaxAllowedReprojectionJumpMeters = 0.45f;
        private const float MinForwardHeadingDot = 0.50f;

        public static Dictionary<CanonicalLaneKey, int> BuildLaneLookup(TrafficGraphData graph)
        {
            int count = graph.Lanes.Length;
            var map = new Dictionary<CanonicalLaneKey, int>(count);
            for (int i = 0; i < count; i++)
            {
                var key = new CanonicalLaneKey(graph.Lanes[i]);
                if (!map.ContainsKey(key))
                {
                    map[key] = i;
                }
            }
            return map;
        }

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

        /// <summary>
        /// Attempts to restore one snapshot into <paramref name="targetSlot"/> on <paramref name="newState"/>.
        /// Returns:
        /// - <c>true</c> with <c>rejectReason == null</c>: vehicle migrated cleanly into <paramref name="targetSlot"/>.
        /// - <c>false</c> with <c>rejectReason == null</c>: vehicle's entire segment/junction left the simulation window (clean retirement).
        /// - <c>false</c> with <c>rejectReason != null</c>: candidate graph has an inconsistent/broken active junction transition or pose jump (abort swap &amp; rollback!).
        /// </summary>
        public static bool TryRestoreVehicle(
            in VehicleEpochSnapshot snap,
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            in TrafficConfig config,
            TrafficFleetSpawner spawner,
            ref Unity.Mathematics.Random candidateRng,
            int targetSlot,
            out string rejectReason)
        {
            rejectReason = null;
            VehicleSpec spec = VehicleSpec.Get(snap.Type, config.Profile);

            if (snap.IsTraversingJunction)
            {
                bool hasFrom = newLaneMap.TryGetValue(snap.FromLaneKey, out int newFromIdx);
                bool hasTo = newLaneMap.TryGetValue(snap.ToLaneKey, out int newToIdx);

                if (!hasFrom && !hasTo)
                {
                    // Entire intersection is outside the new window (e.g. long-distance camera teleport) -> clean retirement.
                    return false;
                }

                if (!hasFrom || !hasTo)
                {
                    rejectReason =
                        $"Mid-junction TripId {snap.Behavior.TripId} at junction {snap.ActiveJunctionId} has partial endpoint missing " +
                        $"(hasFrom={hasFrom}, hasTo={hasTo}).";
                    return false;
                }

                int newTrIdx = FindVerifiedTransitionIndex(newGraph, newFromIdx, newToIdx, snap.ActiveJunctionId);
                if (newTrIdx < 0)
                {
                    rejectReason =
                        $"Mid-junction TripId {snap.Behavior.TripId} missing transition ({newFromIdx}->{newToIdx}) at junction {snap.ActiveJunctionId}.";
                    return false;
                }

                LaneTransition newTr = newGraph.Transitions[newTrIdx];
                if (newTr.CurveLength < 0.01f || newTr.CurvePointCount < 2)
                {
                    rejectReason = $"Mid-junction TripId {snap.Behavior.TripId} mapped to degenerate curve length ({newTr.CurveLength:F3}m).";
                    return false;
                }

                LaneData newFromLane = newGraph.Lanes[newFromIdx];
                LaneData newToLane = newGraph.Lanes[newToIdx];
                VehicleKinematics restoredKin = snap.Kinematics;
                restoredKin.LaneIndex = newFromIdx;
                restoredKin.DistanceAlongLane = math.clamp(snap.Kinematics.DistanceAlongLane, 0f, newFromLane.Length);
                restoredKin.TransitionIndex = newTrIdx;

                if (!TryRestoreCurvePose(newGraph, in newTr, in newToLane, in snap, ref restoredKin, out _))
                {
                    // A newly streamed neighbor leg at the window boundary can shift a junction's
                    // setback/curve geometry by >0.45 m. Cleanly retire that single boundary vehicle
                    // instead of teleporting it or stalling all citywide epoch swaps.
                    return false;
                }

                int goalLane = ResolveDestinationLane(
                    in snap, newGraph, newLaneMap, in config, spawner, ref candidateRng, newToIdx);

                VehicleBehaviorState restoredBeh = snap.Behavior;
                restoredBeh.TransitState = (byte)VehicleTransitState.TraversingJunction;
                restoredBeh.ReachedDestination = 0;
                restoredBeh.PlannedTransitionIndex = newTrIdx;

                bool fullSuffixMapped = WriteTraversalRoute(
                    newGraph, newState, newLaneMap, targetSlot, newFromIdx, newToIdx, goalLane, snap.RemainingRouteKeys);
                restoredBeh.NeedsReroute = (byte)(fullSuffixMapped ? 0 : 1);

                CommitSlot(newState, targetSlot, snap.Type, in spec, in restoredKin, in restoredBeh, snap.ControlOverride, snap.DecisionCooldown);
                return true;
            }

            // On-lane vehicle restoration
            if (!newLaneMap.TryGetValue(snap.CurrentLaneKey, out int newLaneIdx))
            {
                return false;
            }

            LaneData targetLane = newGraph.Lanes[newLaneIdx];
            VehicleKinematics laneKin = snap.Kinematics;
            laneKin.LaneIndex = newLaneIdx;
            laneKin.TransitionIndex = -1;
            laneKin.DistanceAlongCurve = 0f;

            if (!TryRestoreLanePose(newGraph, in targetLane, in snap, ref laneKin, out _))
            {
                // When a newly streamed neighbor chunk reveals an intersection at the simulation
                // window boundary, LaneCenterlineBuilder trims the boundary lane's entry/exit
                // setback. Cleanly retire that boundary vehicle instead of teleporting it or
                // stalling the entire citywide epoch swap for all other vehicles.
                return false;
            }

            int laneGoal = ResolveDestinationLane(
                in snap, newGraph, newLaneMap, in config, spawner, ref candidateRng, newLaneIdx);

            VehicleBehaviorState laneBeh = snap.Behavior;
            laneBeh.ReachedDestination = 0;
            if (snap.HasPlannedTransition && newLaneMap.TryGetValue(snap.PlannedToLaneKey, out int plannedToIdx))
            {
                laneBeh.PlannedTransitionIndex = TrafficGraphQueries.FindTransitionIndex(
                    newGraph.Lanes, newGraph.Transitions, newLaneIdx, plannedToIdx);
            }
            else
            {
                laneBeh.PlannedTransitionIndex = -1;
            }

            bool routeIntact = WriteOnLaneRoute(
                newGraph, newState, newLaneMap, targetSlot, newLaneIdx, laneGoal, snap.RemainingRouteKeys);
            laneBeh.NeedsReroute = (byte)((snap.Behavior.NeedsReroute != 0 || !routeIntact) ? 1 : 0);

            CommitSlot(newState, targetSlot, snap.Type, in spec, in laneKin, in laneBeh, snap.ControlOverride, snap.DecisionCooldown);
            return true;
        }

        private static int FindVerifiedTransitionIndex(
            TrafficGraphData graph,
            int fromLaneIdx,
            int toLaneIdx,
            ulong expectedJunctionId)
        {
            LaneData lane = graph.Lanes[fromLaneIdx];
            int end = lane.TransitionStart + lane.TransitionCount;
            int match = -1;
            for (int i = lane.TransitionStart; i < end; i++)
            {
                LaneTransition tr = graph.Transitions[i];
                if (tr.ToLaneIndex != toLaneIdx) continue;
                if (expectedJunctionId != 0UL &&
                    tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length &&
                    graph.Junctions[tr.JunctionIndex].JunctionId != expectedJunctionId)
                {
                    continue;
                }
                if (match >= 0) return -1; // Ambiguous duplicate transition
                match = i;
            }
            return match;
        }

        private static bool TryRestoreCurvePose(
            TrafficGraphData newGraph,
            in LaneTransition newTr,
            in LaneData newToLane,
            in VehicleEpochSnapshot snap,
            ref VehicleKinematics restoredKin,
            out string error)
        {
            error = null;
            float maxCurveDist = math.max(0f, newTr.CurveLength - 1e-4f);

            // Fast exact path when junction curve length is unchanged
            if (math.abs(newTr.CurveLength - snap.OldCurveLength) <= IdenticalGeometryToleranceMeters)
            {
                float exactDist = math.clamp(snap.OldCurveDistance, 0f, maxCurveDist);
                TrafficGraphQueries.EvaluatePolyline(
                    newGraph.TransitionCurvePoints, newGraph.TransitionCurveCumDist,
                    newTr.CurvePointStart, newTr.CurvePointCount,
                    exactDist, newToLane.EntryPosition, newToLane.EntryForward,
                    out float3 evalBasePos, out float3 evalBaseFwd);

                float3 oldFwd = math.normalizesafe(snap.Kinematics.Forward, evalBaseFwd);
                float3 oldRight = new float3(oldFwd.z, 0f, -oldFwd.x);
                float3 expectedPosFromSmoothFwd = evalBasePos + oldRight * snap.Kinematics.LateralOffset;

                if (math.distance(expectedPosFromSmoothFwd, snap.Kinematics.Position) <= 0.05f &&
                    math.dot(oldFwd.xz, math.normalizesafe(evalBaseFwd).xz) >= MinForwardHeadingDot)
                {
                    // Exact floating-point pose & smoothed yaw preservation!
                    restoredKin.DistanceAlongCurve = exactDist;
                    restoredKin.Position = snap.Kinematics.Position;
                    restoredKin.Forward = oldFwd;
                    return true;
                }
            }

            // Reprojection path when curve geometry changed slightly: exact continuous segment projection near proportional progress
            float oldRatio = snap.OldCurveLength > 0.05f
                ? math.clamp(snap.OldCurveDistance / snap.OldCurveLength, 0f, 1f)
                : 0f;
            float seedDist = oldRatio * newTr.CurveLength;
            float windowHalf = math.max(2.5f, newTr.CurveLength * 0.35f);
            float lo = math.max(0f, seedDist - windowHalf);
            float hi = math.min(maxCurveDist, seedDist + windowHalf);
            float3 prevFwd = math.normalizesafe(snap.Kinematics.Forward, new float3(0f, 0f, 1f));

            ProjectOntoPolylineAnalytic(
                newGraph.TransitionCurvePoints,
                newGraph.TransitionCurveCumDist,
                newTr.CurvePointStart,
                newTr.CurvePointCount,
                lo,
                hi,
                snap.Kinematics.Position,
                prevFwd,
                snap.Kinematics.LateralOffset,
                newToLane.EntryPosition,
                newToLane.EntryForward,
                out float bestDist,
                out float3 bestPos,
                out float3 bestFwd,
                out float bestErrSq);

            if (bestErrSq > MaxAllowedReprojectionJumpMeters * MaxAllowedReprojectionJumpMeters)
            {
                error = $"Mid-junction TripId {snap.Behavior.TripId} curve reprojection exceeded jump threshold ({math.sqrt(bestErrSq):F3}m).";
                return false;
            }

            restoredKin.DistanceAlongCurve = math.clamp(bestDist, 0f, maxCurveDist);
            restoredKin.Position = bestPos;
            restoredKin.Forward = bestFwd;
            return true;
        }

        private static bool TryRestoreLanePose(
            TrafficGraphData newGraph,
            in LaneData targetLane,
            in VehicleEpochSnapshot snap,
            ref VehicleKinematics laneKin,
            out string error)
        {
            error = null;
            float clampedDist = math.clamp(
                snap.Kinematics.DistanceAlongLane,
                0f,
                math.max(0.05f, targetLane.Length));

            TrafficGraphQueries.EvaluatePolyline(
                newGraph.LaneCenterlinePoints, newGraph.LaneCenterlineCumDist,
                targetLane.CenterlineStart, targetLane.CenterlineCount,
                clampedDist, targetLane.EntryPosition, targetLane.EntryForward,
                out float3 evalBasePos, out float3 evalBaseFwd);

            float3 oldFwd = math.normalizesafe(snap.Kinematics.Forward, evalBaseFwd);
            float3 oldRight = new float3(oldFwd.z, 0f, -oldFwd.x);
            float3 expectedFromSmooth = evalBasePos + oldRight * snap.Kinematics.LateralOffset;

            if (math.abs(targetLane.Length - snap.OldLaneLength) <= IdenticalGeometryToleranceMeters &&
                math.distance(expectedFromSmooth, snap.Kinematics.Position) <= 0.05f)
            {
                laneKin.DistanceAlongLane = clampedDist;
                laneKin.Position = snap.Kinematics.Position;
                laneKin.Forward = oldFwd;
                return true;
            }

            // Lane length trimmed/extended at boundary setback: exact continuous segment projection (0 discretization error!)
            ProjectOntoPolylineAnalytic(
                newGraph.LaneCenterlinePoints,
                newGraph.LaneCenterlineCumDist,
                targetLane.CenterlineStart,
                targetLane.CenterlineCount,
                0f,
                targetLane.Length,
                snap.Kinematics.Position,
                oldFwd,
                snap.Kinematics.LateralOffset,
                targetLane.EntryPosition,
                targetLane.EntryForward,
                out float bestDist,
                out float3 bestPos,
                out float3 bestFwd,
                out float bestErrSq);

            if (bestErrSq > MaxAllowedReprojectionJumpMeters * MaxAllowedReprojectionJumpMeters)
            {
                error = $"On-lane TripId {snap.Behavior.TripId} lane reprojection jumped {math.sqrt(bestErrSq):F3}m.";
                return false;
            }

            laneKin.DistanceAlongLane = math.clamp(bestDist, 0f, targetLane.Length);
            laneKin.Position = bestPos;
            laneKin.Forward = bestFwd;
            return true;
        }

        private static void ProjectOntoPolylineAnalytic(
            Unity.Collections.NativeArray<float3> points,
            Unity.Collections.NativeArray<float> cumDist,
            int start,
            int count,
            float minDist,
            float maxDist,
            float3 worldTargetPos,
            float3 prevSmoothFwd,
            float lateralOffset,
            float3 fallbackPos,
            float3 fallbackFwd,
            out float bestAlongDist,
            out float3 bestWorldPos,
            out float3 bestForward,
            out float bestErrSq)
        {
            bestAlongDist = minDist;
            bestForward = prevSmoothFwd;
            float3 initRight = new float3(prevSmoothFwd.z, 0f, -prevSmoothFwd.x);
            bestWorldPos = fallbackPos + initRight * lateralOffset;
            bestErrSq = float.MaxValue;

            if (count <= 1)
            {
                float3 p = count == 1 ? points[start] : fallbackPos;
                float3 f = math.normalizesafe(fallbackFwd, prevSmoothFwd);
                float3 r = new float3(f.z, 0f, -f.x);
                bestWorldPos = p + r * lateralOffset;
                bestForward = f;
                bestErrSq = math.distancesq(bestWorldPos, worldTargetPos);
                return;
            }

            // Pass 0 enforces forward heading alignment; if tight curve segments or a short
            // 2-point turn chord fail the heading filter, Pass 1 falls back to nearest analytic
            // point within [minDist, maxDist] (distance jump threshold is still strictly enforced).
            for (int pass = 0; pass < 2; pass++)
            {
                bool enforceHeadingFilter = pass == 0;
                for (int i = 0; i < count - 1; i++)
                {
                    float d0 = cumDist[start + i];
                    float d1 = cumDist[start + i + 1];
                    if (d1 < minDist || d0 > maxDist) continue;

                    float3 p0 = points[start + i];
                    float3 p1 = points[start + i + 1];
                    float3 segVec = p1 - p0;
                    float segLenSq = math.lengthsq(segVec);
                    if (segLenSq < 1e-8f) continue;

                    float3 segFwd = segVec * math.rsqrt(segLenSq);
                    float headingDot = math.dot(prevSmoothFwd.xz, segFwd.xz);
                    if (enforceHeadingFilter && headingDot < MinForwardHeadingDot) continue;

                    // Preserve smooth vehicle heading when nearly collinear with segment so lateral offset doesn't twitch
                    float3 useFwd = headingDot >= 0.96f ? prevSmoothFwd : segFwd;
                    float3 right = new float3(useFwd.z, 0f, -useFwd.x);
                    float3 shiftedP0 = p0 + right * lateralOffset;

                    float t = math.dot(worldTargetPos - shiftedP0, segVec) / segLenSq;
                    float segLen = d1 - d0;
                    if (segLen > 1e-5f)
                    {
                        float tMin = math.clamp((minDist - d0) / segLen, 0f, 1f);
                        float tMax = math.clamp((maxDist - d0) / segLen, 0f, 1f);
                        t = math.clamp(t, tMin, tMax);
                    }
                    else
                    {
                        t = 0f;
                    }

                    float3 candPos = shiftedP0 + segVec * t;
                    float errSq = math.distancesq(candPos, worldTargetPos);
                    if (errSq < bestErrSq)
                    {
                        bestErrSq = errSq;
                        bestAlongDist = d0 + t * segLen;
                        bestWorldPos = candPos;
                        bestForward = useFwd;
                    }
                }

                if (bestErrSq < float.MaxValue) break;
            }
        }

        private static int ResolveDestinationLane(
            in VehicleEpochSnapshot snap,
            TrafficGraphData newGraph,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            in TrafficConfig config,
            TrafficFleetSpawner spawner,
            ref Unity.Mathematics.Random candidateRng,
            int anchorLaneIdx)
        {
            if (snap.HasDestKey && newLaneMap.TryGetValue(snap.DestKey, out int mappedDest))
            {
                return mappedDest;
            }

            if (newGraph.DrivableLanes.Length > 0)
            {
                return spawner.PickDestinationLane(newGraph, in config, ref candidateRng, anchorLaneIdx, snap.Type);
            }

            return anchorLaneIdx;
        }

        private static bool WriteTraversalRoute(
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            int slot,
            int newFromIdx,
            int newToIdx,
            int goalLaneIdx,
            CanonicalLaneKey[] oldRemainingKeys)
        {
            int routeBase = slot * TrafficSimulationState.MaxRouteLength;
            newState.RouteLaneBuffer[routeBase + 0] = newFromIdx;
            newState.RouteLaneBuffer[routeBase + 1] = newToIdx;
            int len = 2;

            // Append any valid connected suffix after ToLaneKey from the old route
            if (oldRemainingKeys != null && oldRemainingKeys.Length >= 2)
            {
                int startIdxInOld = -1;
                for (int i = 0; i < oldRemainingKeys.Length; i++)
                {
                    if (newLaneMap.TryGetValue(oldRemainingKeys[i], out int mapped) && mapped == newToIdx)
                    {
                        startIdxInOld = i;
                        break;
                    }
                }

                if (startIdxInOld >= 0)
                {
                    int prevIdx = newToIdx;
                    for (int i = startIdxInOld + 1; i < oldRemainingKeys.Length && len < TrafficSimulationState.MaxRouteLength; i++)
                    {
                        if (!newLaneMap.TryGetValue(oldRemainingKeys[i], out int nextIdx)) break;
                        if (TrafficGraphQueries.FindTransitionIndex(newGraph.Lanes, newGraph.Transitions, prevIdx, nextIdx) < 0)
                            break;
                        newState.RouteLaneBuffer[routeBase + len] = nextIdx;
                        len++;
                        prevIdx = nextIdx;
                    }
                }
            }

            int lastLane = newState.RouteLaneBuffer[routeBase + len - 1];
            newState.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = goalLaneIdx
            };

            return lastLane == goalLaneIdx;
        }

        private static bool WriteOnLaneRoute(
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            int slot,
            int newLaneIdx,
            int goalLaneIdx,
            CanonicalLaneKey[] oldRemainingKeys)
        {
            int routeBase = slot * TrafficSimulationState.MaxRouteLength;
            newState.RouteLaneBuffer[routeBase + 0] = newLaneIdx;
            int len = 1;

            if (oldRemainingKeys != null && oldRemainingKeys.Length >= 2)
            {
                int prevIdx = newLaneIdx;
                int startOffset = (newLaneMap.TryGetValue(oldRemainingKeys[0], out int firstMapped) && firstMapped == newLaneIdx) ? 1 : 0;
                for (int i = startOffset; i < oldRemainingKeys.Length && len < TrafficSimulationState.MaxRouteLength; i++)
                {
                    if (!newLaneMap.TryGetValue(oldRemainingKeys[i], out int nextIdx)) break;
                    if (nextIdx == prevIdx) continue;
                    if (TrafficGraphQueries.FindTransitionIndex(newGraph.Lanes, newGraph.Transitions, prevIdx, nextIdx) < 0)
                        break;
                    newState.RouteLaneBuffer[routeBase + len] = nextIdx;
                    len++;
                    prevIdx = nextIdx;
                }
            }

            int lastLane = newState.RouteLaneBuffer[routeBase + len - 1];
            newState.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = goalLaneIdx
            };

            return lastLane == goalLaneIdx;
        }

        private static void CommitSlot(
            TrafficSimulationState newState,
            int slot,
            VehicleType vType,
            in VehicleSpec spec,
            in VehicleKinematics kin,
            in VehicleBehaviorState beh,
            in VehicleControlOverride controlOverride,
            float decisionCooldown)
        {
            newState.Active[slot] = 1;
            newState.Types[slot] = vType;
            newState.Kinematics[slot] = kin;
            newState.Behavior[slot] = beh;
            newState.ControlOverrides[slot] = controlOverride;
            newState.DecisionCooldowns[slot] = decisionCooldown;

            // Update GPU instancing matrix & tint immediately so swap frame has zero visual snap
            VehicleKinematicsIntegrator.ComputeRenderInstance(
                in kin, in beh, in spec,
                out float4x4 instMatrix, out float4 instColor);
            newState.InstanceMatrices[slot] = instMatrix;
            newState.InstanceColors[slot] = instColor;
            newState.InstanceVisible[slot] = 1;
        }
    }
}
