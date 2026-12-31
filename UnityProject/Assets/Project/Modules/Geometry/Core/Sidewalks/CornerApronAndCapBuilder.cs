using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    /// <summary>
    /// Pure C# builder for flat sidewalk/kerb end-caps and flush asphalt corner/median aprons (y = -0.002m).
    /// </summary>
    internal static class CornerApronAndCapBuilder
    {
        public const float ApronElevationY = -0.002f;

        public static void EmitCornerApexApron(
            EndpointPair pair,
            float turnDot,
            int segments,
            Vector3[] innerPts,
            Vector3[] outDirs,
            MeshBlueprint apron)
        {
            if (turnDot >= 0.80f || apron == null) return;

            Vector3 delta = pair.P3 - pair.P0; delta.y = 0f;
            float denom = pair.F0.x * pair.F1.z - pair.F0.z * pair.F1.x;
            Vector3 apex = Vector3.zero;
            bool hasApex = false;

            if (Mathf.Abs(denom) > 0.12f)
            {
                float t0 = (delta.x * pair.F1.z - delta.z * pair.F1.x) / denom;
                float t1 = (pair.F0.x * delta.z - pair.F0.z * delta.x) / denom;
                if (t0 > 0.05f && t1 > 0.05f && t0 < 12.0f && t1 < 12.0f)
                {
                    apex = pair.P0 + pair.F0 * t0;
                    Vector3 midOut = PolylineMath2D.FlattenNormalize(outDirs[segments / 2]);
                    apex -= midOut * 0.45f;
                    apex.y = ApronElevationY;
                    hasApex = Vector3.Dot(apex - innerPts[segments / 2], midOut) < 0.05f;
                }
            }

            if (!hasApex) return;

            for (int i = 0; i < segments; i++)
            {
                Vector3 a = innerPts[i] + outDirs[i] * 0.14f; a.y = ApronElevationY;
                Vector3 b = innerPts[i + 1] + outDirs[i + 1] * 0.14f; b.y = ApronElevationY;
                AddUpwardApronTriangle(apex, a, b, apron);
            }
        }

        public static void CapOpenEndpoints(
            List<RunEndpoint> endpoints,
            List<VehicularRoadRef> vehicularRoads,
            MeshBlueprint kerb,
            MeshBlueprint walk,
            MeshBlueprint apron,
            float kerbHeight = SidewalkMetrics.KerbHeight,
            float skirtBottomY = 0f)
        {
            for (int i = 0; i < endpoints.Count; i++)
            {
                var e = endpoints[i];
                if (e.Used || e.IsVirtualAnchor) continue;

                Vector3 n = e.TangentOut;
                Vector3 b0 = e.EdgePos + Vector3.up * skirtBottomY;
                Vector3 b1 = e.EdgePos + e.OutDir * SidewalkMetrics.KerbWidth + Vector3.up * skirtBottomY;
                Vector3 t0 = e.EdgePos + e.OutDir * SidewalkMetrics.KerbSlopeRun + Vector3.up * kerbHeight;
                Vector3 t1 = e.EdgePos + e.OutDir * SidewalkMetrics.KerbWidth + Vector3.up * kerbHeight;

                AddCapQuad(b0, b1, t0, t1, n, kerb);

                Vector3 wInBot = b1;
                Vector3 wOutBot = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth) + Vector3.up * skirtBottomY;
                Vector3 wInTop = t1;
                Vector3 wOutTop = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth) + Vector3.up * kerbHeight;
                AddCapQuad(wInBot, wOutBot, wInTop, wOutTop, n, walk);

                if (apron != null)
                {
                    Vector3 probe3 = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth * 0.5f) + e.TangentOut * 1.4f;
                    Vector2 probe2 = new Vector2(probe3.x, probe3.z);
                    Vector3 sideProbe3 = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth + 1.2f);
                    Vector2 sideProbe2 = new Vector2(sideProbe3.x, sideProbe3.z);
                    bool facesRoadOrMedian = SidewalkRoadClearanceIndex.IsPointOnVehicularRef(probe2, e.SegmentId, vehicularRoads, 1.2f)
                                          || SidewalkRoadClearanceIndex.IsPointOnVehicularRef(sideProbe2, e.SegmentId, vehicularRoads, 1.0f);
                    if (facesRoadOrMedian)
                    {
                        Vector3 pIn0 = e.EdgePos - e.OutDir * 0.15f - e.TangentOut * 0.15f; pIn0.y = ApronElevationY;
                        Vector3 pOut0 = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth + 0.15f) - e.TangentOut * 0.15f; pOut0.y = ApronElevationY;
                        Vector3 pIn1 = e.EdgePos - e.OutDir * 0.15f + e.TangentOut * 1.55f; pIn1.y = ApronElevationY;
                        Vector3 pOut1 = e.EdgePos + e.OutDir * (SidewalkMetrics.KerbWidth + e.WalkWidth + 0.15f) + e.TangentOut * 1.55f; pOut1.y = ApronElevationY;
                        AddUpwardApronTriangle(pIn0, pOut0, pIn1, apron);
                        AddUpwardApronTriangle(pOut0, pOut1, pIn1, apron);
                    }
                }
            }
        }

        private static void AddUpwardApronTriangle(Vector3 v0, Vector3 v1, Vector3 v2, MeshBlueprint bp)
        {
            Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
            if (cross.sqrMagnitude < 1e-6f) return;
            if (cross.y < 0f)
            {
                Vector3 tmp = v1;
                v1 = v2;
                v2 = tmp;
            }
            int idx = bp.Vertices.Count;
            bp.Vertices.Add(v0); bp.Vertices.Add(v1); bp.Vertices.Add(v2);
            bp.Normals.Add(Vector3.up); bp.Normals.Add(Vector3.up); bp.Normals.Add(Vector3.up);
            bp.Uvs.Add(new Vector2(v0.x * 0.1f, v0.z * 0.1f));
            bp.Uvs.Add(new Vector2(v1.x * 0.1f, v1.z * 0.1f));
            bp.Uvs.Add(new Vector2(v2.x * 0.1f, v2.z * 0.1f));
            var tris = bp.GetSubmeshTriangles(0);
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
        }

        private static void AddCapQuad(
            Vector3 bl, Vector3 br, Vector3 tl, Vector3 tr, Vector3 normal,
            MeshBlueprint bp)
        {
            int idx = bp.Vertices.Count;
            bp.Vertices.Add(bl); bp.Vertices.Add(br); bp.Vertices.Add(tl); bp.Vertices.Add(tr);
            bp.Normals.Add(normal); bp.Normals.Add(normal); bp.Normals.Add(normal); bp.Normals.Add(normal);
            bp.Uvs.Add(new Vector2(0f, 0f)); bp.Uvs.Add(new Vector2(1f, 0f));
            bp.Uvs.Add(new Vector2(0f, 0.22f)); bp.Uvs.Add(new Vector2(1f, 0.22f));

            var tris = bp.GetSubmeshTriangles(0);
            bool flip = Vector3.Dot(Vector3.Cross(tl - bl, br - bl), normal) < 0f;
            if (flip)
            {
                tris.Add(idx + 0); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx + 1); tris.Add(idx + 3); tris.Add(idx + 2);
            }
            else
            {
                tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
                tris.Add(idx + 1); tris.Add(idx + 2); tris.Add(idx + 3);
            }
        }
    }
}
