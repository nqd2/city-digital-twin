using System;
using System.Collections.Generic;
using System.Text;
using Project.Map.Osm;

namespace Project.Import.Osm
{
    /// <summary>
    /// Internal deterministic OSM tag matching &amp; classification rule table backing
    /// <see cref="FeatureClassification"/>. Preserves strict batch precedence across H2a–H2d and
    /// <see cref="FeatureBatch.TechnicalLayer"/>.
    /// </summary>
    internal static class FeatureTagRuleTable
    {
        private static readonly HashSet<string> RouteRelationTypes = CreateSet(
            "route", "route_master", "superroute", "network");

        private static readonly HashSet<string> BridgeTruthyValues = CreateSet(
            "yes", "true", "1", "viaduct", "cantilever", "suspension", "cable_stayed",
            "arch", "boardwalk", "low_water_crossing");

        private static readonly HashSet<string> TunnelTruthyValues = CreateSet(
            "yes", "true", "1", "building_passage", "culvert");

        private static readonly HashSet<string> RailwayStationValues = CreateSet(
            "station", "halt", "subway_entrance");

        private static readonly HashSet<string> RailwayPlatformValues = CreateSet(
            "platform", "platform_edge");

        private static readonly HashSet<string> RailwayCrossingValues = CreateSet(
            "level_crossing", "crossing");

        private static readonly HashSet<string> RailwayTrackValues = CreateSet(
            "rail", "light_rail", "tram", "monorail", "narrow_gauge", "disused",
            "abandoned", "construction", "miniature", "funicular");

        private static readonly HashSet<string> AerowaySurfaceValues = CreateSet(
            "runway", "taxiway", "apron", "taxilane");

        private static readonly HashSet<string> PierOrQuayValues = CreateSet(
            "pier", "quay", "jetty", "breakwater", "groyne");

        private static readonly HashSet<string> TurningCircleValues = CreateSet(
            "turning_circle", "turning_loop", "mini_roundabout");

        private static readonly HashSet<string> PowerCableValues = CreateSet(
            "minor_line", "cable", "busbar");

        private static readonly HashSet<string> PowerPortalValues = CreateSet(
            "portal", "catenary_mast");

        private static readonly HashSet<string> PowerSubstationValues = CreateSet(
            "substation", "plant", "switchyard");

        private static readonly HashSet<string> HighwayTrafficSignValues = CreateSet(
            "stop", "give_way", "motorway_junction");

        private static readonly HashSet<string> TelecomCabinetValues = CreateSet(
            "connection_point", "distribution_point");

        private static readonly HashSet<string> WasteReceptacleValues = CreateSet(
            "waste_basket", "waste_disposal", "recycling");

        private static readonly HashSet<string> UtilityMastValues = CreateSet(
            "mast", "antenna", "tower", "communications_tower");

        private static readonly HashSet<string> StorageTankValues = CreateSet(
            "storage_tank", "silo", "chimney", "water_tower", "gasometer", "cooling_tower", "kiln");

        private static readonly HashSet<string> BarrierFenceValues = CreateSet(
            "fence", "wire_fence", "chain", "railing", "handrail", "glass_barrier");

        private static readonly HashSet<string> BarrierWallValues = CreateSet(
            "wall", "city_wall", "block");

        private static readonly HashSet<string> BarrierLiftGateValues = CreateSet(
            "lift_gate", "height_restrictor", "boom_barrier", "swing_barrier");

        private static readonly HashSet<string> BarrierGateValues = CreateSet(
            "gate", "swing_gate", "sliding_gate", "kissing_gate", "stile", "turnstile",
            "sally_port", "wicket_gate", "door", "entrance");

        private static readonly HashSet<string> BarrierBollardValues = CreateSet(
            "bollard", "planter", "cycle_barrier", "motorcycle_barrier", "log", "concrete_block");

        private static readonly HashSet<string> BarrierKerbValues = CreateSet(
            "kerb", "curb");

