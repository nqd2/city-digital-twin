using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Approach lane layout between junction A and junction B for two-junction corridor experiments.
    /// </summary>
    public enum TwoJunctionLayoutMode : byte
    {
        /// <summary>
        /// Separate dedicated left-turn bay before junction B so left-turners can be paced without blocking through traffic.
        /// </summary>
        DedicatedLeftTurnBay = 0,

        /// <summary>
        /// Shared through/left lane before junction B with no separate waiting pocket.
        /// </summary>
        SharedThroughLeftLane = 1
    }

    /// <summary>
    /// Configurable geometry and signal options for TwoJunctionCorridorBuilder.
    /// </summary>
    [Serializable]
    public sealed class TwoJunctionCorridorOptions
    {
        /// <summary>
        /// Dedicated left-turn bay vs shared through/left lane approaching B.
        /// </summary>
        public TwoJunctionLayoutMode LayoutMode = TwoJunctionLayoutMode.DedicatedLeftTurnBay;

        /// <summary>
        /// Distance between junction A and junction B (meters). Defaults to 200m so Voronoi midpoint is 100m.
        /// </summary>
        public float CorridorLengthMeters = 200f;

        /// <summary>
        /// Length of boundary entry/exit arms (meters).
        /// </summary>
        public float ApproachArmLengthMeters = 100f;

        /// <summary>
        /// Number of through lanes on A -> B (in addition to the dedicated left-turn bay in DedicatedLeftTurnBay mode).
        /// </summary>
        public int ThroughLanesBeforeB = 1;

        /// <summary>
        /// Lane width (meters). Default 3.5m allows motorbike sub-lane filtering around cars.
        /// </summary>
        public float LaneWidthMeters = 3.5f;

        /// <summary>
        /// Free-flow speed limit (m/s).
        /// </summary>
        public float SpeedLimitMps = 13.9f;

        /// <summary>
        /// Fixed-time signal cycle duration (seconds) at junctions A and B.
        /// </summary>
        public float SignalCycleTimeSec = 40f;

        /// <summary>
        /// When true, adds North/South cross-traffic arms at A and B to trigger real multi-phase red signals.
        /// </summary>
        public bool IncludeCrossArms = true;

        /// <summary>
        /// When true, adds opposing westbound lanes (East -> B -> A -> West).
        /// </summary>
        public bool IncludeOpposingTraffic = false;

        /// <summary>
        /// Gap left around junction centers before arm start/end (meters).
        /// </summary>
        public float JunctionMarginMeters = 0f;

        /// <summary>
        /// Road class for corridor segments.
        /// </summary>
        public TrafficRoadClass RoadClass = TrafficRoadClass.Primary;

        public static TwoJunctionCorridorOptions DedicatedBay(float corridorLengthMeters = 200f) =>
            new TwoJunctionCorridorOptions
            {
                LayoutMode = TwoJunctionLayoutMode.DedicatedLeftTurnBay,
                CorridorLengthMeters = corridorLengthMeters
            };

        public static TwoJunctionCorridorOptions SharedLane(float corridorLengthMeters = 200f) =>
            new TwoJunctionCorridorOptions
            {
                LayoutMode = TwoJunctionLayoutMode.SharedThroughLeftLane,
                CorridorLengthMeters = corridorLengthMeters
            };
    }

    /// <summary>
    /// Built TrafficMapDescriptor together with explicit lane and junction IDs for targeted experiments.
    /// </summary>
    public sealed class TwoJunctionCorridorResult
    {
        public TrafficMapDescriptor Map;
        public TwoJunctionLayoutMode LayoutMode;
        public ulong JunctionAId;
        public ulong JunctionBId;

        public List<string> WestEntryLaneIds = new List<string>();
        public List<string> CorridorABLaneIds = new List<string>();
        public string CorridorABLeftLaneId;
        public List<string> CorridorABThroughLaneIds = new List<string>();
        public List<string> EastExitLaneIds = new List<string>();
        public List<string> NorthLeftExitLaneIds = new List<string>();
        public List<string> CrossArmEntryLaneIds = new List<string>();
        public List<string> CrossArmExitLaneIds = new List<string>();
        public List<string> OpposingEntryLaneIds = new List<string>();
        public List<string> OpposingExitLaneIds = new List<string>();
    }

    /// <summary>
    /// Pure C# TrafficMapDescriptor builder for a configurable two-junction corridor (A -> B)
    /// supporting both dedicated left-turn bay and shared through/left lane layouts.
    /// Zero coupling to OSM, MapData, or BrainFramework.
    /// </summary>
    public static class TwoJunctionCorridorBuilder
    {
        private const uint TurnMaskStraightOnly = 1u << (int)TrafficTurnDirection.Straight;
        private const uint TurnMaskLeftOnly = 1u << (int)TrafficTurnDirection.Left;
        private const uint TurnMaskAll = 0xFFu;

        /// <summary>
        /// Builds the two-junction corridor TrafficMapDescriptor.
        /// </summary>
        public static TrafficMapDescriptor Build(TwoJunctionCorridorOptions options = null)
        {
            return BuildWithMetadata(options).Map;
        }

        /// <summary>
        /// Builds the two-junction corridor and returns named lane/junction IDs for test & experiment setup.
        /// </summary>
        public static TwoJunctionCorridorResult BuildWithMetadata(TwoJunctionCorridorOptions options = null)
        {
            TwoJunctionCorridorOptions opt = options ?? new TwoJunctionCorridorOptions();

            float corridorLen = Mathf.Max(20f, opt.CorridorLengthMeters);
            float armLen = Mathf.Max(20f, opt.ApproachArmLengthMeters);
            int throughLanes = Mathf.Max(1, opt.ThroughLanesBeforeB);
            float laneWidth = Mathf.Clamp(opt.LaneWidthMeters, 2.5f, 4.5f);
            float speedLimit = Mathf.Max(3.0f, opt.SpeedLimitMps);
            float cycleTime = Mathf.Max(12.0f, opt.SignalCycleTimeSec);
            float margin = Mathf.Max(0f, opt.JunctionMarginMeters);

            bool isDedicatedBay = opt.LayoutMode == TwoJunctionLayoutMode.DedicatedLeftTurnBay;
            int abForwardLanes = isDedicatedBay ? (throughLanes + 1) : throughLanes;
            int westForwardLanes = abForwardLanes;
            int eastExitLanes = throughLanes;
            int opposingLanes = opt.IncludeOpposingTraffic ? Math.Max(1, throughLanes) : 0;

            var builder = new TrafficMapBuilder();
            var result = new TwoJunctionCorridorResult
            {
                LayoutMode = opt.LayoutMode,
                JunctionAId = 1UL,
                JunctionBId = 2UL
            };

            // Junctions A (x=0) and B (x=corridorLen), both fixed-time TrafficSignal.
            TrafficJunctionDescriptor juncA = builder.AddJunction(
                result.JunctionAId,
                new Vector3(0f, 0f, 0f),
                TrafficControlKind.TrafficSignal,
                cycleTime);

            TrafficJunctionDescriptor juncB = builder.AddJunction(
                result.JunctionBId,
                new Vector3(corridorLen, 0f, 0f),
                TrafficControlKind.TrafficSignal,
                cycleTime);

            // 1. West entry arm -> A
            builder.AddRoadSegment(
                new Vector3(-armLen, 0f, 0f),
                new Vector3(-margin, 0f, 0f),
                westForwardLanes,
                opposingLanes,
                out var westFwd,
                out var westBwd,
                laneWidth,
                speedLimit,
                opt.RoadClass,
                idPrefix: "west");

            result.WestEntryLaneIds.AddRange(westFwd);
            result.OpposingExitLaneIds.AddRange(westBwd);

            // 2. Main corridor segment A -> B
            builder.AddRoadSegment(
                new Vector3(margin, 0f, 0f),
                new Vector3(corridorLen - margin, 0f, 0f),
                abForwardLanes,
                opposingLanes,
                out var abFwd,
                out var abBwd,
                laneWidth,
                speedLimit,
                opt.RoadClass,
                idPrefix: "ab");

            result.CorridorABLaneIds.AddRange(abFwd);
            result.CorridorABLeftLaneId = abFwd[0];
            if (isDedicatedBay)
            {
                for (int i = 1; i < abFwd.Count; i++)
                    result.CorridorABThroughLaneIds.Add(abFwd[i]);
            }
            else
            {
                result.CorridorABThroughLaneIds.AddRange(abFwd);
            }

            // 3. East exit arm: B -> East
            builder.AddRoadSegment(
                new Vector3(corridorLen + margin, 0f, 0f),
                new Vector3(corridorLen + armLen, 0f, 0f),
                eastExitLanes,
                opposingLanes,
                out var eastFwd,
                out var eastBwd,
                laneWidth,
                speedLimit,
                opt.RoadClass,
                idPrefix: "east");

            result.EastExitLaneIds.AddRange(eastFwd);
            result.OpposingEntryLaneIds.AddRange(eastBwd);

            // 4. North exit arm at B (destination for left turns from A -> B)
            builder.AddRoadSegment(
                new Vector3(corridorLen, 0f, margin),
                new Vector3(corridorLen, 0f, armLen),
                1,
                opt.IncludeCrossArms ? 1 : 0,
                out var bNorthOut,
                out var bNorthIn,
                laneWidth,
                speedLimit,
                opt.RoadClass,
                idPrefix: "b_north");

            result.NorthLeftExitLaneIds.AddRange(bNorthOut);
            result.CrossArmEntryLaneIds.AddRange(bNorthIn);

            // 5. Connect West -> A -> AB (1:1 rank mapping)
            for (int i = 0; i < westFwd.Count && i < abFwd.Count; i++)
            {
                builder.ConnectLanes(juncA, westFwd[i], abFwd[i], TrafficTurnDirection.Straight);
            }

            // 6. Connect AB -> B (dedicated left bay vs shared through/left lane)
            if (isDedicatedBay)
            {
                // Lane 0 is a dedicated left-turn bay (Left only -> b_north)
                builder.ConnectLanes(juncB, abFwd[0], bNorthOut[0], TrafficTurnDirection.Left);

                // Lanes 1..N are through-only lanes (Straight only -> east)
                for (int i = 1; i < abFwd.Count; i++)
                {
                    int targetIdx = Math.Min(i - 1, eastFwd.Count - 1);
                    builder.ConnectLanes(juncB, abFwd[i], eastFwd[targetIdx], TrafficTurnDirection.Straight);
                }
            }
            else
            {
                // Shared through/left lane: lane 0 connects to BOTH East (Straight) and North (Left)
                builder.ConnectLanes(juncB, abFwd[0], eastFwd[0], TrafficTurnDirection.Straight);
                builder.ConnectLanes(juncB, abFwd[0], bNorthOut[0], TrafficTurnDirection.Left);

                for (int i = 1; i < abFwd.Count; i++)
                {
                    int targetIdx = Math.Min(i, eastFwd.Count - 1);
                    builder.ConnectLanes(juncB, abFwd[i], eastFwd[targetIdx], TrafficTurnDirection.Straight);
                }
            }

            // 7. Optional opposing westbound connections (East -> B -> AB -> A -> West)
            if (opt.IncludeOpposingTraffic)
            {
                for (int i = 0; i < eastBwd.Count && i < abBwd.Count; i++)
                {
                    builder.ConnectLanes(juncB, eastBwd[i], abBwd[i], TrafficTurnDirection.Straight);
                }
                for (int i = 0; i < abBwd.Count && i < westBwd.Count; i++)
                {
                    builder.ConnectLanes(juncA, abBwd[i], westBwd[i], TrafficTurnDirection.Straight);
                }
            }

            // 8. Optional cross arms at A and B to trigger real multi-phase fixed-time red signals
            if (opt.IncludeCrossArms)
            {
                // A South -> A -> A North
                builder.AddRoadSegment(
                    new Vector3(0f, 0f, -armLen),
                    new Vector3(0f, 0f, -margin),
                    1,
                    1,
                    out var aSouthIn,
                    out var aSouthOut,
                    laneWidth,
                    speedLimit,
                    opt.RoadClass,
                    idPrefix: "a_south");

                builder.AddRoadSegment(
                    new Vector3(0f, 0f, margin),
                    new Vector3(0f, 0f, armLen),
                    1,
                    1,
                    out var aNorthOut,
                    out var aNorthIn,
                    laneWidth,
                    speedLimit,
                    opt.RoadClass,
                    idPrefix: "a_north");

                builder.ConnectLanes(juncA, aSouthIn[0], aNorthOut[0], TrafficTurnDirection.Straight);
                builder.ConnectLanes(juncA, aNorthIn[0], aSouthOut[0], TrafficTurnDirection.Straight);
                result.CrossArmEntryLaneIds.Add(aSouthIn[0]);
                result.CrossArmEntryLaneIds.Add(aNorthIn[0]);
                result.CrossArmExitLaneIds.Add(aNorthOut[0]);
                result.CrossArmExitLaneIds.Add(aSouthOut[0]);

                // B South <-> B North (bNorthIn was already created above)
                builder.AddRoadSegment(
                    new Vector3(corridorLen, 0f, -armLen),
                    new Vector3(corridorLen, 0f, -margin),
                    1,
                    1,
                    out var bSouthIn,
                    out var bSouthOut,
                    laneWidth,
                    speedLimit,
                    opt.RoadClass,
                    idPrefix: "b_south");

                builder.ConnectLanes(juncB, bSouthIn[0], bNorthOut[0], TrafficTurnDirection.Straight);
                if (bNorthIn.Count > 0)
                {
                    builder.ConnectLanes(juncB, bNorthIn[0], bSouthOut[0], TrafficTurnDirection.Straight);
                }
                result.CrossArmEntryLaneIds.Add(bSouthIn[0]);
                result.CrossArmExitLaneIds.Add(bSouthOut[0]);
            }

            result.Map = builder.Build();

            // Re-apply explicit turn masks and boundary flags to guarantee clarity
            if (isDedicatedBay)
            {
                SetLaneTurnMask(result.Map, abFwd[0], TurnMaskLeftOnly);
                for (int i = 1; i < abFwd.Count; i++)
                    SetLaneTurnMask(result.Map, abFwd[i], TurnMaskStraightOnly);
            }
            else
            {
                SetLaneTurnMask(result.Map, abFwd[0], TurnMaskAll);
            }

            MarkExplicitBoundaryFlags(result.Map, result);
            return result;
        }

        private static void SetLaneTurnMask(TrafficMapDescriptor map, string laneId, uint turnMask)
        {
            if (map != null && map.TryGetLane(laneId, out TrafficLaneDescriptor lane))
            {
                lane.AllowedTurnMask = turnMask;
            }
        }

        private static void MarkExplicitBoundaryFlags(TrafficMapDescriptor map, TwoJunctionCorridorResult result)
        {
            if (map == null) return;

            for (int i = 0; i < result.WestEntryLaneIds.Count; i++)
                if (map.TryGetLane(result.WestEntryLaneIds[i], out var l)) l.IsBoundaryEntry = true;

            for (int i = 0; i < result.CrossArmEntryLaneIds.Count; i++)
                if (map.TryGetLane(result.CrossArmEntryLaneIds[i], out var l)) l.IsBoundaryEntry = true;

            for (int i = 0; i < result.OpposingEntryLaneIds.Count; i++)
                if (map.TryGetLane(result.OpposingEntryLaneIds[i], out var l)) l.IsBoundaryEntry = true;

            for (int i = 0; i < result.EastExitLaneIds.Count; i++)
                if (map.TryGetLane(result.EastExitLaneIds[i], out var l)) l.IsBoundaryExit = true;

            for (int i = 0; i < result.NorthLeftExitLaneIds.Count; i++)
                if (map.TryGetLane(result.NorthLeftExitLaneIds[i], out var l)) l.IsBoundaryExit = true;

            for (int i = 0; i < result.CrossArmExitLaneIds.Count; i++)
                if (map.TryGetLane(result.CrossArmExitLaneIds[i], out var l)) l.IsBoundaryExit = true;

            for (int i = 0; i < result.OpposingExitLaneIds.Count; i++)
                if (map.TryGetLane(result.OpposingExitLaneIds[i], out var l)) l.IsBoundaryExit = true;
        }
    }
}
