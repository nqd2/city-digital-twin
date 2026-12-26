using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;

namespace Project.Import.Osm
{
    /// <summary>
    /// Pure document/string orchestration service importing OSM XML into canonical <see cref="RoadNetworkData"/>.
    /// File I/O is intentionally excluded from this service and isolated to <see cref="OsmToRoadNetworkParser.ParseFile"/>.
    /// </summary>
    public sealed class OsmImportService
    {
        private readonly RoadTopologyBuilder _topologyBuilder;

        public OsmImportService() : this(new RoadTopologyBuilder())
        {
        }

        public OsmImportService(RoadTopologyBuilder topologyBuilder)
        {
            _topologyBuilder = topologyBuilder ?? new RoadTopologyBuilder();
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical <see cref="RoadNetworkData"/>.
        /// </summary>
        public RoadNetworkData ImportXml(string osmXml, GeoAreaRequest? request = null)
        {
            OsmRawDocument rawDoc = OsmXmlReader.Read(osmXml, request);
            string sourceHash = request.HasValue
                ? LocalOsmCache.ComputeCacheKey(request.Value)
                : (osmXml ?? string.Empty).GetHashCode().ToString("x8");

            return ImportDocument(rawDoc, sourceHash, request);
        }

        /// <summary>
        /// Imports an already-parsed <see cref="OsmRawDocument"/> into canonical <see cref="RoadNetworkData"/>.
        /// </summary>
        public RoadNetworkData ImportDocument(OsmRawDocument rawDoc, string sourceHash, GeoAreaRequest? request = null)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            var metadata = new MapMetadata
            {
                SourceHash = sourceHash ?? "",
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                OriginLatitude = rawDoc.OriginLatitude,
                OriginLongitude = rawDoc.OriginLongitude,
                RadiusMeters = request.HasValue
                    ? request.Value.RadiusMeters
                    : Mathf.Max(rawDoc.LocalBounds.extents.x, rawDoc.LocalBounds.extents.z),
                ScaleCorrection = rawDoc.ScaleCorrectionFactor,
                BoundingBoxLocal = rawDoc.LocalBounds
            };

            List<TurnRestrictionInput> restrictionInputs = OsmRoadMapper.MapRestrictions(
                OsmRestrictionExtractor.Extract(rawDoc));
            List<RoadWayInput> roadWays = OsmRoadMapper.MapWays(
                OsmRoadExtractor.Extract(rawDoc));
            Dictionary<ulong, JunctionNodeInput> junctionNodes = OsmRoadMapper.MapJunctionNodes(rawDoc.Nodes);

            RoadTopologyBuildOptions options = RoadTopologyBuildOptions.FromRequest(request);
            RoadNetworkData network = _topologyBuilder.Build(
                roadWays,
                junctionNodes,
                restrictionInputs,
                options,
                metadata);

            List<OsmBuildingFeature> buildingFeatures = OsmBuildingExtractor.Extract(rawDoc);
            network.Buildings = OsmBuildingMapper.MapBuildings(buildingFeatures);
            network.Metadata.BuildingCount = network.Buildings.Count;

            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            OsmEnvironmentMapper.MapEnvironment(envFeatures, network);

            network.BuildIndexes();
            return network;
        }
    }
}
