using System;
using System.Collections.Generic;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Immutable-by-convention data payload for a single streamed chunk.
    /// Holds features exclusively owned by <see cref="Coord"/>, optional lossless OSM feature records,
    /// cross-chunk owner dependencies for multi-chunk long features, and a read-only 1-ring boundary halo
    /// of neighboring road segments/junctions so geometry builders can synthesize seamless tapers and sidewalks.
    /// </summary>
    public sealed class ChunkPayload
    {
        // Prepared on the visual worker. Never add spatial neighbours to ownership or the topology halo.
        private readonly RoadNetworkData _visualContext;

        internal ChunkPayload(ChunkPayload source, RoadNetworkData visualContext)
            : this(source.Coord, source.Bounds, source.OwnedNetwork, source.BoundaryHaloSegments,
                source.BoundaryHaloJunctions, source.RawFeatures, source.OwnerDependencies)
        {
            _visualContext = visualContext;
        }

        public ChunkCoord Coord { get; }
        public ChunkBounds2D Bounds { get; }
        public RoadNetworkData OwnedNetwork { get; }
        public IReadOnlyList<CanonicalRoadSegment> BoundaryHaloSegments { get; }
        public IReadOnlyList<CanonicalJunction> BoundaryHaloJunctions { get; }
        public IReadOnlyList<LosslessOsmFeatureRecord> RawFeatures { get; }
        public IReadOnlyList<ChunkCoord> OwnerDependencies { get; }

        public ChunkPayload(
            ChunkCoord coord,
            ChunkBounds2D bounds,
            RoadNetworkData ownedNetwork,
            IReadOnlyList<CanonicalRoadSegment> boundaryHaloSegments = null,
            IReadOnlyList<CanonicalJunction> boundaryHaloJunctions = null,
            IReadOnlyList<LosslessOsmFeatureRecord> rawFeatures = null,
            IReadOnlyList<ChunkCoord> ownerDependencies = null)
        {
            Coord = coord;
            Bounds = bounds;
            OwnedNetwork = ownedNetwork ?? new RoadNetworkData();
            BoundaryHaloSegments = boundaryHaloSegments ?? Array.Empty<CanonicalRoadSegment>();
            BoundaryHaloJunctions = boundaryHaloJunctions ?? Array.Empty<CanonicalJunction>();
            RawFeatures = rawFeatures ?? Array.Empty<LosslessOsmFeatureRecord>();
            OwnerDependencies = ownerDependencies ?? Array.Empty<ChunkCoord>();
        }

        public bool IsEmpty =>
            (OwnedNetwork.Segments == null || OwnedNetwork.Segments.Count == 0) &&
            (OwnedNetwork.Junctions == null || OwnedNetwork.Junctions.Count == 0) &&
            (OwnedNetwork.Buildings == null || OwnedNetwork.Buildings.Count == 0) &&
            (OwnedNetwork.WaterBodies == null || OwnedNetwork.WaterBodies.Count == 0) &&
            (OwnedNetwork.LandAreas == null || OwnedNetwork.LandAreas.Count == 0) &&
            (OwnedNetwork.Trees == null || OwnedNetwork.Trees.Count == 0) &&
            (RawFeatures == null || RawFeatures.Count == 0);

        /// <summary>
        /// Returns a read-only-by-convention view for geometry. Offline visual loads also include nearby
        /// obstacles that share no endpoints with owned roads. Do not use this view for traffic or ownership.
        /// </summary>
        public RoadNetworkData BuildHaloContextNetwork()
        {
            if (_visualContext != null) return _visualContext;
            var combined = CreateHaloView(OwnedNetwork.Metadata);
            combined.BuildIndexes();
            return combined;
        }

        internal RoadNetworkData CreateHaloView(MapMetadata metadata)
        {
            var combined = new RoadNetworkData { Metadata = CloneMetadata(metadata) };

            var seenSegs = new HashSet<long>();
            if (OwnedNetwork.Segments != null)
            {
                for (int i = 0; i < OwnedNetwork.Segments.Count; i++)
                {
                    var s = OwnedNetwork.Segments[i];
                    if (s != null && seenSegs.Add(s.SegmentId))
                    {
                        combined.Segments.Add(s);
                    }
                }
            }

            for (int i = 0; i < BoundaryHaloSegments.Count; i++)
            {
                var s = BoundaryHaloSegments[i];
                if (s != null && seenSegs.Add(s.SegmentId))
                {
                    combined.Segments.Add(s);
                }
            }

            var seenJuncs = new HashSet<ulong>();
            if (OwnedNetwork.Junctions != null)
            {
                for (int i = 0; i < OwnedNetwork.Junctions.Count; i++)
                {
                    var j = OwnedNetwork.Junctions[i];
                    if (j != null && seenJuncs.Add(j.JunctionId))
                    {
                        combined.Junctions.Add(j);
                    }
                }
            }

            for (int i = 0; i < BoundaryHaloJunctions.Count; i++)
            {
                var j = BoundaryHaloJunctions[i];
                if (j != null && seenJuncs.Add(j.JunctionId))
                {
                    combined.Junctions.Add(j);
                }
            }

            if (OwnedNetwork.Lanes != null) combined.Lanes.AddRange(OwnedNetwork.Lanes);
            if (OwnedNetwork.Restrictions != null) combined.Restrictions.AddRange(OwnedNetwork.Restrictions);
            if (OwnedNetwork.Buildings != null) combined.Buildings.AddRange(OwnedNetwork.Buildings);
            if (OwnedNetwork.WaterBodies != null) combined.WaterBodies.AddRange(OwnedNetwork.WaterBodies);
            if (OwnedNetwork.LandAreas != null) combined.LandAreas.AddRange(OwnedNetwork.LandAreas);
            if (OwnedNetwork.Trees != null) combined.Trees.AddRange(OwnedNetwork.Trees);
            return combined;
        }

        private static MapMetadata CloneMetadata(MapMetadata source)
        {
            if (source == null) return new MapMetadata();
            return new MapMetadata
            {
                SourceHash = source.SourceHash,
                CacheKey = source.CacheKey,
                SourceContentHash = source.SourceContentHash,
                DatasetVersion = source.DatasetVersion,
                TimestampUtc = source.TimestampUtc,
                OriginLatitude = source.OriginLatitude,
                OriginLongitude = source.OriginLongitude,
                OriginElevation = source.OriginElevation,
                RadiusMeters = source.RadiusMeters,
                ScaleCorrection = source.ScaleCorrection,
                BoundingBoxLocal = source.BoundingBoxLocal,
                SegmentCount = source.SegmentCount,
                LaneCount = source.LaneCount,
                JunctionCount = source.JunctionCount,
                RestrictionCount = source.RestrictionCount,
                BuildingCount = source.BuildingCount,
                WaterBodyCount = source.WaterBodyCount,
                LandAreaCount = source.LandAreaCount,
                TreeCount = source.TreeCount,
                AttributionNotice = source.AttributionNotice
            };
        }
    }
}
