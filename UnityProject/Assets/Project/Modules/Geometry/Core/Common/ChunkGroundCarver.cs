using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Embankment-shielded conservative ground carver for streamed chunks.
    /// Prunes interior dry and interior wet cells in O(1) via exact boundary/capsule tests,
    /// subdividing only true shoreline-straddling cells down to <see cref="DefaultMinCellSize"/>
    /// and emitting leaf quads only when all 4 corners and the center lie outside water.
    /// </summary>
    internal static class ChunkGroundCarver
    {
        public const float DefaultMinCellSize = 0.5f;
        private const float HalfSqrt2Conservative = 0.70710683f;

        private enum LinearBoxRelation : byte
        {
            Disjoint = 0,
            BoundaryTouches = 1,
            UniformlyWet = 2
        }

        private readonly struct Segment2D
        {
            public readonly float Ax;
            public readonly float Az;
            public readonly float Bx;
            public readonly float Bz;
            public readonly float Dx;
            public readonly float Dz;
            public readonly float InvLenSq;
            public readonly float MinX;
            public readonly float MaxX;
            public readonly float MinZ;
            public readonly float MaxZ;

            public Segment2D(Vector2 a, Vector2 b)
            {
                Ax = a.x;
                Az = a.y;
                Bx = b.x;
                Bz = b.y;
                Dx = b.x - a.x;
                Dz = b.y - a.y;
                float lenSq = Dx * Dx + Dz * Dz;
                InvLenSq = lenSq > 1e-6f ? 1f / lenSq : 0f;
                MinX = a.x < b.x ? a.x : b.x;
                MaxX = a.x > b.x ? a.x : b.x;
                MinZ = a.y < b.y ? a.y : b.y;
                MaxZ = a.y > b.y ? a.y : b.y;
            }
        }

        private readonly struct HoleRing2D
        {
            public readonly Segment2D[] RayEdges;
            public readonly float MinX;
            public readonly float MaxX;
            public readonly float MinZ;
            public readonly float MaxZ;

            public HoleRing2D(Segment2D[] rayEdges, float minX, float maxX, float minZ, float maxZ)
            {
                RayEdges = rayEdges;
                MinX = minX;
                MaxX = maxX;
                MinZ = minZ;
                MaxZ = maxZ;
            }
        }

        private sealed class WaterCutout2D
        {
            public bool IsArea;
            public Segment2D[] OuterRayEdges;
            public Segment2D[] ChunkBoundaryEdges;
            public HoleRing2D[] Holes;
            public Segment2D[] ChunkLinearSegments;
            public float HalfWidth;
            public float HalfWidthSq;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;

            public bool ContainsAreaPointUncheckedAabb(float px, float pz)
            {
                if (!IsPointInEdges2D(px, pz, OuterRayEdges)) return false;
                if (Holes != null)
                {
                    for (int i = 0; i < Holes.Length; i++)
                    {
                        HoleRing2D hole = Holes[i];
                        if (px >= hole.MinX && px <= hole.MaxX && pz >= hole.MinZ && pz <= hole.MaxZ &&
                            IsPointInEdges2D(px, pz, hole.RayEdges))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }

            public bool AreaBoundaryTouchesBox(float x0, float x1, float z0, float z1)
            {
                Segment2D[] edges = ChunkBoundaryEdges;
                for (int i = 0; i < edges.Length; i++)
                {
                    ref readonly Segment2D seg = ref edges[i];
                    if (seg.MaxX < x0 || seg.MinX > x1 || seg.MaxZ < z0 || seg.MinZ > z1)
                        continue;

                    if (SegmentIntersectsBox2DScalar(seg.Ax, seg.Az, seg.Bx, seg.Bz, seg.Dx, seg.Dz, x0, x1, z0, z1))
                        return true;
                }
                return false;
            }

            public LinearBoxRelation ClassifyLinearBox(
                float x0, float x1, float z0, float z1,
                float cx, float cz, float halfDiag)
            {
                bool touched = false;
                float hw = HalfWidth;
                float hwSq = HalfWidthSq;
                float outerR = hw + halfDiag;
                float outerRSq = outerR * outerR;
                bool canBeInner = hw > halfDiag;
                float innerRSq = canBeInner ? (hw - halfDiag) * (hw - halfDiag) : -1f;

                Segment2D[] segs = ChunkLinearSegments;
                for (int i = 0; i < segs.Length; i++)
                {
                    ref readonly Segment2D seg = ref segs[i];
                    if (seg.MaxX + hw < x0 || seg.MinX - hw > x1 ||
                        seg.MaxZ + hw < z0 || seg.MinZ - hw > z1)
                    {
                        continue;
                    }

                    // Exact triangle-inequality bounds from cell center prune both interior dry and wet cells in O(1).
                    float cDistSq = DistSqPointToSegmentScalar(cx, cz, in seg);
                    if (cDistSq > outerRSq) continue;
                    if (canBeInner && cDistSq <= innerRSq) return LinearBoxRelation.UniformlyWet;

                    // Test all 4 corners once: detects both convex-capsule UniformlyWet and corner-touching cells.
                    bool w00 = DistSqPointToSegmentScalar(x0, z0, in seg) <= hwSq;
                    bool w10 = DistSqPointToSegmentScalar(x1, z0, in seg) <= hwSq;
                    bool w01 = DistSqPointToSegmentScalar(x0, z1, in seg) <= hwSq;
                    bool w11 = DistSqPointToSegmentScalar(x1, z1, in seg) <= hwSq;

                    if (w00 && w10 && w01 && w11)
                        return LinearBoxRelation.UniformlyWet;

                    if (w00 || w10 || w01 || w11 || cDistSq <= hwSq)
                    {
                        touched = true;
                        continue;
                    }

                    // All 4 corners and center are outside the capsule; check segment intersection and endpoints.
                    if (SegmentIntersectsBox2DScalar(seg.Ax, seg.Az, seg.Bx, seg.Bz, seg.Dx, seg.Dz, x0, x1, z0, z1) ||
                        SqrDistPointToBox2DScalar(seg.Ax, seg.Az, x0, x1, z0, z1) <= hwSq ||
                        SqrDistPointToBox2DScalar(seg.Bx, seg.Bz, x0, x1, z0, z1) <= hwSq)
                    {
                        touched = true;
                    }
                }

                return touched ? LinearBoxRelation.BoundaryTouches : LinearBoxRelation.Disjoint;
            }

            public bool LinearLeafHitsAnySample(
                float x0, float x1, float z0, float z1,
                float cx, float cz, float halfDiag)
            {
                float hw = HalfWidth;
                float hwSq = HalfWidthSq;
                float outerR = hw + halfDiag;
                float outerRSq = outerR * outerR;

                Segment2D[] segs = ChunkLinearSegments;
                for (int i = 0; i < segs.Length; i++)
                {
                    ref readonly Segment2D seg = ref segs[i];
                    if (seg.MaxX + hw < x0 || seg.MinX - hw > x1 ||
                        seg.MaxZ + hw < z0 || seg.MinZ - hw > z1)
                    {
                        continue;
                    }

                    float cDistSq = DistSqPointToSegmentScalar(cx, cz, in seg);
                    if (cDistSq <= hwSq) return true;
                    if (cDistSq > outerRSq) continue;

                    if (DistSqPointToSegmentScalar(x0, z0, in seg) <= hwSq ||
                        DistSqPointToSegmentScalar(x1, z0, in seg) <= hwSq ||
                        DistSqPointToSegmentScalar(x0, z1, in seg) <= hwSq ||
                        DistSqPointToSegmentScalar(x1, z1, in seg) <= hwSq)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        private struct EmitContext
        {
            public List<Vector3> Vertices;
            public List<Vector3> Normals;
            public List<Vector2> Uvs;
            public List<int> Triangles;
            public WaterCutout2D[] Cutouts;
            public float Y;
            public float MinCellSize;
        }

        public static MeshBlueprint Build(
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            float y,
            IReadOnlyList<CanonicalWaterBody> waterBodies = null,
            float minCellSize = DefaultMinCellSize)
        {
            if (maxX <= minX || maxZ <= minZ)
            {
                return new MeshBlueprint("Chunk_GroundPlane", 4);
            }

            minCellSize = minCellSize < 0.1f ? 0.1f : minCellSize;
            WaterCutout2D[] cutouts = CollectOverlappingWaterCutouts(minX, maxX, minZ, maxZ, waterBodies);
            if (cutouts == null || cutouts.Length == 0)
            {
                var simple = new MeshBlueprint("Chunk_GroundPlane", 4);
                EmitQuadDirect(simple.Vertices, simple.Normals, simple.Uvs, simple.GetSubmeshTriangles(0), minX, maxX, minZ, maxZ, y);
                return simple;
            }

            var bp = new MeshBlueprint("Chunk_GroundPlane", 8192);
            var ctx = new EmitContext
            {
                Vertices = bp.Vertices,
                Normals = bp.Normals,
                Uvs = bp.Uvs,
                Triangles = bp.GetSubmeshTriangles(0),
                Cutouts = cutouts,
                Y = y,
                MinCellSize = minCellSize
            };
            EmitCarvedGroundCell(ref ctx, minX, maxX, minZ, maxZ);
            return bp;
        }

        private static void EmitQuadDirect(
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            List<int> tris,
            float x0,
            float x1,
            float z0,
            float z1,
            float y)
        {
            int baseIdx = verts.Count;
            verts.Add(new Vector3(x0, y, z0));
            verts.Add(new Vector3(x1, y, z0));
            verts.Add(new Vector3(x0, y, z1));
            verts.Add(new Vector3(x1, y, z1));

            Vector3 up = new Vector3(0f, 1f, 0f);
            norms.Add(up);
            norms.Add(up);
            norms.Add(up);
            norms.Add(up);

            uvs.Add(new Vector2(x0, z0));
            uvs.Add(new Vector2(x1, z0));
            uvs.Add(new Vector2(x0, z1));
            uvs.Add(new Vector2(x1, z1));

            tris.Add(baseIdx);
            tris.Add(baseIdx + 2);
            tris.Add(baseIdx + 1);

            tris.Add(baseIdx + 2);
            tris.Add(baseIdx + 3);
            tris.Add(baseIdx + 1);
        }

        private static WaterCutout2D[] CollectOverlappingWaterCutouts(
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            IReadOnlyList<CanonicalWaterBody> waterBodies)
        {
            if (waterBodies == null || waterBodies.Count == 0) return null;

            List<WaterCutout2D> list = null;
            for (int i = 0; i < waterBodies.Count; i++)
            {
                CanonicalWaterBody wb = waterBodies[i];
                if (wb == null) continue;

                WaterCutout2D cut = null;
                if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                {
                    Vector2[] poly = PolylineMath2D.ToXZ(wb.OuterPolygonLocal);
                    ComputeBounds2D(poly, 0f, out float x0, out float x1, out float z0, out float z1);
                    if (x1 < minX || x0 > maxX || z1 < minZ || z0 > maxZ) continue;

                    var boundaryEdges = new List<Segment2D>(16);
                    Segment2D[] outerRayEdges = ExtractRingEdgesForChunk(poly, minX, maxX, minZ, maxZ, boundaryEdges);

                    List<HoleRing2D> holes = null;
                    if (wb.InnerHoles != null && wb.InnerHoles.Count > 0)
                    {
                        for (int h = 0; h < wb.InnerHoles.Count; h++)
                        {
                            PolygonRing ring = wb.InnerHoles[h];
                            if (ring?.Points == null || ring.Points.Length < 3) continue;
                            Vector2[] holePts = PolylineMath2D.ToXZ(ring.Points);
                            ComputeBounds2D(holePts, 0f, out float hx0, out float hx1, out float hz0, out float hz1);
                            if (hx1 < minX || hx0 > maxX || hz1 < minZ || hz0 > maxZ) continue;

                            Segment2D[] holeRayEdges = ExtractRingEdgesForChunk(holePts, minX, maxX, minZ, maxZ, boundaryEdges);
                            holes ??= new List<HoleRing2D>(wb.InnerHoles.Count);
                            holes.Add(new HoleRing2D(holeRayEdges, hx0, hx1, hz0, hz1));
                        }
                    }

                    cut = new WaterCutout2D
                    {
                        IsArea = true,
                        OuterRayEdges = outerRayEdges,
                        ChunkBoundaryEdges = boundaryEdges.ToArray(),
                        Holes = holes != null ? holes.ToArray() : null,
                        MinX = x0,
                        MaxX = x1,
                        MinZ = z0,
                        MaxZ = z1
                    };
                }
                else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                {
                    Vector2[] line = PolylineMath2D.ToXZ(wb.CenterlineLocal);
                    float hw = wb.Width * 0.5f;
                    if (hw < 0.75f) hw = 0.75f;
                    ComputeBounds2D(line, hw, out float x0, out float x1, out float z0, out float z1);
                    if (x1 < minX || x0 > maxX || z1 < minZ || z0 > maxZ) continue;

                    var localSegs = new List<Segment2D>(line.Length - 1);
                    for (int s = 1; s < line.Length; s++)
                    {
                        var seg = new Segment2D(line[s - 1], line[s]);
                        if (seg.MaxX + hw < minX || seg.MinX - hw > maxX ||
                            seg.MaxZ + hw < minZ || seg.MinZ - hw > maxZ)
                        {
                            continue;
                        }
                        localSegs.Add(seg);
                    }
                    if (localSegs.Count == 0) continue;

                    cut = new WaterCutout2D
                    {
                        IsArea = false,
                        ChunkLinearSegments = localSegs.ToArray(),
                        HalfWidth = hw,
                        HalfWidthSq = hw * hw,
                        MinX = x0,
                        MaxX = x1,
                        MinZ = z0,
                        MaxZ = z1
                    };
                }

                if (cut != null)
                {
                    list ??= new List<WaterCutout2D>(4);
                    list.Add(cut);
                }
            }

            return list != null ? list.ToArray() : null;
        }

        private static Segment2D[] ExtractRingEdgesForChunk(
            Vector2[] ring,
            float chunkMinX,
            float chunkMaxX,
            float chunkMinZ,
            float chunkMaxZ,
            List<Segment2D> outBoundaryEdges)
        {
            var rayEdges = new List<Segment2D>(ring.Length);
            int n = ring.Length;
            for (int i = 0; i < n; i++)
            {
                var seg = new Segment2D(ring[i], ring[(i + 1) % n]);

                // Only edges intersecting [chunkMinX, chunkMaxX] x [chunkMinZ, chunkMaxZ] can touch any sub-cell.
                if (SegmentIntersectsBox2DScalar(seg.Ax, seg.Az, seg.Bx, seg.Bz, seg.Dx, seg.Dz, chunkMinX, chunkMaxX, chunkMinZ, chunkMaxZ))
                {
                    outBoundaryEdges.Add(seg);
                }

                // Only edges overlapping [chunkMinZ, chunkMaxZ] and reaching >= chunkMinX can be crossed by a +X ray.
                if (seg.MaxZ >= chunkMinZ && seg.MinZ <= chunkMaxZ && seg.MaxX >= chunkMinX)
                {
                    rayEdges.Add(seg);
                }
            }
            return rayEdges.ToArray();
        }

        private static void EmitCarvedGroundCell(
            ref EmitContext ctx,
            float x0,
            float x1,
            float z0,
            float z1)
        {
            float dx = x1 - x0;
            float dz = z1 - z0;
            float cx = (x0 + x1) * 0.5f;
            float cz = (z0 + z1) * 0.5f;
            float halfDiag = dx == dz ? dx * HalfSqrt2Conservative : Mathf.Sqrt(dx * dx + dz * dz) * 0.5f;
            WaterCutout2D[] cutouts = ctx.Cutouts;

            if (dx <= ctx.MinCellSize && dz <= ctx.MinCellSize)
            {
                // Conservative leaf emission: all 4 corners and center must be outside water
                // so zero ground overhang enters water; <= 0.707 m setback is concealed by the 1.00 m bank.
                for (int i = 0; i < cutouts.Length; i++)
                {
                    WaterCutout2D cut = cutouts[i];
                    if (cut.MaxX < x0 || cut.MinX > x1 || cut.MaxZ < z0 || cut.MinZ > z1) continue;

                    if (cut.IsArea)
                    {
                        if (cut.ContainsAreaPointUncheckedAabb(cx, cz) ||
                            cut.ContainsAreaPointUncheckedAabb(x0, z0) ||
                            cut.ContainsAreaPointUncheckedAabb(x1, z0) ||
                            cut.ContainsAreaPointUncheckedAabb(x0, z1) ||
                            cut.ContainsAreaPointUncheckedAabb(x1, z1))
                        {
                            return;
                        }
                    }
                    else if (cut.LinearLeafHitsAnySample(x0, x1, z0, z1, cx, cz, halfDiag))
                    {
                        return;
                    }
                }

                EmitQuadDirect(ctx.Vertices, ctx.Normals, ctx.Uvs, ctx.Triangles, x0, x1, z0, z1, ctx.Y);
                return;
            }

            // Single-pass exact overlap + boundary/capsule pruning before recursing:
            // - If any single water body covers the entire cell without boundary intersection, prune (0 quads).
            // - If no water body overlaps or touches the cell, emit 1 single dry quad.
            bool anyBoundaryTouches = false;
            for (int i = 0; i < cutouts.Length; i++)
            {
                WaterCutout2D cut = cutouts[i];
                if (cut.MaxX < x0 || cut.MinX > x1 || cut.MaxZ < z0 || cut.MinZ > z1) continue;

                if (cut.IsArea)
                {
                    if (cut.AreaBoundaryTouchesBox(x0, x1, z0, z1))
                    {
                        anyBoundaryTouches = true;
                    }
                    else if (cut.ContainsAreaPointUncheckedAabb(cx, cz))
                    {
                        // Cell is connected and disjoint from outer/hole edges while center is wet -> uniformly wet.
                        return;
                    }
                }
                else
                {
                    LinearBoxRelation rel = cut.ClassifyLinearBox(x0, x1, z0, z1, cx, cz, halfDiag);
                    if (rel == LinearBoxRelation.UniformlyWet)
                    {
                        return;
                    }
                    if (rel == LinearBoxRelation.BoundaryTouches)
                    {
                        anyBoundaryTouches = true;
                    }
                }
            }

            if (!anyBoundaryTouches)
            {
                EmitQuadDirect(ctx.Vertices, ctx.Normals, ctx.Uvs, ctx.Triangles, x0, x1, z0, z1, ctx.Y);
                return;
            }

            if (dx > ctx.MinCellSize && dz > ctx.MinCellSize)
            {
                EmitCarvedGroundCell(ref ctx, x0, cx, z0, cz);
                EmitCarvedGroundCell(ref ctx, cx, x1, z0, cz);
                EmitCarvedGroundCell(ref ctx, x0, cx, cz, z1);
                EmitCarvedGroundCell(ref ctx, cx, x1, cz, z1);
            }
            else if (dx > ctx.MinCellSize)
            {
                EmitCarvedGroundCell(ref ctx, x0, cx, z0, z1);
                EmitCarvedGroundCell(ref ctx, cx, x1, z0, z1);
            }
            else
            {
                EmitCarvedGroundCell(ref ctx, x0, x1, z0, cz);
                EmitCarvedGroundCell(ref ctx, x0, x1, cz, z1);
            }
        }

        /// <summary>
        /// Returns true if closed segment [a, b] intersects the solid closed AABB [x0, x1] x [z0, z1],
        /// including boundary crossings and segments lying wholly inside the box.
        /// </summary>
        internal static bool SegmentIntersectsBox2D(Vector2 a, Vector2 b, float x0, float x1, float z0, float z1)
        {
            return SegmentIntersectsBox2DScalar(a.x, a.y, b.x, b.y, b.x - a.x, b.y - a.y, x0, x1, z0, z1);
        }

        private static bool SegmentIntersectsBox2DScalar(
            float ax, float az, float bx, float bz, float dx, float dz,
            float x0, float x1, float z0, float z1)
        {
            float sMinX = ax < bx ? ax : bx;
            float sMaxX = ax > bx ? ax : bx;
            if (sMaxX < x0 || sMinX > x1) return false;

            float sMinZ = az < bz ? az : bz;
            float sMaxZ = az > bz ? az : bz;
            if (sMaxZ < z0 || sMinZ > z1) return false;

            if ((ax >= x0 && ax <= x1 && az >= z0 && az <= z1) ||
                (bx >= x0 && bx <= x1 && bz >= z0 && bz <= z1))
            {
                return true;
            }

            float tMin = 0f;
            float tMax = 1f;

            if (dx > -1e-8f && dx < 1e-8f)
            {
                if (ax < x0 || ax > x1) return false;
            }
            else
            {
                float invDx = 1f / dx;
                float tx0 = (x0 - ax) * invDx;
                float tx1 = (x1 - ax) * invDx;
                if (tx0 > tx1) { float tmp = tx0; tx0 = tx1; tx1 = tmp; }
                if (tx0 > tMin) tMin = tx0;
                if (tx1 < tMax) tMax = tx1;
                if (tMin > tMax) return false;
            }

            if (dz > -1e-8f && dz < 1e-8f)
            {
                if (az < z0 || az > z1) return false;
            }
            else
            {
                float invDz = 1f / dz;
                float tz0 = (z0 - az) * invDz;
                float tz1 = (z1 - az) * invDz;
                if (tz0 > tz1) { float tmp = tz0; tz0 = tz1; tz1 = tmp; }
                if (tz0 > tMin) tMin = tz0;
                if (tz1 < tMax) tMax = tz1;
                if (tMin > tMax) return false;
            }

            return tMin <= tMax;
        }

        internal static float SqrDistSegmentToBox2D(Vector2 a, Vector2 b, float x0, float x1, float z0, float z1)
        {
            var seg = new Segment2D(a, b);
            if (SegmentIntersectsBox2DScalar(seg.Ax, seg.Az, seg.Bx, seg.Bz, seg.Dx, seg.Dz, x0, x1, z0, z1))
                return 0f;

            float minSq = SqrDistPointToBox2DScalar(seg.Ax, seg.Az, x0, x1, z0, z1);
            float d = SqrDistPointToBox2DScalar(seg.Bx, seg.Bz, x0, x1, z0, z1);
            if (d < minSq) minSq = d;

            d = DistSqPointToSegmentScalar(x0, z0, seg);
            if (d < minSq) minSq = d;
            d = DistSqPointToSegmentScalar(x1, z0, seg);
            if (d < minSq) minSq = d;
            d = DistSqPointToSegmentScalar(x0, z1, seg);
            if (d < minSq) minSq = d;
            d = DistSqPointToSegmentScalar(x1, z1, seg);
            if (d < minSq) minSq = d;

            return minSq;
        }

        private static float DistSqPointToSegmentScalar(float px, float pz, in Segment2D seg)
        {
            float vx = px - seg.Ax;
            float vz = pz - seg.Az;
            float t = (vx * seg.Dx + vz * seg.Dz) * seg.InvLenSq;
            if (t < 0f) t = 0f;
            else if (t > 1f) t = 1f;
            float ex = vx - seg.Dx * t;
            float ez = vz - seg.Dz * t;
            return ex * ex + ez * ez;
        }

        private static float SqrDistPointToBox2DScalar(float px, float pz, float x0, float x1, float z0, float z1)
        {
            float dx = px < x0 ? (x0 - px) : (px > x1 ? (px - x1) : 0f);
            float dz = pz < z0 ? (z0 - pz) : (pz > z1 ? (pz - z1) : 0f);
            return dx * dx + dz * dz;
        }

        private static bool IsPointInEdges2D(float px, float pz, Segment2D[] edges)
        {
            if (edges == null || edges.Length == 0) return false;
            bool inside = false;
            for (int i = 0; i < edges.Length; i++)
            {
                ref readonly Segment2D seg = ref edges[i];
                if (seg.MaxX < px || seg.MaxZ < pz || seg.MinZ > pz) continue;
                if (((seg.Az > pz) != (seg.Bz > pz)) &&
                    (px < seg.Dx * (pz - seg.Az) / seg.Dz + seg.Ax))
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
