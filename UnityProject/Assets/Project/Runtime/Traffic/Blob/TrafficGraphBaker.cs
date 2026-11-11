// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficGraphBaker.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Authored for OSMTrafficSim ECS integration.
// Converts canonical RoadNetworkData into BlobAssetReference<TrafficGraphBlob>.
// ==============================================================================

using System;
using System.Collections.Generic;
using Project.Runtime.MapData;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Utility for baking canonical RoadNetworkData DTOs into high-performance,
    /// unmanaged BlobAssetReference<TrafficGraphBlob> instances for ECS simulation.
    /// </summary>
    public static class TrafficGraphBaker
    {
        /// <summary>
        /// Bakes canonical RoadNetworkData into an immutable unmanaged TrafficGraphBlob.
        /// </summary>
        /// <param name="roadNetwork">Canonical road network model.</param>
        /// <param name="allocator">Allocator for the blob asset (typically Allocator.Persistent).</param>
        /// <returns>BlobAssetReference to the baked traffic graph.</returns>
        public static BlobAssetReference<TrafficGraphBlob> Bake(RoadNetworkData roadNetwork, Allocator allocator = Allocator.Persistent)
        {
            if (roadNetwork == null)
            {
                throw new ArgumentNullException(nameof(roadNetwork), "Cannot bake null RoadNetworkData.");
            }

            roadNetwork.BuildIndexes();

            // 1. Build fast string/long ID to contiguous integer index maps
            var laneIdToIndex = new Dictionary<string, int>(roadNetwork.Lanes.Count);
            for (int i = 0; i < roadNetwork.Lanes.Count; i++)
            {
                var lane = roadNetwork.Lanes[i];
                if (lane != null && !string.IsNullOrEmpty(lane.LaneId))
                {
                    laneIdToIndex[lane.LaneId] = i;
                }
            }

            var segmentIdToIndex = new Dictionary<long, int>(roadNetwork.Segments.Count);
            for (int i = 0; i < roadNetwork.Segments.Count; i++)
            {
                var seg = roadNetwork.Segments[i];
                if (seg != null)
                {
                    segmentIdToIndex[seg.SegmentId] = i;
                }
            }

            var junctionIdToIndex = new Dictionary<ulong, int>(roadNetwork.Junctions.Count);
            var laneIdToDownstreamJunctionIndex = new Dictionary<string, int>();
            for (int i = 0; i < roadNetwork.Junctions.Count; i++)
            {
                var junc = roadNetwork.Junctions[i];
                if (junc != null)
                {
                    junctionIdToIndex[junc.JunctionId] = i;

                    if (junc.IncomingLaneIds != null)
                    {
                        foreach (var incLaneId in junc.IncomingLaneIds)
                        {
                            if (!string.IsNullOrEmpty(incLaneId))
                            {
                                laneIdToDownstreamJunctionIndex[incLaneId] = i;
                            }
                        }
                    }
                }
            }

            // Map segment to its child lane indices
            var segmentToLaneIndices = new Dictionary<long, List<int>>(roadNetwork.Segments.Count);
            for (int i = 0; i < roadNetwork.Lanes.Count; i++)
            {
                var lane = roadNetwork.Lanes[i];
                if (lane == null) continue;
                if (!segmentToLaneIndices.TryGetValue(lane.ParentSegmentId, out var laneList))
                {
                    laneList = new List<int>();
                    segmentToLaneIndices[lane.ParentSegmentId] = laneList;
                }
                laneList.Add(i);
            }

            // 2. Build BlobAsset using BlobBuilder
            using var builder = new BlobBuilder(Allocator.Temp);
            ref var root = ref builder.ConstructRoot<TrafficGraphBlob>();

            // Metadata
            root.OriginLatitude = roadNetwork.Metadata.OriginLatitude;
            root.OriginLongitude = roadNetwork.Metadata.OriginLongitude;
            root.OriginElevation = roadNetwork.Metadata.OriginElevation;
            root.ScaleCorrection = roadNetwork.Metadata.ScaleCorrection;
            root.BoundsMin = (float3)roadNetwork.Metadata.BoundingBoxLocal.min;
            root.BoundsMax = (float3)roadNetwork.Metadata.BoundingBoxLocal.max;

            // 3. Bake Segments
            int segCount = roadNetwork.Segments.Count;
            var blobSegments = builder.Allocate(ref root.Segments, segCount);
            for (int i = 0; i < segCount; i++)
            {
                var srcSeg = roadNetwork.Segments[i];
                blobSegments[i].SegmentId = srcSeg.SegmentId;
                blobSegments[i].OsmWayId = srcSeg.OsmWayId;
                blobSegments[i].SubSegmentIndex = srcSeg.SubSegmentIndex;
                blobSegments[i].RoadClass = (int)srcSeg.RoadClass;
                blobSegments[i].Oneway = (int)srcSeg.Oneway;
                blobSegments[i].ForwardLaneCount = srcSeg.ForwardLaneCount;
                blobSegments[i].BackwardLaneCount = srcSeg.BackwardLaneCount;
                blobSegments[i].TotalLaneCount = srcSeg.TotalLaneCount;
                blobSegments[i].TotalWidth = srcSeg.TotalWidth;
                blobSegments[i].SpeedLimitMps = srcSeg.SpeedLimitMps;
                blobSegments[i].Layer = srcSeg.Layer;
                blobSegments[i].IsBridge = srcSeg.IsBridge;
                blobSegments[i].IsTunnel = srcSeg.IsTunnel;
                blobSegments[i].IsRoundabout = srcSeg.IsRoundabout;

                // Polyline
                int polyCount = srcSeg.PolylineLocal != null ? srcSeg.PolylineLocal.Length : 0;
                var blobPoly = builder.Allocate(ref blobSegments[i].Polyline, polyCount);
                for (int p = 0; p < polyCount; p++)
                {
                    blobPoly[p] = (float3)srcSeg.PolylineLocal[p];
                }

                // Child lane indices
                if (segmentToLaneIndices.TryGetValue(srcSeg.SegmentId, out var childLanes))
                {
                    var blobLaneIndices = builder.Allocate(ref blobSegments[i].LaneIndices, childLanes.Count);
                    for (int l = 0; l < childLanes.Count; l++)
                    {
                        blobLaneIndices[l] = childLanes[l];
                    }
                }
                else
                {
                    builder.Allocate(ref blobSegments[i].LaneIndices, 0);
                }
            }

            // 4. Bake Lanes
            int laneCount = roadNetwork.Lanes.Count;
            var blobLanes = builder.Allocate(ref root.Lanes, laneCount);
            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = roadNetwork.Lanes[i];
                blobLanes[i].LaneIndex = i;
                blobLanes[i].ParentSegmentId = srcLane.ParentSegmentId;
                blobLanes[i].OsmWayId = srcLane.OsmWayId;
                blobLanes[i].RelativeLaneIndex = srcLane.RelativeLaneIndex;
                blobLanes[i].TravelDirection = srcLane.TravelDirection;
                blobLanes[i].Width = srcLane.Width;
                blobLanes[i].SpeedLimitMps = srcLane.SpeedLimitMps;
                blobLanes[i].TurnMask = (uint)srcLane.TurnMask;
                blobLanes[i].Length = srcLane.Length;
                blobLanes[i].EntryPosition = (float3)srcLane.EntryPosition;
                blobLanes[i].ExitPosition = (float3)srcLane.ExitPosition;
                blobLanes[i].EntryForward = (float3)srcLane.EntryForward;
                blobLanes[i].ExitForward = (float3)srcLane.ExitForward;

                blobLanes[i].DownstreamJunctionIndex = laneIdToDownstreamJunctionIndex.TryGetValue(srcLane.LaneId, out int jIdx)
                    ? jIdx
                    : -1;

                // Centerline
                int ptCount = srcLane.Centerline != null ? srcLane.Centerline.Length : 0;
                var blobCenterline = builder.Allocate(ref blobLanes[i].Centerline, ptCount);
                for (int c = 0; c < ptCount; c++)
                {
                    blobCenterline[c] = (float3)srcLane.Centerline[c];
                }

                // Filter legal successor lanes (enforcing TurnRestrictions and GradeSeparation)
                var validSuccessors = new List<int>();
                if (srcLane.SuccessorLaneIds != null)
                {
                    foreach (var succId in srcLane.SuccessorLaneIds)
                    {
                        if (laneIdToIndex.TryGetValue(succId, out int targetIdx))
                        {
                            var targetLane = roadNetwork.Lanes[targetIdx];

                            // Check grade separation
                            if (roadNetwork.TryGetSegment(srcLane.ParentSegmentId, out var mySeg) &&
                                roadNetwork.TryGetSegment(targetLane.ParentSegmentId, out var targetSeg))
                            {
                                if (mySeg.Layer != targetSeg.Layer)
                                {
                                    continue; // Grade separated (e.g. overpass vs ground)
                                }
                            }

                            // Check turn restrictions
                            if (IsTransitionBanned(srcLane.OsmWayId, targetLane.OsmWayId, roadNetwork.Restrictions))
                            {
                                continue;
                            }

                            validSuccessors.Add(targetIdx);
                        }
                    }
                }

                var blobSuccessors = builder.Allocate(ref blobLanes[i].SuccessorLaneIndices, validSuccessors.Count);
                for (int s = 0; s < validSuccessors.Count; s++)
                {
                    blobSuccessors[s] = validSuccessors[s];
                }

                // Predecessors
                var validPredecessors = new List<int>();
                if (srcLane.PredecessorLaneIds != null)
                {
                    foreach (var predId in srcLane.PredecessorLaneIds)
                    {
                        if (laneIdToIndex.TryGetValue(predId, out int predIdx))
                        {
                            validPredecessors.Add(predIdx);
                        }
                    }
                }

                var blobPredecessors = builder.Allocate(ref blobLanes[i].PredecessorLaneIndices, validPredecessors.Count);
                for (int p = 0; p < validPredecessors.Count; p++)
                {
                    blobPredecessors[p] = validPredecessors[p];
                }
            }

            // 5. Bake Nodes (Junctions)
            int juncCount = roadNetwork.Junctions.Count;
            var blobNodes = builder.Allocate(ref root.Nodes, juncCount);
            for (int i = 0; i < juncCount; i++)
            {
                var srcJunc = roadNetwork.Junctions[i];
                blobNodes[i].JunctionId = srcJunc.JunctionId;
                blobNodes[i].OsmNodeId = srcJunc.OsmNodeId;
                blobNodes[i].Position = (float3)srcJunc.Position;
                blobNodes[i].Layer = srcJunc.Layer;
                blobNodes[i].ControlType = (int)srcJunc.ControlType;
                blobNodes[i].SignalCycleTime = srcJunc.SignalCycleTime;
                blobNodes[i].ActivePhase = 0;
                blobNodes[i].PhaseCountdown = srcJunc.SignalCycleTime > 0 ? srcJunc.SignalCycleTime / 2.0f : 20.0f;

                // Connected segments
                var validSegs = new List<int>();
                if (srcJunc.ConnectedSegmentIds != null)
                {
                    foreach (var segId in srcJunc.ConnectedSegmentIds)
                    {
                        if (segmentIdToIndex.TryGetValue(segId, out int sIdx))
                        {
                            validSegs.Add(sIdx);
                        }
                    }
                }
                var blobConnSegs = builder.Allocate(ref blobNodes[i].ConnectedSegmentIndices, validSegs.Count);
                for (int s = 0; s < validSegs.Count; s++)
                {
                    blobConnSegs[s] = validSegs[s];
                }

                // Incoming lanes
                var validIncLanes = new List<int>();
                if (srcJunc.IncomingLaneIds != null)
                {
                    foreach (var lId in srcJunc.IncomingLaneIds)
                    {
                        if (laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            validIncLanes.Add(lIdx);
                        }
                    }
                }
                var blobIncLanes = builder.Allocate(ref blobNodes[i].IncomingLaneIndices, validIncLanes.Count);
                for (int l = 0; l < validIncLanes.Count; l++)
                {
                    blobIncLanes[l] = validIncLanes[l];
                }

                // Outgoing lanes
                var validOutLanes = new List<int>();
                if (srcJunc.OutgoingLaneIds != null)
                {
                    foreach (var lId in srcJunc.OutgoingLaneIds)
                    {
                        if (laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            validOutLanes.Add(lIdx);
                        }
                    }
                }
                var blobOutLanes = builder.Allocate(ref blobNodes[i].OutgoingLaneIndices, validOutLanes.Count);
                for (int l = 0; l < validOutLanes.Count; l++)
                {
                    blobOutLanes[l] = validOutLanes[l];
                }
            }

            // 6. Bake Turn Restrictions
            int restrCount = roadNetwork.Restrictions.Count;
            var blobRestrictions = builder.Allocate(ref root.Restrictions, restrCount);
            for (int i = 0; i < restrCount; i++)
            {
                var srcRestr = roadNetwork.Restrictions[i];
                blobRestrictions[i].RelationId = srcRestr.RelationId;
                blobRestrictions[i].FromWayId = srcRestr.FromWayId;
                blobRestrictions[i].ViaNodeId = srcRestr.ViaNodeId;
                blobRestrictions[i].ToWayId = srcRestr.ToWayId;
                blobRestrictions[i].RestrictionType = (int)srcRestr.RestrictionType;
                blobRestrictions[i].IsBanned = srcRestr.IsBanned;
            }

            return builder.CreateBlobAssetReference<TrafficGraphBlob>(allocator);
        }

        private static bool IsTransitionBanned(ulong fromWayId, ulong toWayId, List<TurnRestriction> restrictions)
        {
            if (restrictions == null || restrictions.Count == 0) return false;

            for (int i = 0; i < restrictions.Count; i++)
            {
                var r = restrictions[i];
                if (r.FromWayId == fromWayId)
                {
                    if (r.IsBanned && r.ToWayId == toWayId)
                    {
                        return true; // e.g. no_left_turn from this way to that way
                    }

                    if (!r.IsBanned && r.ToWayId != toWayId)
                    {
                        return true; // e.g. only_straight_on to a specific way; all others banned
                    }
                }
            }

            return false;
        }
    }
}
