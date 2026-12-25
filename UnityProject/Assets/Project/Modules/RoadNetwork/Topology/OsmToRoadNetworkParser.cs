using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Extraction;
using Project.Map.Osm;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// High-fidelity parser converting OpenStreetMap XML documents into the canonical RoadNetworkData model.
    /// Orchestrates Map-layer XML reading and feature extraction followed by RoadNetwork-layer
    /// segment splitting, directed lane topology, junction turn curves, and restriction resolution.
    /// </summary>
    public class OsmToRoadNetworkParser
    {
        /// <summary>
        /// Parses an OSM XML file from disk into canonical RoadNetworkData.
        /// </summary>
        public RoadNetworkData ParseFile(string filePath, GeoAreaRequest? request = null)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException($"OSM file not found: {filePath}");
            }

            string xmlContent = File.ReadAllText(filePath);
            return Parse(xmlContent, request);
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical RoadNetworkData.
        /// </summary>
        public RoadNetworkData Parse(string osmXml, GeoAreaRequest? request = null)
        {
            // 1. Parse raw OSM XML and project node coordinates into local metric space
            OsmRawDocument rawDoc = OsmXmlReader.Read(osmXml, request);

            // 2. Build canonical RoadNetworkData metadata & turn restrictions
            var network = new RoadNetworkData
            {
                Metadata = new MapMetadata
                {
                    SourceHash = request.HasValue
                        ? LocalOsmCache.ComputeCacheKey(request.Value)
                        : osmXml.GetHashCode().ToString("x8"),
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    OriginLatitude = rawDoc.OriginLatitude,
                    OriginLongitude = rawDoc.OriginLongitude,
                    RadiusMeters = request.HasValue
                        ? request.Value.RadiusMeters
                        : Mathf.Max(rawDoc.LocalBounds.extents.x, rawDoc.LocalBounds.extents.z),
                    ScaleCorrection = rawDoc.ScaleCorrectionFactor,
                    BoundingBoxLocal = rawDoc.LocalBounds
                },
                Restrictions = TurnRestrictionResolver.ResolveRestrictions(OsmRestrictionExtractor.Extract(rawDoc))
            };

            // 3. Extract road ways, split at grade-separated junctions, and build directed lanes
            List<OsmRoadFeature> roadFeatures = OsmRoadExtractor.Extract(rawDoc);
            List<SplitSegmentEntry> splitSegments = SegmentSplitter.SplitRoadSegments(
                roadFeatures, request, network, out var nodeJunctionRegistry);
            LaneTopologyBuilder.BuildLanes(splitSegments, network);

            // 4. Index segments & lanes, then build junctions and lane-to-lane turn connections
            network.BuildIndexes();
            JunctionBuilder.BuildJunctions(network, nodeJunctionRegistry, rawDoc.Nodes);

            // 5. Extract & map buildings
            List<OsmBuildingFeature> buildingFeatures = OsmBuildingExtractor.Extract(rawDoc);
            network.Buildings = MapBuildings(buildingFeatures);
            network.Metadata.BuildingCount = network.Buildings.Count;

            // 6. Extract & map IRL environment (WaterBodies, LandAreas, Trees)
            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            MapEnvironment(envFeatures, network);

            network.BuildIndexes();
            return network;
        }

        private static List<CanonicalBuilding> MapBuildings(List<OsmBuildingFeature> features)
        {
            var buildings = new List<CanonicalBuilding>(features.Count);
            for (int i = 0; i < features.Count; i++)
            {
                var f = features[i];
                buildings.Add(new CanonicalBuilding
                {
                    OsmWayId = f.OsmWayId,
                    Name = f.Name,
                    BuildingType = f.BuildingType,
                    BuildingLevels = f.BuildingLevels,
                    Height = f.Height,
                    RoofShape = f.RoofShape,
                    FootprintLocal = f.FootprintLocal,
                    OsmNodeIds = f.OsmNodeIds
                });
            }
            return buildings;
        }

        private static void MapEnvironment(OsmEnvironmentFeatures env, RoadNetworkData network)
        {
            foreach (var w in env.WaterBodies)
            {
                var wb = new CanonicalWaterBody
                {
                    OsmId = w.OsmId,
                    Name = w.Name,
                    Kind = MapWaterKind(w.Kind),
                    IsArea = w.IsArea,
                    Width = w.Width,
                    OuterPolygonLocal = w.OuterPolygonLocal,
                    CenterlineLocal = w.CenterlineLocal
                };
                foreach (var hole in w.InnerHoles)
                {
                    wb.InnerHoles.Add(new PolygonRing(hole));
                }
                network.WaterBodies.Add(wb);
            }

            foreach (var a in env.LandAreas)
            {
                var area = new CanonicalLandArea
                {
                    OsmId = a.OsmId,
                    Name = a.Name,
                    Kind = MapLandAreaKind(a.Kind),
                    OuterPolygonLocal = a.OuterPolygonLocal
                };
                foreach (var hole in a.InnerHoles)
                {
                    area.InnerHoles.Add(new PolygonRing(hole));
                }
                network.LandAreas.Add(area);
            }

            foreach (var t in env.Trees)
            {
                network.Trees.Add(new CanonicalTree
                {
                    OsmNodeId = t.OsmNodeId,
                    Position = t.Position,
                    HeightMeters = t.HeightMeters,
                    CanopyRadius = t.CanopyRadius,
                    LeafType = MapTreeLeafKind(t.LeafKind),
                    Seed = t.Seed
                });
            }
        }

        private static WaterBodyKind MapWaterKind(OsmWaterKind kind)
        {
            switch (kind)
            {
                case OsmWaterKind.Lake: return WaterBodyKind.Lake;
                case OsmWaterKind.Pond: return WaterBodyKind.Pond;
                case OsmWaterKind.River: return WaterBodyKind.River;
                case OsmWaterKind.Canal: return WaterBodyKind.Canal;
                case OsmWaterKind.Stream: return WaterBodyKind.Stream;
                case OsmWaterKind.Drain: return WaterBodyKind.Drain;
                case OsmWaterKind.Reservoir: return WaterBodyKind.Reservoir;
                case OsmWaterKind.Basin: return WaterBodyKind.Basin;
                default: return WaterBodyKind.Lake;
            }
        }

        private static LandAreaKind MapLandAreaKind(OsmLandAreaKind kind)
        {
            switch (kind)
            {
                case OsmLandAreaKind.Park: return LandAreaKind.Park;
                case OsmLandAreaKind.Garden: return LandAreaKind.Garden;
                case OsmLandAreaKind.Grass: return LandAreaKind.Grass;
                case OsmLandAreaKind.Forest: return LandAreaKind.Forest;
                case OsmLandAreaKind.Flowerbed: return LandAreaKind.Flowerbed;
                case OsmLandAreaKind.Playground: return LandAreaKind.Playground;
                case OsmLandAreaKind.Square: return LandAreaKind.Square;
                case OsmLandAreaKind.Parking: return LandAreaKind.Parking;
                case OsmLandAreaKind.RoadArea: return LandAreaKind.RoadArea;
                case OsmLandAreaKind.Campus: return LandAreaKind.Campus;
                case OsmLandAreaKind.ResidentialBlock: return LandAreaKind.ResidentialBlock;
                case OsmLandAreaKind.Commercial: return LandAreaKind.Commercial;
                case OsmLandAreaKind.Industrial: return LandAreaKind.Industrial;
                case OsmLandAreaKind.Sports: return LandAreaKind.Sports;
                default: return LandAreaKind.Park;
            }
        }

        private static TreeLeafType MapTreeLeafKind(OsmTreeLeafKind kind)
        {
            switch (kind)
            {
                case OsmTreeLeafKind.Broadleaved: return TreeLeafType.Broadleaved;
                case OsmTreeLeafKind.Needleleaved: return TreeLeafType.Needleleaved;
                case OsmTreeLeafKind.Palm: return TreeLeafType.Palm;
                default: return TreeLeafType.Unknown;
            }
        }
    }
}
