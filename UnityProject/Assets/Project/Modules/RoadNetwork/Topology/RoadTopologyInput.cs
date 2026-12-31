using System.Collections.Generic;
using UnityEngine;
using Project.Foundation.Spatial;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Source-agnostic road way input consumed by <see cref="RoadTopologyBuilder"/>.
    /// Contains zero map-provider or raw OSM tag types.
    /// </summary>
    public sealed class RoadWayInput
    {
        public ulong WayId;
        public string RoadName = "";
        public RoadClass RoadClass;
        public ServiceAlleyKind AlleyKind;
        public OnewayType Oneway;
        public sbyte Layer;
        public bool IsBridge;
        public bool IsTunnel;
        public bool IsRoundabout;

        public int? ExplicitForwardLanes;
        public int? ExplicitBackwardLanes;
        public int? ExplicitTotalLanes;
        public float? ExplicitWidthMeters;
        public float? ExplicitSpeedLimitMps;

        public TurnDirection[] ForwardTurnHints;
        public TurnDirection[] BackwardTurnHints;

        public IReadOnlyList<ulong> RawNodeRefs;
        public IReadOnlyList<ulong> ValidNodeIds;
        public IReadOnlyList<Vector3> PolylinePoints;
    }

    /// <summary>
    /// Source-agnostic node position and intersection control metadata consumed by <see cref="RoadTopologyBuilder"/>.
    /// </summary>
    public readonly struct JunctionNodeInput
    {
        public readonly ulong NodeId;
        public readonly Vector3 Position;
        public readonly TrafficControlType ControlType;

        public JunctionNodeInput(ulong nodeId, Vector3 position, TrafficControlType controlType)
        {
            NodeId = nodeId;
            Position = position;
            ControlType = controlType;
        }
    }

    /// <summary>
    /// Source-agnostic turn restriction input consumed by <see cref="RoadTopologyBuilder"/>.
    /// </summary>
    public sealed class TurnRestrictionInput
    {
        public ulong RelationId;
        public RestrictionType RestrictionType;
        public ulong FromWayId;
        public ulong ViaNodeId;
        public ulong ToWayId;
        public bool IsBanned;
    }

    /// <summary>
    /// Source-agnostic calibration options governing inferred road lane counts and widths.
    /// </summary>
    public struct RoadTopologyBuildOptions
    {
        public RoadWidthCalibrationMode WidthCalibrationMode;
        public float RoadWidthScale;

        public static RoadTopologyBuildOptions Default => new RoadTopologyBuildOptions
        {
            WidthCalibrationMode = RoadWidthCalibrationMode.StrictOsm,
            RoadWidthScale = 1.0f
        };

        public static RoadTopologyBuildOptions FromRequest(GeoAreaRequest? request)
        {
            return new RoadTopologyBuildOptions
            {
                WidthCalibrationMode = request.HasValue
                    ? RoadWidthProfile.ResolveMode(request.Value.ProfileId)
                    : RoadWidthCalibrationMode.StrictOsm,
                RoadWidthScale = (request.HasValue && request.Value.RoadWidthScale > 0.01f)
                    ? request.Value.RoadWidthScale
                    : 1.0f
            };
        }
    }
}