        private static readonly HashSet<string> BarrierGuardRailValues = CreateSet(
            "guard_rail", "jersey_barrier", "cable_barrier", "ditch");

        private static readonly HashSet<string> HistoricArchValues = CreateSet(
            "arch", "city_gate");

        private static readonly HashSet<string> ManMadeArchValues = CreateSet(
            "arch", "ceremonial_gate", "gatehouse");

        private static readonly HashSet<string> HistoricMonumentValues = CreateSet(
            "monument", "memorial", "statue", "obelisk", "sculpture", "ruins",
            "castle", "tomb", "wayside_shrine");

        private static readonly HashSet<string> WorksFacilityValues = CreateSet(
            "wastewater_plant", "water_works", "works", "pumping_station", "pipeline");

        private static readonly HashSet<string> LeisureStadiumValues = CreateSet(
            "stadium", "bleachers", "grandstand");

        private static readonly HashSet<string> LeisurePitchValues = CreateSet(
            "pitch", "track", "court", "sports_centre");

        private static readonly HashSet<string> ParkingAmenityValues = CreateSet(
            "parking", "parking_space", "motorcycle_parking", "bicycle_parking");

        private static readonly HashSet<string> StandaloneKioskValues = CreateSet(
            "kiosk", "shelter", "marketplace", "toilets", "atm", "telephone",
            "post_box", "drinking_water");

        private static readonly HashSet<string> NaturalWaterValues = CreateSet(
            "water", "bay", "strait");

        private static readonly HashSet<string> WaterwayStructureValues = CreateSet(
            "dam", "weir", "lock_gate", "waterfall", "embankment");

        private static readonly HashSet<string> EmbankmentManMadeValues = CreateSet(
            "embankment", "dyke", "levee");

        private static readonly HashSet<string> NaturalShrubValues = CreateSet(
            "scrub", "bush", "shrubbery", "heath");

        private static readonly HashSet<string> NaturalWoodValues = CreateSet(
            "wood", "forest", "mangrove");

        private static readonly HashSet<string> LanduseWoodValues = CreateSet(
            "forest", "orchard", "vineyard");

        private static readonly HashSet<string> NaturalWetlandOrSurfaceValues = CreateSet(
            "wetland", "sand", "mud", "beach", "shingle", "shoal", "bare_rock");

        private static readonly HashSet<string> NaturalRockOrTerrainValues = CreateSet(
            "rock", "stone", "peak", "saddle", "volcano", "cliff", "ridge", "cave_entrance");

        private static readonly HashSet<string> WaterWellValues = CreateSet(
            "water_well", "water_tap");

        private static readonly HashSet<string> LeisureGolfValues = CreateSet(
            "golf_course", "miniature_golf");

        private static readonly HashSet<string> CemeteryValues = CreateSet(
            "cemetery", "grave_yard");

        private static readonly HashSet<string> ConstructionLanduseValues = CreateSet(
            "construction", "brownfield", "landfill", "quarry");

        private static readonly HashSet<string> GrassLanduseValues = CreateSet(
            "grass", "meadow", "farmland", "farmyard", "greenfield", "allotments",
            "village_green", "recreation_ground", "park");

        private static readonly HashSet<string> GrassLeisureValues = CreateSet(
            "park", "garden", "nature_reserve", "common");

        private static readonly HashSet<string> GrassNaturalValues = CreateSet(
            "grassland", "fell");

        private static readonly string[] PoiTagKeys =
        {
            "shop", "amenity", "office", "tourism", "healthcare", "craft", "leisure", "club"
        };

