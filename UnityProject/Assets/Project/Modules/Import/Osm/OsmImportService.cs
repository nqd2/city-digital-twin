using System;
using System.Collections.Generic;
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
            return ImportXml(osmXml, request, worldOrigin: null);
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical <see cref="RoadNetworkData"/> projected into
        /// an explicit shared world <see cref="CoordinateTransform"/> for seamless chunk streaming.
        /// </summary>
        public RoadNetworkData ImportXml(string osmXml, GeoAreaRequest? request, CoordinateTransform worldOrigin)
        {
            OsmRawDocument rawDoc = OsmXmlReader.Read(osmXml, request, worldOrigin);
            MapMetadata metadata = MapMetadataFactory.Create(rawDoc, osmXml, request);
            return ImportDocument(rawDoc, metadata, request);
        }

        /// <summary>
        /// Imports an already-parsed <see cref="OsmRawDocument"/> using a precomputed legacy source hash.
        /// </summary>
        public RoadNetworkData ImportDocument(OsmRawDocument rawDoc, string sourceHash, GeoAreaRequest? request = null)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            string cacheKey = request.HasValue
                ? OsmRequestCacheKey.Compute(request.Value)
                : string.Empty;

            MapMetadata metadata = MapMetadataFactory.CreateFromDigests(
                rawDoc,
                sourceHash,
                cacheKey,
                sourceContentHash: string.Empty,
                request: request);

            return ImportDocument(rawDoc, metadata, request);
        }

        /// <summary>
        /// Imports an already-parsed <see cref="OsmRawDocument"/> with explicit <see cref="MapMetadata"/>.
        /// </summary>
        public RoadNetworkData ImportDocument(OsmRawDocument rawDoc, MapMetadata metadata, GeoAreaRequest? request = null)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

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
                metadata ?? new MapMetadata());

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
