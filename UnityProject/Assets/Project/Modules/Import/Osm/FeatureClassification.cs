using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Project.Map.Osm;
using UnityEngine;

namespace Project.Import.Osm
{
    public enum FeatureBatch : byte
    {
        H2aTransportCivil = 0,
        H2bUtilitiesStreetFurniture = 1,
        H2cBuildingsServicesPublic = 2,
        H2dNatureRemaining = 3,
        TechnicalLayer = 4
    }

    public enum FeatureRepresentationKind : byte
    {
        DedicatedMesh = 0,
        ReusedExistingMesh = 1,
        AttachedToParent = 2,
        TechnicalToggleLayer = 3,
        SkippedNonFeature = 4
    }

    public enum FeatureModelKind : ushort
    {
        None = 0,

        // H2a — Transport & Civil
        BridgeDeckRailing = 10,
        TunnelPortal = 11,
        RailwayTrack = 12,
        SubwayTrack = 13,
        RailwayStation = 14,
        PlatformEdgeOrSurface = 15,
        LevelCrossing = 16,
        BusStopPole = 17,
        BusShelter = 18,
        AirportRunwayTaxiway = 19,
        RoadMarkingArea = 20,
        CrosswalkStripe = 21,
        RumbleStrip = 22,
        SpeedBump = 23,
        TollBoothOrGantry = 24,
        HighwayTurningCircle = 25,
        RoadWayHandledByRoadMesh = 26,
        PierOrQuay = 27,

        // H2b — Utilities & Street Furniture
        PowerPole = 100,
        PowerTower = 101,
        PowerLine = 102,
        PowerCableOrMinor = 103,
        PowerPortal = 104,
        PowerSubstation = 105,
        PowerTransformer = 106,
        StreetLamp = 107,
        StreetCabinet = 108,
        TrafficSignal = 109,
        TrafficSign = 110,
        Bench = 111,
        WasteBasket = 112,
        FireHydrant = 113,
        SurveillanceCamera = 114,
        UtilityMastOrAntenna = 115,
        StorageTankOrChimney = 116,
        BarrierFence = 117,
        BarrierWall = 118,
        BarrierGate = 119,
        BarrierLiftGate = 120,
        BarrierBollard = 121,
        BarrierKerb = 122,
        BarrierHedge = 123,
        BarrierJerseyOrGuardRail = 124,
        RetainingWall = 125,
        ChargingPoint = 126,
        Flagpole = 127,
        EntranceMarker = 128,
        TrafficMirror = 129,
        SpeedCamera = 130,

        // H2c — Buildings, Services & Public Spaces
        BuildingHandledByBuildingMesh = 200,
        BuildingPartVolume = 201,
        AttachedPoiSign = 202,
        StandaloneKioskOrShelter = 203,
        SportsPitchSurface = 204,
        PlaygroundZone = 205,
        SwimmingPool = 206,
        GrandstandOrStadium = 207,
        CeremonialGateOrArch = 208,
        HistoricMonument = 209,
        AdvertisingBoard = 210,
        SolarOrWorksFacility = 211,
        ParkingSurface = 212,

        // H2d — Nature & Remaining
        WaterSurfaceHandledByWaterMesh = 300,
        WaterwayChannel = 301,
        WaterwayEmbankmentOrDam = 302,
        TreeSingle = 303,
        TreeRow = 304,
        ShrubCluster = 305,
        WoodlandCanopyArea = 306,
        GrassOrFarmlandArea = 307,
        WetlandOrSandOrMudArea = 308,
        RockOrPeakOrSaddle = 309,
        WaterWellOrTap = 310,
        GolfFeature = 311,
        CemeteryGround = 312,
        ConstructionSite = 313,
        HelipadOrApron = 314,

        // Technical / Toggleable Overlay Layer
        AdministrativeBoundaryTechnical = 400,
        RouteRelationTechnical = 401,
        RestrictionRelationTechnical = 402,
        NoExitTechnical = 403,
        UnknownTechnical = 499
    }

    /// <summary>
    /// Deterministic, regional-agnostic classification result for a single lossless OSM feature record.
    /// </summary>
    public sealed class ClassifiedFeature
    {
        public OsmElementKind OsmKind;
        public ulong OsmId;
        public uint Version;
        public FeatureBatch Batch;
        public FeatureModelKind ModelKind;
        public FeatureRepresentationKind RepresentationKind;
        public OsmElementKind ParentKind;
        public ulong ParentOsmId;
        public string Reason = string.Empty;

        public float ExplicitHeightMeters;
        public bool HeightIsExplicit;
        public float ExplicitWidthMeters;
        public bool WidthIsExplicit;
        public float ExplicitLevels;
        public bool LevelsAreExplicit;
        public float ElevationMeters;
        public bool ElevationIsExplicit;
        public bool HasShelter;
        public string ColorHexOrKey = string.Empty;
        public float OrientationDegrees;
        public bool HasOrientation;
        public bool IsLinearOrArea;
        public sbyte Layer;
        public ushort PartIndex;
        public Vector3[][] Rings = Array.Empty<Vector3[]>();
        public byte[] RingRoles = Array.Empty<byte>();
        public string RawTagKeys = string.Empty;
    }

