using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Low-level watertight pure-C# parametric mesh primitives and polyline/ring geometry
    /// helpers shared by <see cref="FeatureMeshBuilder"/>.
    /// Zero UnityEngine.Mesh / GameObject / RNG calls.
    /// </summary>
    internal static class FeatureMeshPrimitives
    {
        // ============================================================
        // Low-level watertight pure-C# parametric primitives
        // ============================================================

        internal static void AddArchPortal(MeshBlueprint bp, Vector3 center, Vector3 forward, float width, float height, float depth)
        {
            Vector3 f = FlattenNorm(forward);
            float yaw = Mathf.Atan2(f.x, f.z);
            float pierW = Mathf.Max(0.8f, width * 0.14f);
            float halfSpan = width * 0.5f;
            float archBaseH = height * 0.62f;

            AddBox(bp, center + RotateY(new Vector3(-halfSpan, archBaseH * 0.5f, 0f), yaw), new Vector3(pierW, archBaseH, depth), yaw);
            AddBox(bp, center + RotateY(new Vector3(halfSpan, archBaseH * 0.5f, 0f), yaw), new Vector3(pierW, archBaseH, depth), yaw);
            AddBox(bp, center + new Vector3(0f, height - 0.55f, 0f), new Vector3(width + pierW * 1.1f, 1.1f, depth), yaw);

            // Segmented arch haunches
            const int archSegs = 5;
            for (int i = 0; i < archSegs; i++)
            {
                float t = (i + 0.5f) / archSegs;
                float ang = t * Mathf.PI;
                float x = Mathf.Cos(ang) * (halfSpan - pierW * 0.2f);
                float y = archBaseH + Mathf.Sin(ang) * (height - archBaseH - 0.55f);
                AddBox(bp, center + RotateY(new Vector3(x, y, 0f), yaw), new Vector3(width * 0.26f, 0.55f, depth * 0.94f), yaw);
            }
        }

        internal static void AddBox(MeshBlueprint bp, Vector3 center, Vector3 size, float yawRad)
        {
            if (!IsFinite(center) || !IsFinite(size)) return;
            Vector3 h = size * 0.5f;
            if (h.x <= 1e-4f || h.y <= 1e-4f || h.z <= 1e-4f) return;

            // 6 faces with outward normals & CW winding
            AddFace(bp, center, yawRad,
                new Vector3(-h.x, h.y, -h.z), new Vector3(-h.x, h.y, h.z),
                new Vector3(h.x, h.y, h.z), new Vector3(h.x, h.y, -h.z), Vector3.up);
            AddFace(bp, center, yawRad,
                new Vector3(-h.x, -h.y, h.z), new Vector3(-h.x, -h.y, -h.z),
                new Vector3(h.x, -h.y, -h.z), new Vector3(h.x, -h.y, h.z), Vector3.down);
            AddFace(bp, center, yawRad,
                new Vector3(-h.x, -h.y, h.z), new Vector3(-h.x, h.y, h.z),
                new Vector3(h.x, h.y, h.z), new Vector3(h.x, -h.y, h.z), Vector3.forward);
            AddFace(bp, center, yawRad,
                new Vector3(h.x, -h.y, -h.z), new Vector3(h.x, h.y, -h.z),
                new Vector3(-h.x, h.y, -h.z), new Vector3(-h.x, -h.y, -h.z), Vector3.back);
            AddFace(bp, center, yawRad,
                new Vector3(h.x, -h.y, h.z), new Vector3(h.x, h.y, h.z),
                new Vector3(h.x, h.y, -h.z), new Vector3(h.x, -h.y, -h.z), Vector3.right);
            AddFace(bp, center, yawRad,
                new Vector3(-h.x, -h.y, -h.z), new Vector3(-h.x, h.y, -h.z),
                new Vector3(-h.x, h.y, h.z), new Vector3(-h.x, -h.y, h.z), Vector3.left);
        }

        internal static void AddFace(MeshBlueprint bp, Vector3 center, float yawRad, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 localNormal)
        {
            int idx = bp.Vertices.Count;
            Vector3 n = RotateY(localNormal, yawRad).normalized;
            bp.Vertices.Add(center + RotateY(a, yawRad));
            bp.Vertices.Add(center + RotateY(b, yawRad));
            bp.Vertices.Add(center + RotateY(c, yawRad));
            bp.Vertices.Add(center + RotateY(d, yawRad));
            for (int i = 0; i < 4; i++) bp.Normals.Add(n);
            bp.Uvs.Add(new Vector2(0f, 0f));
            bp.Uvs.Add(new Vector2(0f, 1f));
            bp.Uvs.Add(new Vector2(1f, 1f));
            bp.Uvs.Add(new Vector2(1f, 0f));
            var tris = bp.GetSubmeshTriangles(0);
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
        }

        internal static void AddCylinderOrFrustum(MeshBlueprint bp, Vector3 baseCenter, float bottomR, float topR, float height, int segments, float yawRad, bool capped)
        {
            if (!IsFinite(baseCenter) || height <= 1e-4f || segments < 3) return;
            bottomR = Mathf.Max(0.01f, bottomR);
            topR = Mathf.Max(0.01f, topR);

            var tris = bp.GetSubmeshTriangles(0);
            float step = Mathf.PI * 2f / segments;

            for (int i = 0; i < segments; i++)
            {
                float a0 = yawRad + i * step;
                float a1 = yawRad + (i + 1) * step;
                Vector3 d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
                Vector3 d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));

                Vector3 b0 = baseCenter + d0 * bottomR;
                Vector3 b1 = baseCenter + d1 * bottomR;
                Vector3 t0 = baseCenter + d0 * topR + new Vector3(0f, height, 0f);
                Vector3 t1 = baseCenter + d1 * topR + new Vector3(0f, height, 0f);

                int idx = bp.Vertices.Count;
                bp.Vertices.Add(b0); bp.Vertices.Add(t0); bp.Vertices.Add(t1); bp.Vertices.Add(b1);
                bp.Normals.Add(d0); bp.Normals.Add(d0); bp.Normals.Add(d1); bp.Normals.Add(d1);
                float u0 = (float)i / segments;
                float u1 = (float)(i + 1) / segments;
                bp.Uvs.Add(new Vector2(u0, 0f)); bp.Uvs.Add(new Vector2(u0, 1f));
                bp.Uvs.Add(new Vector2(u1, 1f)); bp.Uvs.Add(new Vector2(u1, 0f));
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
            }

            if (capped)
            {
                int topCenter = bp.Vertices.Count;
                bp.Vertices.Add(baseCenter + new Vector3(0f, height, 0f));
                bp.Normals.Add(Vector3.up);
                bp.Uvs.Add(new Vector2(0.5f, 0.5f));
                for (int i = 0; i < segments; i++)
                {
                    float a = yawRad + i * step;
                    bp.Vertices.Add(baseCenter + new Vector3(Mathf.Cos(a) * topR, height, Mathf.Sin(a) * topR));
                    bp.Normals.Add(Vector3.up);
                    bp.Uvs.Add(new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f));
                }
                for (int i = 0; i < segments; i++)
                {
                    int curr = topCenter + 1 + i;
                    int next = topCenter + 1 + ((i + 1) % segments);
                    tris.Add(topCenter); tris.Add(next); tris.Add(curr);
                }
            }
        }

        internal static void AddSphereOrDome(MeshBlueprint bp, Vector3 center, float rx, float ry, float rz, int lonSegs, int latSegs)
        {
            if (!IsFinite(center) || lonSegs < 4 || latSegs < 2) return;
            var tris = bp.GetSubmeshTriangles(0);
            int baseIdx = bp.Vertices.Count;

            for (int lat = 0; lat <= latSegs; lat++)
            {
                float v = (float)lat / latSegs;
                float phi = v * Mathf.PI;
                float sinP = Mathf.Sin(phi);
                float cosP = Mathf.Cos(phi);

                for (int lon = 0; lon <= lonSegs; lon++)
                {
                    float u = (float)lon / lonSegs;
                    float theta = u * Mathf.PI * 2f;
                    Vector3 unit = new Vector3(sinP * Mathf.Cos(theta), cosP, sinP * Mathf.Sin(theta));
                    bp.Vertices.Add(center + new Vector3(unit.x * rx, unit.y * ry, unit.z * rz));
                    bp.Normals.Add(unit);
                    bp.Uvs.Add(new Vector2(u, v));
                }
            }

            int stride = lonSegs + 1;
            for (int lat = 0; lat < latSegs; lat++)
            for (int lon = 0; lon < lonSegs; lon++)
            {
                int i0 = baseIdx + lat * stride + lon;
                int i1 = i0 + stride;
                int i2 = i0 + 1;
                int i3 = i1 + 1;
                tris.Add(i0); tris.Add(i2); tris.Add(i1);
                tris.Add(i2); tris.Add(i3); tris.Add(i1);
            }
        }

        internal static void AddBeam(MeshBlueprint bp, Vector3 p0, Vector3 p1, float thickness)
        {
            if (!IsFinite(p0) || !IsFinite(p1)) return;
            Vector3 diff = p1 - p0;
            float len = diff.magnitude;
            if (len < 1e-3f) return;

            Vector3 fwd = diff / len;
            Vector3 refUp = Mathf.Abs(Vector3.Dot(fwd, Vector3.up)) > 0.92f ? Vector3.right : Vector3.up;
            Vector3 right = Vector3.Cross(refUp, fwd).normalized * (thickness * 0.5f);
            Vector3 up = Vector3.Cross(fwd, right).normalized * (thickness * 0.5f);

            AddQuadOriented(bp, p0 - right - up, p0 - right + up, p1 - right + up, p1 - right - up, -right.normalized);
            AddQuadOriented(bp, p0 + right + up, p0 + right - up, p1 + right - up, p1 + right + up, right.normalized);
            AddQuadOriented(bp, p0 - right + up, p0 + right + up, p1 + right + up, p1 - right + up, up.normalized);
            AddQuadOriented(bp, p0 + right - up, p0 - right - up, p1 - right - up, p1 + right - up, -up.normalized);
        }

        internal static void AddCatenaryWire(MeshBlueprint bp, Vector3 p0, Vector3 p1, float sag, float radius, int segs)
        {
            Vector3 prev = p0;
            for (int i = 1; i <= segs; i++)
            {
                float t = (float)i / segs;
                Vector3 curr = Vector3.Lerp(p0, p1, t);
                curr.y -= 4f * sag * t * (1f - t);
                AddBeam(bp, prev, curr, radius * 2f);
                prev = curr;
            }
        }

        internal static void AddRibbon(MeshBlueprint bp, Vector3[] line, float centerY, float width, float thickness)
        {
            if (line == null || line.Length < 2) return;
            float hw = width * 0.5f;
            float hh = thickness * 0.5f;
            for (int i = 0; i < line.Length - 1; i++)
            {
                Vector3 a = new Vector3(line[i].x, centerY, line[i].z);
                Vector3 b = new Vector3(line[i + 1].x, centerY, line[i + 1].z);
                if (!IsFinite(a) || !IsFinite(b)) continue;
                Vector3 seg = b - a;
                if (seg.sqrMagnitude < 1e-4f) continue;

                Vector3 dir = seg.normalized;
                Vector3 right = new Vector3(dir.z, 0f, -dir.x) * hw;
                Vector3 up = new Vector3(0f, hh, 0f);

                // Top
                AddQuadOriented(bp, a - right + up, b - right + up, b + right + up, a + right + up, Vector3.up);
                // Left side
                AddQuadOriented(bp, a - right - up, b - right - up, b - right + up, a - right + up, -right.normalized);
                // Right side
                AddQuadOriented(bp, a + right + up, b + right + up, b + right - up, a + right - up, right.normalized);
            }
        }

        internal static void AddQuadOriented(MeshBlueprint bp, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            int idx = bp.Vertices.Count;
            bp.Vertices.Add(a); bp.Vertices.Add(b); bp.Vertices.Add(c); bp.Vertices.Add(d);
            Vector3 n = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
            for (int i = 0; i < 4; i++) bp.Normals.Add(n);
            bp.Uvs.Add(new Vector2(0f, 0f)); bp.Uvs.Add(new Vector2(0f, 1f));
            bp.Uvs.Add(new Vector2(1f, 1f)); bp.Uvs.Add(new Vector2(1f, 0f));
            var tris = bp.GetSubmeshTriangles(0);
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
        }

        internal static void AddPolygonSurface(MeshBlueprint bp, Vector3[] outer, List<IReadOnlyList<Vector2>> holes, float y, IPolygonTriangulator2D triangulator)
        {
            var outer2D = ToVector2List(outer);
            if (outer2D.Count < 3) return;
            var res = triangulator.Triangulate(outer2D, holes);
            if (!res.Success) return;

            int baseIdx = bp.Vertices.Count;
            for (int i = 0; i < res.Vertices.Length; i++)
            {
                Vector2 v = res.Vertices[i];
                bp.Vertices.Add(new Vector3(v.x, y, v.y));
                bp.Normals.Add(Vector3.up);
                bp.Uvs.Add(v * 0.25f);
            }
            for (int t = 0; t + 2 < res.Triangles.Length; t += 3)
            {
                bp.AddUpwardTriangle(baseIdx + res.Triangles[t], baseIdx + res.Triangles[t + 1], baseIdx + res.Triangles[t + 2]);
            }
        }

        internal static void AddPolygonPrism(MeshBlueprint bp, Vector3[] outer, List<IReadOnlyList<Vector2>> holes, float baseY, float height, IPolygonTriangulator2D triangulator)
        {
            if (height <= 1e-4f) return;
            AddPolygonSurface(bp, outer, holes, baseY + height, triangulator);
            // Extrude perimeter side walls
            for (int i = 0; i < outer.Length; i++)
            {
                Vector3 a = new Vector3(outer[i].x, baseY, outer[i].z);
                Vector3 b = new Vector3(outer[(i + 1) % outer.Length].x, baseY, outer[(i + 1) % outer.Length].z);
                if (!IsFinite(a) || !IsFinite(b) || (b - a).sqrMagnitude < 1e-4f) continue;
                Vector3 dir = (b - a).normalized;
                Vector3 n = new Vector3(dir.z, 0f, -dir.x);
                AddQuadOriented(bp, a, a + new Vector3(0f, height, 0f), b + new Vector3(0f, height, 0f), b, n);
            }
        }

        internal static void AddPostsAlongPolyline(MeshBlueprint bp, Vector3[] line, float baseY, float height, float radius, float spacing)
        {
            var pts = SamplePointsAlongPolyline(line, baseY, spacing);
            for (int i = 0; i < pts.Count; i++)
            {
                AddCylinderOrFrustum(bp, pts[i], radius, radius, height, 6, 0f, true);
            }
        }

        internal static void AddSleepersAlongPolyline(MeshBlueprint bp, Vector3[] line, float y, float width, float depth, float height, float spacing)
        {
            if (line == null || line.Length < 2) return;
            for (int i = 0; i < line.Length - 1; i++)
            {
                Vector3 a = line[i];
                Vector3 b = line[i + 1];
                float dist = Vector3.Distance(new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z));
                if (dist < 0.2f) continue;
                float yaw = Mathf.Atan2(b.x - a.x, b.z - a.z);
                int steps = Mathf.Max(1, Mathf.FloorToInt(dist / spacing));
                for (int s = 0; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    Vector3 p = Vector3.Lerp(a, b, t);
                    AddBox(bp, new Vector3(p.x, y, p.z), new Vector3(width, height, depth), yaw);
                }
            }
        }

        // ============================================================
        // Geometry & Trace Helpers
        // ============================================================

        internal static Vector3[] GetPrimaryRing(FeatureRenderRequest req)
        {
            if (req.Rings == null || req.Rings.Length == 0) return null;
            return req.Rings[0];
        }

        internal static bool IsClosedPolygon(Vector3[][] rings)
        {
            if (rings == null || rings.Length == 0 || rings[0] == null || rings[0].Length < 3) return false;
            Vector3 first = rings[0][0];
            Vector3 last = rings[0][rings[0].Length - 1];
            float d2 = (first.x - last.x) * (first.x - last.x) + (first.z - last.z) * (first.z - last.z);
            return d2 <= 0.25f;
        }

        internal static List<IReadOnlyList<Vector2>> GetHoles(Vector3[][] rings, byte[] roles)
        {
            if (rings == null || rings.Length <= 1) return null;
            List<IReadOnlyList<Vector2>> holes = null;
            for (int i = 1; i < rings.Length; i++)
            {
                bool isInner = roles != null && i < roles.Length && roles[i] == 1;
                if (!isInner || rings[i] == null || rings[i].Length < 3) continue;
                holes ??= new List<IReadOnlyList<Vector2>>();
                holes.Add(ToVector2List(rings[i]));
            }
            return holes;
        }

        internal static List<Vector2> ToVector2List(Vector3[] ring)
        {
            var list = new List<Vector2>(ring.Length);
            for (int i = 0; i < ring.Length; i++)
            {
                if (!IsFinite(ring[i])) continue;
                list.Add(new Vector2(ring[i].x, ring[i].z));
            }
            return list;
        }

        internal static Vector3[] OffsetPolyline(Vector3[] line, float rightOffset)
        {
            var result = new Vector3[line.Length];
            for (int i = 0; i < line.Length; i++)
            {
                Vector3 prev = i > 0 ? line[i - 1] : line[i];
                Vector3 next = i < line.Length - 1 ? line[i + 1] : line[i];
                Vector3 dir = FlattenNorm(next - prev);
                Vector3 right = new Vector3(dir.z, 0f, -dir.x);
                result[i] = line[i] + right * rightOffset;
            }
            return result;
        }

        internal static List<Vector3> SamplePointsAlongPolyline(Vector3[] line, float baseY, float spacing)
        {
            var pts = new List<Vector3>();
            if (line == null || line.Length == 0) return pts;
            pts.Add(SanitizePoint(line[0], baseY));
            float carry = 0f;
            for (int i = 0; i < line.Length - 1; i++)
            {
                Vector3 a = SanitizePoint(line[i], baseY);
                Vector3 b = SanitizePoint(line[i + 1], baseY);
                float segLen = Vector3.Distance(a, b);
                if (segLen < 1e-3f) continue;
                float cursor = spacing - carry;
                while (cursor <= segLen)
                {
                    pts.Add(Vector3.Lerp(a, b, cursor / segLen));
                    cursor += spacing;
                }
                carry = segLen - (cursor - spacing);
            }
            return pts;
        }

        internal static Vector3 SanitizePoint(Vector3 p, float y)
        {
            float px = float.IsNaN(p.x) || float.IsInfinity(p.x) ? 0f : p.x;
            float pz = float.IsNaN(p.z) || float.IsInfinity(p.z) ? 0f : p.z;
            return new Vector3(px, y, pz);
        }

        internal static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x) &&
                   !float.IsNaN(v.y) && !float.IsInfinity(v.y) &&
                   !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        internal static Vector3 FlattenNorm(Vector3 v)
        {
            Vector3 f = new Vector3(v.x, 0f, v.z);
            float m = f.magnitude;
            return m > 1e-4f ? f / m : Vector3.forward;
        }

        internal static float InferYawRadians(Vector3[] line, float fallbackYaw)
        {
            if (line != null && line.Length >= 2)
            {
                Vector3 d = line[1] - line[0];
                if (d.x * d.x + d.z * d.z > 1e-4f) return Mathf.Atan2(d.x, d.z);
            }
            return fallbackYaw;
        }

        internal static Vector3 RotateY(Vector3 v, float rad)
        {
            float c = Mathf.Cos(rad);
            float s = Mathf.Sin(rad);
            return new Vector3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
        }

    }
}
