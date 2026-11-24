using System;
using System.Collections.Generic;
using Project.Runtime.MapData;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Clean-room compiler converting canonical RoadNetworkData into an unmanaged,
    /// Burst-ready TrafficGraphData with precomputed lane routing, Bezier junction curves,
    /// 2D conflict masks, adjacent lane links, and heading-clustered signal approach groups.
    /// </summary>
    public static class TrafficGraphBuilder
    {
        private const int DefaultCurveSamples = 7;

        public static TrafficGraphData Build(RoadNetworkData roadNetwork, Allocator allocator = Allocator.Persistent)
        {
            if (roadNetwork == null)
            {
                throw new ArgumentNullException(nameof(roadNetwork), "Cannot build TrafficGraphData from null RoadNetworkData.");
            }

            roadNetwork.BuildIndexes();

            int laneCount = roadNetwork.Lanes.Count;
            int segCount = roadNetwork.Segments.Count;
            int juncCount = roadNetwork.Junctions.Count;

            // 1. Build fast ID -> contiguous index maps
            var laneIdToIndex = new Dictionary<string, int>(laneCount);
            for (int i = 0; i < laneCount; i++)
            {
                var lane = roadNetwork.Lanes[i];
                if (lane != null && !string.IsNullOrEmpty(lane.LaneId))
                {
                    laneIdToIndex[lane.LaneId] = i;
                }
            }

            var segmentIdToIndex = new Dictionary<long, int>(segCount);
            for (int i = 0; i < segCount; i++)
            {
                var seg = roadNetwork.Segments[i];
                if (seg != null)
                {
                    segmentIdToIndex[seg.SegmentId] = i;
                }
            }

            var laneToDownstreamJunc = new Dictionary<int, int>(laneCount);
            var laneToUpstreamJunc = new Dictionary<int, int>(laneCount);
            var juncTurnLookup = new Dictionary<(int fromLane, int toLane), LaneTurnConnection>();

            for (int j = 0; j < juncCount; j++)
            {
                var junc = roadNetwork.Junctions[j];
                if (junc == null) continue;

                if (junc.IncomingLaneIds != null)
                {
                    foreach (var lId in junc.IncomingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            laneToDownstreamJunc[lIdx] = j;
                        }
                    }
                }

                if (junc.OutgoingLaneIds != null)
                {
                    foreach (var lId in junc.OutgoingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            laneToUpstreamJunc[lIdx] = j;
                        }
                    }
                }

                if (junc.TurnConnections != null)
                {
                    foreach (var conn in junc.TurnConnections)
                    {
                        if (conn == null) continue;
                        if (laneIdToIndex.TryGetValue(conn.FromLaneId, out int fIdx) &&
                            laneIdToIndex.TryGetValue(conn.ToLaneId, out int tIdx))
                        {
                            juncTurnLookup[(fIdx, tIdx)] = conn;
                        }
                    }
                }
            }

            // 2. Group lanes by (ParentSegmentId, TravelDirection) to compute AdjacentLeft / AdjacentRight
            var adjLeft = new int[laneCount];
            var adjRight = new int[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                adjLeft[i] = -1;
                adjRight[i] = -1;
            }

            var segDirGroups = new Dictionary<(long segId, int dir), List<int>>();
            for (int i = 0; i < laneCount; i++)
            {
                var l = roadNetwork.Lanes[i];
                if (l == null) continue;
                var key = (l.ParentSegmentId, l.TravelDirection >= 0 ? 1 : -1);
                if (!segDirGroups.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    segDirGroups[key] = list;
                }
                list.Add(i);
            }

            foreach (var kv in segDirGroups)
            {
                var group = kv.Value;
                if (group.Count <= 1) continue;

                // Sort lanes geometrically from left to right relative to travel forward direction
                var refLane = roadNetwork.Lanes[group[0]];
                float3 fwd = NormalizeXZ((float3)refLane.EntryForward);
                float3 rightAxis = new float3(fwd.z, 0f, -fwd.x); // Unity left-handed Y-up: cross(up, fwd) = (fwd.z, 0, -fwd.x)
                float3 origin = (float3)refLane.EntryPosition;

                group.Sort((a, b) =>
                {
                    float projA = math.dot((float3)roadNetwork.Lanes[a].EntryPosition - origin, rightAxis);
                    float projB = math.dot((float3)roadNetwork.Lanes[b].EntryPosition - origin, rightAxis);
                    int cmp = projA.CompareTo(projB);
                    return cmp != 0 ? cmp : roadNetwork.Lanes[a].RelativeLaneIndex.CompareTo(roadNetwork.Lanes[b].RelativeLaneIndex);
                });

                for (int k = 0; k < group.Count; k++)
                {
                    int cur = group[k];
                    if (k > 0) adjLeft[cur] = group[k - 1];
                    if (k + 1 < group.Count) adjRight[cur] = group[k + 1];
                }
            }

            // 3. Cluster incoming lanes at each junction into opposing ApproachGroups (0..3)
            var laneApproachGroup = new byte[laneCount];
            var junctionPhaseCount = new int[juncCount];
            var junctionIncomingList = new List<int>[juncCount];

            for (int j = 0; j < juncCount; j++)
            {
                var junc = roadNetwork.Junctions[j];
                var inc = new List<int>();
                junctionIncomingList[j] = inc;

                if (junc?.IncomingLaneIds != null)
                {
                    foreach (var lId in junc.IncomingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            inc.Add(lIdx);
                        }
                    }
                }

                if (inc.Count == 0)
                {
                    junctionPhaseCount[j] = 1;
                    continue;
                }

                // Group opposing approaches (heading mod PI within ~38 degrees) into the same phase group
                var axisAngles = new List<float>(4);
                for (int k = 0; k < inc.Count; k++)
                {
                    int lIdx = inc[k];
                    float3 dir = NormalizeXZ((float3)roadNetwork.Lanes[lIdx].ExitForward);
                    float angle = math.atan2(dir.z, dir.x); // [-PI, PI]
                    // Fold opposite directions onto the same axis [0, PI)
                    float axisAngle = angle < 0f ? angle + math.PI : angle;
                    if (axisAngle >= math.PI) axisAngle -= math.PI;

                    int matchedGroup = -1;
                    float bestDiff = math.radians(38f);
                    for (int g = 0; g < axisAngles.Count; g++)
                    {
                        float diff = AngularDiffModPi(axisAngle, axisAngles[g]);
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            matchedGroup = g;
                        }
                    }

                    if (matchedGroup < 0)
                    {
                        if (axisAngles.Count < 4)
                        {
                            matchedGroup = axisAngles.Count;
                            axisAngles.Add(axisAngle);
                        }
                        else
                        {
                            // Assign to closest existing group
                            float minD = float.MaxValue;
                            for (int g = 0; g < axisAngles.Count; g++)
                            {
                                float diff = AngularDiffModPi(axisAngle, axisAngles[g]);
                                if (diff < minD)
                                {
                                    minD = diff;
                                    matchedGroup = g;
                                }
                            }
                        }
                    }

                    laneApproachGroup[lIdx] = (byte)math.clamp(matchedGroup, 0, 3);
                }

                junctionPhaseCount[j] = math.max(1, axisAngles.Count);
            }

            // 4. Build flattened Lane Centerlines & Legal Transitions + Bezier Curves
            var allCenterlinePts = new List<float3>(laneCount * 6);
            var allCenterlineCum = new List<float>(laneCount * 6);
            var allTransitions = new List<LaneTransition>(laneCount * 2);
            var allCurvePts = new List<float3>(laneCount * 14);
            var allCurveCum = new List<float>(laneCount * 14);

            var laneTransStart = new int[laneCount];
            var laneTransCount = new int[laneCount];
            var laneCenterStart = new int[laneCount];
            var laneCenterCount = new int[laneCount];
            var laneActualLength = new float[laneCount];

            var juncTransLists = new List<int>[juncCount];
            for (int j = 0; j < juncCount; j++)
            {
                juncTransLists[j] = new List<int>();
            }

            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = roadNetwork.Lanes[i];
                laneCenterStart[i] = allCenterlinePts.Count;

                if (srcLane.Centerline != null && srcLane.Centerline.Length >= 2)
                {
                    float cum = 0f;
                    float3 prev = (float3)srcLane.Centerline[0];
                    allCenterlinePts.Add(prev);
                    allCenterlineCum.Add(0f);
                    for (int p = 1; p < srcLane.Centerline.Length; p++)
                    {
                        float3 cur = (float3)srcLane.Centerline[p];
                        cum += math.distance(prev, cur);
                        allCenterlinePts.Add(cur);
                        allCenterlineCum.Add(cum);
                        prev = cur;
                    }
                    laneCenterCount[i] = srcLane.Centerline.Length;
                    laneActualLength[i] = math.max(0.1f, cum);
                }
                else
                {
                    float3 p0 = (float3)srcLane.EntryPosition;
                    float3 p1 = (float3)srcLane.ExitPosition;
                    float d = math.max(0.1f, math.distance(p0, p1));
                    allCenterlinePts.Add(p0);
                    allCenterlineCum.Add(0f);
                    allCenterlinePts.Add(p1);
                    allCenterlineCum.Add(d);
                    laneCenterCount[i] = 2;
                    laneActualLength[i] = d;
                }

                // Legal transitions out of lane i
                laneTransStart[i] = allTransitions.Count;
                int downstreamJunc = laneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1;
                ulong viaNodeId = (downstreamJunc >= 0 && downstreamJunc < juncCount)
                    ? roadNetwork.Junctions[downstreamJunc].OsmNodeId
                    : 0UL;

                roadNetwork.TryGetSegment(srcLane.ParentSegmentId, out var srcSeg);

                if (srcLane.SuccessorLaneIds != null)
                {
                    // Collect all legal successor candidates first so we can prune accidental 180-deg U-turns
                    // whenever any non-U-turn continuation exists (prevents hairpin heading snaps).
                    var legalCandidates = new List<(int targetIdx, CanonicalLane dstLane, CanonicalRoadSegment dstSeg, LaneTurnConnection conn, TurnKind turnKind, bool isSameSegUturn)>();
                    var addedTargets = new HashSet<int>();
                    bool hasNonUturn = false;

                    foreach (var succId in srcLane.SuccessorLaneIds)
                    {
                        if (string.IsNullOrEmpty(succId) || !laneIdToIndex.TryGetValue(succId, out int targetIdx))
                            continue;
                        if (targetIdx == i || !addedTargets.Add(targetIdx))
                            continue;

                        var dstLane = roadNetwork.Lanes[targetIdx];
                        roadNetwork.TryGetSegment(dstLane.ParentSegmentId, out var dstSeg);

                        // Enforce grade separation
                        if (srcSeg != null && dstSeg != null && srcSeg.Layer != dstSeg.Layer)
                            continue;

                        // Enforce OSM turn restrictions (both via-node specific and way-pair fallback)
                        if (IsTransitionBanned(srcLane.OsmWayId, viaNodeId, dstLane.OsmWayId, roadNetwork.Restrictions))
                            continue;

                        juncTurnLookup.TryGetValue((i, targetIdx), out var conn);
                        TurnKind turnKind = ClassifyTurn(srcLane, dstLane, conn);

                        float headingDot = math.dot(NormalizeXZ((float3)srcLane.ExitForward), NormalizeXZ((float3)dstLane.EntryForward));
                        bool isSameSegUturn = (srcLane.ParentSegmentId == dstLane.ParentSegmentId) ||
                                              (turnKind == TurnKind.UTurn) ||
                                              (headingDot < -0.82f);

                        if (!isSameSegUturn) hasNonUturn = true;
                        legalCandidates.Add((targetIdx, dstLane, dstSeg, conn, turnKind, isSameSegUturn));
                    }

                    for (int c = 0; c < legalCandidates.Count; c++)
                    {
                        var cand = legalCandidates[c];
                        // Prune U-turns / 180-deg hairpins whenever normal turns/continuations exist
                        if (cand.isSameSegUturn && hasNonUturn)
                            continue;
                        // Even at dead-ends, skip near-zero-width 180-deg self-reversals on the exact same segment
                        if (cand.isSameSegUturn && srcLane.ParentSegmentId == cand.dstLane.ParentSegmentId)
                            continue;

                        int curveStart = allCurvePts.Count;
                        float curveLen = AppendTransitionCurve(srcLane, cand.dstLane, cand.conn, allCurvePts, allCurveCum);
                        int curveCount = allCurvePts.Count - curveStart;

                        byte priorityRank = ComputePriorityRank(srcSeg, downstreamJunc >= 0 ? roadNetwork.Junctions[downstreamJunc] : null, cand.turnKind);

                        int transIdx = allTransitions.Count;
                        int localIdx = -1;
                        if (downstreamJunc >= 0 && downstreamJunc < juncCount)
                        {
                            localIdx = juncTransLists[downstreamJunc].Count;
                            juncTransLists[downstreamJunc].Add(transIdx);
                        }

                        allTransitions.Add(new LaneTransition
                        {
                            TransitionIndex = transIdx,
                            FromLaneIndex = i,
                            ToLaneIndex = cand.targetIdx,
                            JunctionIndex = downstreamJunc,
                            LocalJunctionTransitionIndex = localIdx,
                            TurnType = (byte)cand.turnKind,
                            ApproachGroup = laneApproachGroup[i],
                            PriorityRank = priorityRank,
                            CurvePointStart = curveStart,
                            CurvePointCount = curveCount,
                            CurveLength = curveLen,
                            ConflictMask = 0UL
                        });
                    }
                }

                laneTransCount[i] = allTransitions.Count - laneTransStart[i];
            }

            // 5. Precompute 2D ConflictMask between transitions within each junction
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
                                         CurvesIntersectXZ(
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

            // 6. Populate unmanaged TrafficGraphData arrays
            var graph = new TrafficGraphData
            {
                OriginLatitude = roadNetwork.Metadata != null ? roadNetwork.Metadata.OriginLatitude : 0.0,
                OriginLongitude = roadNetwork.Metadata != null ? roadNetwork.Metadata.OriginLongitude : 0.0,
                OriginElevation = roadNetwork.Metadata != null ? roadNetwork.Metadata.OriginElevation : 0.0,
                ScaleCorrection = roadNetwork.Metadata != null ? roadNetwork.Metadata.ScaleCorrection : 1.0f,
                BoundsMin = roadNetwork.Metadata != null ? (float3)roadNetwork.Metadata.BoundingBoxLocal.min : float3.zero,
                BoundsMax = roadNetwork.Metadata != null ? (float3)roadNetwork.Metadata.BoundingBoxLocal.max : float3.zero,
                SegmentCount = segCount,
                Lanes = new NativeArray<LaneData>(laneCount, allocator),
                LaneCenterlinePoints = new NativeArray<float3>(allCenterlinePts.Count, allocator),
                LaneCenterlineCumDist = new NativeArray<float>(allCenterlineCum.Count, allocator),
                Transitions = new NativeArray<LaneTransition>(allTransitions.Count, allocator),
                TransitionCurvePoints = new NativeArray<float3>(allCurvePts.Count, allocator),
                TransitionCurveCumDist = new NativeArray<float>(allCurveCum.Count, allocator),
                Junctions = new NativeArray<JunctionData>(juncCount, allocator)
            };

            for (int i = 0; i < allCenterlinePts.Count; i++)
            {
                graph.LaneCenterlinePoints[i] = allCenterlinePts[i];
                graph.LaneCenterlineCumDist[i] = allCenterlineCum[i];
            }

            for (int i = 0; i < allTransitions.Count; i++)
            {
                graph.Transitions[i] = allTransitions[i];
            }

            for (int i = 0; i < allCurvePts.Count; i++)
            {
                graph.TransitionCurvePoints[i] = allCurvePts[i];
                graph.TransitionCurveCumDist[i] = allCurveCum[i];
            }

            // Flatten junction incoming lanes and transition lists
            var flatJuncInc = new List<int>();
            var flatJuncTrans = new List<int>();
            int signaledCount = 0;

            for (int j = 0; j < juncCount; j++)
            {
                var srcJunc = roadNetwork.Junctions[j];
                int incStart = flatJuncInc.Count;
                flatJuncInc.AddRange(junctionIncomingList[j]);

                int trStart = flatJuncTrans.Count;
                flatJuncTrans.AddRange(juncTransLists[j]);

                int signalIndex = -1;
                if (srcJunc.ControlType == TrafficControlType.TrafficSignal && junctionIncomingList[j].Count > 0)
                {
                    signalIndex = signaledCount++;
                }

                // Find closest same-layer nearby junction within 16m (for complex multi-node intersections)
                int nearbyJunc = -1;
                float bestNearbySq = 16f * 16f;
                float3 jPos = (float3)srcJunc.Position;
                for (int o = 0; o < juncCount; o++)
                {
                    if (o == j) continue;
                    var otherJ = roadNetwork.Junctions[o];
                    if (otherJ == null || otherJ.Layer != srcJunc.Layer) continue;
                    float dSq = math.distancesq(jPos.xz, ((float3)otherJ.Position).xz);
                    if (dSq < bestNearbySq)
                    {
                        bestNearbySq = dSq;
                        nearbyJunc = o;
                    }
                }

                graph.Junctions[j] = new JunctionData
                {
                    JunctionIndex = j,
                    JunctionId = srcJunc.JunctionId,
                    OsmNodeId = srcJunc.OsmNodeId,
                    Position = jPos,
                    Layer = srcJunc.Layer,
                    ControlType = (byte)srcJunc.ControlType,
                    SignalCycleTime = srcJunc.SignalCycleTime > 0f ? srcJunc.SignalCycleTime : 60f,
                    SignalIndex = signalIndex,
                    PhaseCount = junctionPhaseCount[j],
                    TransitionStart = trStart,
                    TransitionCount = juncTransLists[j].Count,
                    IncomingLaneStart = incStart,
                    IncomingLaneCount = junctionIncomingList[j].Count,
                    NearbyJunctionIndex = nearbyJunc
                };
            }

            graph.SignaledJunctionCount = signaledCount;
            graph.JunctionIncomingLanes = new NativeArray<int>(flatJuncInc.Count, allocator);
            for (int i = 0; i < flatJuncInc.Count; i++) graph.JunctionIncomingLanes[i] = flatJuncInc[i];

            graph.JunctionTransitionIndices = new NativeArray<int>(flatJuncTrans.Count, allocator);
            for (int i = 0; i < flatJuncTrans.Count; i++) graph.JunctionTransitionIndices[i] = flatJuncTrans[i];

            // Build LaneData + Boundary / Drivable / CoreDrivable sets
            var boundaryEntries = new List<int>();
            var boundaryExits = new List<int>();
            var drivable = new List<int>(laneCount);
            var coreDrivable = new List<int>(laneCount);
            float maxNetSpeed = 10f;
            float reqRadius = roadNetwork.Metadata != null ? roadNetwork.Metadata.RadiusMeters : 0f;
            float coreLimitSq = reqRadius > 1f ? (reqRadius * 1.12f) * (reqRadius * 1.12f) : float.MaxValue;

            // Count incoming transitions per lane to detect boundary entries accurately
            var incomingTransitionCount = new int[laneCount];
            for (int i = 0; i < allTransitions.Count; i++)
            {
                int dst = allTransitions[i].ToLaneIndex;
                if (dst >= 0 && dst < laneCount) incomingTransitionCount[dst]++;
            }

            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = roadNetwork.Lanes[i];
                roadNetwork.TryGetSegment(srcLane.ParentSegmentId, out var srcSeg);
                int segIdx = segmentIdToIndex.TryGetValue(srcLane.ParentSegmentId, out int si) ? si : -1;

                bool isBoundaryEntry = incomingTransitionCount[i] == 0 && laneTransCount[i] > 0;
                bool isBoundaryExit = laneTransCount[i] == 0 && incomingTransitionCount[i] > 0;

                float3 midPt = ((float3)srcLane.EntryPosition + (float3)srcLane.ExitPosition) * 0.5f;
                bool inCoreArea = (midPt.x * midPt.x + midPt.z * midPt.z) <= coreLimitSq;
                bool isMinorService = srcSeg != null && (srcSeg.RoadClass == RoadClass.LivingStreet || srcSeg.RoadClass == RoadClass.Service);

                LaneFlags flags = LaneFlags.None;
                if (isBoundaryEntry) flags |= LaneFlags.BoundaryEntry;
                if (isBoundaryExit) flags |= LaneFlags.BoundaryExit;
                if (inCoreArea) flags |= LaneFlags.CoreArea;
                if (isMinorService) flags |= LaneFlags.MinorService;
                if (srcSeg != null)
                {
                    if (srcSeg.IsRoundabout) flags |= LaneFlags.Roundabout;
                    if (srcSeg.IsBridge) flags |= LaneFlags.Bridge;
                    if (srcSeg.IsTunnel) flags |= LaneFlags.Tunnel;
                }

                float speedLimit = srcLane.SpeedLimitMps > 1.0f ? srcLane.SpeedLimitMps : 11.1f;
                if (speedLimit > maxNetSpeed) maxNetSpeed = speedLimit;

                // Clamp OSM lane widths to realistic urban range [2.2m .. 4.5m]
                VehicleTypeMask allowed = VehicleTypeMask.All;
                float width = srcLane.Width > 0.5f ? math.clamp(srcLane.Width, 2.2f, 4.5f) : 3.2f;
                if (width < 2.4f || isMinorService)
                {
                    allowed = VehicleTypeMask.Motorbike | VehicleTypeMask.Car;
                }

                graph.Lanes[i] = new LaneData
                {
                    LaneIndex = i,
                    SegmentIndex = segIdx,
                    ParentSegmentId = srcLane.ParentSegmentId,
                    OsmWayId = srcLane.OsmWayId,
                    RelativeLaneIndex = srcLane.RelativeLaneIndex,
                    TravelDirection = srcLane.TravelDirection >= 0 ? 1 : -1,
                    Width = width,
                    Length = laneActualLength[i],
                    SpeedLimitMps = speedLimit,
                    TurnMask = (uint)srcLane.TurnMask,
                    EntryPosition = (float3)srcLane.EntryPosition,
                    ExitPosition = (float3)srcLane.ExitPosition,
                    EntryForward = NormalizeXZ((float3)srcLane.EntryForward),
                    ExitForward = NormalizeXZ((float3)srcLane.ExitForward),
                    DownstreamJunctionIndex = laneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1,
                    UpstreamJunctionIndex = laneToUpstreamJunc.TryGetValue(i, out int uj) ? uj : -1,
                    AdjacentLeftLaneIndex = adjLeft[i],
                    AdjacentRightLaneIndex = adjRight[i],
                    CenterlineStart = laneCenterStart[i],
                    CenterlineCount = laneCenterCount[i],
                    TransitionStart = laneTransStart[i],
                    TransitionCount = laneTransCount[i],
                    ApproachGroup = laneApproachGroup[i],
                    AllowedVehicleMask = (byte)allowed,
                    Flags = (byte)flags,
                    Layer = srcSeg != null ? srcSeg.Layer : (sbyte)0
                };

                if (laneActualLength[i] >= 3.0f)
                {
                    drivable.Add(i);
                    if (inCoreArea && laneTransCount[i] > 0 && !isMinorService)
                    {
                        coreDrivable.Add(i);
                    }
                    if (isBoundaryEntry && inCoreArea) boundaryEntries.Add(i);
                    if (isBoundaryExit && inCoreArea) boundaryExits.Add(i);
                }
            }

            // Fallback if network has only minor/stub lanes
            if (coreDrivable.Count == 0)
            {
                for (int i = 0; i < drivable.Count; i++)
                {
                    int lIdx = drivable[i];
                    if ((graph.Lanes[lIdx].Flags & (byte)LaneFlags.CoreArea) != 0)
                        coreDrivable.Add(lIdx);
                }
                if (coreDrivable.Count == 0) coreDrivable.AddRange(drivable);
            }

            graph.MaxNetworkSpeedMps = maxNetSpeed;
            graph.BoundaryEntryLanes = new NativeArray<int>(boundaryEntries.Count, allocator);
            for (int i = 0; i < boundaryEntries.Count; i++) graph.BoundaryEntryLanes[i] = boundaryEntries[i];

            graph.BoundaryExitLanes = new NativeArray<int>(boundaryExits.Count, allocator);
            for (int i = 0; i < boundaryExits.Count; i++) graph.BoundaryExitLanes[i] = boundaryExits[i];

            graph.DrivableLanes = new NativeArray<int>(drivable.Count, allocator);
            for (int i = 0; i < drivable.Count; i++) graph.DrivableLanes[i] = drivable[i];

            graph.CoreDrivableLanes = new NativeArray<int>(coreDrivable.Count, allocator);
            for (int i = 0; i < coreDrivable.Count; i++) graph.CoreDrivableLanes[i] = coreDrivable[i];

            return graph;
        }

        private static bool IsTransitionBanned(
            ulong fromWayId,
            ulong viaNodeId,
            ulong toWayId,
            List<TurnRestriction> restrictions)
        {
            if (restrictions == null || restrictions.Count == 0) return false;

            for (int i = 0; i < restrictions.Count; i++)
            {
                var r = restrictions[i];
                if (r == null || r.FromWayId != fromWayId) continue;

                // Match via node if both specified
                if (viaNodeId != 0UL && r.ViaNodeId != 0UL && r.ViaNodeId != viaNodeId)
                    continue;

                if (r.IsBanned)
                {
                    if (r.ToWayId == toWayId) return true;
                }
                else
                {
                    // only_* restriction bans every other target way at this junction
                    if (r.ToWayId != toWayId) return true;
                }
            }

            return false;
        }

        private static TurnKind ClassifyTurn(CanonicalLane src, CanonicalLane dst, LaneTurnConnection conn)
        {
            if (conn != null && conn.TurnType != TurnDirection.None)
            {
                if ((conn.TurnType & TurnDirection.UTurn) != 0) return TurnKind.UTurn;
                if ((conn.TurnType & (TurnDirection.Left | TurnDirection.SlightLeft | TurnDirection.SharpLeft)) != 0) return TurnKind.Left;
                if ((conn.TurnType & (TurnDirection.Right | TurnDirection.SlightRight | TurnDirection.SharpRight)) != 0) return TurnKind.Right;
                return TurnKind.Straight;
            }

            float3 f0 = NormalizeXZ((float3)src.ExitForward);
            float3 f1 = NormalizeXZ((float3)dst.EntryForward);
            float dot = math.clamp(math.dot(f0, f1), -1f, 1f);
            float crossY = f0.x * f1.z - f0.z * f1.x; // > 0 => turning left in Unity (X east, Z north)

            if (dot < -0.75f) return TurnKind.UTurn;
            if (dot > 0.78f) return TurnKind.Straight;
            return crossY > 0f ? TurnKind.Left : TurnKind.Right;
        }

        private static byte ComputePriorityRank(CanonicalRoadSegment srcSeg, CanonicalJunction junc, TurnKind turnKind)
        {
            if (srcSeg != null && srcSeg.IsRoundabout)
                return 3; // Circulating roundabout traffic has highest priority

            if (junc != null && (junc.ControlType == TrafficControlType.Yield || junc.ControlType == TrafficControlType.Stop))
                return 0;

            int classBonus = 0;
            if (srcSeg != null)
            {
                if (srcSeg.RoadClass == RoadClass.Motorway || srcSeg.RoadClass == RoadClass.Trunk || srcSeg.RoadClass == RoadClass.Primary)
                    classBonus = 1;
            }

            if (turnKind == TurnKind.Straight || turnKind == TurnKind.Right)
                return (byte)(2 + classBonus);

            return (byte)(1 + classBonus); // Left turn / U-turn yields to oncoming straight
        }

        private static float AppendTransitionCurve(
            CanonicalLane src,
            CanonicalLane dst,
            LaneTurnConnection conn,
            List<float3> outPts,
            List<float> outCum)
        {
            if (conn != null && conn.CurveGeometry != null && conn.CurveGeometry.Length >= 2 && IsCurveMonotonicAndSmooth(conn.CurveGeometry))
            {
                float cum = 0f;
                float3 prev = (float3)conn.CurveGeometry[0];
                outPts.Add(prev);
                outCum.Add(0f);
                for (int k = 1; k < conn.CurveGeometry.Length; k++)
                {
                    float3 cur = (float3)conn.CurveGeometry[k];
                    cum += math.distance(prev, cur);
                    outPts.Add(cur);
                    outCum.Add(cum);
                    prev = cur;
                }
                return math.max(0.05f, cum);
            }

            // Synthesize cusp-free cubic Bezier curve from src.ExitPosition to dst.EntryPosition
            float3 p0 = (float3)src.ExitPosition;
            float3 p3 = (float3)dst.EntryPosition;
            float chord = math.distance(p0, p3);
            if (chord < 0.35f)
            {
                outPts.Add(p0);
                outCum.Add(0f);
                outPts.Add(p3);
                outCum.Add(math.max(0.05f, chord));
                return math.max(0.05f, chord);
            }

            float3 f0 = NormalizeXZ((float3)src.ExitForward);
            float3 f1 = NormalizeXZ((float3)dst.EntryForward);
            float turnDot = math.dot(f0, f1);
            float handleScale = turnDot < 0f ? 0.22f : 0.34f;
            float handleLen = math.clamp(chord * handleScale, 0.25f, 7.0f);
            float3 p1 = p0 + f0 * handleLen;
            float3 p2 = p3 - f1 * handleLen;

            float totalLen = 0f;
            float3 prevPt = p0;
            outPts.Add(p0);
            outCum.Add(0f);

            for (int s = 1; s < DefaultCurveSamples; s++)
            {
                float t = s / (float)(DefaultCurveSamples - 1);
                float u = 1f - t;
                float3 pt = (u * u * u) * p0
                          + (3f * u * u * t) * p1
                          + (3f * u * t * t) * p2
                          + (t * t * t) * p3;
                totalLen += math.distance(prevPt, pt);
                outPts.Add(pt);
                outCum.Add(totalLen);
                prevPt = pt;
            }

            return math.max(0.05f, totalLen);
        }

        private static bool IsCurveMonotonicAndSmooth(Vector3[] pts)
        {
            if (pts == null || pts.Length < 2) return false;
            float3 prevDir = float3.zero;
            bool hasPrev = false;
            for (int i = 1; i < pts.Length; i++)
            {
                float3 d = (float3)pts[i] - (float3)pts[i - 1];
                d.y = 0f;
                float lenSq = math.lengthsq(d);
                if (lenSq < 1e-4f) continue;
                float3 dir = d * math.rsqrt(lenSq);
                if (hasPrev && math.dot(prevDir, dir) < 0.15f)
                {
                    return false; // Sharp reversal or self-loop cusp -> regenerate smooth curve
                }
                prevDir = dir;
                hasPrev = true;
            }
            return hasPrev;
        }

        private static bool CurvesIntersectXZ(
            List<float3> pts, int startA, int countA,
            List<float3> ptsB, int startB, int countB)
        {
            if (countA < 2 || countB < 2) return false;

            int segCountA = countA - 1;
            int segCountB = countB - 1;
            for (int i = 0; i < segCountA; i++)
            {
                float2 a1 = pts[startA + i].xz;
                float2 a2 = pts[startA + i + 1].xz;
                for (int j = 0; j < segCountB; j++)
                {
                    float2 b1 = ptsB[startB + j].xz;
                    float2 b2 = ptsB[startB + j + 1].xz;
                    if (SegmentsIntersect2D(a1, a2, b1, b2, out float t, out float u))
                    {
                        bool atCurveEndpointA = (i == 0 && t < 0.05f) || (i == segCountA - 1 && t > 0.95f);
                        bool atCurveEndpointB = (j == 0 && u < 0.05f) || (j == segCountB - 1 && u > 0.95f);
                        if (!(atCurveEndpointA && atCurveEndpointB))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool SegmentsIntersect2D(float2 a1, float2 a2, float2 b1, float2 b2, out float t, out float u)
        {
            t = 0f;
            u = 0f;
            float2 r = a2 - a1;
            float2 s = b2 - b1;
            float rxs = r.x * s.y - r.y * s.x;
            float2 diff = b1 - a1;
            float qpxr = diff.x * r.y - diff.y * r.x;

            if (math.abs(rxs) < 1e-5f)
            {
                return false;
            }

            t = (diff.x * s.y - diff.y * s.x) / rxs;
            u = qpxr / rxs;
            return t >= -1e-4f && t <= 1.0001f && u >= -1e-4f && u <= 1.0001f;
        }

        private static float AngularDiffModPi(float a, float b)
        {
            float diff = math.abs(a - b);
            return math.min(diff, math.PI - diff);
        }

        private static float3 NormalizeXZ(float3 v)
        {
            v.y = 0f;
            float lenSq = math.lengthsq(v);
            return lenSq > 1e-6f ? v * math.rsqrt(lenSq) : new float3(0f, 0f, 1f);
        }
    }
}
