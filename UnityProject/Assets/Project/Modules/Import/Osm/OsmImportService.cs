using System;
using System.Collections.Generic;
using System.IO;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;

namespace Project.Import.Osm
{
    /// <summary>
    /// Pure document/stream orchestration service importing OSM XML or pre-projected <c>"OSMP"</c> v1
    /// binary streams into canonical <see cref="RoadNetworkData"/> and lossless feature records.
    /// File path I/O is isolated to <see cref="OsmToRoadNetworkParser.ParseFile"/> and offline bakers.
    /// </summary>
    public sealed class OsmImportService
    {
        private const float BuildingGridCellMeters = 32.0f;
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

            RoadTopologyBuildOptions options = RoadTopologyBuildOptions.FromRequest(request);
            RoadNetworkData network = BuildRoadTopology(rawDoc, options, metadata ?? new MapMetadata());

            List<OsmBuildingFeature> buildingFeatures = OsmBuildingExtractor.Extract(rawDoc);
            network.Buildings = OsmBuildingMapper.MapBuildings(buildingFeatures);
            network.Metadata.BuildingCount = network.Buildings.Count;

            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            OsmEnvironmentMapper.MapEnvironment(envFeatures, network);

            network.BuildIndexes();
            return network;
        }

        /// <summary>
        /// Imports a pre-projected <c>"OSMP"</c> v1 binary stream into canonical <see cref="RoadNetworkData"/>
        /// using full ordered way node sequences BEFORE spatial chunk partitioning, while emitting lossless
        /// case-sensitive <see cref="LosslessOsmFeatureRecord"/> entries for all in-scope features.
        /// </summary>
        public RoadNetworkData ImportProjectedBinary(
            Stream osmpStream,
            RoadTopologyBuildOptions topologyOptions,
            out List<LosslessOsmFeatureRecord> losslessFeatures,
            out HashSet<(OsmElementKind, ulong)> inScopeSet)
        {
            if (osmpStream == null) throw new ArgumentNullException(nameof(osmpStream));

            ProjectedOsmDocument projDoc = ProjectedOsmBinarySource.ReadProjectedBinary(osmpStream);
            return ImportProjectedDocument(projDoc, topologyOptions, out losslessFeatures, out inScopeSet);
        }

        public RoadNetworkData ImportProjectedDocument(
            ProjectedOsmDocument projDoc,
            RoadTopologyBuildOptions topologyOptions,
            out List<LosslessOsmFeatureRecord> losslessFeatures,
            out HashSet<(OsmElementKind, ulong)> inScopeSet)
        {
            if (projDoc == null) throw new ArgumentNullException(nameof(projDoc));

            ProjectedOsmAssembly assembly = ProjectedOsmDocumentAssembler.Assemble(projDoc);
            OsmRawDocument rawDoc = assembly.RawDocument;
            inScopeSet = assembly.InScopeSet;

            // Build canonical road topology over full unsplit way sequences BEFORE chunk partitioning.
            RoadNetworkData network = BuildRoadTopology(rawDoc, topologyOptions, assembly.Metadata);

            // Extract buildings (both standalone building ways and type=multipolygon/building relations).
            List<CanonicalBuilding> buildings = OsmBuildingMapper.MapBuildings(OsmBuildingExtractor.Extract(rawDoc));
            var buildingParentKinds = new List<OsmElementKind>(buildings.Count);
            var existingBuildingWayIds = new HashSet<ulong>();
            for (int i = 0; i < buildings.Count; i++)
            {
                buildingParentKinds.Add(OsmElementKind.Way);
                if (buildings[i].OsmWayId != 0) existingBuildingWayIds.Add(buildings[i].OsmWayId);
            }

            ProjectedOsmDocumentAssembler.AppendMultipolygonBuildings(
                rawDoc, buildings, buildingParentKinds, existingBuildingWayIds);
            network.Buildings = buildings;

            // Extract water bodies, land areas, and in-scope trees.
            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            ProjectedOsmDocumentAssembler.FilterInScopeTrees(envFeatures, rawDoc, assembly.InScopeNodeIds);
            OsmEnvironmentMapper.MapEnvironment(envFeatures, network);
            network.BuildIndexes();

            // Build 2D spatial hash index over in-scope buildings for fast (<0.5s citywide) POI->Building parent linkage.
            OsmBuildingSpatialIndex buildingIndex = OsmBuildingSpatialIndex.Build(
                buildings, buildingParentKinds, BuildingGridCellMeters);

            // Emit lossless case-sensitive feature records for all in-scope features.
            losslessFeatures = OsmLosslessFeatureEmitter.Emit(projDoc, assembly, buildingIndex);

            return network;
        }

        private RoadNetworkData BuildRoadTopology(
            OsmRawDocument rawDoc,
            RoadTopologyBuildOptions options,
            MapMetadata metadata)
        {
            List<TurnRestrictionInput> restrictionInputs = OsmRoadMapper.MapRestrictions(
                OsmRestrictionExtractor.Extract(rawDoc));
            List<RoadWayInput> roadWays = OsmRoadMapper.MapWays(
                OsmRoadExtractor.Extract(rawDoc));
            Dictionary<ulong, JunctionNodeInput> junctionNodes = OsmRoadMapper.MapJunctionNodes(rawDoc.Nodes);

            return _topologyBuilder.Build(
                roadWays,
                junctionNodes,
                restrictionInputs,
                options,
                metadata);
        }
    }
}
