using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    internal struct JunctionLayerSurface
    {
        public sbyte Layer;
        public string ObjectName;
        public MeshBlueprint Blueprint;
    }

    /// <summary>
    /// Pure C# junction polygon construction and triangulation via <see cref="IPolygonTriangulator2D"/>.
    /// </summary>
    internal static class JunctionSurfaceBuilder
    {
        public static List<JunctionLayerSurface> BuildJunctionSurfaces(
            CanonicalJunction junction,
            RoadNetworkData data,
            float layerElevationStep,
            RoadWidthTaperSolver taperSolver = null,
            IPolygonTriangulator2D triangulator = null)
        {
            var results = new List<JunctionLayerSurface>();
            if (junction == null || junction.ConnectedSegmentIds == null || junction.ConnectedSegmentIds.Count < 2)
                return results;

            triangulator ??= EarClippingTriangulator2D.Instance;

            var layerGroups = new Dictionary<sbyte, List<ArmEnd>>();
            foreach (var segId in junction.ConnectedSegmentIds)
            {
                if (!data.TryGetSegment(segId, out var segment) || segment.Polyline == null || segment.Polyline.Length < 2)
                    continue;

                sbyte effectiveLayer = BridgeElevationResolver.ResolveEffectiveLayer(segment, data);
                if (!layerGroups.TryGetValue(effectiveLayer, out var group))
                {
                    group = new List<ArmEnd>();
                    layerGroups[effectiveLayer] = group;
                }

                float distStart = Vector3.Distance(segment.StartPosition, junction.Position);
                float distEnd = Vector3.Distance(segment.EndPosition, junction.Position);

                bool atStart = distStart < distEnd;
                Vector3 endPt = atStart ? segment.StartPosition : segment.EndPosition;
                Vector3 dirOut = atStart
                    ? (segment.Polyline[1] - segment.Polyline[0])
                    : (segment.Polyline[segment.Polyline.Length - 2] - segment.Polyline[segment.Polyline.Length - 1]);
                dirOut.y = 0f;
                if (dirOut.sqrMagnitude < 1e-6f) continue;
                dirOut.Normalize();

                Vector3 rightNormal = Vector3.Cross(Vector3.up, dirOut).normalized;

                RoadWidthTaperSolver.GetBaseOffsets(segment, out float leftOff, out float rightOff);
                if (taperSolver != null && taperSolver.TryGetTaper(segment.SegmentId, out var tp))
                {
                    if (atStart && tp.HasStartTaper) { leftOff = tp.StartLeftOff; rightOff = tp.StartRightOff; }
                    else if (!atStart && tp.HasEndTaper) { leftOff = tp.EndLeftOff; rightOff = tp.EndRightOff; }
                }

                // Outgoing from an end node reverses the segment's left/right convention.
                if (!atStart) (leftOff, rightOff) = (rightOff, leftOff);

                group.Add(new ArmEnd
                {
                    EndPt = endPt,
                    DirOut = dirOut,
                    RightPt = endPt + rightNormal * rightOff,
                    LeftPt = endPt - rightNormal * leftOff,
                    MaxHalfWidth = Mathf.Max(leftOff, rightOff)
                });
            }

            foreach (var kvp in layerGroups)
            {
                sbyte layer = kvp.Key;
                var arms = kvp.Value;
                if (arms.Count < 2) continue;

                float layerElevation = layer * layerElevationStep;
                if (arms.Count == 2)
                {
                    var elbowBp = BuildTwoArmElbowSurface(junction.JunctionId, arms[0], arms[1], layerElevation, triangulator);
                    if (elbowBp != null && !elbowBp.IsEmpty)
                    {
                        results.Add(new JunctionLayerSurface
                        {
                            Layer = layer,
                            ObjectName = $"Junction_{junction.JunctionId}_Layer{layer}",
                            Blueprint = elbowBp
                        });
                    }
                    continue;
                }

                var perimeterPoints = new List<Vector3>(arms.Count * 2);
                for (int i = 0; i < arms.Count; i++)
                {
                    perimeterPoints.Add(arms[i].LeftPt);
                    perimeterPoints.Add(arms[i].RightPt);
                }

                if (perimeterPoints.Count < 3) continue;

                Vector3 center = junction.Position;
                perimeterPoints.Sort((a, b) =>
                {
                    float angleA = Mathf.Atan2(a.z - center.z, a.x - center.x);
                    float angleB = Mathf.Atan2(b.z - center.z, b.x - center.x);
                    return angleA.CompareTo(angleB);
                });

                var ring2D = new List<Vector2>(perimeterPoints.Count);
                for (int i = 0; i < perimeterPoints.Count; i++)
                {
                    ring2D.Add(new Vector2(perimeterPoints[i].x, perimeterPoints[i].z));
                }

                var triRes = triangulator.Triangulate(ring2D, null);
                if (!triRes.Success) continue;

                var bp = new MeshBlueprint($"Junction_{junction.JunctionId}_Mesh", triRes.Vertices.Length);
                for (int i = 0; i < triRes.Vertices.Length; i++)
                {
                    Vector2 v = triRes.Vertices[i];
                    bp.Vertices.Add(new Vector3(v.x, layerElevation, v.y));
                    bp.Normals.Add(Vector3.up);
                    bp.Uvs.Add(new Vector2(v.x * 0.1f, v.y * 0.1f));
                }

                for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
                {
                    bp.AddUpwardTriangle(triRes.Triangles[t], triRes.Triangles[t + 1], triRes.Triangles[t + 2]);
                }

                if (!bp.IsEmpty)
                {
                    results.Add(new JunctionLayerSurface
                    {
                        Layer = layer,
                        ObjectName = $"Junction_{junction.JunctionId}_Layer{layer}",
                        Blueprint = bp
                    });
                }
            }

            return results;
        }

        /// <summary>
        /// Builds a flush semicircular asphalt end-cap (and optional bevelled kerb arc) for a true
        /// degree-1 terminal road endpoint so dead-end streets do not terminate with an open edge.
        /// </summary>
        public static void AppendDeadEndCap(
            Vector3 endPt,
            Vector3 dirAwayFromRoad,
            float leftOff,
            float rightOff,
            float layerElevation,
            bool emitKerb,
            MeshBlueprint roadCapTarget,
            MeshBlueprint kerbTarget,
            int arcSegments = 8)
        {
            dirAwayFromRoad.y = 0f;
            if (dirAwayFromRoad.sqrMagnitude < 1e-6f || roadCapTarget == null) return;
            dirAwayFromRoad.Normalize();

            Vector3 rightDir = Vector3.Cross(Vector3.up, dirAwayFromRoad).normalized;
            float halfW = (leftOff + rightOff) * 0.5f;
            if (halfW < 0.25f) return;

            // Keep dead-end projection compact so tight urban alleys do not push into adjacent walls.
            float outDepth = Mathf.Min(halfW, 1.25f);
            Vector3 center = endPt + rightDir * ((rightOff - leftOff) * 0.5f);
            center.y = layerElevation;

            Vector3 prev = center - rightDir * halfW;
            const float kerbWidth = 0.27f;
            const float kerbSlope = 0.08f;
            const float kerbHeight = 0.22f;

            for (int i = 1; i <= arcSegments; i++)
            {
                float angle = Mathf.PI * (i / (float)arcSegments);
                float lateral = -Mathf.Cos(angle) * halfW;
                float forward = Mathf.Sin(angle) * outDepth;
                Vector3 next = center + rightDir * lateral + dirAwayFromRoad * forward;
                next.y = layerElevation;

                AddUpwardTri(roadCapTarget, center, prev, next);

                if (emitKerb && kerbTarget != null)
                {
                    Vector3 outPrev = prev - center;
                    outPrev.y = 0f;
                    outPrev = outPrev.sqrMagnitude > 1e-6f ? outPrev.normalized : dirAwayFromRoad;

                    Vector3 outNext = next - center;
                    outNext.y = 0f;
                    outNext = outNext.sqrMagnitude > 1e-6f ? outNext.normalized : dirAwayFromRoad;

                    Vector3 pSlope = prev + outPrev * kerbSlope + Vector3.up * kerbHeight;
                    Vector3 nSlope = next + outNext * kerbSlope + Vector3.up * kerbHeight;
                    Vector3 pOutTop = prev + outPrev * kerbWidth + Vector3.up * kerbHeight;
                    Vector3 nOutTop = next + outNext * kerbWidth + Vector3.up * kerbHeight;
                    Vector3 pOutBot = prev + outPrev * kerbWidth;
                    Vector3 nOutBot = next + outNext * kerbWidth;

                    AddKerbQuad(prev, pSlope, next, nSlope, kerbTarget);
                    AddKerbQuad(pSlope, pOutTop, nSlope, nOutTop, kerbTarget);
                    AddKerbQuad(pOutTop, pOutBot, nOutTop, nOutBot, kerbTarget);
                }

                prev = next;
            }
        }

        private struct ArmEnd
        {
            public Vector3 EndPt;
            public Vector3 DirOut;
            public Vector3 LeftPt;
            public Vector3 RightPt;
            public float MaxHalfWidth;
        }

        private static MeshBlueprint BuildTwoArmElbowSurface(
            ulong junctionId,
            ArmEnd a,
            ArmEnd b,
            float layerElevation,
            IPolygonTriangulator2D triangulator)
        {
            float maxHW = Mathf.Max(a.MaxHalfWidth, b.MaxHalfWidth);
            Vector3 center = (a.EndPt + b.EndPt) * 0.5f;
            center.y = layerElevation;

            Vector3 aLeft = a.LeftPt; aLeft.y = layerElevation;
            Vector3 aRight = a.RightPt; aRight.y = layerElevation;
            Vector3 bLeft = b.LeftPt; bLeft.y = layerElevation;
            Vector3 bRight = b.RightPt; bRight.y = layerElevation;

            var bp = new MeshBlueprint($"Junction_{junctionId}_Mesh", 8);

            // Check both matching edge pairs for an outer miter intersection (tA > 0, tB > 0
            // along -DirOut toward the corner apex). Straight-through width steps fall back to the 4-gon.
            if (TryComputeOuterMiter(a.RightPt, a.DirOut, b.LeftPt, b.DirOut, maxHW, out Vector3 apex1))
            {
                apex1.y = layerElevation;
                AddUpwardTri(bp, center, aRight, apex1);
                AddUpwardTri(bp, center, apex1, bLeft);
                AddUpwardTri(bp, center, bLeft, aLeft);
                AddUpwardTri(bp, center, aLeft, bRight);
                AddUpwardTri(bp, center, bRight, aRight);
                return bp;
            }

            if (TryComputeOuterMiter(a.LeftPt, a.DirOut, b.RightPt, b.DirOut, maxHW, out Vector3 apex2))
            {
                apex2.y = layerElevation;
                AddUpwardTri(bp, center, aLeft, apex2);
                AddUpwardTri(bp, center, apex2, bRight);
                AddUpwardTri(bp, center, bRight, aRight);
                AddUpwardTri(bp, center, aRight, bLeft);
                AddUpwardTri(bp, center, bLeft, aLeft);
                return bp;
            }

            var perimeter = new List<Vector3>(4) { aLeft, aRight, bLeft, bRight };
            perimeter.Sort((p, q) =>
                Mathf.Atan2(p.z - center.z, p.x - center.x).CompareTo(Mathf.Atan2(q.z - center.z, q.x - center.x)));

            var ring2D = new List<Vector2>(4);
            for (int i = 0; i < perimeter.Count; i++)
                ring2D.Add(new Vector2(perimeter[i].x, perimeter[i].z));

            var triRes = triangulator.Triangulate(ring2D, null);
            if (!triRes.Success) return null;

            for (int i = 0; i < triRes.Vertices.Length; i++)
            {
                Vector2 v = triRes.Vertices[i];
                bp.Vertices.Add(new Vector3(v.x, layerElevation, v.y));
                bp.Normals.Add(Vector3.up);
                bp.Uvs.Add(new Vector2(v.x * 0.1f, v.y * 0.1f));
            }
            for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
            {
                bp.AddUpwardTriangle(triRes.Triangles[t], triRes.Triangles[t + 1], triRes.Triangles[t + 2]);
            }
            return bp;
        }

        private static bool TryComputeOuterMiter(
            Vector3 edgeA,
            Vector3 dirOutA,
            Vector3 edgeB,
            Vector3 dirOutB,
            float maxHalfWidth,
            out Vector3 apex)
        {
            apex = Vector3.zero;
            float dot = dirOutA.x * dirOutB.x + dirOutA.z * dirOutB.z;
            if (dot < -0.96f || dot > 0.94f) return false;

            // Solve edgeA - tA * dirOutA = edgeB - tB * dirOutB
            Vector2 rA = new Vector2(-dirOutA.x, -dirOutA.z);
            Vector2 rB = new Vector2(-dirOutB.x, -dirOutB.z);
            float denom = rA.x * rB.y - rA.y * rB.x;
            if (Mathf.Abs(denom) < 0.08f) return false;

            Vector2 d = new Vector2(edgeB.x - edgeA.x, edgeB.z - edgeA.z);
            float tA = (d.x * rB.y - d.y * rB.x) / denom;
            float tB = (d.x * rA.y - d.y * rA.x) / denom;
            if (tA <= 0.05f || tB <= 0.05f) return false;

            float maxReach = Mathf.Max(2.5f, maxHalfWidth * 3.0f);
            float clampLen = Mathf.Max(tA, tB);
            if (clampLen > maxReach)
            {
                float scale = maxReach / clampLen;
                tA *= scale;
                tB *= scale;
                Vector2 pA = new Vector2(edgeA.x, edgeA.z) + rA * tA;
                Vector2 pB = new Vector2(edgeB.x, edgeB.z) + rB * tB;
                apex = new Vector3((pA.x + pB.x) * 0.5f, 0f, (pA.y + pB.y) * 0.5f);
                return true;
            }

            Vector2 hit = new Vector2(edgeA.x, edgeA.z) + rA * tA;
            apex = new Vector3(hit.x, 0f, hit.y);
            return true;
        }

        private static void AddUpwardTri(MeshBlueprint bp, Vector3 v0, Vector3 v1, Vector3 v2)
        {
            Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
            if (cross.sqrMagnitude < 1e-8f) return;

            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(v0); bp.Vertices.Add(v1); bp.Vertices.Add(v2);
            bp.Normals.Add(Vector3.up); bp.Normals.Add(Vector3.up); bp.Normals.Add(Vector3.up);
            bp.Uvs.Add(new Vector2(v0.x * 0.1f, v0.z * 0.1f));
            bp.Uvs.Add(new Vector2(v1.x * 0.1f, v1.z * 0.1f));
            bp.Uvs.Add(new Vector2(v2.x * 0.1f, v2.z * 0.1f));
            bp.AddUpwardTriangle(baseIdx, baseIdx + 1, baseIdx + 2);
        }

        private static void AddKerbQuad(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, MeshBlueprint bp)
        {
            Vector3 n = Vector3.Cross(b0 - a0, a1 - a0);
            if (n.sqrMagnitude < 1e-8f) n = Vector3.up;
            else n.Normalize();

            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(a0); bp.Vertices.Add(a1); bp.Vertices.Add(b0); bp.Vertices.Add(b1);
            bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n);
            bp.Uvs.Add(new Vector2(a0.x * 0.5f, a0.z * 0.5f));
            bp.Uvs.Add(new Vector2(a1.x * 0.5f, a1.z * 0.5f));
            bp.Uvs.Add(new Vector2(b0.x * 0.5f, b0.z * 0.5f));
            bp.Uvs.Add(new Vector2(b1.x * 0.5f, b1.z * 0.5f));
            var tris = bp.GetSubmeshTriangles(0);
            tris.Add(baseIdx + 0); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
            tris.Add(baseIdx + 1); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
        }
    }
}
