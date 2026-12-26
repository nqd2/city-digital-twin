using System.Collections.Generic;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.RoadNetwork.Unity;
using UnityEngine;

namespace Project.Geometry.Unity.Roads
{
    /// <summary>
    /// Attaches and populates <see cref="RoadSegmentMetadata"/> on generated road segment GameObjects
    /// and registers them into <see cref="RoadSceneReferences"/>.
    /// </summary>
    internal static class RoadMetadataBinder
    {
        public static RoadSegmentMetadata Bind(
            GameObject roadObj,
            CanonicalRoadSegment segment,
            List<CanonicalLane> lanes,
            float layerElevation,
            RoadSceneReferences references = null)
        {
            if (roadObj == null || segment == null) return null;

            var meta = roadObj.AddComponent<RoadSegmentMetadata>();
            if (meta == null) return null;

            meta.SegmentId = segment.SegmentId;
            meta.OsmWayId = segment.OsmWayId;
            meta.SubSegmentIndex = segment.SubSegmentIndex;
            meta.RoadName = segment.RoadName;
            meta.RoadClass = segment.RoadClass;
            meta.Oneway = segment.Oneway;
            meta.TotalWidth = segment.TotalWidth;
            meta.ForwardWidth = segment.ForwardWidth;
            meta.BackwardWidth = segment.BackwardWidth;
            meta.ForwardLaneCount = segment.ForwardLaneCount;
            meta.BackwardLaneCount = segment.BackwardLaneCount;
            meta.TotalLaneCount = segment.TotalLaneCount;
            meta.SpeedLimitMps = segment.SpeedLimitMps;
            meta.Layer = segment.Layer;
            meta.IsBridge = segment.IsBridge;
            meta.IsTunnel = segment.IsTunnel;
            meta.IsRoundabout = segment.IsRoundabout;
            meta.ForwardLaneIds = segment.ForwardLaneIds != null ? new List<string>(segment.ForwardLaneIds) : new List<string>();
            meta.BackwardLaneIds = segment.BackwardLaneIds != null ? new List<string>(segment.BackwardLaneIds) : new List<string>();

            if (lanes != null)
            {
                foreach (var lane in lanes)
                {
                    if (lane.Centerline == null || lane.Centerline.Length < 2) continue;
                    var elevatedCenterline = new Vector3[lane.Centerline.Length];
                    for (int k = 0; k < lane.Centerline.Length; k++)
                    {
                        elevatedCenterline[k] = lane.Centerline[k] + Vector3.up * (layerElevation + 0.03f);
                    }
                    if (lane.TravelDirection > 0) meta.CachedForwardCenterlines.Add(elevatedCenterline);
                    else meta.CachedBackwardCenterlines.Add(elevatedCenterline);
                }
            }

            references?.RegisterSegment(meta);
            return meta;
        }
    }
}
