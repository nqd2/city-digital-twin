using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    internal struct Obb2D
    {
        public Vector2 Center;
        public Vector2 AxisU;
        public Vector2 AxisV;
        public float SizeU;
        public float SizeV;
        public float Area => SizeU * SizeV;
    }

    /// <summary>
    /// Pure C# building footprint cleaning, winding normalization, minimum-area OBB, and street-facing solver.
    /// </summary>
    internal static class FootprintObbSolver
    {
        public static Vector3[] CleanFootprint(Vector3[] pts)
        {
            var list = new List<Vector3>(pts.Length);
            for (int i = 0; i < pts.Length; i++)
            {
                if (list.Count == 0 || Vector2.Distance(new Vector2(pts[i].x, pts[i].z), new Vector2(list[list.Count - 1].x, list[list.Count - 1].z)) > 0.05f)
                {
                    list.Add(pts[i]);
                }
            }
            if (list.Count > 2 && Vector2.Distance(new Vector2(list[0].x, list[0].z), new Vector2(list[list.Count - 1].x, list[list.Count - 1].z)) < 0.05f)
            {
                list.RemoveAt(list.Count - 1);
            }
            return list.ToArray();
        }

        public static float ComputeSignedAreaXZ(Vector3[] pts)
        {
            float sum = 0f;
            int n = pts.Length;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[(i + 1) % n];
                sum += a.x * b.z - b.x * a.z;
            }
            return sum * 0.5f;
        }

        public static void EnsureCounterClockwiseXZ(Vector3[] pts)
        {
            if (ComputeSignedAreaXZ(pts) < 0f)
            {
                Array.Reverse(pts);
            }
        }

        public static Obb2D ComputeMinimumAreaObb(Vector3[] pts)
        {
            Obb2D best = new Obb2D { SizeU = 1e6f, SizeV = 1e6f };
            int n = pts.Length;

            for (int i = 0; i < n; i++)
            {
                Vector2 p0 = new Vector2(pts[i].x, pts[i].z);
                Vector2 p1 = new Vector2(pts[(i + 1) % n].x, pts[(i + 1) % n].z);
                Vector2 edge = p1 - p0;
                float len = edge.magnitude;
                if (len < 0.01f) continue;

                Vector2 u = edge / len;
                Vector2 v = new Vector2(-u.y, u.x);

                float minU = float.MaxValue, maxU = float.MinValue;
                float minV = float.MaxValue, maxV = float.MinValue;

                for (int k = 0; k < n; k++)
                {
                    Vector2 pk = new Vector2(pts[k].x, pts[k].z);
                    float pu = Vector2.Dot(pk, u);
                    float pv = Vector2.Dot(pk, v);
                    if (pu < minU) minU = pu;
                    if (pu > maxU) maxU = pu;
                    if (pv < minV) minV = pv;
                    if (pv > maxV) maxV = pv;
                }

                float su = maxU - minU;
                float sv = maxV - minV;
                if (su * sv < best.Area)
                {
                    float cu = (minU + maxU) * 0.5f;
                    float cv = (minV + maxV) * 0.5f;
                    best = new Obb2D
                    {
                        Center = u * cu + v * cv,
                        AxisU = u,
                        AxisV = v,
                        SizeU = su,
                        SizeV = sv
                    };
                }
            }

            return best;
        }

        public static Vector2 FindNearestRoadDirection(
            Vector2 buildingCenter,
            Obb2D obb,
            IReadOnlyList<CanonicalRoadSegment> roadSegments)
        {
            if (roadSegments != null && roadSegments.Count > 0)
            {
                float bestDistSq = float.MaxValue;
                Vector2 bestProj = buildingCenter;

                for (int s = 0; s < roadSegments.Count; s++)
                {
                    var seg = roadSegments[s];
                    if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) continue;

                    for (int k = 0; k < seg.Polyline.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                        Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                        Vector2 ab = b - a;
                        float lenSq = ab.sqrMagnitude;
                        if (lenSq < 1e-5f) continue;

                        float t = Mathf.Clamp01(Vector2.Dot(buildingCenter - a, ab) / lenSq);
                        Vector2 proj = a + t * ab;
                        float dSq = (proj - buildingCenter).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestProj = proj;
                        }
                    }
                }

                Vector2 dir = bestProj - buildingCenter;
                if (dir.sqrMagnitude > 0.01f && bestDistSq < 100f * 100f)
                {
                    return dir.normalized;
                }
            }

            return obb.SizeU <= obb.SizeV ? obb.AxisV : obb.AxisU;
        }
    }
}
