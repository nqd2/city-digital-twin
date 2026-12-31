using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Builds <see cref="CanonicalJunction"/>s, lane-to-lane successor links, and cubic Bézier turn paths.
    /// </summary>
    internal static class JunctionBuilder
    {
        public static void BuildJunctions(
            RoadNetworkData network,
            Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>> nodeJunctionRegistry,
            IReadOnlyDictionary<ulong, JunctionNodeInput> junctionNodes)
        {
            if (network == null || nodeJunctionRegistry == null || junctionNodes == null) return;

            Dictionary<ulong, List<TurnRestriction>> restrictionsByViaNode = BuildRestrictionsByViaNode(network.Restrictions);

            foreach (var kvp in nodeJunctionRegistry)
            {
                ulong nodeId = kvp.Key.nodeId;
                sbyte layer = kvp.Key.layer;
                var connectedSegs = kvp.Value;

                // A junction requires 2 or more connected segments sharing the same grade layer
                if (connectedSegs.Count < 2) continue;

                if (!junctionNodes.TryGetValue(nodeId, out JunctionNodeInput juncNode)) continue;

                var junction = new CanonicalJunction
                {
                    JunctionId = nodeId,
                    OsmNodeId = nodeId,
                    Position = juncNode.Position,
                    Layer = layer,
                    ControlType = juncNode.ControlType,
                    SignalCycleTime = 60.0f
                };

                var incomingLanes = new List<CanonicalLane>();
                var outgoingLanes = new List<CanonicalLane>();

                CollectJunctionLanes(network, nodeId, connectedSegs, junction, incomingLanes, outgoingLanes);
                List<TurnRestriction> nodeRestrictions = null;
                restrictionsByViaNode?.TryGetValue(nodeId, out nodeRestrictions);
                ConnectLegalTurns(nodeRestrictions, nodeId, junction, incomingLanes, outgoingLanes);

                network.Junctions.Add(junction);
            }
        }

        private static void CollectJunctionLanes(
            RoadNetworkData network,
            ulong nodeId,
            List<CanonicalRoadSegment> connectedSegs,
            CanonicalJunction junction,
            List<CanonicalLane> incomingLanes,
            List<CanonicalLane> outgoingLanes)
        {
            foreach (var seg in connectedSegs)
            {
                if (!junction.ConnectedSegmentIds.Contains(seg.SegmentId))
                {
                    junction.ConnectedSegmentIds.Add(seg.SegmentId);
                }

                // Forward lanes
                foreach (var fwdLaneId in seg.ForwardLaneIds)
                {
                    if (network.TryGetLane(fwdLaneId, out CanonicalLane fwdLane))
                    {
                        if (seg.EndNodeId == nodeId)
                        {
                            incomingLanes.Add(fwdLane);
                            junction.IncomingLaneIds.Add(fwdLane.LaneId);
                        }
                        if (seg.StartNodeId == nodeId)
                        {
                            outgoingLanes.Add(fwdLane);
                            junction.OutgoingLaneIds.Add(fwdLane.LaneId);
                        }
                    }
                }

                // Backward lanes (travel from EndNode to StartNode)
                foreach (var bwdLaneId in seg.BackwardLaneIds)
                {
                    if (network.TryGetLane(bwdLaneId, out CanonicalLane bwdLane))
                    {
                        if (seg.StartNodeId == nodeId)
                        {
                            incomingLanes.Add(bwdLane);
                            junction.IncomingLaneIds.Add(bwdLane.LaneId);
                        }
                        if (seg.EndNodeId == nodeId)
                        {
                            outgoingLanes.Add(bwdLane);
                            junction.OutgoingLaneIds.Add(bwdLane.LaneId);
                        }
                    }
                }
            }
        }

        private static Dictionary<ulong, List<TurnRestriction>> BuildRestrictionsByViaNode(
            IReadOnlyList<TurnRestriction> restrictions)
        {
            if (restrictions == null || restrictions.Count == 0) return null;

            var index = new Dictionary<ulong, List<TurnRestriction>>();
            for (int i = 0; i < restrictions.Count; i++)
            {
                TurnRestriction r = restrictions[i];
                if (r == null) continue;

                if (!index.TryGetValue(r.ViaNodeId, out List<TurnRestriction> list))
                {
                    list = new List<TurnRestriction>(2);
                    index[r.ViaNodeId] = list;
                }
                list.Add(r);
            }

            return index;
        }

        private static void ConnectLegalTurns(
            IReadOnlyList<TurnRestriction> nodeRestrictions,
            ulong nodeId,
            CanonicalJunction junction,
            List<CanonicalLane> incomingLanes,
            List<CanonicalLane> outgoingLanes)
        {
            foreach (var inLane in incomingLanes)
            {
                Vector3 inForward = inLane.ExitForward;

                foreach (var outLane in outgoingLanes)
                {
                    // Disallow immediate U-turns on same segment
                    if (inLane.ParentSegmentId == outLane.ParentSegmentId) continue;

                    // Check turn restriction relations (T-09)
                    if (nodeRestrictions != null &&
                        TurnRestrictionResolver.IsTurnRestricted(nodeRestrictions, nodeId, inLane.OsmWayId, outLane.OsmWayId))
                    {
                        continue;
                    }

                    // Check turn direction mask
                    Vector3 outForward = outLane.EntryForward;
                    float angle = Vector3.SignedAngle(inForward, outForward, Vector3.up);
                    TurnDirection maneuver = AngleToTurnDirection(angle);

                    if (inLane.TurnMask != TurnDirection.None && inLane.TurnMask != TurnDirection.All)
                    {
                        if ((inLane.TurnMask & maneuver) == 0)
                        {
                            continue;
                        }
                    }

                    if (!inLane.SuccessorLaneIds.Contains(outLane.LaneId))
                    {
                        inLane.SuccessorLaneIds.Add(outLane.LaneId);
                    }
                    if (!outLane.PredecessorLaneIds.Contains(inLane.LaneId))
                    {
                        outLane.PredecessorLaneIds.Add(inLane.LaneId);
                    }

                    // Generate cubic connection curve through intersection
                    Vector3 p0 = inLane.ExitPosition;
                    Vector3 p3 = outLane.EntryPosition;
                    float dist = Vector3.Distance(p0, p3) * 0.4f;
                    Vector3 p1 = p0 + inForward * dist;
                    Vector3 p2 = p3 - outForward * dist;
                    Vector3[] curve = GenerateBezierCurve(p0, p1, p2, p3, 6);

                    junction.TurnConnections.Add(new LaneTurnConnection
                    {
                        ConnectionId = LaneTurnConnection.GenerateId(inLane.LaneId, outLane.LaneId),
                        FromLaneId = inLane.LaneId,
                        ToLaneId = outLane.LaneId,
                        TurnType = maneuver,
                        CurveGeometry = curve,
                        Length = LaneTopologyBuilder.ComputePolylineLength(curve)
                    });
                }
            }
        }

        public static Vector3[] GenerateBezierCurve(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, int segments)
        {
            Vector3[] pts = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                float u = 1f - t;
                pts[i] = u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
            }
            return pts;
        }

        public static TurnDirection AngleToTurnDirection(float signedAngle)
        {
            if (signedAngle < -120f) return TurnDirection.SharpLeft;
            if (signedAngle < -45f) return TurnDirection.Left;
            if (signedAngle < -15f) return TurnDirection.SlightLeft;
            if (signedAngle <= 15f) return TurnDirection.Straight;
            if (signedAngle <= 45f) return TurnDirection.SlightRight;
            if (signedAngle <= 120f) return TurnDirection.Right;
            return TurnDirection.SharpRight;
        }
    }
}
