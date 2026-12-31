using System;
using System.Collections.Generic;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Computes cross-chunk owner dependencies, clipped multi-chunk linear slices,
    /// and 1-ring topological boundary halos for offline chunk baking.
    /// </summary>
    internal static class ChunkHaloDependencyBuilder
    {
        public static void AddCrossedWaterBodyDependencies(
            CanonicalWaterBody water,
            ChunkCoord owner,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            HashSet<ChunkCoord> intersectedScratch)
        {
            if (water == null) return;

            intersectedScratch.Clear();
            if (water.IsArea)
            {
                CollectIntersectedChunksForClosedRing(water.OuterPolygonLocal, grid, intersectedScratch);
                if (water.InnerHoles != null)
                {
                    for (int h = 0; h < water.InnerHoles.Count; h++)
                    {
                        CollectIntersectedChunksForClosedRing(water.InnerHoles[h]?.Points, grid, intersectedScratch);
                    }
                }
            }
            else if (water.CenterlineLocal != null && water.CenterlineLocal.Length >= 2)
            {
                CollectIntersectedChunksForPolyline(water.CenterlineLocal, grid, intersectedScratch);
            }

            foreach (ChunkCoord crossed in intersectedScratch)
            {
                state.ExpandBounds(crossed);
                if (crossed == owner) continue;
                state.GetBucket(crossed).OwnerDependencies.Add(owner);
            }
        }

        private static void CollectIntersectedChunksForClosedRing(
            Vector3[] ring,
            WorldChunkGrid grid,
            HashSet<ChunkCoord> result)
        {
            if (ring == null || ring.Length < 2) return;
            float cs = grid.ChunkSizeMeters;
            for (int i = 0; i < ring.Length; i++)
            {
                Vector3 a = ring[i];
                Vector3 b = ring[(i + 1) % ring.Length];
                ChunkCoord ca = grid.WorldToChunk(a);
                ChunkCoord cb = grid.WorldToChunk(b);
                result.Add(ca);
                result.Add(cb);
                if (ca == cb) continue;

                int minX = Math.Min(ca.X, cb.X);
                int maxX = Math.Max(ca.X, cb.X);
                int minZ = Math.Min(ca.Z, cb.Z);
                int maxZ = Math.Max(ca.Z, cb.Z);
                for (int x = minX; x <= maxX; x++)
                {
                    float x0 = x * cs;
                    float x1 = x0 + cs;
                    for (int z = minZ; z <= maxZ; z++)
                    {
                        var candidate = new ChunkCoord(x, z);
                        if (result.Contains(candidate)) continue;
                        float z0 = z * cs;
                        float z1 = z0 + cs;
                        if (SegmentIntersectsAabb2D(a.x, a.z, b.x, b.z, x0, x1, z0, z1, out _, out _))
                        {
                            result.Add(candidate);
                        }
                    }
                }
            }
        }

        public static void AddCrossedSegmentHalosAndDependencies(
            CanonicalRoadSegment seg,
            ChunkCoord owner,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            HashSet<ChunkCoord> intersectedScratch)
        {
            CollectIntersectedChunksForPolyline(seg.Polyline, grid, intersectedScratch);
            foreach (ChunkCoord crossed in intersectedScratch)
            {
                state.ExpandBounds(crossed);
                if (crossed == owner) continue;

                MutableChunkBucket crossedBucket = state.GetBucket(crossed);
                crossedBucket.OwnerDependencies.Add(owner);
                if (crossedBucket.HaloSegmentIds.Add(seg.SegmentId))
                {
                    crossedBucket.HaloSegments.Add(seg);
                }
            }
        }

        public static void AddCrossedLosslessLineSlicesAndDependencies(
            LosslessOsmFeatureRecord rec,
            ChunkCoord owner,
            bool isRoadWay,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            HashSet<ChunkCoord> intersectedScratch)
        {
            // For non-road multi-chunk linear features (railways, power lines, waterways, barriers), emit clipped visual slices (PartIndex >= 1)
            // and record OwnerDependencies so every crossed chunk knows the canonical owner.
            if (rec.GeometryKind != LosslessGeometryKind.Line ||
                rec.Rings == null || rec.Rings.Length == 0 || rec.Rings[0] == null || rec.Rings[0].Length < 2)
            {
                return;
            }

            CollectIntersectedChunksForPolyline(rec.Rings[0], grid, intersectedScratch);
            if (intersectedScratch.Count <= 1) return;

            var sortedCrossed = new List<ChunkCoord>(intersectedScratch);
            sortedCrossed.Sort();

            ushort nextPart = 1;
            for (int c = 0; c < sortedCrossed.Count; c++)
            {
                ChunkCoord crossed = sortedCrossed[c];
                state.ExpandBounds(crossed);
                if (crossed == owner) continue;

                MutableChunkBucket crossedBucket = state.GetBucket(crossed);
                crossedBucket.OwnerDependencies.Add(owner);

                if (!isRoadWay && nextPart < ushort.MaxValue)
                {
                    List<Vector3[]> clippedRuns = ClipPolylineToChunkBounds(rec.Rings[0], grid.GetChunkBounds(crossed));
                    for (int r = 0; r < clippedRuns.Count && nextPart < ushort.MaxValue; r++)
                    {
                        crossedBucket.RawFeatures.Add(new LosslessOsmFeatureRecord
                        {
                            Kind = rec.Kind,
                            OsmId = rec.OsmId,
                            Version = rec.Version,
                            IsInScope = rec.IsInScope,
                            GeometryKind = LosslessGeometryKind.Line,
                            Layer = rec.Layer,
                            PartIndex = nextPart++,
                            ParentKind = rec.ParentKind,
                            ParentOsmId = rec.ParentOsmId,
                            Tags = rec.Tags,
                            Rings = new[] { clippedRuns[r] },
                            RingRoles = new byte[] { 0 },
                            NodeRefs = Array.Empty<ulong>(),
                            RelationMembers = Array.Empty<LosslessOsmMember>()
                        });
                    }
                }
            }
        }

        public static void BuildBoundaryHalos(ChunkPartitionResult state, RoadNetworkData network)
        {
            // Complete 1-ring boundary halos (endpoint junctions of owned + intersecting halo segments, plus neighbor segments).
            foreach (var kv in state.Buckets)
            {
                MutableChunkBucket bucket = kv.Value;
                bucket.Owned.BuildIndexes();

                for (int i = 0; i < bucket.Owned.Segments.Count; i++)
                {
                    CanonicalRoadSegment seg = bucket.Owned.Segments[i];
                    CollectBoundaryHaloForNode(seg.StartNodeId, bucket, network);
                    CollectBoundaryHaloForNode(seg.EndNodeId, bucket, network);
                }

                // Also ensure endpoint junctions of intersecting multi-chunk halo segments are included so stitching/tapers stay closed.
                int initialHaloSegCount = bucket.HaloSegments.Count;
                for (int i = 0; i < initialHaloSegCount; i++)
                {
                    CanonicalRoadSegment hSeg = bucket.HaloSegments[i];
                    AddHaloJunctionOnly(hSeg.StartNodeId, bucket, network);
                    AddHaloJunctionOnly(hSeg.EndNodeId, bucket, network);
                }

                for (int i = 0; i < bucket.Owned.Junctions.Count; i++)
                {
                    CanonicalJunction junc = bucket.Owned.Junctions[i];
                    if (junc.ConnectedSegmentIds == null) continue;
                    for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
                    {
                        long segId = junc.ConnectedSegmentIds[k];
                        if (bucket.Owned.SegmentMap.ContainsKey(segId) || !bucket.HaloSegmentIds.Add(segId)) continue;
                        if (network.TryGetSegment(segId, out CanonicalRoadSegment neighbor) && neighbor != null)
                        {
                            bucket.HaloSegments.Add(neighbor);
                        }
                    }
                }
            }
        }

        private static void CollectBoundaryHaloForNode(
            ulong nodeId,
            MutableChunkBucket bucket,
            RoadNetworkData source)
        {
            if (nodeId == 0UL || !source.TryGetJunction(nodeId, out CanonicalJunction junc) || junc == null)
                return;

            if (!bucket.Owned.JunctionMap.ContainsKey(junc.JunctionId) && bucket.HaloJunctionIds.Add(junc.JunctionId))
            {
                bucket.HaloJunctions.Add(junc);
            }

            if (junc.ConnectedSegmentIds == null) return;
            for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
            {
                long segId = junc.ConnectedSegmentIds[k];
                if (bucket.Owned.SegmentMap.ContainsKey(segId) || !bucket.HaloSegmentIds.Add(segId)) continue;
                if (source.TryGetSegment(segId, out CanonicalRoadSegment neighbor) && neighbor != null)
                {
                    bucket.HaloSegments.Add(neighbor);
                }
            }
        }

        private static void AddHaloJunctionOnly(
            ulong nodeId,
            MutableChunkBucket bucket,
            RoadNetworkData source)
        {
            if (nodeId == 0UL || !source.TryGetJunction(nodeId, out CanonicalJunction junc) || junc == null)
                return;

            if (!bucket.Owned.JunctionMap.ContainsKey(junc.JunctionId) && bucket.HaloJunctionIds.Add(junc.JunctionId))
            {
                bucket.HaloJunctions.Add(junc);
            }
        }

        private static void CollectIntersectedChunksForPolyline(
            Vector3[] polyline,
            WorldChunkGrid grid,
            HashSet<ChunkCoord> outChunks)
        {
            outChunks.Clear();
            if (polyline == null || polyline.Length == 0) return;

            float cs = grid.ChunkSizeMeters;
            outChunks.Add(grid.WorldToChunk(polyline[0]));

            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 a = polyline[i - 1];
                Vector3 b = polyline[i];
                outChunks.Add(grid.WorldToChunk(b));

                ChunkCoord ca = grid.WorldToChunk(a);
                ChunkCoord cb = grid.WorldToChunk(b);
                if (ca == cb) continue;

                int minX = Math.Min(ca.X, cb.X);
                int maxX = Math.Max(ca.X, cb.X);
                int minZ = Math.Min(ca.Z, cb.Z);
                int maxZ = Math.Max(ca.Z, cb.Z);

                if ((long)(maxX - minX + 1) * (maxZ - minZ + 1) <= 256L)
                {
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        float x0 = cx * cs;
                        float x1 = x0 + cs;
                        for (int cz = minZ; cz <= maxZ; cz++)
                        {
                            float z0 = cz * cs;
                            float z1 = z0 + cs;
                            if (SegmentIntersectsAabb2D(a.x, a.z, b.x, b.z, x0, x1, z0, z1, out _, out _))
                            {
                                outChunks.Add(new ChunkCoord(cx, cz));
                            }
                        }
                    }
                }
                else
                {
                    float dist = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                    int steps = Mathf.CeilToInt(dist / (cs * 0.25f));
                    for (int s = 1; s < steps; s++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, (float)s / steps);
                        outChunks.Add(grid.WorldToChunk(p));
                    }
                }
            }
        }

        private static List<Vector3[]> ClipPolylineToChunkBounds(Vector3[] polyline, ChunkBounds2D bounds)
        {
            var runs = new List<Vector3[]>();
            if (polyline == null || polyline.Length < 2) return runs;

            var cur = new List<Vector3>();
            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 a = polyline[i - 1];
                Vector3 b = polyline[i];

                if (SegmentIntersectsAabb2D(a.x, a.z, b.x, b.z, bounds.MinX, bounds.MaxX, bounds.MinZ, bounds.MaxZ, out float t0, out float t1))
                {
                    Vector3 p0 = Vector3.Lerp(a, b, t0);
                    Vector3 p1 = Vector3.Lerp(a, b, t1);

                    if (cur.Count == 0)
                    {
                        cur.Add(p0);
                    }
                    else if ((cur[cur.Count - 1] - p0).sqrMagnitude > 1e-4f)
                    {
                        if (cur.Count >= 2) runs.Add(cur.ToArray());
                        cur.Clear();
                        cur.Add(p0);
                    }

                    if ((cur[cur.Count - 1] - p1).sqrMagnitude > 1e-6f)
                    {
                        cur.Add(p1);
                    }

                    if (t1 < 0.9999f)
                    {
                        if (cur.Count >= 2) runs.Add(cur.ToArray());
                        cur.Clear();
                    }
                }
                else if (cur.Count > 0)
                {
                    if (cur.Count >= 2) runs.Add(cur.ToArray());
                    cur.Clear();
                }
            }

            if (cur.Count >= 2) runs.Add(cur.ToArray());
            return runs;
        }

        private static bool SegmentIntersectsAabb2D(
            float x0, float z0, float x1, float z1,
            float minX, float maxX, float minZ, float maxZ,
            out float tEnter, out float tExit)
        {
            tEnter = 0f;
            tExit = 1f;
            float dx = x1 - x0;
            float dz = z1 - z0;

            if (!ClipAxis(dx, minX - x0, maxX - x0, ref tEnter, ref tExit)) return false;
            if (!ClipAxis(dz, minZ - z0, maxZ - z0, ref tEnter, ref tExit)) return false;
            return tExit >= tEnter;
        }

        private static bool ClipAxis(float delta, float minDiff, float maxDiff, ref float tEnter, ref float tExit)
        {
            if (Mathf.Abs(delta) < 1e-7f)
            {
                return minDiff <= 0f && maxDiff >= 0f;
            }

            float inv = 1f / delta;
            float t1 = minDiff * inv;
            float t2 = maxDiff * inv;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
            }

            if (t1 > tEnter) tEnter = t1;
            if (t2 < tExit) tExit = t2;
            return tEnter <= tExit;
        }
    }
}
