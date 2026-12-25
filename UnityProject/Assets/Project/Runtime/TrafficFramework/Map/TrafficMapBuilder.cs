using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Fluent pure-C# builder for constructing map-agnostic TrafficMapDescriptor networks
    /// (two-way roads, multi-lane corridors, and signaled/unsignaled 4-way crossroads)
    /// with zero dependency on OSM or external map assets.
    /// </summary>
    public sealed class TrafficMapBuilder : ITrafficMapSource
    {
        private readonly TrafficMapDescriptor _map = new TrafficMapDescriptor();
        private long _nextSegmentId = 1;
        private ulong _nextJunctionId = 1;
        private ulong _nextRestrictionId = 1;

        public TrafficMapBuilder WithMetadata(
            double originLatitude = 0.0,
            double originLongitude = 0.0,
            double originElevation = 0.0,
            float radiusMeters = 0f,
            float scaleCorrection = 1.0f)
        {
            _map.Metadata.OriginLatitude = originLatitude;
            _map.Metadata.OriginLongitude = originLongitude;
            _map.Metadata.OriginElevation = originElevation;
            _map.Metadata.RadiusMeters = radiusMeters;
            _map.Metadata.ScaleCorrection = scaleCorrection;
            return this;
        }

        public TrafficSegmentDescriptor AddSegment(
            long segmentId,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary,
            bool isOneway = false,
            float speedLimitMps = 13.9f,
            int forwardLaneCount = 1,
            int backwardLaneCount = 1,
            bool isRoundabout = false,
            bool isBridge = false,
            bool isTunnel = false,
            sbyte layer = 0)
        {
            if (segmentId <= 0)
            {
                segmentId = _nextSegmentId++;
            }
            else if (segmentId >= _nextSegmentId)
            {
                _nextSegmentId = segmentId + 1;
            }

            var seg = new TrafficSegmentDescriptor
            {
                SegmentId = segmentId,
                OsmWayId = (ulong)segmentId,
                RoadClass = roadClass,
                IsOneway = isOneway,
                IsRoundabout = isRoundabout,
                IsBridge = isBridge,
                IsTunnel = isTunnel,
                Layer = layer,
                SpeedLimitMps = speedLimitMps,
                ForwardLaneCount = forwardLaneCount,
                BackwardLaneCount = isOneway ? 0 : backwardLaneCount
            };
            _map.Segments.Add(seg);
            return seg;
        }

        public TrafficLaneDescriptor AddLane(
            string laneId,
            long parentSegmentId,
            List<Vector3> centerlinePoints,
            int relativeLaneIndex = 0,
            int travelDirection = 1,
            float width = 3.4f,
            float speedLimitMps = 13.9f,
            uint allowedTurnMask = 0xFFu,
            bool isRoundabout = false,
            sbyte layer = 0,
            bool isMinorService = false)
        {
            if (string.IsNullOrEmpty(laneId))
            {
                throw new ArgumentException("LaneId must not be null or empty.", nameof(laneId));
            }
            if (centerlinePoints == null || centerlinePoints.Count < 2)
            {
                throw new ArgumentException("CenterlinePoints must contain at least 2 points.", nameof(centerlinePoints));
            }

            var pts = new List<Vector3>(centerlinePoints);
            Vector3 entryPos = pts[0];
            Vector3 exitPos = pts[pts.Count - 1];
            Vector3 entryFwd = NormalizeXZ(pts[1] - pts[0]);
            Vector3 exitFwd = NormalizeXZ(pts[pts.Count - 1] - pts[pts.Count - 2]);

            var lane = new TrafficLaneDescriptor
            {
                LaneId = laneId,
                ParentSegmentId = parentSegmentId,
                OsmWayId = (ulong)Math.Max(1L, parentSegmentId),
                RelativeLaneIndex = relativeLaneIndex,
                TravelDirection = travelDirection >= 0 ? 1 : -1,
                Width = width,
                SpeedLimitMps = speedLimitMps,
                AllowedTurnMask = allowedTurnMask,
                CenterlinePoints = pts,
                EntryPosition = entryPos,
                ExitPosition = exitPos,
                EntryForward = entryFwd,
                ExitForward = exitFwd,
                IsRoundabout = isRoundabout,
                Layer = layer,
                IsMinorService = isMinorService
            };
            _map.Lanes.Add(lane);
            return lane;
        }

        public TrafficJunctionDescriptor AddJunction(
            ulong junctionId,
            Vector3 position,
            TrafficControlKind controlKind = TrafficControlKind.None,
            float signalCycleTime = 60.0f,
            sbyte layer = 0)
        {
            if (junctionId == 0UL)
            {
                junctionId = _nextJunctionId++;
            }
            else if (junctionId >= _nextJunctionId)
            {
                _nextJunctionId = junctionId + 1;
            }

            var junc = new TrafficJunctionDescriptor
            {
                JunctionId = junctionId,
                OsmNodeId = junctionId,
                Position = position,
                Layer = layer,
                ControlKind = controlKind,
                SignalCycleTime = signalCycleTime
            };
            _map.Junctions.Add(junc);
            return junc;
        }

        /// <summary>
        /// Adds a straight or multi-point road segment with parallel forward and optional backward lanes
        /// using right-hand traffic offsets. Returns the forward and backward lane IDs created.
        /// </summary>
        public TrafficMapBuilder AddRoadSegment(
            Vector3 start,
            Vector3 end,
            int forwardLanes,
            int backwardLanes,
            out List<string> forwardLaneIds,
            out List<string> backwardLaneIds,
            float laneWidth = 3.4f,
            float speedLimitMps = 13.9f,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary,
            sbyte layer = 0,
            string idPrefix = null)
        {
            forwardLaneIds = new List<string>(Math.Max(0, forwardLanes));
            backwardLaneIds = new List<string>(Math.Max(0, backwardLanes));

            bool isOneway = backwardLanes <= 0;
            var seg = AddSegment(0, roadClass, isOneway, speedLimitMps, forwardLanes, backwardLanes, layer: layer);
            string prefix = string.IsNullOrEmpty(idPrefix) ? $"seg_{seg.SegmentId}" : idPrefix;

            Vector3 fwd = NormalizeXZ(end - start);
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            bool isMinor = roadClass == TrafficRoadClass.Service || roadClass == TrafficRoadClass.LivingStreet;

            // Forward lanes: centered when oneway, or shifted right of road centerline when two-way
            for (int i = 0; i < forwardLanes; i++)
            {
                float lateralOffset = isOneway
                    ? (i - (forwardLanes - 1) * 0.5f) * laneWidth
                    : (i + 0.5f) * laneWidth;

                Vector3 p0 = start + right * lateralOffset;
                Vector3 p1 = end + right * lateralOffset;
                string laneId = $"{prefix}_fwd_{i}";
                AddLane(laneId, seg.SegmentId, CreateSubdividedLine(p0, p1), i, +1, laneWidth, speedLimitMps, layer: layer, isMinorService: isMinor);
                forwardLaneIds.Add(laneId);
            }

            // Backward lanes: travel from end -> start, positioned on the opposite side of centerline
            for (int i = 0; i < backwardLanes; i++)
            {
                float lateralOffset = -(i + 0.5f) * laneWidth;
                Vector3 p0 = end + right * lateralOffset;
                Vector3 p1 = start + right * lateralOffset;
                string laneId = $"{prefix}_bwd_{i}";
                AddLane(laneId, seg.SegmentId, CreateSubdividedLine(p0, p1), i, -1, laneWidth, speedLimitMps, layer: layer, isMinorService: isMinor);
                backwardLaneIds.Add(laneId);
            }

            return this;
        }

        /// <summary>
        /// Connects an incoming lane to an outgoing lane across a junction.
        /// Updates junction Incoming/Outgoing/TurnConnections and lane Successor/Predecessor lists.
        /// </summary>
        public TrafficMapBuilder ConnectLanes(
            TrafficJunctionDescriptor junction,
            string fromLaneId,
            string toLaneId,
            TrafficTurnDirection turnDirection = TrafficTurnDirection.Straight,
            bool isAllowed = true)
        {
            if (junction == null) throw new ArgumentNullException(nameof(junction));
            if (string.IsNullOrEmpty(fromLaneId) || string.IsNullOrEmpty(toLaneId)) return this;

            if (!junction.IncomingLaneIds.Contains(fromLaneId))
            {
                junction.IncomingLaneIds.Add(fromLaneId);
            }
            if (!junction.OutgoingLaneIds.Contains(toLaneId))
            {
                junction.OutgoingLaneIds.Add(toLaneId);
            }

            junction.TurnConnections.Add(new TrafficTurnConnectionDescriptor
            {
                FromLaneId = fromLaneId,
                ToLaneId = toLaneId,
                TurnDirection = turnDirection,
                IsAllowed = isAllowed
            });

            if (isAllowed)
            {
                var fromLane = FindLane(fromLaneId);
                var toLane = FindLane(toLaneId);
                if (fromLane != null && !fromLane.SuccessorLaneIds.Contains(toLaneId))
                {
                    fromLane.SuccessorLaneIds.Add(toLaneId);
                }
                if (toLane != null && !toLane.PredecessorLaneIds.Contains(fromLaneId))
                {
                    toLane.PredecessorLaneIds.Add(fromLaneId);
                }
            }

            return this;
        }

        public TrafficMapBuilder AddRestriction(
            long fromSegmentId,
            long toSegmentId,
            ulong viaJunctionId = 0UL,
            bool isProhibitory = true,
            bool isMandatory = false)
        {
            _map.Restrictions.Add(new TrafficTurnRestrictionDescriptor
            {
                RestrictionId = _nextRestrictionId++,
                FromSegmentId = fromSegmentId,
                ToSegmentId = toSegmentId,
                ViaJunctionId = viaJunctionId,
                IsProhibitory = isProhibitory,
                IsMandatory = isMandatory
            });
            return this;
        }

        public TrafficMapDescriptor Build()
        {
            Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);
            bool hasBounds = false;

            for (int i = 0; i < _map.Lanes.Count; i++)
            {
                var lane = _map.Lanes[i];
                if (lane == null || lane.CenterlinePoints == null) continue;

                lane.IsBoundaryEntry = lane.PredecessorLaneIds.Count == 0 && lane.SuccessorLaneIds.Count > 0;
                lane.IsBoundaryExit = lane.SuccessorLaneIds.Count == 0 && lane.PredecessorLaneIds.Count > 0;

                for (int p = 0; p < lane.CenterlinePoints.Count; p++)
                {
                    Vector3 pt = lane.CenterlinePoints[p];
                    if (!hasBounds)
                    {
                        bounds = new Bounds(pt, Vector3.zero);
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(pt);
                    }
                }
            }

            _map.Metadata.BoundingBoxLocal = bounds;
            if (_map.Metadata.RadiusMeters <= 0f && hasBounds)
            {
                _map.Metadata.RadiusMeters = Mathf.Max(bounds.extents.x, bounds.extents.z);
            }

            _map.BuildIndexes();
            return _map;
        }

        public TrafficMapDescriptor BuildMapDescriptor()
        {
            return Build();
        }

        // -----------------------------------------------------------------
        // Ready-to-use standalone map presets (no OSM required)
        // -----------------------------------------------------------------

        /// <summary>
        /// Builds a standalone straight two-way road along +X / -X with optional multiple lanes per direction.
        /// </summary>
        public static TrafficMapDescriptor CreateTwoWayRoad(
            float length = 120f,
            int lanesPerDirection = 1,
            float laneWidth = 3.4f,
            float speedLimitMps = 13.9f,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary)
        {
            var builder = new TrafficMapBuilder();
            float half = Mathf.Max(10f, length) * 0.5f;
            builder.AddRoadSegment(
                new Vector3(-half, 0f, 0f),
                new Vector3(half, 0f, 0f),
                Math.Max(1, lanesPerDirection),
                Math.Max(1, lanesPerDirection),
                out _,
                out _,
                laneWidth,
                speedLimitMps,
                roadClass,
                idPrefix: "road");
            return builder.Build();
        }

        /// <summary>
        /// Builds a standalone multi-segment, multi-lane corridor along +X (and optional -X)
        /// connected through intermediate junctions for DLS, IDM, and signal tests.
        /// </summary>
        public static TrafficMapDescriptor CreateMultiLaneCorridor(
            int segmentCount = 2,
            float segmentLength = 100f,
            int forwardLanes = 2,
            int backwardLanes = 0,
            float laneWidth = 3.4f,
            float speedLimitMps = 13.9f,
            TrafficControlKind junctionControl = TrafficControlKind.None,
            float signalCycleTime = 40f,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary)
        {
            int segs = Math.Max(1, segmentCount);
            float segLen = Mathf.Max(15f, segmentLength);
            float junctionGap = 4.0f;

            var builder = new TrafficMapBuilder();
            var fwdPerSeg = new List<List<string>>(segs);
            var bwdPerSeg = new List<List<string>>(segs);

            float xCursor = 0f;
            for (int s = 0; s < segs; s++)
            {
                Vector3 p0 = new Vector3(xCursor, 0f, 0f);
                Vector3 p1 = new Vector3(xCursor + segLen, 0f, 0f);
                builder.AddRoadSegment(
                    p0, p1,
                    Math.Max(1, forwardLanes),
                    Math.Max(0, backwardLanes),
                    out var fwdIds,
                    out var bwdIds,
                    laneWidth,
                    speedLimitMps,
                    roadClass,
                    idPrefix: $"corridor_{s}");

                fwdPerSeg.Add(fwdIds);
                bwdPerSeg.Add(bwdIds);
                xCursor += segLen + junctionGap;
            }

            for (int s = 0; s < segs - 1; s++)
            {
                float jx = (s + 1) * segLen + s * junctionGap + junctionGap * 0.5f;
                var junc = builder.AddJunction(0UL, new Vector3(jx, 0f, 0f), junctionControl, signalCycleTime);

                // Forward connections (lane i -> lane i)
                int fCount = Math.Min(fwdPerSeg[s].Count, fwdPerSeg[s + 1].Count);
                for (int i = 0; i < fCount; i++)
                {
                    builder.ConnectLanes(junc, fwdPerSeg[s][i], fwdPerSeg[s + 1][i], TrafficTurnDirection.Straight);
                }

                // Backward connections (segment s+1 -> segment s)
                int bCount = Math.Min(bwdPerSeg[s].Count, bwdPerSeg[s + 1].Count);
                for (int i = 0; i < bCount; i++)
                {
                    builder.ConnectLanes(junc, bwdPerSeg[s + 1][i], bwdPerSeg[s][i], TrafficTurnDirection.Straight);
                }
            }

            return builder.Build();
        }

        /// <summary>
        /// Builds a standalone 4-way crossroad centered at origin (West/East/South/North arms)
        /// with configurable lane count per direction and traffic control (TrafficSignal, Yield, Stop, None).
        /// </summary>
        public static TrafficMapDescriptor CreateSignaledCrossroad(
            float armLength = 80f,
            int lanesPerDirection = 1,
            float laneWidth = 3.4f,
            float speedLimitMps = 13.9f,
            TrafficControlKind controlKind = TrafficControlKind.TrafficSignal,
            float signalCycleTime = 40f,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary)
        {
            int lpd = Math.Max(1, lanesPerDirection);
            float arm = Mathf.Max(25f, armLength);
            float margin = lpd * laneWidth + 4.0f;

            var builder = new TrafficMapBuilder();
            var centerJunction = builder.AddJunction(1UL, Vector3.zero, controlKind, signalCycleTime);

            // West arm: (-arm -> -margin, 0, 0). Forward = Eastbound (incoming), Backward = Westbound (outgoing)
            builder.AddRoadSegment(
                new Vector3(-arm, 0f, 0f), new Vector3(-margin, 0f, 0f),
                lpd, lpd, out var westIn, out var westOut,
                laneWidth, speedLimitMps, roadClass, idPrefix: "west");

            // East arm: (+margin -> +arm, 0, 0). Forward = Eastbound (outgoing), Backward = Westbound (incoming)
            builder.AddRoadSegment(
                new Vector3(margin, 0f, 0f), new Vector3(arm, 0f, 0f),
                lpd, lpd, out var eastOut, out var eastIn,
                laneWidth, speedLimitMps, roadClass, idPrefix: "east");

            // South arm: (0, 0, -arm -> -margin). Forward = Northbound (incoming), Backward = Southbound (outgoing)
            builder.AddRoadSegment(
                new Vector3(0f, 0f, -arm), new Vector3(0f, 0f, -margin),
                lpd, lpd, out var southIn, out var southOut,
                laneWidth, speedLimitMps, roadClass, idPrefix: "south");

            // North arm: (0, 0, +margin -> +arm). Forward = Northbound (outgoing), Backward = Southbound (incoming)
            builder.AddRoadSegment(
                new Vector3(0f, 0f, margin), new Vector3(0f, 0f, arm),
                lpd, lpd, out var northOut, out var northIn,
                laneWidth, speedLimitMps, roadClass, idPrefix: "north");

            // Connect each arm's incoming lanes to Straight, Left, and Right outgoing arms
            ConnectCrossroadArm(builder, centerJunction, westIn, straightOut: eastOut, leftOut: northOut, rightOut: southOut);
            ConnectCrossroadArm(builder, centerJunction, eastIn, straightOut: westOut, leftOut: southOut, rightOut: northOut);
            ConnectCrossroadArm(builder, centerJunction, southIn, straightOut: northOut, leftOut: westOut, rightOut: eastOut);
            ConnectCrossroadArm(builder, centerJunction, northIn, straightOut: southOut, leftOut: eastOut, rightOut: westOut);

            return builder.Build();
        }

        private static void ConnectCrossroadArm(
            TrafficMapBuilder builder,
            TrafficJunctionDescriptor junction,
            List<string> incoming,
            List<string> straightOut,
            List<string> leftOut,
            List<string> rightOut)
        {
            int n = incoming.Count;
            if (n == 0) return;

            // Every lane goes straight to matching lane index
            for (int i = 0; i < n && i < straightOut.Count; i++)
            {
                builder.ConnectLanes(junction, incoming[i], straightOut[i], TrafficTurnDirection.Straight);
            }

            // Innermost lane (0) can turn left into innermost outgoing lane (0)
            if (leftOut.Count > 0)
            {
                builder.ConnectLanes(junction, incoming[0], leftOut[0], TrafficTurnDirection.Left);
            }

            // Outermost lane (n - 1) can turn right into outermost outgoing lane
            if (rightOut.Count > 0)
            {
                builder.ConnectLanes(junction, incoming[n - 1], rightOut[rightOut.Count - 1], TrafficTurnDirection.Right);
            }
        }

        private TrafficLaneDescriptor FindLane(string laneId)
        {
            for (int i = 0; i < _map.Lanes.Count; i++)
            {
                if (_map.Lanes[i] != null && _map.Lanes[i].LaneId == laneId)
                    return _map.Lanes[i];
            }
            return null;
        }

        private static List<Vector3> CreateSubdividedLine(Vector3 start, Vector3 end)
        {
            float dist = Vector3.Distance(start, end);
            int steps = Mathf.Clamp(Mathf.CeilToInt(dist / 25f), 2, 16);
            var pts = new List<Vector3>(steps + 1);
            for (int i = 0; i <= steps; i++)
            {
                pts.Add(Vector3.Lerp(start, end, i / (float)steps));
            }
            return pts;
        }

        private static Vector3 NormalizeXZ(Vector3 v)
        {
            v.y = 0f;
            float sqr = v.x * v.x + v.z * v.z;
            return sqr > 1e-6f ? v / Mathf.Sqrt(sqr) : Vector3.forward;
        }
    }
}
