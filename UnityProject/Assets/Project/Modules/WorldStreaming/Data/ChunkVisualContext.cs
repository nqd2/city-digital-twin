using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>Worker-local spatial broad phase for roads, facades, water seams, and lot exclusions.</summary>
    internal sealed class ChunkVisualContext
    {
        // Covers 2 * StreetLotPlanner.MaxExpandedLotDepth + 8m = 64m so adjacent chunks
        // see identical opposing streets, lots, and OSM buildings across chunk seams.
        internal const float MarginMeters = 64f;
        private const int MaxSecondHopChunkDistance = 8;

        private readonly ChunkCoord _sourceCoord;
        private readonly ChunkBounds2D _search;
        private readonly List<CanonicalWaterBody> _ownedWaterBodies;
        private readonly List<ChunkBounds2D> _waterSearchBoxes;
        private readonly RoadNetworkData _view;
        private readonly HashSet<long> _segments = new HashSet<long>();
        private readonly HashSet<ulong> _junctions = new HashSet<ulong>();
        private readonly HashSet<CanonicalWaterBody> _waterBodies = new HashSet<CanonicalWaterBody>();

        internal ChunkVisualContext(ChunkPayload source, WorldChunkGrid grid, MapMetadata metadata)
        {
            _sourceCoord = source.Coord;

            // BuildIndexes writes counts; never give the geometry view the cached owner's metadata.
            _view = source.CreateHaloView(metadata);
            foreach (var segment in _view.Segments) _segments.Add(segment.SegmentId);
            foreach (var junction in _view.Junctions) _junctions.Add(junction.JunctionId);
            foreach (var water in _view.WaterBodies)
            {
                if (water != null) _waterBodies.Add(water);
            }

            // Accommodate owned geometry beyond the seam, but don't scan a city-sized rectangle for
            // a single long motorway. The baked endpoint halo still applies along the whole segment.
            var bounds = source.Bounds;
            foreach (var road in source.OwnedNetwork.Segments) bounds = Enclose(bounds, road.Polyline);
            foreach (var building in source.OwnedNetwork.Buildings) bounds = Enclose(bounds, building.FootprintLocal);
            var limit = source.Bounds.Expand(2f * grid.ChunkSizeMeters);
            _search = new ChunkBounds2D(Math.Max(bounds.MinX, limit.MinX), Math.Min(bounds.MaxX, limit.MaxX),
                Math.Max(bounds.MinZ, limit.MinZ), Math.Min(bounds.MaxZ, limit.MaxZ)).Expand(MarginMeters);

            // Long rivers/canals and multi-chunk river polygons can span more than 2 chunks beyond their owner.
            // Keep a dedicated water-only search region so embankment clipping and ground carving see all
            // intersecting water bodies without bloating road/building lookups.
            if (source.OwnedNetwork.WaterBodies != null && source.OwnedNetwork.WaterBodies.Count > 0)
            {
                _ownedWaterBodies = source.OwnedNetwork.WaterBodies;
                _waterSearchBoxes = new List<ChunkBounds2D>(_ownedWaterBodies.Count);
                for (int i = 0; i < _ownedWaterBodies.Count; i++)
                {
                    CanonicalWaterBody water = _ownedWaterBodies[i];
                    if (TryComputeWaterBounds(water, out ChunkBounds2D wb))
                    {
                        _waterSearchBoxes.Add(wb.Expand(MarginMeters));
                    }
                }
            }
        }

        internal SortedSet<ChunkCoord> CollectSources(WorldChunkGrid grid,
            IReadOnlyDictionary<ChunkCoord, OfflineChunkIndexEntry> index)
        {
            var sources = new SortedSet<ChunkCoord>();
            var min = grid.WorldToChunkXZ(_search.MinX, _search.MinZ);
            var max = grid.WorldToChunkXZ(_search.MaxX, _search.MaxZ);
            for (int x = min.X; x <= max.X; x++)
            for (int z = min.Z; z <= max.Z; z++)
            {
                var coord = new ChunkCoord(x, z);
                if (!index.TryGetValue(coord, out var entry)) continue;
                sources.Add(coord);
                // One hop is sufficient for roads/lines; multi-chunk water polygons are expanded below.
                foreach (var owner in entry.OwnerDependencies) sources.Add(owner);
            }

            // Follow one extra OwnerDependencies hop from the source chunk's own dependencies so chunks
            // along a multi-chunk river corridor (e.g. linear waterway -> wider riverbank polygon owner)
            // discover distant water polygon owners for accurate ground carving and embankment clipping.
            var secondHopRoots = new HashSet<ChunkCoord>();
            if (index.TryGetValue(_sourceCoord, out var sourceEntry))
            {
                foreach (var dep in sourceEntry.OwnerDependencies) secondHopRoots.Add(dep);
            }

            // Walk the actual corridor of each owned water body (never a bloated off-diagonal AABB) so
            // long rivers/polygons gather every neighboring chunk whose water meets their shoreline.
            if (_ownedWaterBodies != null)
            {
                float stepMeters = Math.Max(16f, grid.ChunkSizeMeters * 0.5f);
                for (int i = 0; i < _ownedWaterBodies.Count; i++)
                {
                    CanonicalWaterBody water = _ownedWaterBodies[i];
                    if (water == null) continue;

                    if (water.IsArea)
                    {
                        CollectWaterPolylineChunks(water.OuterPolygonLocal, closed: true, MarginMeters, stepMeters, grid, index, sources, secondHopRoots);
                        if (water.InnerHoles != null)
                        {
                            for (int h = 0; h < water.InnerHoles.Count; h++)
                            {
                                CollectWaterPolylineChunks(water.InnerHoles[h]?.Points, closed: true, MarginMeters, stepMeters, grid, index, sources, secondHopRoots);
                            }
                        }
                    }
                    else
                    {
                        float pad = MarginMeters + Mathf.Max(0.75f, water.Width * 0.5f);
                        CollectWaterPolylineChunks(water.CenterlineLocal, closed: false, pad, stepMeters, grid, index, sources, secondHopRoots);
                    }
                }
            }

            foreach (var root in secondHopRoots)
            {
                if (!index.TryGetValue(root, out var depEntry)) continue;
                foreach (var dep in depEntry.OwnerDependencies)
                {
                    if (Math.Abs(dep.X - root.X) <= MaxSecondHopChunkDistance &&
                        Math.Abs(dep.Z - root.Z) <= MaxSecondHopChunkDistance)
                    {
                        sources.Add(dep);
                    }
                }
            }

            return sources;
        }

        internal void Include(RoadNetworkData neighbour)
        {
            // The baker assigns each area to exactly one owner. Visit owners once, not their halos.
            foreach (var road in neighbour.Segments)
                if (Overlaps(road.Polyline, road.TotalWidth * 0.5f) && _segments.Add(road.SegmentId))
                    _view.Segments.Add(road);
            foreach (var junction in neighbour.Junctions)
                if (_search.Contains(junction.Position) && _junctions.Add(junction.JunctionId))
                    _view.Junctions.Add(junction);
            foreach (var building in neighbour.Buildings)
                if (Overlaps(building.FootprintLocal)) _view.Buildings.Add(building);
            foreach (var water in neighbour.WaterBodies)
            {
                if (water == null) continue;
                bool overlaps = water.IsArea
                    ? OverlapsWaterSearch(water.OuterPolygonLocal, 0f)
                    : OverlapsWaterSearch(water.CenterlineLocal, Mathf.Max(0.75f, water.Width * 0.5f));
                if (overlaps && _waterBodies.Add(water))
                    _view.WaterBodies.Add(water);
            }
            foreach (var land in neighbour.LandAreas)
                if (Overlaps(land.OuterPolygonLocal)) _view.LandAreas.Add(land);
        }

        internal ChunkPayload Finish(ChunkPayload source)
        {
            // Shared features must be considered in the same order from either side of a seam.
            _view.Segments.Sort((a, b) => a.SegmentId.CompareTo(b.SegmentId));
            _view.Junctions.Sort((a, b) => a.JunctionId.CompareTo(b.JunctionId));
            _view.Buildings.Sort((a, b) => a.OsmWayId.CompareTo(b.OsmWayId));
            _view.WaterBodies.Sort((a, b) => a.OsmId.CompareTo(b.OsmId));
            _view.LandAreas.Sort((a, b) => a.OsmId.CompareTo(b.OsmId));
            _view.BuildIndexes();
            return new ChunkPayload(source, _view);
        }

        private bool Overlaps(Vector3[] points, float halfWidth = 0f)
        {
            if (points == null || points.Length == 0) return false;
            var p = points[0];
            var box = Enclose(new ChunkBounds2D(p.x, p.x, p.z, p.z), points);
            return OverlapsBox(box, _search, halfWidth);
        }

        private bool OverlapsWaterSearch(Vector3[] points, float halfWidth)
        {
            if (points == null || points.Length == 0) return false;
            var p = points[0];
            var box = Enclose(new ChunkBounds2D(p.x, p.x, p.z, p.z), points);
            if (OverlapsBox(box, _search, halfWidth)) return true;

            if (_waterSearchBoxes != null)
            {
                for (int i = 0; i < _waterSearchBoxes.Count; i++)
                {
                    if (OverlapsBox(box, _waterSearchBoxes[i], halfWidth)) return true;
                }
            }
            return false;
        }

        private static bool OverlapsBox(ChunkBounds2D box, ChunkBounds2D target, float pad) =>
            box.MinX <= target.MaxX + pad && box.MaxX >= target.MinX - pad &&
            box.MinZ <= target.MaxZ + pad && box.MaxZ >= target.MinZ - pad;

        private static bool TryComputeWaterBounds(CanonicalWaterBody water, out ChunkBounds2D bounds)
        {
            bounds = default;
            if (water == null) return false;

            Vector3[] points = water.IsArea ? water.OuterPolygonLocal : water.CenterlineLocal;
            if (points == null || points.Length == 0) return false;

            float pad = water.IsArea ? 0f : Mathf.Max(0.75f, water.Width * 0.5f);
            var p0 = points[0];
            bounds = Enclose(new ChunkBounds2D(p0.x, p0.x, p0.z, p0.z), points);
            if (pad > 0f) bounds = bounds.Expand(pad);
            return true;
        }

        private static void CollectWaterPolylineChunks(
            Vector3[] points,
            bool closed,
            float padMeters,
            float stepMeters,
            WorldChunkGrid grid,
            IReadOnlyDictionary<ChunkCoord, OfflineChunkIndexEntry> index,
            SortedSet<ChunkCoord> sources,
            HashSet<ChunkCoord> secondHopRoots)
        {
            if (points == null || points.Length == 0) return;

            int segCount = closed ? points.Length : points.Length - 1;
            if (segCount <= 0)
            {
                AddChunksInBox(points[0].x - padMeters, points[0].x + padMeters, points[0].z - padMeters, points[0].z + padMeters, grid, index, sources, secondHopRoots);
                return;
            }

            for (int i = 0; i < segCount; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[(i + 1) % points.Length];
                float dx = b.x - a.x;
                float dz = b.z - a.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                int steps = Math.Max(1, Mathf.CeilToInt(dist / stepMeters));

                float prevX = a.x;
                float prevZ = a.z;
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    float curX = a.x + dx * t;
                    float curZ = a.z + dz * t;
                    float minX = Math.Min(prevX, curX) - padMeters;
                    float maxX = Math.Max(prevX, curX) + padMeters;
                    float minZ = Math.Min(prevZ, curZ) - padMeters;
                    float maxZ = Math.Max(prevZ, curZ) + padMeters;
                    AddChunksInBox(minX, maxX, minZ, maxZ, grid, index, sources, secondHopRoots);
                    prevX = curX;
                    prevZ = curZ;
                }
            }
        }

        private static void AddChunksInBox(
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            WorldChunkGrid grid,
            IReadOnlyDictionary<ChunkCoord, OfflineChunkIndexEntry> index,
            SortedSet<ChunkCoord> sources,
            HashSet<ChunkCoord> secondHopRoots)
        {
            var cMin = grid.WorldToChunkXZ(minX, minZ);
            var cMax = grid.WorldToChunkXZ(maxX, maxZ);
            for (int x = cMin.X; x <= cMax.X; x++)
            for (int z = cMin.Z; z <= cMax.Z; z++)
            {
                var coord = new ChunkCoord(x, z);
                if (!index.TryGetValue(coord, out var entry)) continue;
                sources.Add(coord);
                foreach (var owner in entry.OwnerDependencies)
                {
                    sources.Add(owner);
                    secondHopRoots.Add(owner);
                }
            }
        }

        private static ChunkBounds2D Enclose(ChunkBounds2D bounds, Vector3[] points)
        {
            if (points == null) return bounds;
            float minX = bounds.MinX, maxX = bounds.MaxX, minZ = bounds.MinZ, maxZ = bounds.MaxZ;
            foreach (var p in points)
            {
                minX = Math.Min(minX, p.x);
                maxX = Math.Max(maxX, p.x);
                minZ = Math.Min(minZ, p.z);
                maxZ = Math.Max(maxZ, p.z);
            }
            return new ChunkBounds2D(minX, maxX, minZ, maxZ);
        }
    }
}