        private readonly struct ExtractedTags
        {
            public readonly Dictionary<string, string> Map;
            public readonly string Highway;
            public readonly string Railway;
            public readonly string Aeroway;
            public readonly string PublicTransport;
            public readonly string TrafficCalming;
            public readonly string ManMade;
            public readonly string Barrier;
            public readonly string Amenity;
            public readonly string Building;
            public readonly string BuildingPart;
            public readonly string Power;
            public readonly string Natural;
            public readonly string Waterway;
            public readonly string Landuse;
            public readonly string Leisure;
            public readonly string Historic;
            public readonly string Tourism;
            public readonly string Emergency;

            public ExtractedTags(Dictionary<string, string> tags)
            {
                Map = tags;
                Highway = Get(tags, "highway");
                Railway = Get(tags, "railway");
                Aeroway = Get(tags, "aeroway");
                PublicTransport = Get(tags, "public_transport");
                TrafficCalming = Get(tags, "traffic_calming");
                ManMade = Get(tags, "man_made");
                Barrier = Get(tags, "barrier");
                Amenity = Get(tags, "amenity");
                Building = Get(tags, "building");
                BuildingPart = Get(tags, "building:part");
                Power = Get(tags, "power");
                Natural = Get(tags, "natural");
                Waterway = Get(tags, "waterway");
                Landuse = Get(tags, "landuse");
                Leisure = Get(tags, "leisure");
                Historic = Get(tags, "historic");
                Tourism = Get(tags, "tourism");
                Emergency = Get(tags, "emergency");
            }
        }

        internal static ClassifiedFeature Classify(
            LosslessOsmFeatureRecord record,
            Dictionary<string, string> tags,
            ClassifiedFeature result)
        {
            if (TryClassifyTechnicalRelations(tags, result)) return result;

            var t = new ExtractedTags(tags);

            if (TryClassifyTransportCivil(t, result)) return result;
            if (TryClassifyUtilitiesAndFurniture(t, result)) return result;
            if (TryClassifyBuildingsServicesPublic(t, result)) return result;
            if (TryClassifyNatureAndRemaining(t, result)) return result;

            return ClassifyFallback(record, t, result);
        }

        internal static Dictionary<string, string> BuildTagMap(LosslessOsmTag[] tags)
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

        internal static string BuildTagKeySummary(LosslessOsmTag[] tags)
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

        internal static string Get(Dictionary<string, string> tags, string key)
        {
            return tags.TryGetValue(key, out string val) ? val : null;
        }

        internal static bool IsTruthy(string v)
        {
            return EqualsCI(v, "yes") || EqualsCI(v, "true") || EqualsCI(v, "1");
        }

        private static bool TryClassifyTechnicalRelations(Dictionary<string, string> tags, ClassifiedFeature result)
        {
            string relType = Get(tags, "type");
            if (EqualsCI(relType, "restriction") || tags.ContainsKey("restriction"))
            {
                Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RestrictionRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Turn restriction relation/rule");
                return true;
            }

            if (Matches(relType, RouteRelationTypes))
            {
                Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RouteRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, $"Route relation (type={relType})");
                return true;
            }

            if (tags.ContainsKey("boundary") || EqualsCI(relType, "boundary"))
            {
                string boundary = Get(tags, "boundary");
                if (string.IsNullOrEmpty(boundary)) boundary = "relation";
                Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.AdministrativeBoundaryTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, $"Boundary layer (boundary={boundary})");
                return true;
            }

