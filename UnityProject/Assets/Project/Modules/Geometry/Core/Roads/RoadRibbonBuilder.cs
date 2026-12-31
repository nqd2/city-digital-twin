using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Pure C# road ribbon mesh blueprint builder with smooth width taper support.
    /// </summary>
    internal static class RoadRibbonBuilder
    {
        internal static bool IsVehicular(RoadClass roadClass) =>
            roadClass != RoadClass.Pedestrian && roadClass != RoadClass.Footway &&
            roadClass != RoadClass.Cycleway && roadClass != RoadClass.Track && roadClass != RoadClass.Other;

        internal static Vector3 RightAt(List<Vector3> points, int i)
        {
            Vector3 forward;
            if (i == 0) forward = (points[1] - points[0]).normalized;
            else if (i == points.Count - 1) forward = (points[i] - points[i - 1]).normalized;
            else forward = ((points[i] - points[i - 1]).normalized + (points[i + 1] - points[i]).normalized).normalized;
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            return Vector3.Cross(Vector3.up, forward).normalized;
        }

        // The canonical junction registry is keyed by (node, raw layer), so it cannot supply an
        // elbow where a street-level water bridge meets its approach. Only the deck owner fills
        // the outside wedge between the two end sections, even when the approach is in the halo.
        internal static void JoinBridgeApproaches(MeshBlueprint mesh, int firstVertex,
            CanonicalRoadSegment bridge, IReadOnlyList<CanonicalRoadSegment> context, float spacing)
        {
            if (!bridge.IsBridge || bridge.Layer != 1 || !IsVehicular(bridge.RoadClass)) return;
            int lastPair = mesh.Vertices.Count - 2;
            Join(firstVertex, true);
            Join(lastPair, false);

            void Join(int pair, bool bridgeStarts)
            {
                Vector3 center = bridgeStarts ? bridge.StartPosition : bridge.EndPosition;
                Vector3 across = (mesh.Vertices[pair + 1] - mesh.Vertices[pair]).normalized;
                if (!TryGetBridgeCorner(bridge, bridgeStarts, across, context, spacing, out var tip)) return;
                int edge = Vector3.Dot(across, tip - center) > 0f ? pair + 1 : pair;
                int index = mesh.Vertices.Count;
                mesh.Vertices.Add(center);
                mesh.Vertices.Add(tip);
                mesh.Normals.Add(Vector3.up);
                mesh.Normals.Add(Vector3.up);
                mesh.Uvs.Add((mesh.Uvs[pair] + mesh.Uvs[pair + 1]) * 0.5f);
                mesh.Uvs.Add(mesh.Uvs[edge] + Vector2.up * (bridgeStarts ? -0.1f : 0.1f) * Vector3.Distance(tip, mesh.Vertices[edge]));
                mesh.AddUpwardTriangle(index, edge, index + 1);
            }
        }

        private const float BridgeApproachConnectTolSq = 2.25f; // 1.5 m XZ endpoint tolerance matching BridgeElevationResolver
        private const float BridgeApproachDotTieTol = 1e-5f;

        private struct BridgeApproachCandidate
        {
            public float Dot;
            public long SegmentId;
            public Vector3 Corner;
        }

        internal static bool TryGetBridgeCorner(CanonicalRoadSegment bridge, bool atStart, Vector3 across,
            IReadOnlyList<CanonicalRoadSegment> context, float spacing, out Vector3 corner)
        {
            corner = default;
            if (bridge?.Polyline == null || bridge.Polyline.Length < 2 || context == null || context.Count == 0)
                return false;

            ulong node = atStart ? bridge.StartNodeId : bridge.EndNodeId;
            Vector3 center = atStart ? bridge.StartPosition : bridge.EndPosition;
            Vector3 intoDeck = Vector3.Cross(across, Vector3.up) * (atStart ? 1f : -1f);
            Vector2 intoDeck2 = new Vector2(intoDeck.x, intoDeck.z);
            if (intoDeck2.sqrMagnitude < 1e-6f) return false;
            intoDeck2.Normalize();

            if (node != 0 && TryFindBestBridgeApproach(bridge, node, center, across, intoDeck2, context, spacing, useNodeIds: true, out corner))
                return true;

            return TryFindBestBridgeApproach(bridge, node, center, across, intoDeck2, context, spacing, useNodeIds: false, out corner);
        }

        private static bool TryFindBestBridgeApproach(
            CanonicalRoadSegment bridge,
            ulong node,
            Vector3 center,
            Vector3 across,
            Vector2 intoDeck2,
            IReadOnlyList<CanonicalRoadSegment> context,
            float spacing,
            bool useNodeIds,
            out Vector3 corner)
        {
            corner = default;
            List<BridgeApproachCandidate> candidates = null;

            for (int r = 0; r < context.Count; r++)
            {
                var road = context[r];
                if (road?.Polyline == null || road.Polyline.Length < 2 || road.SegmentId == bridge.SegmentId ||
                    road.Layer != 0 || road.IsTunnel || !IsVehicular(road.RoadClass))
                    continue;

                bool matchStart;
                bool matchEnd;
                if (useNodeIds)
                {
                    matchStart = node == road.StartNodeId;
                    matchEnd = node == road.EndNodeId;
                }
                else
                {
                    matchStart = PolylineMath2D.SqrDistXZ(center, road.StartPosition) <= BridgeApproachConnectTolSq;
                    matchEnd = PolylineMath2D.SqrDistXZ(center, road.EndPosition) <= BridgeApproachConnectTolSq;
                }

                if (!matchStart && !matchEnd) continue;

                var points = PolylineMath2D.ResamplePolyline(road.Polyline, spacing);
                if (points.Count < 2) continue;

                RoadWidthTaperSolver.GetBaseOffsets(road, out float leftWidth, out float rightWidth);

                if (matchStart)
                    TryCollectBridgeApproachCandidate(road.SegmentId, true, points, center, across, intoDeck2, leftWidth, rightWidth, ref candidates);
                if (matchEnd)
                    TryCollectBridgeApproachCandidate(road.SegmentId, false, points, center, across, intoDeck2, leftWidth, rightWidth, ref candidates);
            }

            if (candidates == null || candidates.Count == 0) return false;

            float minDot = candidates[0].Dot;
            for (int i = 1; i < candidates.Count; i++)
            {
                if (candidates[i].Dot < minDot) minDot = candidates[i].Dot;
            }

            int bestIdx = -1;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Dot > minDot + BridgeApproachDotTieTol) continue;
                if (bestIdx < 0 || candidates[i].SegmentId < candidates[bestIdx].SegmentId)
                    bestIdx = i;
            }

            if (bestIdx < 0) return false;
            corner = candidates[bestIdx].Corner;
            return true;
        }

        private static void TryCollectBridgeApproachCandidate(
            long segmentId,
            bool roadStarts,
            List<Vector3> points,
            Vector3 center,
            Vector3 across,
            Vector2 intoDeck2,
            float leftWidth,
            float rightWidth,
            ref List<BridgeApproachCandidate> candidates)
        {
            Vector3 right = RightAt(points, roadStarts ? 0 : points.Count - 1);
            Vector3 away = Vector3.Cross(right, Vector3.up) * (roadStarts ? 1f : -1f);
            Vector2 away2 = new Vector2(away.x, away.z);
            if (away2.sqrMagnitude < 1e-6f) return;
            away2.Normalize();

            // Only a shallow continuation, not a crossing street or a parallel road nearby.
            float dot = Vector2.Dot(intoDeck2, away2);
            float turn = Vector3.Dot(across, away);
            if (dot > -0.96f || Mathf.Abs(turn) < 0.001f) return;

            bool outerRight = Vector3.Dot(across, right) * turn < 0f;
            Vector3 candidateCorner = center + right * (outerRight ? rightWidth : -leftWidth);
            if (candidates == null) candidates = new List<BridgeApproachCandidate>(2);
            candidates.Add(new BridgeApproachCandidate
            {
                Dot = dot,
                SegmentId = segmentId,
                Corner = candidateCorner
            });
        }

        public static MeshBlueprint BuildMultiRunRibbonBlueprint(
            string meshName,
            List<List<Vector3>> runs,
            float leftOffset,
            float rightOffset,
            float layerElevation,
            RoadWidthTaperSolver taperSolver = null,
            long segmentId = 0L)
        {
            var blueprint = new MeshBlueprint(meshName);
            var vertices = blueprint.Vertices;
            var uvs = blueprint.Uvs;
            var normals = blueprint.Normals;
            var indices = blueprint.GetSubmeshTriangles(0);

            bool useTaper = taperSolver != null && segmentId != 0L && taperSolver.HasTaper(segmentId);

            foreach (var sampledPoints in runs)
            {
                if (sampledPoints == null || sampledPoints.Count < 2) continue;

                float totalRunLen = 0f;
                for (int k = 1; k < sampledPoints.Count; k++)
                    totalRunLen += Vector3.Distance(sampledPoints[k - 1], sampledPoints[k]);

                Vector3 prevRight = Vector3.zero;
                Vector3 prevLeft = Vector3.zero;
                Vector3 prevCenter = Vector3.zero;
                float prevLeftOff = leftOffset;
                float prevRightOff = rightOffset;
                float distAlong = 0f;

                for (int i = 0; i < sampledPoints.Count; i++)
                {
                    Vector3 current = sampledPoints[i];
                    current.y += layerElevation;

                    if (i > 0)
                    {
                        distAlong += Vector3.Distance(prevCenter, current);
                    }

                    float curLeftOff = leftOffset;
                    float curRightOff = rightOffset;
                    if (useTaper)
                    {
                        taperSolver.EvaluateOffsets(segmentId, distAlong, totalRunLen, leftOffset, rightOffset, out curLeftOff, out curRightOff);
                    }

                    Vector3 rightNormal = RightAt(sampledPoints, i);
                    Vector3 rightPt = current + rightNormal * curRightOff;
                    Vector3 leftPt = current - rightNormal * curLeftOff;

                    if (i > 0)
                    {
                        int baseIdx = vertices.Count;
                        float segLen = Vector3.Distance(prevCenter, current);
                        float vCoord0 = (distAlong - segLen) * 0.1f;
                        float vCoord1 = distAlong * 0.1f;

                        vertices.Add(prevLeft);
                        vertices.Add(prevRight);
                        vertices.Add(leftPt);
                        vertices.Add(rightPt);

                        uvs.Add(new Vector2(-prevLeftOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(prevRightOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(-curLeftOff * 0.1f, vCoord1));
                        uvs.Add(new Vector2(curRightOff * 0.1f, vCoord1));

                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);

                        indices.Add(baseIdx);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 1);

                        indices.Add(baseIdx + 1);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 3);
                    }

                    prevCenter = current;
                    prevRight = rightPt;
                    prevLeft = leftPt;
                    prevLeftOff = curLeftOff;
                    prevRightOff = curRightOff;
                }
            }

            return blueprint;
        }
    }
}
