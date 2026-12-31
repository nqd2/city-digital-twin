using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Analytical parametric interval clipper that removes shoreline embankment sub-segments
    /// falling inside neighboring water bodies (river/canal/lake T-junctions and shared seams),
    /// using AABB broad-phase pre-filtering, <see cref="object.ReferenceEquals"/> self-exclusion,
    /// full <see cref="CanonicalWaterBody.InnerHoles"/> awareness, and outward bank-width coverage.
    /// </summary>
    internal sealed class WaterEmbankmentClipper
    {
        public const float DefaultBankWidth = 1.0f;
        private const float MinSurvivingLengthMeters = 0.05f;
        private const float ParamEpsilon = 1e-5f;

        public readonly struct ParamInterval : IComparable<ParamInterval>
        {
            public readonly float T0;
            public readonly float T1;

            public ParamInterval(float t0, float t1)
            {
                T0 = t0;
                T1 = t1;
            }

            public int CompareTo(ParamInterval other)
            {
                int c = T0.CompareTo(other.T0);
                return c != 0 ? c : T1.CompareTo(other.T1);
            }
        }

        private readonly struct HoleRing2D
        {
            public readonly Vector2[] Points;
            public readonly float MinX;
            public readonly float MaxX;
            public readonly float MinZ;
            public readonly float MaxZ;

            public HoleRing2D(Vector2[] points, float minX, float maxX, float minZ, float maxZ)
            {
                Points = points;
                MinX = minX;
                MaxX = maxX;
                MinZ = minZ;
                MaxZ = maxZ;
            }

            public bool OverlapsBox(float x0, float x1, float z0, float z1) =>
                MaxX >= x0 && MinX <= x1 && MaxZ >= z0 && MinZ <= z1;

            public bool ContainsAabb(Vector2 p) =>
                p.x >= MinX && p.x <= MaxX && p.y >= MinZ && p.y <= MaxZ;
        }

        private sealed class WaterClipEntry
        {
            public CanonicalWaterBody Source;
            public bool IsArea;
            public Vector2[] Outer;
            public List<HoleRing2D> Holes;
            public Vector2[] Centerline;
            public float HalfWidth;
            public float HalfWidthSq;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;

            public bool OverlapsBox(float x0, float x1, float z0, float z1) =>
                MaxX >= x0 && MinX <= x1 && MaxZ >= z0 && MinZ <= z1;

            public bool ContainsAreaPoint(Vector2 p)
            {
                if (p.x < MinX || p.x > MaxX || p.y < MinZ || p.y > MaxZ) return false;
                if (!IsPointInPolygon2D(p, Outer)) return false;
                if (Holes != null)
                {
                    for (int i = 0; i < Holes.Count; i++)
                    {
                        HoleRing2D hole = Holes[i];
                        if (hole.ContainsAabb(p) && IsPointInPolygon2D(p, hole.Points))
                            return false;
                    }
                }
                return true;
            }
        }

        private readonly List<WaterClipEntry> _entries = new List<WaterClipEntry>();
        private readonly List<ParamInterval> _clippedOut = new List<ParamInterval>(16);
        private readonly List<ParamInterval> _surviving = new List<ParamInterval>(8);
        private readonly List<float> _splits = new List<float>(32);

        public WaterEmbankmentClipper(
            IReadOnlyList<CanonicalWaterBody> waterBodies,
            IReadOnlyList<CanonicalWaterBody> contextWaterBodies = null)
        {
            var seen = new HashSet<CanonicalWaterBody>();
            AddBodies(contextWaterBodies, seen);
            AddBodies(waterBodies, seen);
        }

        private void AddBodies(IReadOnlyList<CanonicalWaterBody> bodies, HashSet<CanonicalWaterBody> seen)
        {
            if (bodies == null) return;
            for (int i = 0; i < bodies.Count; i++)
            {
                CanonicalWaterBody wb = bodies[i];
                if (wb == null || !seen.Add(wb)) continue;

                if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                {
                    Vector2[] outer = PolylineMath2D.ToXZ(wb.OuterPolygonLocal);
                    ComputeBounds2D(outer, 0f, out float x0, out float x1, out float z0, out float z1);

                    List<HoleRing2D> holes = null;
                    if (wb.InnerHoles != null && wb.InnerHoles.Count > 0)
                    {
                        holes = new List<HoleRing2D>(wb.InnerHoles.Count);
                        for (int h = 0; h < wb.InnerHoles.Count; h++)
                        {
                            PolygonRing ring = wb.InnerHoles[h];
                            if (ring?.Points == null || ring.Points.Length < 3) continue;
                            Vector2[] holePts = PolylineMath2D.ToXZ(ring.Points);
                            ComputeBounds2D(holePts, 0f, out float hx0, out float hx1, out float hz0, out float hz1);
                            holes.Add(new HoleRing2D(holePts, hx0, hx1, hz0, hz1));
                        }
                    }

                    _entries.Add(new WaterClipEntry
                    {
                        Source = wb,
                        IsArea = true,
                        Outer = outer,
                        Holes = holes,
                        MinX = x0,
                        MaxX = x1,
                        MinZ = z0,
                        MaxZ = z1
                    });
                }
                else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                {
                    Vector2[] line = PolylineMath2D.ToXZ(wb.CenterlineLocal);
                    float hw = Mathf.Max(0.75f, wb.Width * 0.5f);
                    ComputeBounds2D(line, hw, out float x0, out float x1, out float z0, out float z1);

                    _entries.Add(new WaterClipEntry
                    {
                        Source = wb,
                        IsArea = false,
                        Centerline = line,
                        HalfWidth = hw,
                        HalfWidthSq = hw * hw,
                        MinX = x0,
                        MaxX = x1,
                        MinZ = z0,
                        MaxZ = z1
                    });
                }
            }
        }

        /// <summary>
        /// Computes the surviving parametric [T0, T1] sub-intervals of an embankment edge [a, b]
        /// with outward normal <paramref name="outward"/> and strip width <paramref name="bankWidth"/>
        /// after removing portions that fall inside neighboring water bodies.
        /// Note: the returned list is reused across calls on the same clipper instance.
        /// </summary>
        public IReadOnlyList<ParamInterval> ClipSegment(
            CanonicalWaterBody self,
            Vector2 a,
            Vector2 b,
            Vector2 outward,
            float bankWidth = DefaultBankWidth)
        {
            _surviving.Clear();

            Vector2 segDir = b - a;
            float segLen = segDir.magnitude;
            if (segLen < 1e-4f) return _surviving;

            if (_entries.Count == 0 || (_entries.Count == 1 && ReferenceEquals(_entries[0].Source, self)))
            {
                _surviving.Add(new ParamInterval(0f, 1f));
                return _surviving;
            }

            float w = Mathf.Max(0f, bankWidth);
            Vector2 aOut = a + outward * w;
            Vector2 bOut = b + outward * w;

            float stripMinX = Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(aOut.x, bOut.x));
            float stripMaxX = Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(aOut.x, bOut.x));
            float stripMinZ = Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(aOut.y, bOut.y));
            float stripMaxZ = Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(aOut.y, bOut.y));

            _clippedOut.Clear();

            for (int i = 0; i < _entries.Count; i++)
            {
                WaterClipEntry entry = _entries[i];
                if (ReferenceEquals(entry.Source, self)) continue;
                if (!entry.OverlapsBox(stripMinX, stripMaxX, stripMinZ, stripMaxZ)) continue;

                // Sample analytical intersections along inner shoreline (0), mid-bank (0.5*w),
                // and outer rim (w) so neither the slope nor the 1.0 m rim crosses neighboring water.
                if (ClipOffsetLineAgainstEntry(entry, a, b, segDir) ||
                    (w > 1e-4f && ClipOffsetLineAgainstEntry(entry, a + outward * (w * 0.5f), b + outward * (w * 0.5f), segDir)) ||
                    (w > 1e-4f && ClipOffsetLineAgainstEntry(entry, aOut, bOut, segDir)))
                {
                    return _surviving; // Entire [0, 1] segment discarded
                }
            }

            if (_clippedOut.Count == 0)
            {
                _surviving.Add(new ParamInterval(0f, 1f));
                return _surviving;
            }

            _clippedOut.Sort();

            float minParamSpan = MinSurvivingLengthMeters / segLen;
            float cursor = 0f;
            for (int i = 0; i < _clippedOut.Count; i++)
            {
                ParamInterval cut = _clippedOut[i];
                if (cut.T0 > cursor + ParamEpsilon && (cut.T0 - cursor) >= minParamSpan)
                {
                    _surviving.Add(new ParamInterval(cursor, cut.T0));
                }
                if (cut.T1 > cursor)
                {
                    cursor = cut.T1;
                }
                if (cursor >= 1f - ParamEpsilon)
                {
                    return _surviving;
                }
            }

            if (1f > cursor + ParamEpsilon && (1f - cursor) >= minParamSpan)
            {
                _surviving.Add(new ParamInterval(cursor, 1f));
            }

            return _surviving;
        }

        /// <summary>
        /// Appends analytical inside intervals for line [p0, p1] against <paramref name="entry"/>.
        /// Returns true if a single interval already covers the full [0, 1] range.
        /// </summary>
        private bool ClipOffsetLineAgainstEntry(WaterClipEntry entry, Vector2 p0, Vector2 p1, Vector2 dir)
        {
            float segMinX = p0.x < p1.x ? p0.x : p1.x;
            float segMaxX = p0.x > p1.x ? p0.x : p1.x;
            float segMinZ = p0.y < p1.y ? p0.y : p1.y;
            float segMaxZ = p0.y > p1.y ? p0.y : p1.y;

            if (!entry.OverlapsBox(segMinX, segMaxX, segMinZ, segMaxZ))
                return false;

            int beforeCount = _clippedOut.Count;
            if (entry.IsArea)
            {
                AppendAreaWaterIntervals(entry, p0, dir, segMinX, segMaxX, segMinZ, segMaxZ);
            }
            else
            {
                AppendLinearWaterIntervals(entry, p0, dir, segMinX, segMaxX, segMinZ, segMaxZ);
            }

            for (int i = beforeCount; i < _clippedOut.Count; i++)
            {
                if (_clippedOut[i].T0 <= ParamEpsilon && _clippedOut[i].T1 >= 1f - ParamEpsilon)
                    return true;
            }
            return false;
        }

        private void AppendAreaWaterIntervals(
            WaterClipEntry entry,
            Vector2 p0,
            Vector2 dir,
            float segMinX,
            float segMaxX,
            float segMinZ,
            float segMaxZ)
        {
            _splits.Clear();
            _splits.Add(0f);
            _splits.Add(1f);

            CollectRingIntersections(p0, dir, segMinX, segMaxX, segMinZ, segMaxZ, entry.Outer, _splits);

            if (entry.Holes != null)
            {
                for (int h = 0; h < entry.Holes.Count; h++)
                {
                    HoleRing2D hole = entry.Holes[h];
                    if (hole.OverlapsBox(segMinX, segMaxX, segMinZ, segMaxZ))
                    {
                        CollectRingIntersections(p0, dir, segMinX, segMaxX, segMinZ, segMaxZ, hole.Points, _splits);
                    }
                }
            }

            _splits.Sort();

            bool inRun = false;
            float runStart = 0f;
            float runEnd = 0f;
            float prevT = _splits[0];

            for (int i = 1; i < _splits.Count; i++)
            {
                float curT = _splits[i];
                if (curT - prevT <= ParamEpsilon) continue;

                float tMid = (prevT + curT) * 0.5f;
                if (entry.ContainsAreaPoint(p0 + dir * tMid))
                {
                    if (!inRun)
                    {
                        inRun = true;
                        runStart = prevT;
                    }
                    runEnd = curT;
                }
                else if (inRun)
                {
                    _clippedOut.Add(new ParamInterval(runStart, runEnd));
                    inRun = false;
                }

                prevT = curT;
            }

            if (inRun)
            {
                _clippedOut.Add(new ParamInterval(runStart, runEnd));
            }
        }

        private static void CollectRingIntersections(
            Vector2 p0,
            Vector2 dir,
            float segMinX,
            float segMaxX,
            float segMinZ,
            float segMaxZ,
            Vector2[] ring,
            List<float> splits)
        {
            float dLenSq = dir.sqrMagnitude;
            if (dLenSq < 1e-10f) return;

            int n = ring.Length;
            for (int i = 0; i < n; i++)
            {
                Vector2 e0 = ring[i];
                Vector2 e1 = ring[(i + 1) % n];

                float eMinX = e0.x < e1.x ? e0.x : e1.x;
                float eMaxX = e0.x > e1.x ? e0.x : e1.x;
                if (eMaxX < segMinX - 1e-4f || eMinX > segMaxX + 1e-4f) continue;

                float eMinZ = e0.y < e1.y ? e0.y : e1.y;
                float eMaxZ = e0.y > e1.y ? e0.y : e1.y;
                if (eMaxZ < segMinZ - 1e-4f || eMinZ > segMaxZ + 1e-4f) continue;

                Vector2 e = e1 - e0;
                float denom = dir.x * e.y - dir.y * e.x;
                if (Mathf.Abs(denom) > 1e-7f)
                {
                    Vector2 diff = e0 - p0;
                    float t = (diff.x * e.y - diff.y * e.x) / denom;
                    float u = (diff.x * dir.y - diff.y * dir.x) / denom;
                    if (t > ParamEpsilon && t < 1f - ParamEpsilon && u >= -ParamEpsilon && u <= 1f + ParamEpsilon)
                    {
                        splits.Add(t);
                    }
                }
                else
                {
                    // Collinear / near-parallel edge: project edge endpoints onto p0->p1.
                    Vector2 diff = e0 - p0;
                    float cross = diff.x * dir.y - diff.y * dir.x;
                    if (cross * cross <= 1e-6f * dLenSq)
                    {
                        float invDLenSq = 1f / dLenSq;
                        float t0 = Vector2.Dot(e0 - p0, dir) * invDLenSq;
                        float t1 = Vector2.Dot(e1 - p0, dir) * invDLenSq;
                        if (t0 > ParamEpsilon && t0 < 1f - ParamEpsilon) splits.Add(t0);
                        if (t1 > ParamEpsilon && t1 < 1f - ParamEpsilon) splits.Add(t1);
                    }
                }
            }
        }

        private void AppendLinearWaterIntervals(
            WaterClipEntry entry,
            Vector2 p0,
            Vector2 dir,
            float segMinX,
            float segMaxX,
            float segMinZ,
            float segMaxZ)
        {
            float hw = entry.HalfWidth;
            float hwSq = entry.HalfWidthSq;
            float dLenSq = dir.sqrMagnitude;
            Vector2[] line = entry.Centerline;

            for (int i = 1; i < line.Length; i++)
            {
                Vector2 c0 = line[i - 1];
                Vector2 c1 = line[i];

                float cMinX = c0.x < c1.x ? c0.x : c1.x;
                float cMaxX = c0.x > c1.x ? c0.x : c1.x;
                if (cMaxX + hw < segMinX || cMinX - hw > segMaxX) continue;

                float cMinZ = c0.y < c1.y ? c0.y : c1.y;
                float cMaxZ = c0.y > c1.y ? c0.y : c1.y;
                if (cMaxZ + hw < segMinZ || cMinZ - hw > segMaxZ) continue;

                // Exact capsule intersection = Disk(c0, hw) U Disk(c1, hw) U OrientedRect(c0, c1, hw).
                // Because a capsule is convex, the union of any hitting pieces is a single [minT, maxT].
                bool hit = false;
                float minT = 1f;
                float maxT = 0f;

                if (TryClipSegmentToDisk(p0, dir, dLenSq, c0, hwSq, out float a0, out float a1))
                {
                    hit = true;
                    if (a0 < minT) minT = a0;
                    if (a1 > maxT) maxT = a1;
                }

                if (TryClipSegmentToDisk(p0, dir, dLenSq, c1, hwSq, out float b0, out float b1))
                {
                    hit = true;
                    if (b0 < minT) minT = b0;
                    if (b1 > maxT) maxT = b1;
                }

                if (TryClipSegmentToOrientedRect(p0, dir, c0, c1, hw, out float r0, out float r1))
                {
                    hit = true;
                    if (r0 < minT) minT = r0;
                    if (r1 > maxT) maxT = r1;
                }

                if (hit && maxT > minT + ParamEpsilon)
                {
                    _clippedOut.Add(new ParamInterval(minT, maxT));
                    if (minT <= ParamEpsilon && maxT >= 1f - ParamEpsilon)
                        return;
                }
            }
        }

        private static bool TryClipSegmentToDisk(
            Vector2 p0,
            Vector2 dir,
            float dLenSq,
            Vector2 center,
            float radiusSq,
            out float t0,
            out float t1)
        {
            t0 = 0f;
            t1 = 0f;

            Vector2 v = p0 - center;
            float c = v.sqrMagnitude - radiusSq;
            if (dLenSq < 1e-10f)
            {
                if (c <= 0f)
                {
                    t0 = 0f;
                    t1 = 1f;
                    return true;
                }
                return false;
            }

            float b = Vector2.Dot(v, dir);
            float disc = b * b - dLenSq * c;
            if (disc < 0f) return false;

            float sqrtDisc = Mathf.Sqrt(disc);
            float invA = 1f / dLenSq;
            float s0 = (-b - sqrtDisc) * invA;
            float s1 = (-b + sqrtDisc) * invA;
            if (s0 < 0f) s0 = 0f;
            if (s1 > 1f) s1 = 1f;
            if (s1 <= s0 + ParamEpsilon) return false;

            t0 = s0;
            t1 = s1;
            return true;
        }

        private static bool TryClipSegmentToOrientedRect(
            Vector2 p0,
            Vector2 dir,
            Vector2 c0,
            Vector2 c1,
            float halfWidth,
            out float t0,
            out float t1)
        {
            t0 = 0f;
            t1 = 0f;

            Vector2 seg = c1 - c0;
            float len = seg.magnitude;
            if (len < 1e-5f) return false;

            Vector2 u = seg / len;
            Vector2 n = new Vector2(-u.y, u.x);
            Vector2 rel = p0 - c0;

            float tMin = 0f;
            float tMax = 1f;

            if (!Clip1DSlab(Vector2.Dot(rel, u), Vector2.Dot(dir, u), 0f, len, ref tMin, ref tMax))
                return false;
            if (!Clip1DSlab(Vector2.Dot(rel, n), Vector2.Dot(dir, n), -halfWidth, halfWidth, ref tMin, ref tMax))
                return false;

            if (tMax <= tMin + ParamEpsilon) return false;
            t0 = tMin;
            t1 = tMax;
            return true;
        }

        private static bool Clip1DSlab(
            float origin,
            float delta,
            float minVal,
            float maxVal,
            ref float tMin,
            ref float tMax)
        {
            if (Mathf.Abs(delta) < 1e-8f)
            {
                return origin >= minVal && origin <= maxVal;
            }

            float inv = 1f / delta;
            float a = (minVal - origin) * inv;
            float b = (maxVal - origin) * inv;
            if (a > b) { float tmp = a; a = b; b = tmp; }
            if (a > tMin) tMin = a;
            if (b < tMax) tMax = b;
            return tMin <= tMax;
        }

        private static bool IsPointInPolygon2D(Vector2 p, Vector2[] poly)
        {
            if (poly == null || poly.Length < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].y > p.y) != (poly[j].y > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static void ComputeBounds2D(
            Vector2[] pts,
            float pad,
            out float minX,
            out float maxX,
            out float minZ,
            out float maxZ)
        {
            minX = float.MaxValue;
            maxX = float.MinValue;
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            for (int i = 0; i < pts.Length; i++)
            {
                if (pts[i].x < minX) minX = pts[i].x;
                if (pts[i].x > maxX) maxX = pts[i].x;
                if (pts[i].y < minZ) minZ = pts[i].y;
                if (pts[i].y > maxZ) maxZ = pts[i].y;
            }
            minX -= pad;
            maxX += pad;
            minZ -= pad;
            maxZ += pad;
        }
    }
}