            return false;
        }

        private static bool TryClassifyTransportCivil(in ExtractedTags t, ClassifiedFeature result)
        {
            bool isBridge = Matches(Get(t.Map, "bridge"), BridgeTruthyValues) || EqualsCI(t.ManMade, "bridge");
            bool isTunnel = Matches(Get(t.Map, "tunnel"), TunnelTruthyValues) || EqualsCI(t.ManMade, "tunnel");

            if (isBridge && (string.IsNullOrEmpty(t.Building) || EqualsCI(t.Building, "no") ||
                EqualsCI(t.ManMade, "bridge") || !string.IsNullOrEmpty(t.Highway) || !string.IsNullOrEmpty(t.Railway)))
            {
                Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BridgeDeckRailing,
                    FeatureRepresentationKind.DedicatedMesh, "Bridge deck/railing structure");
                return true;
            }

            if (isTunnel && (!string.IsNullOrEmpty(t.Highway) || !string.IsNullOrEmpty(t.Railway) ||
                EqualsCI(t.ManMade, "tunnel")))
            {
                Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.TunnelPortal,
                    FeatureRepresentationKind.DedicatedMesh, "Tunnel portal and lining structure");
                return true;
            }

            if (!string.IsNullOrEmpty(t.Railway))
            {
                if (EqualsCI(t.Railway, "subway"))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.SubwayTrack,
                        FeatureRepresentationKind.DedicatedMesh, "Subway track");
                if (Matches(t.Railway, RailwayStationValues))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayStation,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway station ({t.Railway})");
                if (Matches(t.Railway, RailwayPlatformValues))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PlatformEdgeOrSurface,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway platform ({t.Railway})");
                if (Matches(t.Railway, RailwayCrossingValues))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.LevelCrossing,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway crossing ({t.Railway})");
                if (Matches(t.Railway, RailwayTrackValues))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayTrack,
                        FeatureRepresentationKind.DedicatedMesh, $"Railway track ({t.Railway})");
            }

            if (!string.IsNullOrEmpty(t.Aeroway))
            {
                if (EqualsCI(t.Aeroway, "helipad"))
                    return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.HelipadOrApron,
                        FeatureRepresentationKind.DedicatedMesh, "Helipad landing pad");
                if (Matches(t.Aeroway, AerowaySurfaceValues))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.AirportRunwayTaxiway,
                        FeatureRepresentationKind.DedicatedMesh, $"Aeroway surface ({t.Aeroway})");
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.AirportRunwayTaxiway,
                    FeatureRepresentationKind.DedicatedMesh, $"Aeroway feature ({t.Aeroway})");
            }

            if (Matches(t.ManMade, PierOrQuayValues))
            {
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PierOrQuay,
                    FeatureRepresentationKind.DedicatedMesh, $"Marine/waterfront structure ({t.ManMade})");
            }

            bool isBusStop = EqualsCI(t.Highway, "bus_stop") ||
                             EqualsCI(t.PublicTransport, "stop_position") && IsTruthy(Get(t.Map, "bus"));
            bool isPtShelter = EqualsCI(t.Amenity, "shelter") &&
                               EqualsCI(Get(t.Map, "shelter_type"), "public_transport");
            if (isBusStop || isPtShelter)
            {
                if (result.HasShelter || isPtShelter)
                {
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BusShelter,
                        FeatureRepresentationKind.DedicatedMesh, "Bus stop with shelter");
                }
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.BusStopPole,
                    FeatureRepresentationKind.DedicatedMesh, "Bus stop pole/sign");
            }

            if (EqualsCI(t.PublicTransport, "station"))
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayStation,
                    FeatureRepresentationKind.DedicatedMesh, "Public transport station");
            if (EqualsCI(t.PublicTransport, "platform"))
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.PlatformEdgeOrSurface,
                    FeatureRepresentationKind.DedicatedMesh, "Public transport platform");

            if (EqualsCI(t.Barrier, "toll_booth") || EqualsCI(t.Highway, "toll_gantry"))
            {
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.TollBoothOrGantry,
                    FeatureRepresentationKind.DedicatedMesh, "Toll booth or overhead gantry");
            }

            if (t.Map.ContainsKey("area:highway") || (!string.IsNullOrEmpty(t.Highway) && IsTruthy(Get(t.Map, "area"))))
            {
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadMarkingArea,
                    FeatureRepresentationKind.DedicatedMesh, "Explicit highway area surface");
            }

            if (EqualsCI(t.Highway, "crossing"))
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.CrosswalkStripe,
                    FeatureRepresentationKind.DedicatedMesh, "Pedestrian crosswalk stripes");

            if (!string.IsNullOrEmpty(t.TrafficCalming))
            {
                if (EqualsCI(t.TrafficCalming, "rumble_strip"))
                    return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RumbleStrip,
                        FeatureRepresentationKind.DedicatedMesh, "Rumble strip");
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.SpeedBump,
                    FeatureRepresentationKind.DedicatedMesh, $"Traffic calming ({t.TrafficCalming})");
            }

            if (Matches(t.Highway, TurningCircleValues))
            {
                return Match(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.HighwayTurningCircle,
                    FeatureRepresentationKind.DedicatedMesh, $"Road turning geometry ({t.Highway})");
            }

            return false;
        }

        private static bool TryClassifyUtilitiesAndFurniture(in ExtractedTags t, ClassifiedFeature result)
        {
            if (!string.IsNullOrEmpty(t.Power))
            {
                if (EqualsCI(t.Power, "pole"))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPole,
                        FeatureRepresentationKind.DedicatedMesh, "Power utility pole");
                if (EqualsCI(t.Power, "tower"))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTower,
                        FeatureRepresentationKind.DedicatedMesh, "High-voltage power tower");
                if (EqualsCI(t.Power, "line"))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerLine,
                        FeatureRepresentationKind.DedicatedMesh, "High-voltage overhead power line");
                if (Matches(t.Power, PowerCableValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerCableOrMinor,
                        FeatureRepresentationKind.DedicatedMesh, $"Power minor line/cable ({t.Power})");
                if (Matches(t.Power, PowerPortalValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPortal,
                        FeatureRepresentationKind.DedicatedMesh, $"Power portal/mast ({t.Power})");
                if (Matches(t.Power, PowerSubstationValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerSubstation,
                        FeatureRepresentationKind.DedicatedMesh, $"Power substation/plant ({t.Power})");
                if (EqualsCI(t.Power, "solar") || EqualsCI(Get(t.Map, "generator:source"), "solar"))
                    return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SolarOrWorksFacility,
                        FeatureRepresentationKind.DedicatedMesh, "Solar generation facility");
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTransformer,
                    FeatureRepresentationKind.DedicatedMesh, $"Power equipment ({t.Power})");
            }

            if (EqualsCI(t.Highway, "street_lamp") || EqualsCI(t.ManMade, "lamp"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetLamp,
                    FeatureRepresentationKind.DedicatedMesh, "Street lamp");

            if (EqualsCI(t.Highway, "traffic_signals"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSignal,
                    FeatureRepresentationKind.DedicatedMesh, "Traffic signal mast/heads");

            if (EqualsCI(t.Highway, "speed_camera") || t.Map.ContainsKey("enforcement"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SpeedCamera,
                    FeatureRepresentationKind.DedicatedMesh, "Speed/enforcement camera");

            if (EqualsCI(t.Highway, "mirror") || EqualsCI(t.ManMade, "traffic_mirror") ||
                EqualsCI(Get(t.Map, "traffic_sign"), "mirror"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficMirror,
                    FeatureRepresentationKind.DedicatedMesh, "Roadside traffic mirror");

            if (t.Map.ContainsKey("traffic_sign") || Matches(t.Highway, HighwayTrafficSignValues))
            {
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSign,
                    FeatureRepresentationKind.DedicatedMesh, "Traffic sign/gantry");
            }

            if (EqualsCI(t.ManMade, "street_cabinet") ||
                t.Map.ContainsKey("utility") && EqualsCI(Get(t.Map, "utility"), "telecom") ||
                Matches(Get(t.Map, "telecom"), TelecomCabinetValues))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetCabinet,
                    FeatureRepresentationKind.DedicatedMesh, "Utility street cabinet");

            if (EqualsCI(t.Amenity, "bench"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Bench,
                    FeatureRepresentationKind.DedicatedMesh, "Public bench");

            if (Matches(t.Amenity, WasteReceptacleValues))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.WasteBasket,
                    FeatureRepresentationKind.DedicatedMesh, $"Waste receptacle ({t.Amenity})");

            if (EqualsCI(t.Emergency, "fire_hydrant") || t.Map.ContainsKey("fire_hydrant:type"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.FireHydrant,
                    FeatureRepresentationKind.DedicatedMesh, "Fire hydrant");

            if (EqualsCI(t.ManMade, "surveillance") || t.Map.ContainsKey("surveillance"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SurveillanceCamera,
                    FeatureRepresentationKind.DedicatedMesh, "Surveillance camera mount");

            if (EqualsCI(t.ManMade, "flagpole"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Flagpole,
                    FeatureRepresentationKind.DedicatedMesh, "Flagpole");

            if (Matches(t.ManMade, UtilityMastValues))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.UtilityMastOrAntenna,
                    FeatureRepresentationKind.DedicatedMesh, $"Mast/antenna/tower ({t.ManMade})");

            if (Matches(t.ManMade, StorageTankValues))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StorageTankOrChimney,
                    FeatureRepresentationKind.DedicatedMesh, $"Industrial tank/chimney ({t.ManMade})");

            if (EqualsCI(t.ManMade, "retaining_wall") || EqualsCI(t.Barrier, "retaining_wall"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.RetainingWall,
                    FeatureRepresentationKind.DedicatedMesh, "Retaining wall");

            if (!string.IsNullOrEmpty(t.Barrier))
            {
                if (Matches(t.Barrier, BarrierFenceValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierFence,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier fence ({t.Barrier})");
                if (Matches(t.Barrier, BarrierWallValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierWall,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier wall ({t.Barrier})");
                if (Matches(t.Barrier, BarrierLiftGateValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierLiftGate,
                        FeatureRepresentationKind.DedicatedMesh, $"Lift gate ({t.Barrier})");
                if (Matches(t.Barrier, BarrierGateValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierGate,
                        FeatureRepresentationKind.DedicatedMesh, $"Barrier gate ({t.Barrier})");
                if (Matches(t.Barrier, BarrierBollardValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierBollard,
                        FeatureRepresentationKind.DedicatedMesh, $"Bollard/barrier post ({t.Barrier})");
                if (Matches(t.Barrier, BarrierKerbValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierKerb,
                        FeatureRepresentationKind.DedicatedMesh, "Explicit kerb barrier");
                if (EqualsCI(t.Barrier, "hedge"))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierHedge,
                        FeatureRepresentationKind.DedicatedMesh, "Hedge barrier");
                if (Matches(t.Barrier, BarrierGuardRailValues))
                    return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierJerseyOrGuardRail,
                        FeatureRepresentationKind.DedicatedMesh, $"Guard rail/jersey barrier ({t.Barrier})");
            }

            if (EqualsCI(t.Amenity, "charging_station"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.ChargingPoint,
                    FeatureRepresentationKind.DedicatedMesh, "Vehicle charging pedestal");

            if (t.Map.ContainsKey("entrance"))
                return Match(result, FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.EntranceMarker,
                    FeatureRepresentationKind.AttachedToParent, $"Building entrance ({Get(t.Map, "entrance")})");

            return false;
        }

        private static bool TryClassifyBuildingsServicesPublic(in ExtractedTags t, ClassifiedFeature result)
        {
            if (!string.IsNullOrEmpty(t.BuildingPart) && !EqualsCI(t.BuildingPart, "no"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingPartVolume,
                    FeatureRepresentationKind.DedicatedMesh, $"Building part volume ({t.BuildingPart})");

            if (!string.IsNullOrEmpty(t.Building) && !EqualsCI(t.Building, "no"))
            {
                if (EqualsCI(t.Building, "grandstand"))
                    return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.GrandstandOrStadium,
                        FeatureRepresentationKind.DedicatedMesh, "Grandstand structure");
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingHandledByBuildingMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, $"Building footprint ({t.Building}) handled by BuildingSceneBuilder");
            }

            if (Matches(t.Historic, HistoricArchValues) || Matches(t.ManMade, ManMadeArchValues))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.CeremonialGateOrArch,
                    FeatureRepresentationKind.DedicatedMesh, "Ceremonial gate or arch");

            if (Matches(t.Historic, HistoricMonumentValues) || EqualsCI(t.Tourism, "artwork"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.HistoricMonument,
                    FeatureRepresentationKind.DedicatedMesh, "Historic monument or artwork");

            if (t.Map.ContainsKey("advertising"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AdvertisingBoard,
                    FeatureRepresentationKind.DedicatedMesh, $"Advertising board ({Get(t.Map, "advertising")})");

            if (Matches(t.ManMade, WorksFacilityValues) || EqualsCI(Get(t.Map, "generator:source"), "solar"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SolarOrWorksFacility,
                    FeatureRepresentationKind.DedicatedMesh, "Utility works/solar facility");

            if (EqualsCI(t.Leisure, "swimming_pool") || EqualsCI(t.Amenity, "swimming_pool"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SwimmingPool,
                    FeatureRepresentationKind.DedicatedMesh, "Swimming pool basin");

            if (Matches(t.Leisure, LeisureStadiumValues))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.GrandstandOrStadium,
                    FeatureRepresentationKind.DedicatedMesh, $"Stadium/grandstand ({t.Leisure})");

            if (EqualsCI(t.Leisure, "playground"))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.PlaygroundZone,
                    FeatureRepresentationKind.DedicatedMesh, "Playground zone");

            if (Matches(t.Leisure, LeisurePitchValues))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SportsPitchSurface,
                    FeatureRepresentationKind.DedicatedMesh, $"Sports pitch ({t.Leisure})");

            if (Matches(t.Amenity, ParkingAmenityValues))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.ParkingSurface,
                    FeatureRepresentationKind.DedicatedMesh, $"Parking area ({t.Amenity})");

            if (Matches(t.Amenity, StandaloneKioskValues))
                return Match(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.StandaloneKioskOrShelter,
                    FeatureRepresentationKind.DedicatedMesh, $"Standalone kiosk/amenity ({t.Amenity})");

            return false;
        }

        private static bool TryClassifyNatureAndRemaining(in ExtractedTags t, ClassifiedFeature result)
        {
            if (Matches(t.Natural, NaturalWaterValues) || t.Map.ContainsKey("water"))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterSurfaceHandledByWaterMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, "Water polygon handled by WaterMeshBuilder");

            if (!string.IsNullOrEmpty(t.Waterway))
            {
                if (Matches(t.Waterway, WaterwayStructureValues))
                    return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayEmbankmentOrDam,
                        FeatureRepresentationKind.DedicatedMesh, $"Waterway structure ({t.Waterway})");
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayChannel,
                    FeatureRepresentationKind.DedicatedMesh, $"Waterway channel ({t.Waterway})");
            }

            if (Matches(t.ManMade, EmbankmentManMadeValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayEmbankmentOrDam,
                    FeatureRepresentationKind.DedicatedMesh, $"Embankment/dyke ({t.ManMade})");

            if (EqualsCI(t.Natural, "tree"))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeSingle,
                    FeatureRepresentationKind.DedicatedMesh, "Single tree");

            if (EqualsCI(t.Natural, "tree_row"))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeRow,
                    FeatureRepresentationKind.DedicatedMesh, "Tree row polyline");

            if (Matches(t.Natural, NaturalShrubValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.ShrubCluster,
                    FeatureRepresentationKind.DedicatedMesh, $"Shrub cluster ({t.Natural})");

            if (Matches(t.Natural, NaturalWoodValues) || Matches(t.Landuse, LanduseWoodValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WoodlandCanopyArea,
                    FeatureRepresentationKind.DedicatedMesh, "Woodland/orchard canopy area");

            if (Matches(t.Natural, NaturalWetlandOrSurfaceValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WetlandOrSandOrMudArea,
                    FeatureRepresentationKind.DedicatedMesh, $"Natural surface ({t.Natural})");

            if (Matches(t.Natural, NaturalRockOrTerrainValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.RockOrPeakOrSaddle,
                    FeatureRepresentationKind.DedicatedMesh, $"Terrain/rock feature ({t.Natural})");

            if (Matches(t.ManMade, WaterWellValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterWellOrTap,
                    FeatureRepresentationKind.DedicatedMesh, $"Water well/tap ({t.ManMade})");

            if (t.Map.ContainsKey("golf") || Matches(t.Leisure, LeisureGolfValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.GolfFeature,
                    FeatureRepresentationKind.DedicatedMesh, "Golf course feature");

            if (Matches(t.Landuse, CemeteryValues) || EqualsCI(t.Amenity, "grave_yard"))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.CemeteryGround,
                    FeatureRepresentationKind.DedicatedMesh, "Cemetery ground");

            if (Matches(t.Landuse, ConstructionLanduseValues) || t.Map.ContainsKey("construction"))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.ConstructionSite,
                    FeatureRepresentationKind.DedicatedMesh, "Construction/brownfield site");

            if (Matches(t.Landuse, GrassLanduseValues) || Matches(t.Leisure, GrassLeisureValues) ||
                Matches(t.Natural, GrassNaturalValues))
                return Match(result, FeatureBatch.H2dNatureRemaining, FeatureModelKind.GrassOrFarmlandArea,
                    FeatureRepresentationKind.DedicatedMesh, "Grass/park/farmland area");

            return false;
        }

        private static ClassifiedFeature ClassifyFallback(
            LosslessOsmFeatureRecord record,
            in ExtractedTags t,
            ClassifiedFeature result)
        {
            for (int i = 0; i < PoiTagKeys.Length; i++)
            {
                if (t.Map.ContainsKey(PoiTagKeys[i]))
                {
                    FeatureRepresentationKind rep = record.ParentOsmId != 0
                        ? FeatureRepresentationKind.AttachedToParent
                        : FeatureRepresentationKind.DedicatedMesh;
                    return Set(result, FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AttachedPoiSign,
                        rep, record.ParentOsmId != 0
                            ? $"POI signboard attached to parent {record.ParentKind}:{record.ParentOsmId}"
                            : "Standalone POI signboard");
                }
            }

            if (!string.IsNullOrEmpty(t.Highway))
            {
                return Set(result, FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadWayHandledByRoadMesh,
                    FeatureRepresentationKind.ReusedExistingMesh, $"Highway ({t.Highway}) handled by RoadRibbonBuilder");
            }

            if (IsTruthy(Get(t.Map, "noexit")))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.NoExitTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Technical topology marker (noexit=yes)");
            }

            if (t.Map.ContainsKey("route") || !string.IsNullOrEmpty(t.PublicTransport))
            {
                return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.RouteRelationTechnical,
                    FeatureRepresentationKind.TechnicalToggleLayer, "Public transport/route technical metadata");
            }

            return Set(result, FeatureBatch.TechnicalLayer, FeatureModelKind.UnknownTechnical,
                FeatureRepresentationKind.TechnicalToggleLayer, $"Unrecognized tags: {result.RawTagKeys}");
        }

        private static bool Match(
            ClassifiedFeature f,
            FeatureBatch batch,
            FeatureModelKind kind,
            FeatureRepresentationKind rep,
            string reason)
        {
            Set(f, batch, kind, rep, reason);
            return true;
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

        private static HashSet<string> CreateSet(params string[] values)
        {
            return new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        }

        private static bool Matches(string value, HashSet<string> set)
        {
            return !string.IsNullOrEmpty(value) && set.Contains(value);
        }

        private static bool EqualsCI(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