    /// <summary>
    /// Lossless OSM feature classifier mapping every observed physical class to a dedicated
    /// <see cref="FeatureModelKind"/> and routing technical/unknown elements into <see cref="FeatureBatch.TechnicalLayer"/>.
    /// </summary>
    public static class FeatureClassification
    {
        public static ClassifiedFeature Classify(LosslessOsmFeatureRecord record)
        {
            if (record == null)
            {
                return new ClassifiedFeature
                {
                    Batch = FeatureBatch.TechnicalLayer,
                    ModelKind = FeatureModelKind.None,
                    RepresentationKind = FeatureRepresentationKind.SkippedNonFeature,
                    Reason = "Null feature record"
                };
            }

            bool hasTags = record.Tags != null && record.Tags.Length > 0;
            bool isLinearOrArea = record.GeometryKind == LosslessGeometryKind.Line ||
                                  record.GeometryKind == LosslessGeometryKind.Polygon ||
                                  record.GeometryKind == LosslessGeometryKind.MultiPolygon;

            var result = new ClassifiedFeature
            {
                OsmKind = record.Kind,
                OsmId = record.OsmId,
                Version = record.Version,
                ParentKind = record.ParentKind,
                ParentOsmId = record.ParentOsmId,
                IsLinearOrArea = isLinearOrArea,
                Layer = record.Layer,
                PartIndex = record.PartIndex,
                Rings = record.Rings ?? Array.Empty<Vector3[]>(),
                RingRoles = record.RingRoles ?? Array.Empty<byte>()
            };

            if (!hasTags)
            {
                result.Batch = FeatureBatch.TechnicalLayer;
                result.ModelKind = FeatureModelKind.None;
                result.RepresentationKind = FeatureRepresentationKind.SkippedNonFeature;
                result.Reason = "Untagged node/way-constituent or empty metadata record";
                return result;
            }

            var tags = BuildTagMap(record.Tags);
            result.RawTagKeys = BuildTagKeySummary(record.Tags);
            ExtractCommonAttributes(tags, result);

            // 1. Technical relations & explicit non-physical topology markers
            string relType = Get(tags, "type");
            if (EqualsCI(relType, "restriction") || tags.ContainsKey("restriction"))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RestrictionRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Turn restriction relation/rule");
            }

