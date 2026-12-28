using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Deterministic offline <see cref="IChunkDataSource"/> that partitions a canonical <see cref="RoadNetworkData"/>
    /// into single-owner <see cref="ChunkPayload"/> slices with exact 1-ring boundary halos.
    /// Zero network I/O; suitable for local streaming scenes and deterministic automated tests.
    /// </summary>
    public sealed class RoadNetworkPartitionSource : IChunkDataSource
    {
        public const float SpatialHaloMarginMeters = 24.0f;

        private readonly Dictionary<ChunkCoord, ChunkPayload> _chunks;
        private readonly List<ChunkCoord> _sortedCoords;

        public WorldChunkGrid Grid { get; }
        public IReadOnlyList<ChunkCoord> AvailableChunks => _sortedCoords;

        public RoadNetworkPartitionSource(RoadNetworkData sourceNetwork, WorldChunkGrid grid)
        {
            if (sourceNetwork == null) throw new ArgumentNullException(nameof(sourceNetwork));
            Grid = grid ?? throw new ArgumentNullException(nameof(grid));

            _chunks = PartitionNetwork(sourceNetwork, grid);
            _sortedCoords = new List<ChunkCoord>(_chunks.Keys);
            _sortedCoords.Sort();
        }

        public bool CanProvideChunk(ChunkCoord coord) => _chunks.ContainsKey(coord);

        /// <summary>
        /// Synchronous O(1) lookup for pre-partitioned offline topology so simulation residency
        /// does not depend on visual mesh worker completion order or timing.
        /// </summary>
        public bool TryGetImmediatePayload(ChunkCoord coord, out ChunkPayload payload) =>
            _chunks.TryGetValue(coord, out payload);

        public Task<ChunkPayload> LoadChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_chunks.TryGetValue(coord, out ChunkPayload payload))
            {
                return Task.FromResult(payload);
            }

            return Task.FromResult(new ChunkPayload(coord, Grid.GetChunkBounds(coord), new RoadNetworkData()));
        }

        /// <summary>
        /// Extracts a single <see cref="ChunkPayload"/> owned by <paramref name="targetCoord"/> from a larger
        /// network (such as a padded OSM tile import), attaching 1-ring boundary halo segments and junctions.
        /// </summary>
        public static ChunkPayload ExtractSingleChunk(RoadNetworkData network, WorldChunkGrid grid, ChunkCoord targetCoord)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            if (grid == null) throw new ArgumentNullException(nameof(grid));

            Dictionary<ChunkCoord, ChunkPayload> all = PartitionNetwork(network, grid);
            if (all.TryGetValue(targetCoord, out ChunkPayload payload))
            {
                return payload;
            }

            return new ChunkPayload(targetCoord, grid.GetChunkBounds(targetCoord), new RoadNetworkData
            {
                Metadata = CloneMetadataHeader(network.Metadata)
            });
        }

        private static Dictionary<ChunkCoord, ChunkPayload> PartitionNetwork(RoadNetworkData source, WorldChunkGrid grid)
        {
            source.BuildIndexes();

            var buckets = new Dictionary<ChunkCoord, RoadNetworkData>();
            var segmentOwner = new Dictionary<long, ChunkCoord>(source.Segments.Count);
            var junctionOwner = new Dictionary<ulong, ChunkCoord>(source.Junctions.Count);

            RoadNetworkData GetOrCreateBucket(ChunkCoord coord)
            {
                if (!buckets.TryGetValue(coord, out RoadNetworkData bucket))
                {
                    bucket = new RoadNetworkData { Metadata = CloneMetadataHeader(source.Metadata) };
                    buckets[coord] = bucket;
                }
                return bucket;
            }

            // 1. Road segments (single-owner by arc-length midpoint)
            var seenSegIds = new HashSet<long>();
            for (int i = 0; i < source.Segments.Count; i++)
            {
                var seg = source.Segments[i];
                if (seg == null || !seenSegIds.Add(seg.SegmentId)) continue;
                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, seg);
                segmentOwner[seg.SegmentId] = owner;
                GetOrCreateBucket(owner).Segments.Add(seg);
            }

            // 2. Lanes follow their parent segment's owner so every segment owns its lanes atomically.
            var seenLaneIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < source.Lanes.Count; i++)
            {
                var lane = source.Lanes[i];
                if (lane == null || string.IsNullOrEmpty(lane.LaneId) || !seenLaneIds.Add(lane.LaneId)) continue;
                ChunkCoord owner = segmentOwner.TryGetValue(lane.ParentSegmentId, out ChunkCoord segCoord)
                    ? segCoord
                    : (lane.Centerline != null && lane.Centerline.Length > 0
                        ? grid.WorldToChunk(lane.Centerline[lane.Centerline.Length / 2])
                        : new ChunkCoord(0, 0));
                GetOrCreateBucket(owner).Lanes.Add(lane);
            }

            // 3. Junctions (single-owner by junction position)
            var seenJuncIds = new HashSet<ulong>();
            for (int i = 0; i < source.Junctions.Count; i++)
            {
                var junc = source.Junctions[i];
                if (junc == null || !seenJuncIds.Add(junc.JunctionId)) continue;
                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, junc);
                junctionOwner[junc.JunctionId] = owner;
                GetOrCreateBucket(owner).Junctions.Add(junc);
            }

            // 4. Turn restrictions follow their via-junction's owner (or fallback to first chunk).
            for (int i = 0; i < source.Restrictions.Count; i++)
            {
                var r = source.Restrictions[i];
                if (r == null) continue;
                ChunkCoord owner = junctionOwner.TryGetValue(r.ViaNodeId, out ChunkCoord jc)
                    ? jc
                    : new ChunkCoord(0, 0);
                GetOrCreateBucket(owner).Restrictions.Add(r);
            }

            // 5. Buildings, WaterBodies, LandAreas, Trees (single-owner by centroid/position + ID dedup)
            if (source.Buildings != null)
            {
                var seenBuildings = new HashSet<ulong>();
                for (int i = 0; i < source.Buildings.Count; i++)
                {
                    var b = source.Buildings[i];
                    if (b == null) continue;
                    if (b.OsmWayId != 0 && !seenBuildings.Add(b.OsmWayId)) continue;
                    GetOrCreateBucket(ChunkFeatureOwnerRule.GetOwnerChunk(grid, b)).Buildings.Add(b);
                }
            }

            if (source.WaterBodies != null)
            {
                var seenWater = new HashSet<ulong>();
                for (int i = 0; i < source.WaterBodies.Count; i++)
                {
                    var w = source.WaterBodies[i];
                    if (w == null) continue;
                    if (w.OsmId != 0 && !seenWater.Add(w.OsmId)) continue;
                    GetOrCreateBucket(ChunkFeatureOwnerRule.GetOwnerChunk(grid, w)).WaterBodies.Add(w);
                }
            }

            if (source.LandAreas != null)
            {
                var seenLand = new HashSet<ulong>();
                for (int i = 0; i < source.LandAreas.Count; i++)
                {
                    var l = source.LandAreas[i];
                    if (l == null) continue;
                    if (l.OsmId != 0 && !seenLand.Add(l.OsmId)) continue;
                    GetOrCreateBucket(ChunkFeatureOwnerRule.GetOwnerChunk(grid, l)).LandAreas.Add(l);
                }
            }

            if (source.Trees != null)
            {
                var seenTrees = new HashSet<ulong>();
                for (int i = 0; i < source.Trees.Count; i++)
                {
                    var t = source.Trees[i];
                    if (t == null) continue;
                    if (t.OsmNodeId != 0 && !seenTrees.Add(t.OsmNodeId)) continue;
                    GetOrCreateBucket(ChunkFeatureOwnerRule.GetOwnerChunk(grid, t)).Trees.Add(t);
                }
            }

            // 6. Build 1-ring topological + 24 m spatial proximity halo per chunk so multi-hop stubs
            //    (e.g. a 1 m footway crossing next to a 17.5 m arterial in the neighboring chunk) still
            //    receive the nearby arterial for sidewalk trimming and building clearance.
            var spatialHaloByChunk = BuildSpatialRoadHaloMap(source.Segments, buckets, grid, SpatialHaloMarginMeters);

            var result = new Dictionary<ChunkCoord, ChunkPayload>(buckets.Count);
            foreach (var kv in buckets)
            {
                ChunkCoord coord = kv.Key;
                RoadNetworkData owned = kv.Value;
                owned.BuildIndexes();

                var haloSegs = new List<CanonicalRoadSegment>();
                var haloSegIds = new HashSet<long>();
                var haloJuncs = new List<CanonicalJunction>();
                var haloJuncIds = new HashSet<ulong>();

                // Gather boundary junctions referenced by owned segments (StartNodeId / EndNodeId)
                for (int i = 0; i < owned.Segments.Count; i++)
                {
                    var seg = owned.Segments[i];
                    CollectHaloForJunction(seg.StartNodeId, owned, source, haloJuncs, haloJuncIds, haloSegs, haloSegIds);
                    CollectHaloForJunction(seg.EndNodeId, owned, source, haloJuncs, haloJuncIds, haloSegs, haloSegIds);
                }

                // Gather neighbor segments touching owned junctions
                for (int i = 0; i < owned.Junctions.Count; i++)
                {
                    var junc = owned.Junctions[i];
                    if (junc.ConnectedSegmentIds == null) continue;
                    for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
                    {
                        long segId = junc.ConnectedSegmentIds[k];
                        if (owned.SegmentMap.ContainsKey(segId) || !haloSegIds.Add(segId)) continue;
                        if (source.TryGetSegment(segId, out var neighborSeg) && neighborSeg != null)
                        {
                            haloSegs.Add(neighborSeg);
                        }
                    }
                }

                // Gather nearby layer-0 vehicular road segments within SpatialHaloMarginMeters of chunk bounds
                if (spatialHaloByChunk.TryGetValue(coord, out var nearbySegs))
                {
                    for (int i = 0; i < nearbySegs.Count; i++)
                    {
                        var seg = nearbySegs[i];
                        if (seg == null || owned.SegmentMap.ContainsKey(seg.SegmentId) || !haloSegIds.Add(seg.SegmentId))
                            continue;
                        haloSegs.Add(seg);
                    }
                }

                result[coord] = new ChunkPayload(coord, grid.GetChunkBounds(coord), owned, haloSegs, haloJuncs);
            }

            return result;
        }

        private static Dictionary<ChunkCoord, List<CanonicalRoadSegment>> BuildSpatialRoadHaloMap(
            List<CanonicalRoadSegment> segments,
            Dictionary<ChunkCoord, RoadNetworkData> buckets,
            WorldChunkGrid grid,
            float marginMeters)
        {
            var map = new Dictionary<ChunkCoord, List<CanonicalRoadSegment>>(buckets.Count);
            if (segments == null || segments.Count == 0 || marginMeters <= 0f) return map;

            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (seg.RoadClass == RoadClass.Footway ||
                    seg.RoadClass == RoadClass.Cycleway ||
                    seg.RoadClass == RoadClass.Pedestrian ||
                    seg.RoadClass == RoadClass.Track ||
                    seg.RoadClass == RoadClass.Other)
                    continue;

                float minX = float.MaxValue, maxX = float.MinValue;
                float minZ = float.MaxValue, maxZ = float.MinValue;
                for (int p = 0; p < seg.Polyline.Length; p++)
                {
                    Vector3 pt = seg.Polyline[p];
                    if (pt.x < minX) minX = pt.x;
                    if (pt.x > maxX) maxX = pt.x;
                    if (pt.z < minZ) minZ = pt.z;
                    if (pt.z > maxZ) maxZ = pt.z;
                }

                ChunkCoord cMin = grid.WorldToChunk(new UnityEngine.Vector3(minX - marginMeters, 0f, minZ - marginMeters));
                ChunkCoord cMax = grid.WorldToChunk(new UnityEngine.Vector3(maxX + marginMeters, 0f, maxZ + marginMeters));

                for (int cz = cMin.Z; cz <= cMax.Z; cz++)
                {
                    for (int cx = cMin.X; cx <= cMax.X; cx++)
                    {
                        var coord = new ChunkCoord(cx, cz);
                        if (!buckets.ContainsKey(coord)) continue;
                        if (!map.TryGetValue(coord, out var list))
                        {
                            list = new List<CanonicalRoadSegment>(16);
                            map[coord] = list;
                        }
                        list.Add(seg);
                    }
                }
            }

            return map;
        }

        private static void CollectHaloForJunction(
            ulong nodeId,
            RoadNetworkData owned,
            RoadNetworkData source,
            List<CanonicalJunction> haloJuncs,
            HashSet<ulong> haloJuncIds,
            List<CanonicalRoadSegment> haloSegs,
            HashSet<long> haloSegIds)
        {
            if (nodeId == 0) return;
            if (!source.TryGetJunction(nodeId, out var junc) || junc == null) return;

            if (!owned.JunctionMap.ContainsKey(junc.JunctionId) && haloJuncIds.Add(junc.JunctionId))
            {
                haloJuncs.Add(junc);
            }

            if (junc.ConnectedSegmentIds == null) return;
            for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
            {
                long segId = junc.ConnectedSegmentIds[k];
                if (owned.SegmentMap.ContainsKey(segId) || !haloSegIds.Add(segId)) continue;
                if (source.TryGetSegment(segId, out var neighborSeg) && neighborSeg != null)
                {
                    haloSegs.Add(neighborSeg);
                }
            }
        }

        private static MapMetadata CloneMetadataHeader(MapMetadata src)
        {
            if (src == null) return new MapMetadata();
            return new MapMetadata
            {
                SourceHash = src.SourceHash,
                CacheKey = src.CacheKey,
                SourceContentHash = src.SourceContentHash,
                DatasetVersion = src.DatasetVersion,
                TimestampUtc = src.TimestampUtc,
                OriginLatitude = src.OriginLatitude,
                OriginLongitude = src.OriginLongitude,
                OriginElevation = src.OriginElevation,
                RadiusMeters = src.RadiusMeters,
                ScaleCorrection = src.ScaleCorrection,
                AttributionNotice = src.AttributionNotice
            };
        }
    }
}
