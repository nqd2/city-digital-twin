using System;
using System.Collections.Generic;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    internal sealed class MutableChunkBucket
    {
        public readonly ChunkCoord Coord;
        public readonly RoadNetworkData Owned;
        public readonly List<CanonicalRoadSegment> HaloSegments = new List<CanonicalRoadSegment>();
        public readonly HashSet<long> HaloSegmentIds = new HashSet<long>();
        public readonly List<CanonicalJunction> HaloJunctions = new List<CanonicalJunction>();
        public readonly HashSet<ulong> HaloJunctionIds = new HashSet<ulong>();
        public readonly List<LosslessOsmFeatureRecord> RawFeatures = new List<LosslessOsmFeatureRecord>();
        public readonly HashSet<ChunkCoord> OwnerDependencies = new HashSet<ChunkCoord>();

        public MutableChunkBucket(ChunkCoord coord, MapMetadata templateMeta)
        {
            MapMetadata meta = templateMeta ?? new MapMetadata();
            Coord = coord;
            Owned = new RoadNetworkData
            {
                Metadata = new MapMetadata
                {
                    SourceHash = meta.SourceHash,
                    SourceContentHash = meta.SourceContentHash,
                    DatasetVersion = meta.DatasetVersion,
                    OriginLatitude = meta.OriginLatitude,
                    OriginLongitude = meta.OriginLongitude,
                    ScaleCorrection = meta.ScaleCorrection,
                    AttributionNotice = meta.AttributionNotice
                }
            };
        }

        public bool HasAnyData =>
            Owned.Segments.Count > 0 ||
            Owned.Lanes.Count > 0 ||
            Owned.Junctions.Count > 0 ||
            Owned.Restrictions.Count > 0 ||
            Owned.Buildings.Count > 0 ||
            Owned.WaterBodies.Count > 0 ||
            Owned.LandAreas.Count > 0 ||
            Owned.Trees.Count > 0 ||
            HaloSegments.Count > 0 ||
            HaloJunctions.Count > 0 ||
            RawFeatures.Count > 0 ||
            OwnerDependencies.Count > 0;
    }

    internal sealed class ChunkPartitionResult
    {
        private readonly MapMetadata _templateMeta;

        public Dictionary<ChunkCoord, MutableChunkBucket> Buckets { get; }
        public Dictionary<(byte kind, ulong id), ElementLocatorRow> ElementLocators { get; }
        public bool HasChunkBounds { get; private set; }
        public int MinChunkX { get; private set; }
        public int MaxChunkX { get; private set; }
        public int MinChunkZ { get; private set; }
        public int MaxChunkZ { get; private set; }

        public ChunkPartitionResult(MapMetadata templateMeta, int elementLocatorCapacity)
        {
            _templateMeta = templateMeta;
            Buckets = new Dictionary<ChunkCoord, MutableChunkBucket>();
            ElementLocators = new Dictionary<(byte kind, ulong id), ElementLocatorRow>(elementLocatorCapacity);
        }

        public MutableChunkBucket GetBucket(ChunkCoord coord)
        {
            if (!Buckets.TryGetValue(coord, out MutableChunkBucket bucket))
            {
                bucket = new MutableChunkBucket(coord, _templateMeta);
                Buckets[coord] = bucket;
            }
            return bucket;
        }

        public void ExpandBounds(ChunkCoord coord)
        {
            if (!HasChunkBounds)
            {
                MinChunkX = MaxChunkX = coord.X;
                MinChunkZ = MaxChunkZ = coord.Z;
                HasChunkBounds = true;
            }
            else
            {
                if (coord.X < MinChunkX) MinChunkX = coord.X;
                if (coord.X > MaxChunkX) MaxChunkX = coord.X;
                if (coord.Z < MinChunkZ) MinChunkZ = coord.Z;
                if (coord.Z > MaxChunkZ) MaxChunkZ = coord.Z;
            }
        }

        public void FinalizeEmptyBounds()
        {
            if (!HasChunkBounds)
            {
                MinChunkX = MaxChunkX = 0;
                MinChunkZ = MaxChunkZ = 0;
            }
        }

        public void RecordLocator(OsmElementKind kind, ulong id, ChunkCoord owner, Vector3 pos, bool overwrite)
        {
            if (kind == OsmElementKind.None || id == 0UL) return;
            var key = ((byte)kind, id);
            if (!overwrite && ElementLocators.ContainsKey(key)) return;
            ElementLocators[key] = new ElementLocatorRow
            {
                Kind = (byte)kind,
                OsmId = id,
                OwnerCx = owner.X,
                OwnerCz = owner.Z,
                WorldX = pos.x,
                WorldZ = pos.z
            };
        }
    }

    /// <summary>
    /// Assigns canonical network features and lossless OSM records to single-owner chunks,
    /// tracks dataset chunk bounds, and builds the element-locator table during offline baking.
    /// </summary>
    internal static class ChunkFeaturePartitioner
    {
        public static ChunkPartitionResult Partition(
            ProjectedOsmDocument projDoc,
            RoadNetworkData network,
            IReadOnlyList<LosslessOsmFeatureRecord> losslessFeatures,
            WorldChunkGrid grid)
        {
            int locatorCapacity = projDoc.Nodes.Length / 4 + projDoc.Ways.Length + projDoc.Relations.Length + 16;
            var state = new ChunkPartitionResult(network.Metadata, locatorCapacity);

            SeedInScopeNodes(projDoc, grid, state);

            var segmentOwner = new Dictionary<long, ChunkCoord>(network.Segments.Count);
            var junctionOwner = new Dictionary<ulong, ChunkCoord>(network.Junctions.Count);
            var roadWayIds = new HashSet<ulong>();
            var intersectedScratch = new HashSet<ChunkCoord>();

            // 1. Partition road segments (strictly single owner per SegmentId) & compute multi-chunk OwnerDependencies + intersecting halos.
            PartitionSegments(network, grid, state, segmentOwner, roadWayIds, intersectedScratch);

            // 2. Lanes follow parent segment owner atomically.
            PartitionLanes(network, grid, state, segmentOwner);

            // 3. Junctions (single owner by position).
            PartitionJunctions(network, grid, state, junctionOwner);

            // 4. Turn restrictions follow their via-junction owner.
            PartitionRestrictions(network, grid, state, junctionOwner);

            // 5. Buildings, WaterBodies, LandAreas, Trees (strictly single owner).
            PartitionEnvironmentFeatures(network, grid, state, intersectedScratch);

            // 6. Lossless feature records: primary single-owner record (PartIndex = 0) + clipped PartIndex >= 1 slices for multi-chunk non-road lines.
            PartitionLosslessFeatures(losslessFeatures, grid, state, roadWayIds, intersectedScratch);

            return state;
        }

        private static void SeedInScopeNodes(
            ProjectedOsmDocument projDoc,
            WorldChunkGrid grid,
            ChunkPartitionResult state)
        {
            // Expand dataset grid bounds over all in-scope nodes so roadless chunks inside municipal limits are covered.
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                if (!n.InScope) continue;
                state.ExpandBounds(grid.WorldToChunkXZ(n.LocalX, n.LocalZ));
            }

            // Seed locators for all in-scope nodes.
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                if (!n.InScope) continue;
                var pos = new Vector3(n.LocalX, 0f, n.LocalZ);
                state.RecordLocator(OsmElementKind.Node, n.Id, grid.WorldToChunk(pos), pos, overwrite: false);
            }
        }

        private static void PartitionSegments(
            RoadNetworkData network,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            Dictionary<long, ChunkCoord> segmentOwner,
            HashSet<ulong> roadWayIds,
            HashSet<ChunkCoord> intersectedScratch)
        {
            var seenSegIds = new HashSet<long>();
            for (int i = 0; i < network.Segments.Count; i++)
            {
                CanonicalRoadSegment seg = network.Segments[i];
                if (seg == null) continue;
                if (seg.OsmWayId != 0UL)
                {
                    roadWayIds.Add(seg.OsmWayId);
                }
                if (!seenSegIds.Add(seg.SegmentId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(seg);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                state.ExpandBounds(owner);
                segmentOwner[seg.SegmentId] = owner;
                state.GetBucket(owner).Owned.Segments.Add(seg);

                if (seg.SubSegmentIndex == 0 && seg.OsmWayId != 0UL)
                {
                    state.RecordLocator(OsmElementKind.Way, seg.OsmWayId, owner, anchor, overwrite: true);
                }

                ChunkHaloDependencyBuilder.AddCrossedSegmentHalosAndDependencies(
                    seg, owner, grid, state, intersectedScratch);
            }
        }

        private static void PartitionLanes(
            RoadNetworkData network,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            Dictionary<long, ChunkCoord> segmentOwner)
        {
            var seenLaneIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < network.Lanes.Count; i++)
            {
                CanonicalLane lane = network.Lanes[i];
                if (lane == null || string.IsNullOrEmpty(lane.LaneId) || !seenLaneIds.Add(lane.LaneId)) continue;

                ChunkCoord owner = segmentOwner.TryGetValue(lane.ParentSegmentId, out ChunkCoord sc)
                    ? sc
                    : (lane.Centerline != null && lane.Centerline.Length > 0
                        ? grid.WorldToChunk(lane.Centerline[lane.Centerline.Length / 2])
                        : new ChunkCoord(0, 0));
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.Lanes.Add(lane);
            }
        }

        private static void PartitionJunctions(
            RoadNetworkData network,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            Dictionary<ulong, ChunkCoord> junctionOwner)
        {
            var seenJuncIds = new HashSet<ulong>();
            for (int i = 0; i < network.Junctions.Count; i++)
            {
                CanonicalJunction junc = network.Junctions[i];
                if (junc == null || !seenJuncIds.Add(junc.JunctionId)) continue;

                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, junc);
                state.ExpandBounds(owner);
                junctionOwner[junc.JunctionId] = owner;
                state.GetBucket(owner).Owned.Junctions.Add(junc);

                if (junc.OsmNodeId != 0UL)
                {
                    state.RecordLocator(OsmElementKind.Node, junc.OsmNodeId, owner, junc.Position, overwrite: true);
                }
            }
        }

        private static void PartitionRestrictions(
            RoadNetworkData network,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            Dictionary<ulong, ChunkCoord> junctionOwner)
        {
            for (int i = 0; i < network.Restrictions.Count; i++)
            {
                TurnRestriction r = network.Restrictions[i];
                if (r == null) continue;

                ChunkCoord owner = junctionOwner.TryGetValue(r.ViaNodeId, out ChunkCoord jc)
                    ? jc
                    : new ChunkCoord(0, 0);
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.Restrictions.Add(r);

                if (r.RelationId != 0UL)
                {
                    Vector3 pos = network.TryGetJunction(r.ViaNodeId, out CanonicalJunction vj) && vj != null
                        ? vj.Position
                        : grid.GetChunkCenter(owner);
                    state.RecordLocator(OsmElementKind.Relation, r.RelationId, owner, pos, overwrite: true);
                }
            }
        }

        private static void PartitionEnvironmentFeatures(
            RoadNetworkData network,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            HashSet<ChunkCoord> intersectedScratch)
        {
            var seenBuildings = new HashSet<ulong>();
            for (int i = 0; i < network.Buildings.Count; i++)
            {
                CanonicalBuilding b = network.Buildings[i];
                if (b == null) continue;
                if (b.OsmWayId != 0UL && !seenBuildings.Add(b.OsmWayId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(b);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.Buildings.Add(b);

                if (b.OsmWayId != 0UL && (b.OsmWayId & (1UL << 62)) == 0UL)
                {
                    state.RecordLocator(OsmElementKind.Way, b.OsmWayId, owner, anchor, overwrite: false);
                }
            }

            var seenWater = new HashSet<ulong>();
            for (int i = 0; i < network.WaterBodies.Count; i++)
            {
                CanonicalWaterBody w = network.WaterBodies[i];
                if (w == null) continue;
                if (w.OsmId != 0UL && !seenWater.Add(w.OsmId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(w);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.WaterBodies.Add(w);
                ChunkHaloDependencyBuilder.AddCrossedWaterBodyDependencies(
                    w, owner, grid, state, intersectedScratch);
            }

            var seenLand = new HashSet<ulong>();
            for (int i = 0; i < network.LandAreas.Count; i++)
            {
                CanonicalLandArea l = network.LandAreas[i];
                if (l == null) continue;
                if (l.OsmId != 0UL && !seenLand.Add(l.OsmId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(l);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.LandAreas.Add(l);
            }

            var seenTrees = new HashSet<ulong>();
            for (int i = 0; i < network.Trees.Count; i++)
            {
                CanonicalTree t = network.Trees[i];
                if (t == null) continue;
                if (t.OsmNodeId != 0UL && !seenTrees.Add(t.OsmNodeId)) continue;

                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, t);
                state.ExpandBounds(owner);
                state.GetBucket(owner).Owned.Trees.Add(t);
            }
        }

        private static void PartitionLosslessFeatures(
            IReadOnlyList<LosslessOsmFeatureRecord> losslessFeatures,
            WorldChunkGrid grid,
            ChunkPartitionResult state,
            HashSet<ulong> roadWayIds,
            HashSet<ChunkCoord> intersectedScratch)
        {
            for (int i = 0; i < losslessFeatures.Count; i++)
            {
                LosslessOsmFeatureRecord rec = losslessFeatures[i];
                if (rec == null) continue;

                Vector3 anchor = ComputeLosslessAnchor(rec);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                state.ExpandBounds(owner);

                rec.PartIndex = 0;
                state.GetBucket(owner).RawFeatures.Add(rec);
                bool isRoadWay = rec.Kind == OsmElementKind.Way && roadWayIds.Contains(rec.OsmId);
                state.RecordLocator(rec.Kind, rec.OsmId, owner, anchor, overwrite: !isRoadWay);

                ChunkHaloDependencyBuilder.AddCrossedLosslessLineSlicesAndDependencies(
                    rec, owner, isRoadWay, grid, state, intersectedScratch);
            }
        }

        private static Vector3 ComputeLosslessAnchor(LosslessOsmFeatureRecord rec)
        {
            if (rec.Rings == null || rec.Rings.Length == 0 || rec.Rings[0] == null || rec.Rings[0].Length == 0)
            {
                return Vector3.zero;
            }

            Vector3[] primary = rec.Rings[0];
            if (primary.Length == 1 || rec.GeometryKind == LosslessGeometryKind.Point)
            {
                return primary[0];
            }

            if (rec.GeometryKind == LosslessGeometryKind.Line)
            {
                float total = 0f;
                for (int i = 1; i < primary.Length; i++)
                {
                    total += Vector3.Distance(primary[i - 1], primary[i]);
                }

                if (total <= 1e-4f) return (primary[0] + primary[primary.Length - 1]) * 0.5f;

                float half = total * 0.5f;
                float accum = 0f;
                for (int i = 1; i < primary.Length; i++)
                {
                    float segLen = Vector3.Distance(primary[i - 1], primary[i]);
                    if (accum + segLen >= half && segLen > 1e-6f)
                    {
                        return Vector3.Lerp(primary[i - 1], primary[i], (half - accum) / segLen);
                    }
                    accum += segLen;
                }
                return primary[primary.Length / 2];
            }

            Vector3 sum = Vector3.zero;
            for (int i = 0; i < primary.Length; i++) sum += primary[i];
            return sum / primary.Length;
        }
    }
}