            if (EqualsCI(relType, "route") || EqualsCI(relType, "route_master") ||
                EqualsCI(relType, "superroute") || EqualsCI(relType, "network"))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RouteRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, $"Route relation (type={relType})");
            }

            if (tags.ContainsKey("boundary") || EqualsCI(relType, "boundary"))
            {
                string boundary = Get(tags, "boundary");
                if (string.IsNullOrEmpty(boundary)) boundary = "relation";
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.AdministrativeBoundaryTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, $"Boundary layer (boundary={boundary})");
            }

            // 2. Check H2a — Transport & Civil (bridge/tunnel/rail/bus/aviation/markings/piers)
            string highway = Get(tags, "highway");
            string railway = Get(tags, "railway");
            string aeroway = Get(tags, "aeroway");
            string publicTransport = Get(tags, "public_transport");
            string trafficCalming = Get(tags, "traffic_calming");
            string manMade = Get(tags, "man_made");
            string barrier = Get(tags, "barrier");
            string amenity = Get(tags, "amenity");
            string building = Get(tags, "building");
            string buildingPart = Get(tags, "building:part");
            string power = Get(tags, "power");
            string natural = Get(tags, "natural");
            string waterway = Get(tags, "waterway");
            string landuse = Get(tags, "landuse");
            string leisure = Get(tags, "leisure");
            string historic = Get(tags, "historic");
            string tourism = Get(tags, "tourism");
            string emergency = Get(tags, "emergency");

            // Check explicit buildings & building parts early only for pure building bridges/tunnels
            bool isBridge = IsTruthyBridge(Get(tags, "bridge")) || EqualsCI(manMade, "bridge");
            bool isTunnel = IsTruthyTunnel(Get(tags, "tunnel")) || EqualsCI(manMade, "tunnel");

            if (isBridge && (string.IsNullOrEmpty(building) || EqualsCI(building, "no") || EqualsCI(manMade, "bridge") || !string.IsNullOrEmpty(highway) || !string.IsNullOrEmpty(railway)))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BridgeDeckRailing,
                    FeatureRepresentationKind.DedicatedMesh, "Bridge deck/railing structure");
            }

            if (isTunnel && (!string.IsNullOrEmpty(highway) || !string.IsNullOrEmpty(railway) || EqualsCI(manMade, "tunnel")))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.TunnelPortal,
                    FeatureRepresentationKind.DedicatedMesh, "Tunnel portal and lining structure");
            }

            // Railway & subway
            if (!string.IsNullOrEmpty(railway))
            {
                if (EqualsCI(railway, "subway"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.SubwayTrack,
                        FeatureRepresentationKind.DedicatedMesh, "Subway track");
                if (EqualsCI(railway, "station") || EqualsCI(railway, "halt") || EqualsCI(railway, "subway_entrance"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayStation,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway station ({railway})");
                if (EqualsCI(railway, "platform") || EqualsCI(railway, "platform_edge"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PlatformEdgeOrSurface,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway platform ({railway})");
                if (EqualsCI(railway, "level_crossing") || EqualsCI(railway, "crossing"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.LevelCrossing,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway crossing ({railway})");
                if (EqualsCI(railway, "rail") || EqualsCI(railway, "light_rail") || EqualsCI(railway, "tram") ||
                    EqualsCI(railway, "monorail") || EqualsCI(railway, "narrow_gauge") || EqualsCI(railway, "disused") ||
                    EqualsCI(railway, "abandoned") || EqualsCI(railway, "construction") || EqualsCI(railway, "miniature") ||
                    EqualsCI(railway, "funicular"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayTrack,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway track ({railway})");
            }

            // Aeroway
            if (!string.IsNullOrEmpty(aeroway))
            {
                if (EqualsCI(aeroway, "helipad"))
                    return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.HelipadOrApron,
                        FeatureRepresentationKind.DedicatedMesh, "Helipad landing pad");
                if (EqualsCI(aeroway, "runway") || EqualsCI(aeroway, "taxiway") || EqualsCI(aeroway, "apron") ||
                    EqualsCI(aeroway, "taxilane"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.AirportRunwayTaxiway,
                        FeatureRepresentationKind.DedicatedMesh, $"Aeroway surface ({aeroway})");
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.AirportRunwayTaxiway,
                    FeatureRepresentationKind.DedicatedMesh, $"Aeroway feature ({aeroway})");
            }

            // Piers / Quays
            if (EqualsCI(manMade, "pier") || EqualsCI(manMade, "quay") || EqualsCI(manMade, "jetty") ||
                EqualsCI(manMade, "breakwater") || EqualsCI(manMade, "groyne"))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PierOrQuay,
                    FeatureRepresentationKind.DedicatedMesh, $"Marine/waterfront structure ({manMade})");
            }

            // Bus stops / public transport stops & shelters
            bool isBusStop = EqualsCI(highway, "bus_stop") ||
                             EqualsCI(publicTransport, "stop_position") && IsTruthy(Get(tags, "bus"));
            bool isPtShelter = EqualsCI(amenity, "shelter") && EqualsCI(Get(tags, "shelter_type"), "public_transport");
            if (isBusStop || isPtShelter)
            {
                if (result.HasShelter || isPtShelter)
                {
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BusShelter,
                        FeatureRepresentationKind.DedicatedMesh, "Bus stop with shelter");
                }
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BusStopPole,
                    FeatureRepresentationKind.DedicatedMesh, "Bus stop pole/sign");
            }

            if (EqualsCI(publicTransport, "station"))
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayStation,
                    FeatureRepresentationKind.DedicatedMesh, "Public transport station");
            if (EqualsCI(publicTransport, "platform"))
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PlatformEdgeOrSurface,
                    FeatureRepresentationKind.DedicatedMesh, "Public transport platform");

            // Toll booths / gantries
            if (EqualsCI(barrier, "toll_booth") || EqualsCI(highway, "toll_gantry"))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.TollBoothOrGantry,
                    FeatureRepresentationKind.DedicatedMesh, "Toll booth or overhead gantry");
            }

            // Road area markings
            if (tags.ContainsKey("area:highway") || (!string.IsNullOrEmpty(highway) && IsTruthy(Get(tags, "area"))))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadMarkingArea,
                    FeatureRepresentationKind.DedicatedMesh, "Explicit highway area surface");
            }

            // Crosswalks, traffic calming, turning circles
            if (EqualsCI(highway, "crossing"))
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.CrosswalkStripe,
                    FeatureRepresentationKind.DedicatedMesh, "Pedestrian crosswalk stripes");

            if (!string.IsNullOrEmpty(trafficCalming))
            {
                if (EqualsCI(trafficCalming, "rumble_strip"))
                    return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RumbleStrip,
                        FeatureRepresentationKind.DedicatedMesh, "Rumble strip");
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.SpeedBump,
                    FeatureRepresentationKind.DedicatedMesh, $"Traffic calming ({trafficCalming})");
            }

            if (EqualsCI(highway, "turning_circle") || EqualsCI(highway, "turning_loop") ||
                EqualsCI(highway, "mini_roundabout"))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.HighwayTurningCircle,
                    FeatureRepresentationKind.DedicatedMesh, $"Road turning geometry ({highway})");
            }

            // 3. H2b — Utilities & Street Furniture
            if (!string.IsNullOrEmpty(power))
            {
                if (EqualsCI(power, "pole"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPole,
                        FeatureRepresentationKind.DedicatedMesh, "Power utility pole");
                if (EqualsCI(power, "tower"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTower,
                        FeatureRepresentationKind.DedicatedMesh, "High-voltage power tower");
                if (EqualsCI(power, "line"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerLine,
                        FeatureRepresentationKind.DedicatedMesh, "High-voltage overhead power line");
                if (EqualsCI(power, "minor_line") || EqualsCI(power, "cable") || EqualsCI(power, "busbar"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerCableOrMinor,
                        FeatureRepresentationKind.DedicatedMesh, $"Power minor line/cable ({power})");
                if (EqualsCI(power, "portal") || EqualsCI(power, "catenary_mast"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPortal,
                        FeatureRepresentationKind.DedicatedMesh, $"Power portal/mast ({power})");
                if (EqualsCI(power, "substation") || EqualsCI(power, "plant") || EqualsCI(power, "switchyard"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerSubstation,
                        FeatureRepresentationKind.DedicatedMesh, $"Power substation/plant ({power})");
                if (EqualsCI(power, "solar") || EqualsCI(Get(tags, "generator:source"), "solar"))
                    return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SolarOrWorksFacility,
                        FeatureRepresentationKind.DedicatedMesh, "Solar generation facility");
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTransformer,
                    FeatureRepresentationKind.DedicatedMesh, $"Power equipment ({power})");
            }

            if (EqualsCI(highway, "street_lamp") || EqualsCI(manMade, "lamp"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetLamp,
                    FeatureRepresentationKind.DedicatedMesh, "Street lamp");

            if (EqualsCI(highway, "traffic_signals"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSignal,
                    FeatureRepresentationKind.DedicatedMesh, "Traffic signal mast/heads");

            if (EqualsCI(highway, "speed_camera") || tags.ContainsKey("enforcement"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SpeedCamera,
                    FeatureRepresentationKind.DedicatedMesh, "Speed/enforcement camera");

            if (EqualsCI(highway, "mirror") || EqualsCI(manMade, "traffic_mirror") || EqualsCI(Get(tags, "traffic_sign"), "mirror"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficMirror,
                    FeatureRepresentationKind.DedicatedMesh, "Roadside traffic mirror");

            if (tags.ContainsKey("traffic_sign") || EqualsCI(highway, "stop") || EqualsCI(highway, "give_way") ||
                EqualsCI(highway, "motorway_junction"))
            {
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSign,
                    FeatureRepresentationKind.DedicatedMesh, "Traffic sign/gantry");
            }

            if (EqualsCI(manMade, "street_cabinet") || tags.ContainsKey("utility") && EqualsCI(Get(tags, "utility"), "telecom") ||
                EqualsCI(Get(tags, "telecom"), "connection_point") || EqualsCI(Get(tags, "telecom"), "distribution_point"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetCabinet,
                    FeatureRepresentationKind.DedicatedMesh, "Utility street cabinet");

            if (EqualsCI(amenity, "bench"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Bench,
                    FeatureRepresentationKind.DedicatedMesh, "Public bench");

            if (EqualsCI(amenity, "waste_basket") || EqualsCI(amenity, "waste_disposal") || EqualsCI(amenity, "recycling"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.WasteBasket,
                    FeatureRepresentationKind.DedicatedMesh, $"Waste receptacle ({amenity})");

            if (EqualsCI(emergency, "fire_hydrant") || tags.ContainsKey("fire_hydrant:type"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.FireHydrant,
                    FeatureRepresentationKind.DedicatedMesh, "Fire hydrant");

            if (EqualsCI(manMade, "surveillance") || tags.ContainsKey("surveillance"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SurveillanceCamera,
                    FeatureRepresentationKind.DedicatedMesh, "Surveillance camera mount");

            if (EqualsCI(manMade, "flagpole"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Flagpole,
                    FeatureRepresentationKind.DedicatedMesh, "Flagpole");

            if (EqualsCI(manMade, "mast") || EqualsCI(manMade, "antenna") || EqualsCI(manMade, "tower") ||
                EqualsCI(manMade, "communications_tower"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.UtilityMastOrAntenna,
                    FeatureRepresentationKind.DedicatedMesh, $"Mast/antenna/tower ({manMade})");

            if (EqualsCI(manMade, "storage_tank") || EqualsCI(manMade, "silo") || EqualsCI(manMade, "chimney") ||
                EqualsCI(manMade, "water_tower") || EqualsCI(manMade, "gasometer") || EqualsCI(manMade, "cooling_tower") ||
                EqualsCI(manMade, "kiln"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StorageTankOrChimney,
                    FeatureRepresentationKind.DedicatedMesh, $"Industrial tank/chimney ({manMade})");

            if (EqualsCI(manMade, "retaining_wall") || EqualsCI(barrier, "retaining_wall"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.RetainingWall,
                    FeatureRepresentationKind.DedicatedMesh, "Retaining wall");

            if (!string.IsNullOrEmpty(barrier))
            {
                if (EqualsCI(barrier, "fence") || EqualsCI(barrier, "wire_fence") || EqualsCI(barrier, "chain") ||
                    EqualsCI(barrier, "railing") || EqualsCI(barrier, "handrail") || EqualsCI(barrier, "glass_barrier"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierFence,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier fence ({barrier})");
                if (EqualsCI(barrier, "wall") || EqualsCI(barrier, "city_wall") || EqualsCI(barrier, "block"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierWall,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier wall ({barrier})");
                if (EqualsCI(barrier, "lift_gate") || EqualsCI(barrier, "height_restrictor") ||
                    EqualsCI(barrier, "boom_barrier") || EqualsCI(barrier, "swing_barrier"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierLiftGate,
                        FeatureRepresentationKind.DedicatedMesh, $"Lift gate ({barrier})");
                if (EqualsCI(barrier, "gate") || EqualsCI(barrier, "swing_gate") || EqualsCI(barrier, "sliding_gate") ||
                    EqualsCI(barrier, "kissing_gate") || EqualsCI(barrier, "stile") || EqualsCI(barrier, "turnstile") ||
                    EqualsCI(barrier, "sally_port") || EqualsCI(barrier, "wicket_gate") || EqualsCI(barrier, "door") ||
                    EqualsCI(barrier, "entrance"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierGate,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier gate ({barrier})");
                if (EqualsCI(barrier, "bollard") || EqualsCI(barrier, "planter") || EqualsCI(barrier, "cycle_barrier") ||
                    EqualsCI(barrier, "motorcycle_barrier") || EqualsCI(barrier, "log") || EqualsCI(barrier, "concrete_block"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierBollard,
                        FeatureRepresentationKind.DedicatedMesh, $"Bollard/barrier post ({barrier})");
                if (EqualsCI(barrier, "kerb") || EqualsCI(barrier, "curb"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierKerb,
                        FeatureRepresentationKind.DedicatedMesh, "Explicit kerb barrier");
                if (EqualsCI(barrier, "hedge"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierHedge,
                        FeatureRepresentationKind.DedicatedMesh, "Hedge barrier");
                if (EqualsCI(barrier, "guard_rail") || EqualsCI(barrier, "jersey_barrier") ||
                    EqualsCI(barrier, "cable_barrier") || EqualsCI(barrier, "ditch"))
                    return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierJerseyOrGuardRail,
                        FeatureRepresentationKind.DedicatedMesh, $"Guard rail/jersey barrier ({barrier})");
            }

            if (EqualsCI(amenity, "charging_station"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.ChargingPoint,
                    FeatureRepresentationKind.DedicatedMesh, "Vehicle charging pedestal");

            if (tags.ContainsKey("entrance"))
                return Set(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.EntranceMarker,
                    FeatureRepresentationKind.AttachedToParent, $"Building entrance ({Get(tags, "entrance")})");

            // 4. H2c — Buildings, Services & Public Spaces
            if (!string.IsNullOrEmpty(buildingPart) && !EqualsCI(buildingPart, "no"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingPartVolume,
                    FeatureRepresentationKind.DedicatedMesh, $"Building part volume ({buildingPart})");

            if (!string.IsNullOrEmpty(building) && !EqualsCI(building, "no"))
            {
                if (EqualsCI(building, "grandstand"))
                    return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.GrandstandOrStadium,
                        FeatureRepresentationKind.DedicatedMesh, "Grandstand structure");
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingHandledByBuildingMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, $"Building footprint ({building}) handled by BuildingSceneBuilder");
            }

            if (EqualsCI(historic, "arch") || EqualsCI(historic, "city_gate") ||
                EqualsCI(manMade, "arch") || EqualsCI(manMade, "ceremonial_gate") || EqualsCI(manMade, "gatehouse"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.CeremonialGateOrArch,
                    FeatureRepresentationKind.DedicatedMesh, "Ceremonial gate or arch");

            if (EqualsCI(historic, "monument") || EqualsCI(historic, "memorial") || EqualsCI(historic, "statue") ||
                EqualsCI(historic, "obelisk") || EqualsCI(historic, "sculpture") || EqualsCI(historic, "ruins") ||
                EqualsCI(historic, "castle") || EqualsCI(historic, "tomb") || EqualsCI(historic, "wayside_shrine") ||
                EqualsCI(tourism, "artwork"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.HistoricMonument,
                    FeatureRepresentationKind.DedicatedMesh, "Historic monument or artwork");

            if (tags.ContainsKey("advertising"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AdvertisingBoard,
                    FeatureRepresentationKind.DedicatedMesh, $"Advertising board ({Get(tags, "advertising")})");

            if (EqualsCI(manMade, "wastewater_plant") || EqualsCI(manMade, "water_works") ||
                EqualsCI(manMade, "works") || EqualsCI(manMade, "pumping_station") ||
                EqualsCI(manMade, "pipeline") || EqualsCI(Get(tags, "generator:source"), "solar"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SolarOrWorksFacility,
                    FeatureRepresentationKind.DedicatedMesh, "Utility works/solar facility");

            if (EqualsCI(leisure, "swimming_pool") || EqualsCI(amenity, "swimming_pool"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SwimmingPool,
                    FeatureRepresentationKind.DedicatedMesh, "Swimming pool basin");

            if (EqualsCI(leisure, "stadium") || EqualsCI(leisure, "bleachers") || EqualsCI(leisure, "grandstand"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.GrandstandOrStadium,
                    FeatureRepresentationKind.DedicatedMesh, $"Stadium/grandstand ({leisure})");

            if (EqualsCI(leisure, "playground"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.PlaygroundZone,
                    FeatureRepresentationKind.DedicatedMesh, "Playground zone");

            if (EqualsCI(leisure, "pitch") || EqualsCI(leisure, "track") || EqualsCI(leisure, "court") ||
                EqualsCI(leisure, "sports_centre"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SportsPitchSurface,
                    FeatureRepresentationKind.DedicatedMesh, $"Sports pitch ({leisure})");

            if (EqualsCI(amenity, "parking") || EqualsCI(amenity, "parking_space") ||
                EqualsCI(amenity, "motorcycle_parking") || EqualsCI(amenity, "bicycle_parking"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.ParkingSurface,
                    FeatureRepresentationKind.DedicatedMesh, $"Parking area ({amenity})");

            if (EqualsCI(amenity, "kiosk") || EqualsCI(amenity, "shelter") || EqualsCI(amenity, "marketplace") ||
                EqualsCI(amenity, "toilets") || EqualsCI(amenity, "atm") || EqualsCI(amenity, "telephone") ||
                EqualsCI(amenity, "post_box") || EqualsCI(amenity, "drinking_water"))
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.StandaloneKioskOrShelter,
                    FeatureRepresentationKind.DedicatedMesh, $"Standalone kiosk/amenity ({amenity})");

            // 5. H2d — Nature & Remaining
            if (EqualsCI(natural, "water") || EqualsCI(natural, "bay") || EqualsCI(natural, "strait") || tags.ContainsKey("water"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterSurfaceHandledByWaterMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, "Water polygon handled by WaterMeshBuilder");

            if (!string.IsNullOrEmpty(waterway))
            {
                if (EqualsCI(waterway, "dam") || EqualsCI(waterway, "weir") || EqualsCI(waterway, "lock_gate") ||
                    EqualsCI(waterway, "waterfall") || EqualsCI(waterway, "embankment"))
                    return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayEmbankmentOrDam,
                        FeatureRepresentationKind.DedicatedMesh, $"Waterway structure ({waterway})");
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayChannel,
                    FeatureRepresentationKind.DedicatedMesh, $"Waterway channel ({waterway})");
            }

            if (EqualsCI(manMade, "embankment") || EqualsCI(manMade, "dyke") || EqualsCI(manMade, "levee"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayEmbankmentOrDam,
                    FeatureRepresentationKind.DedicatedMesh, $"Embankment/dyke ({manMade})");

            if (EqualsCI(natural, "tree"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeSingle,
                    FeatureRepresentationKind.DedicatedMesh, "Single tree");

            if (EqualsCI(natural, "tree_row"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeRow,
                    FeatureRepresentationKind.DedicatedMesh, "Tree row polyline");

            if (EqualsCI(natural, "scrub") || EqualsCI(natural, "bush") || EqualsCI(natural, "shrubbery") || EqualsCI(natural, "heath"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.ShrubCluster,
                    FeatureRepresentationKind.DedicatedMesh, $"Shrub cluster ({natural})");

            if (EqualsCI(natural, "wood") || EqualsCI(natural, "forest") || EqualsCI(natural, "mangrove") ||
                EqualsCI(landuse, "forest") || EqualsCI(landuse, "orchard") || EqualsCI(landuse, "vineyard"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WoodlandCanopyArea,
                    FeatureRepresentationKind.DedicatedMesh, "Woodland/orchard canopy area");

            if (EqualsCI(natural, "wetland") || EqualsCI(natural, "sand") || EqualsCI(natural, "mud") ||
                EqualsCI(natural, "beach") || EqualsCI(natural, "shingle") || EqualsCI(natural, "shoal") ||
                EqualsCI(natural, "bare_rock"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WetlandOrSandOrMudArea,
                    FeatureRepresentationKind.DedicatedMesh, $"Natural surface ({natural})");

            if (EqualsCI(natural, "rock") || EqualsCI(natural, "stone") || EqualsCI(natural, "peak") ||
                EqualsCI(natural, "saddle") || EqualsCI(natural, "volcano") || EqualsCI(natural, "cliff") ||
                EqualsCI(natural, "ridge") || EqualsCI(natural, "cave_entrance"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.RockOrPeakOrSaddle,
                    FeatureRepresentationKind.DedicatedMesh, $"Terrain/rock feature ({natural})");

            if (EqualsCI(manMade, "water_well") || EqualsCI(manMade, "water_tap"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterWellOrTap,
                    FeatureRepresentationKind.DedicatedMesh, $"Water well/tap ({manMade})");

            if (tags.ContainsKey("golf") || EqualsCI(leisure, "golf_course") || EqualsCI(leisure, "miniature_golf"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.GolfFeature,
                    FeatureRepresentationKind.DedicatedMesh, "Golf course feature");

            if (EqualsCI(landuse, "cemetery") || EqualsCI(landuse, "grave_yard") || EqualsCI(amenity, "grave_yard"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.CemeteryGround,
                    FeatureRepresentationKind.DedicatedMesh, "Cemetery ground");

            if (EqualsCI(landuse, "construction") || EqualsCI(landuse, "brownfield") || EqualsCI(landuse, "landfill") ||
                EqualsCI(landuse, "quarry") || tags.ContainsKey("construction"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.ConstructionSite,
                    FeatureRepresentationKind.DedicatedMesh, "Construction/brownfield site");

            if (EqualsCI(landuse, "grass") || EqualsCI(landuse, "meadow") || EqualsCI(landuse, "farmland") ||
                EqualsCI(landuse, "farmyard") || EqualsCI(landuse, "greenfield") || EqualsCI(landuse, "allotments") ||
                EqualsCI(landuse, "village_green") || EqualsCI(landuse, "recreation_ground") || EqualsCI(landuse, "park") ||
                EqualsCI(leisure, "park") || EqualsCI(leisure, "garden") || EqualsCI(leisure, "nature_reserve") ||
                EqualsCI(leisure, "common") || EqualsCI(natural, "grassland") || EqualsCI(natural, "fell"))
                return Set(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.GrassOrFarmlandArea,
                    FeatureRepresentationKind.DedicatedMesh, "Grass/park/farmland area");

            // Standalone POI signboards (shop, amenity, office, tourism, healthcare, craft, leisure, club)
            if (tags.ContainsKey("shop") || tags.ContainsKey("amenity") || tags.ContainsKey("office") ||
                tags.ContainsKey("tourism") || tags.ContainsKey("healthcare") || tags.ContainsKey("craft") ||
                tags.ContainsKey("leisure") || tags.ContainsKey("club"))
            {
                FeatureRepresentationKind rep = record.ParentOsmId != 0
                    ? FeatureRepresentationKind.AttachedToParent
                    : FeatureRepresentationKind.DedicatedMesh;
                return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AttachedPoiSign,
                    rep, record.ParentOsmId != 0
                        ? $"POI signboard attached to parent {record.ParentKind}:{record.ParentOsmId}"
                        : "Standalone POI signboard");
            }

            // Standard linear highways already handled by RoadRibbonBuilder
            if (!string.IsNullOrEmpty(highway))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadWayHandledByRoadMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, $"Highway ({highway}) handled by RoadRibbonBuilder");
            }

            if (IsTruthy(Get(tags, "noexit")))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.NoExitTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Technical topology marker (noexit=yes)");
            }

            if (tags.ContainsKey("route") || !string.IsNullOrEmpty(publicTransport))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RouteRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Public transport/route technical metadata");
            }

            // Fallback: never silently drop! Log raw tag keys into TechnicalLayer.
            return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.UnknownTechnical,
                FeatureRepresentationKind.TechnicalToggleLayer, $"Unrecognized tags: {result.RawTagKeys}");
        }

        public static bool TryParseLengthMeters(string raw, out float meters)
        {
            meters = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim().ToLowerInvariant();
            float scale = 1f;

            if (s.EndsWith("km", StringComparison.Ordinal))
            {
                scale = 1000f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("cm", StringComparison.Ordinal))
            {
                scale = 0.01f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("mm", StringComparison.Ordinal))
            {
                scale = 0.001f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("ft", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("'", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 1).Trim();
            }
            else if (s.EndsWith("m", StringComparison.Ordinal))
            {
                scale = 1f;
                s = s.Substring(0, s.Length - 1).Trim();
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) &&
                !float.IsNaN(val) && !float.IsInfinity(val) && val > 0f)
            {
                meters = val * scale;
                return true;
            }

            return false;
        }

        public static bool TryParseSignedMeters(string raw, out float meters)
        {
            meters = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim().ToLowerInvariant();
            float scale = 1f;
            if (s.EndsWith("ft", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("m", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1).Trim();
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) &&
                !float.IsNaN(val) && !float.IsInfinity(val))
            {
                meters = val * scale;
                return true;
            }
            return false;
        }

        public static bool TryParseOrientationDegrees(string raw, out float degrees)
        {
            degrees = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim().ToUpperInvariant();
            switch (s)
            {
                case "N": degrees = 0f; return true;
                case "NE": degrees = 45f; return true;
                case "E": degrees = 90f; return true;
                case "SE": degrees = 135f; return true;
                case "S": degrees = 180f; return true;
                case "SW": degrees = 225f; return true;
                case "W": degrees = 270f; return true;
                case "NW": degrees = 315f; return true;
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float num) &&
                !float.IsNaN(num) && !float.IsInfinity(num))
            {
                degrees = ((num % 360f) + 360f) % 360f;
                return true;
            }
            return false;
        }

        private static void ExtractCommonAttributes(Dictionary<string, string> tags, ClassifiedFeature result)
        {
            if (TryParseLengthMeters(Get(tags, "height"), out float h))
            {
                result.ExplicitHeightMeters = h;
                result.HeightIsExplicit = true;
            }

            string widthRaw = Get(tags, "width");
            if (string.IsNullOrWhiteSpace(widthRaw)) widthRaw = Get(tags, "est_width");
            if (TryParseLengthMeters(widthRaw, out float w))
            {
                result.ExplicitWidthMeters = w;
                result.WidthIsExplicit = true;
            }

            string levelsRaw = Get(tags, "building:levels");
            if (!string.IsNullOrWhiteSpace(levelsRaw) &&
                float.TryParse(levelsRaw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float lv) &&
                !float.IsNaN(lv) && !float.IsInfinity(lv) && lv > 0f)
            {
                result.ExplicitLevels = lv;
                result.LevelsAreExplicit = true;
            }

            if (TryParseSignedMeters(Get(tags, "ele"), out float ele))
            {
                result.ElevationMeters = ele;
                result.ElevationIsExplicit = true;
            }

            string dirRaw = Get(tags, "traffic_sign:direction");
            if (string.IsNullOrWhiteSpace(dirRaw)) dirRaw = Get(tags, "direction");
            if (TryParseOrientationDegrees(dirRaw, out float deg))
            {
                result.OrientationDegrees = deg;
                result.HasOrientation = true;
            }

            string shelter = Get(tags, "shelter");
            string covered = Get(tags, "covered");
            string bench = Get(tags, "bench");
            string roof = Get(tags, "roof");
            result.HasShelter = IsTruthy(shelter) || IsTruthy(covered) || (IsTruthy(bench) && IsTruthy(roof));

            string colour = Get(tags, "colour");
            if (string.IsNullOrWhiteSpace(colour)) colour = Get(tags, "color");
            if (string.IsNullOrWhiteSpace(colour)) colour = Get(tags, "building:colour");
            result.ColorHexOrKey = colour ?? string.Empty;
        }

        private static ClassifiedFeature Set(
            ClassifiedFeature f,
            FeatureBatch batch,
            FeatureModelKind kind,
            FeatureRepresentationKind rep,
            string reason)
        {
            f.Batch = batch;
            f.ModelKind = kind;
            f.RepresentationKind = rep;
            f.Reason = reason;
            return f;
        }

        private static Dictionary<string, string> BuildTagMap(LosslessOsmTag[] tags)
        {
            var map = new Dictionary<string, string>(tags.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tags.Length; i++)
            {
                string key = tags[i].Key;
                if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
                {
                    map[key] = tags[i].Value ?? string.Empty;
                }
            }
            return map;
        }

        private static string BuildTagKeySummary(LosslessOsmTag[] tags)
        {
            int count = Math.Min(tags.Length, 8);
            var sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(tags[i].Key);
            }
            if (tags.Length > count) sb.Append(",...");
            return sb.ToString();
        }

        private static string Get(Dictionary<string, string> tags, string key)
        {
            return tags.TryGetValue(key, out string val) ? val : null;
        }

        private static bool EqualsCI(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTruthy(string v)
        {
            return EqualsCI(v, "yes") || EqualsCI(v, "true") || EqualsCI(v, "1");
        }

        private static bool IsTruthyBridge(string v)
        {
            return IsTruthy(v) || EqualsCI(v, "viaduct") || EqualsCI(v, "cantilever") ||
                   EqualsCI(v, "suspension") || EqualsCI(v, "cable_stayed") || EqualsCI(v, "arch") ||
                   EqualsCI(v, "boardwalk") || EqualsCI(v, "low_water_crossing");
        }

        private static bool IsTruthyTunnel(string v)
        {
            return IsTruthy(v) || EqualsCI(v, "building_passage") || EqualsCI(v, "culvert");
        }
    }
}
