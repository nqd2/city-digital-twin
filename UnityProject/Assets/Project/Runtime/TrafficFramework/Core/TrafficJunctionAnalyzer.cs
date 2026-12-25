using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Junction turn rules, priority ranking, cross-street trimming, and 2D conflict mask analysis
    /// used by TrafficGraphBuilder during graph compilation.
    /// </summary>
    internal static class TrafficJunctionAnalyzer
    {
        public static bool IsTransitionBanned(
            long fromSegmentId,
            ulong viaJunctionId,
            long toSegmentId,
            ulong fromWayId,
            ulong viaNodeId,
            ulong toWayId,
            List<TrafficTurnRestrictionDescriptor> restrictions)
        {
            if (restrictions == null || restrictions.Count == 0) return false;

            for (int i = 0; i < restrictions.Count; i++)
            {
                var r = restrictions[i];
                if (r == null) continue;

                if (!r.IsProhibitory && !r.IsMandatory) continue;
                bool isBanned = r.IsProhibitory;

                // Segment/Junction-based restriction matching (standalone maps)
                if (r.FromSegmentId != 0L && r.FromSegmentId == fromSegmentId)
                {
                    if (viaJunctionId != 0UL && r.ViaJunctionId != 0UL && r.ViaJunctionId != viaJunctionId)
                        continue;

                    if (isBanned)
                    {
                        if (r.ToSegmentId == toSegmentId) return true;
                    }
                    else
                    {
                        if (r.ToSegmentId != toSegmentId) return true;
                    }
                    continue;
                }

                // OSM way/node-based restriction matching (OSM map adapters)
                if (r.FromOsmWayId != 0UL && r.FromOsmWayId == fromWayId)
                {
                    if (viaNodeId != 0UL && r.ViaOsmNodeId != 0UL && r.ViaOsmNodeId != viaNodeId)
                        continue;

                    if (isBanned)
                    {
                        if (r.ToOsmWayId == toWayId) return true;
                    }
                    else
                    {
                        if (r.ToOsmWayId != toWayId) return true;
                    }
                }
            }

            return false;
        }

        public static TurnKind ClassifyTurn(TrafficLaneDescriptor src, TrafficLaneDescriptor dst, TrafficTurnConnectionDescriptor conn)
        {
            if (conn != null)
            {
                switch (conn.TurnDirection)
                {
                    case TrafficTurnDirection.UTurn:
                        return TurnKind.UTurn;
                    case TrafficTurnDirection.Left:
                    case TrafficTurnDirection.SlightLeft:
                        return TurnKind.Left;
                    case TrafficTurnDirection.Right:
                    case TrafficTurnDirection.SlightRight:
                        return TurnKind.Right;
                    case TrafficTurnDirection.Straight:
                        return TurnKind.Straight;
                }
            }

            float3 f0 = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveExitForward(src));
            float3 f1 = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(dst));
            float dot = math.clamp(math.dot(f0, f1), -1f, 1f);
            float crossY = f0.x * f1.z - f0.z * f1.x; // > 0 => turning left in Unity (X east, Z north)

            if (dot < -0.75f) return TurnKind.UTurn;
            if (dot > 0.78f) return TurnKind.Straight;
            return crossY > 0f ? TurnKind.Left : TurnKind.Right;
        }

        public static byte ComputePriorityRank(
            TrafficSegmentDescriptor srcSeg,
            bool isRoundabout,
            TrafficJunctionDescriptor junc,
            TurnKind turnKind)
        {
            if (isRoundabout)
                return 3; // Circulating roundabout traffic has highest priority

            if (junc != null && (junc.ControlKind == TrafficControlKind.Yield || junc.ControlKind == TrafficControlKind.Stop))
                return 0;

            int classBonus = 0;
            if (srcSeg != null)
            {
                if (srcSeg.RoadClass == TrafficRoadClass.Motorway ||
                    srcSeg.RoadClass == TrafficRoadClass.Trunk ||
                    srcSeg.RoadClass == TrafficRoadClass.Primary)
                {
                    classBonus = 1;
                }
            }

            if (turnKind == TurnKind.Straight || turnKind == TurnKind.Right)
                return (byte)(2 + classBonus);

            return (byte)(1 + classBonus); // Left turn / U-turn yields to oncoming straight
        }

        /// <summary>
        /// Computes the exact geometric setback (in meters) required to pull a lane endpoint clear of all
        /// non-parallel crossing/turning lanes at a junction so right/left turns never overshoot past the
        /// target lane entry (preventing 270-degree CCW loops on right-hand-traffic intersections).
        /// </summary>
        public static float ComputeJunctionSetback(
            int laneIdx,
            float3 laneEndpoint,
            float3 laneFwd,
            bool isTailTrim,
            int junctionIdx,
            TrafficMapDescriptor mapDescriptor,
            bool[] laneIsNonVehicular,
            List<int>[] junctionIncomingList,
            List<int>[] junctionOutgoingList)
        {
            const float cornerClearance = 2.50f;
            const float maxSetback = 16.0f;

            float maxNeeded = 0f;

            maxNeeded = math.max(maxNeeded, ScanCrossLaneSetback(
                laneIdx, laneEndpoint, laneFwd, isTailTrim,
                junctionIncomingList[junctionIdx], useExitPosAndFwd: true,
                mapDescriptor, laneIsNonVehicular, cornerClearance));

            maxNeeded = math.max(maxNeeded, ScanCrossLaneSetback(
                laneIdx, laneEndpoint, laneFwd, isTailTrim,
                junctionOutgoingList[junctionIdx], useExitPosAndFwd: false,
                mapDescriptor, laneIsNonVehicular, cornerClearance));

            return math.min(maxNeeded, maxSetback);
        }

        private static float ScanCrossLaneSetback(
            int laneIdx,
            float3 laneEndpoint,
            float3 laneFwd,
            bool isTailTrim,
            List<int> candidates,
            bool useExitPosAndFwd,
            TrafficMapDescriptor mapDescriptor,
            bool[] laneIsNonVehicular,
            float cornerClearance)
        {
            float maxNeeded = 0f;
            for (int k = 0; k < candidates.Count; k++)
            {
                int otherIdx = candidates[k];
                if (otherIdx == laneIdx || laneIsNonVehicular[otherIdx]) continue;

                var otherLane = mapDescriptor.Lanes[otherIdx];
                float3 otherFwd = TrafficGeometryMath.NormalizeXZ(useExitPosAndFwd
                    ? TrafficGeometryMath.ResolveExitForward(otherLane)
                    : TrafficGeometryMath.ResolveEntryForward(otherLane));

                // Skip parallel / straight-through / opposing lanes on the same road axis
                if (math.abs(math.dot(laneFwd, otherFwd)) >= 0.78f) continue;

                float3 otherPos = useExitPosAndFwd
                    ? TrafficGeometryMath.ResolveExitPosition(otherLane)
                    : TrafficGeometryMath.ResolveEntryPosition(otherLane);

                float3 delta = otherPos - laneEndpoint;
                delta.y = 0f;
                float signedAlong = math.dot(delta, laneFwd);

                // For tail trim (pulling exit backward along -laneFwd), a crossing lane behind the exit
                // has signedAlong < 0, requiring setback >= (-signedAlong) + halfWidth + clearance.
                // For head trim (pushing entry forward along +laneFwd), a crossing lane ahead of entry
                // has signedAlong > 0, requiring setback >= (+signedAlong) + halfWidth + clearance.
                float overlapAlong = isTailTrim ? -signedAlong : signedAlong;
                float otherLaneW = otherLane.Width > 0.5f ? math.clamp(otherLane.Width, 2.2f, 4.5f) : 3.2f;
                float needed = math.max(0f, overlapAlong) + otherLaneW * 0.25f + cornerClearance;
                if (needed > maxNeeded)
                {
                    maxNeeded = needed;
                }
            }
            return maxNeeded;
        }

        public static void PopulateConflictMasks(
            int juncCount,
            List<int>[] juncTransLists,
            List<LaneTransition> allTransitions,
            List<float3> allCurvePts)
        {
            for (int j = 0; j < juncCount; j++)
            {
                var transIndices = juncTransLists[j];
                int n = math.min(transIndices.Count, 64);
                for (int a = 0; a < n; a++)
                {
                    int idxA = transIndices[a];
                    var tA = allTransitions[idxA];

                    for (int b = a + 1; b < n; b++)
                    {
                        int idxB = transIndices[b];
                        var tB = allTransitions[idxB];

                        // Same incoming lane never conflicts with itself (vehicles are already ordered sequentially)
                        if (tA.FromLaneIndex == tB.FromLaneIndex)
                            continue;

                        bool conflicts = (tA.ToLaneIndex == tB.ToLaneIndex) ||
                                         TrafficGeometryMath.CurvesIntersectXZ(
                                             allCurvePts, tA.CurvePointStart, tA.CurvePointCount,
                                             allCurvePts, tB.CurvePointStart, tB.CurvePointCount);

                        if (conflicts)
                        {
                            tA.ConflictMask |= (1UL << b);
                            tB.ConflictMask |= (1UL << a);
                            allTransitions[idxB] = tB;
                        }
                    }

                    allTransitions[idxA] = tA;
                }
            }
        }
    }
}
