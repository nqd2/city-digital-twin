using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Shared pure XZ 2D geometry helpers used across Roads, Sidewalks, Buildings, and Environment builders.
    /// </summary>
    internal static class PolylineMath2D
    {
        public static List<Vector3> SamplePolyline(Vector3[] polyline, float spacing)
        {
            var result = new List<Vector3>();
            if (polyline == null || polyline.Length == 0) return result;

            result.Add(polyline[0]);
            float accumulatedDist = 0f;

            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 p0 = polyline[i - 1];
                Vector3 p1 = polyline[i];
                float segLen = Vector3.Distance(p0, p1);

                if (segLen <= 0.001f) continue;

                while (accumulatedDist + segLen >= spacing)
                {
                    float remain = spacing - accumulatedDist;
                    float t = remain / segLen;
                    Vector3 interp = Vector3.Lerp(p0, p1, t);
                    result.Add(interp);

                    p0 = interp;
                    segLen = Vector3.Distance(p0, p1);
                    accumulatedDist = 0f;
                }

                accumulatedDist += segLen;
            }

            if (Vector3.Distance(result[result.Count - 1], polyline[polyline.Length - 1]) > 0.1f)
            {
                result.Add(polyline[polyline.Length - 1]);
            }

            return result;
        }

        public static List<Vector3> ResamplePolyline(Vector3[] polyline, float spacing)
        {
            var result = new List<Vector3>();
            if (polyline == null || polyline.Length == 0) return result;

            result.Add(polyline[0]);
            float acc = 0f;
            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 p0 = polyline[i - 1];
                Vector3 p1 = polyline[i];
                float len = Vector3.Distance(p0, p1);
                if (len < 0.01f) continue;

                while (acc + len >= spacing)
                {
                    float t = (spacing - acc) / len;
                    Vector3 interp = Vector3.Lerp(p0, p1, t);
                    result.Add(interp);
                    p0 = interp;
                    len = Vector3.Distance(p0, p1);
                    acc = 0f;
                }
                acc += len;
            }

            if (Vector3.Distance(result[result.Count - 1], polyline[polyline.Length - 1]) > 0.1f)
            {
                result.Add(polyline[polyline.Length - 1]);
            }
            return result;
        }

        public static Vector3[] SimplifyMicroJogs(Vector3[] polyline)
        {
            if (polyline == null || polyline.Length <= 2) return polyline;
            var pts = new List<Vector3>(polyline.Length);
            pts.Add(polyline[0]);

            for (int i = 1; i < polyline.Length - 1; i++)
            {
                Vector3 prev = pts[pts.Count - 1];
                Vector3 cur = polyline[i];
                Vector3 next = polyline[i + 1];

                Vector3 d0 = cur - prev; d0.y = 0f;
                Vector3 d1 = next - cur; d1.y = 0f;
                float l0 = d0.magnitude;
                float l1 = d1.magnitude;
                if (l0 < 0.15f) continue;

                if (l1 > 0.15f)
                {
                    float dot = Vector3.Dot(d0 / l0, d1 / l1);
                    if ((l0 < 3.5f || l1 < 3.5f) && dot < 0.35f)
                    {
                        Vector3 span = next - prev; span.y = 0f;
                        if (span.magnitude >= 1.5f)
                            continue;
                    }
                }
                pts.Add(cur);
            }
            pts.Add(polyline[polyline.Length - 1]);
            return pts.ToArray();
        }

        public static float SignedAreaXZ(Vector3[] ring)
        {
            if (ring == null || ring.Length < 3) return 0f;
            double sum = 0.0;
            for (int i = 0; i < ring.Length; i++)
            {
                Vector3 a = ring[i];
                Vector3 b = ring[(i + 1) % ring.Length];
                sum += (double)a.x * b.z - (double)b.x * a.z;
            }
            return (float)(0.5 * sum);
        }

        public static bool IsPointInPolygonXZ(Vector2 p, Vector3[] poly)
        {
            if (poly == null || poly.Length < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].z > p.y) != (poly[j].z > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].z) / ((poly[j].z - poly[i].z) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        public static bool IsPointInPolygon2D(Vector2 p, IReadOnlyList<Vector2> poly)
        {
            if (poly == null || poly.Count < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if (((poly[i].y > p.y) != (poly[j].y > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / ((poly[j].y - poly[i].y) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        public static float DistSqPointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + t * ab;
            return (p - proj).sqrMagnitude;
        }

        public static bool RaySegmentIntersect2D(Vector2 origin, Vector2 dir, Vector2 a, Vector2 b, out float t)
        {
            t = float.MaxValue;
            Vector2 s = b - a;
            float denom = dir.x * s.y - dir.y * s.x;
            if (Mathf.Abs(denom) < 1e-6f) return false;
            Vector2 diff = a - origin;
            float rayT = (diff.x * s.y - diff.y * s.x) / denom;
            float segU = (diff.x * dir.y - diff.y * dir.x) / denom;
            if (rayT >= 0f && segU >= 0f && segU <= 1f)
            {
                t = rayT;
                return true;
            }
            return false;
        }

        public static Vector3 EvaluateCubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return (u * u * u) * p0
                 + (3f * u * u * t) * p1
                 + (3f * u * t * t) * p2
                 + (t * t * t) * p3;
        }

        public static Vector3 EvaluateCubicBezierTangent(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return 3f * u * u * (p1 - p0)
                 + 6f * u * t * (p2 - p1)
                 + 3f * t * t * (p3 - p2);
        }

        public static Vector3 FlattenNormalize(Vector3 v)
        {
            v.y = 0f;
            float sq = v.sqrMagnitude;
            return sq > 1e-6f ? v / Mathf.Sqrt(sq) : Vector3.zero;
        }

        public static float ComputePolylineLengthXZ(Vector3[] poly)
        {
            if (poly == null || poly.Length < 2) return 0f;
            float sum = 0f;
            for (int i = 1; i < poly.Length; i++)
            {
                Vector3 d = poly[i] - poly[i - 1];
                d.y = 0f;
                sum += d.magnitude;
            }
            return sum;
        }

        public static float SqrDistXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        public static Vector2[] ToXZ(Vector3[] pts)
        {
            if (pts == null) return null;
            var res = new Vector2[pts.Length];
            for (int i = 0; i < pts.Length; i++)
                res[i] = new Vector2(pts[i].x, pts[i].z);
            return res;
        }
    }
}
