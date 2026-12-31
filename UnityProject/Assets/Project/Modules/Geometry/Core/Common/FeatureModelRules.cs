using System;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    public enum FeatureVisualCategory : byte
    {
        CivilConcrete = 0,
        SteelMetal = 1,
        TimberWood = 2,
        TransitAccent = 3,
        SignalRed = 4,
        SignalAmber = 5,
        SignalGreen = 6,
        GlassCanopy = 7,
        AsphaltPaving = 8,
        UtilityConcrete = 9,
        PowerLineCable = 10,
        BuildingPartWall = 11,
        PoiSignboard = 12,
        SportsSurface = 13,
        WaterSurface = 14,
        FoliageCanopy = 15,
        NaturalGround = 16
    }

    public enum FeatureRepresentationType : byte
    {
        DedicatedMesh = 0,
        ReusedExistingMesh = 1,
        AttachedToParent = 2,
        TechnicalToggleLayer = 3,
        SkippedNonFeature = 4
    }

    public enum FeatureModelType : ushort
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

        // Technical Layer
        AdministrativeBoundaryTechnical = 400,
        RouteRelationTechnical = 401,
        RestrictionRelationTechnical = 402,
        NoExitTechnical = 403,
        UnknownTechnical = 499
    }

    /// <summary>
    /// Regional-agnostic, pure C# request descriptor consumed by <see cref="FeatureMeshBuilder"/>.
    /// Keeps Project.Geometry.Core decoupled from Project.Map and Project.Import.Osm.
    /// </summary>
    public sealed class FeatureRenderRequest
    {
        public string OsmKindName = string.Empty;
        public ulong OsmId;
        public ushort PartIndex;
        public FeatureModelType ModelType;
        public FeatureRepresentationType Representation;
        public string Reason = string.Empty;

        public float ExplicitHeightMeters;
        public bool HeightIsExplicit;
        public float ExplicitWidthMeters;
        public bool WidthIsExplicit;
        public float ExplicitLevels;
        public bool LevelsAreExplicit;
        public float ElevationMeters;
        public bool HasShelter;
        public float OrientationDegrees;
        public bool HasOrientation;
        public bool IsLinearOrArea;
        public sbyte Layer;
        public string ColorHexOrKey = string.Empty;
        public Vector3[][] Rings = Array.Empty<Vector3[]>();
        public byte[] RingRoles = Array.Empty<byte>();
    }

    /// <summary>
    /// Per-feature build traceability record proving zero silent drops and distinguishing
    /// explicit OSM dimensions from deterministic defaults.
    /// </summary>
    public sealed class FeatureTraceEntry
    {
        public string OsmKind = string.Empty;
        public ulong OsmId;
        public ushort PartIndex;
        public string ModelKindName = string.Empty;
        public FeatureVisualCategory Category;
        public FeatureRepresentationType RepresentationKind;
        public string Reason = string.Empty;
        public int TriangleCount;
        public int VertexCount;
        public bool UsedExplicitHeight;
        public bool UsedExplicitWidth;
        public bool SkippedForLod;
    }

    public readonly struct ResolvedFeatureDimensions
    {
        public readonly float Height;
        public readonly float Width;
        public readonly float Depth;
        public readonly float Radius;
        public readonly bool UsedExplicitHeight;
        public readonly bool UsedExplicitWidth;
        public readonly float DeterministicVariation;

        public ResolvedFeatureDimensions(
            float height,
            float width,
            float depth,
            float radius,
            bool usedExplicitHeight,
            bool usedExplicitWidth,
            float deterministicVariation)
        {
            Height = height;
            Width = width;
            Depth = depth;
            Radius = radius;
            UsedExplicitHeight = usedExplicitHeight;
            UsedExplicitWidth = usedExplicitWidth;
            DeterministicVariation = deterministicVariation;
        }
    }

    /// <summary>
    /// Deterministic dimension resolver honoring explicit OSM units first and deterministic
    /// OsmId-hashed variation second (never consuming traffic simulation RNG).
    /// </summary>
    public static class FeatureModelRules
    {
        public const float DefaultMetersPerLevel = 3.2f;
        public const float LayerElevationStep = 5.0f;

        /// <summary>
        /// SplitMix64 hash of OsmId normalized into [0, 1]. Guaranteed identical across runs and threads.
        /// </summary>
        public static float DeterministicUnit(ulong osmId, uint salt = 0u)
        {
            ulong z = osmId ^ ((ulong)salt * 0x9E3779B97F4A7C15UL) + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z = z ^ (z >> 31);
            return (z & 0xFFFFFFUL) / (float)0xFFFFFFUL;
        }

        public static bool IsLargeEnoughForLod1(FeatureModelType type)
        {
            switch (type)
            {
                case FeatureModelType.BridgeDeckRailing:
                case FeatureModelType.TunnelPortal:
                case FeatureModelType.RailwayTrack:
                case FeatureModelType.SubwayTrack:
                case FeatureModelType.RailwayStation:
                case FeatureModelType.PlatformEdgeOrSurface:
                case FeatureModelType.AirportRunwayTaxiway:
                case FeatureModelType.HelipadOrApron:
                case FeatureModelType.PierOrQuay:
                case FeatureModelType.PowerTower:
                case FeatureModelType.PowerLine:
                case FeatureModelType.PowerCableOrMinor:
                case FeatureModelType.PowerPortal:
                case FeatureModelType.PowerSubstation:
                case FeatureModelType.StorageTankOrChimney:
                case FeatureModelType.UtilityMastOrAntenna:
                case FeatureModelType.RetainingWall:
                case FeatureModelType.BuildingPartVolume:
                case FeatureModelType.GrandstandOrStadium:
                case FeatureModelType.CeremonialGateOrArch:
                case FeatureModelType.SolarOrWorksFacility:
                case FeatureModelType.WaterwayChannel:
                case FeatureModelType.WaterwayEmbankmentOrDam:
                case FeatureModelType.TreeSingle:
                case FeatureModelType.TreeRow:
                case FeatureModelType.WoodlandCanopyArea:
                case FeatureModelType.GrassOrFarmlandArea:
                case FeatureModelType.WetlandOrSandOrMudArea:
                case FeatureModelType.CemeteryGround:
                case FeatureModelType.ConstructionSite:
                    return true;
                default:
                    return false;
            }
        }

        public static FeatureVisualCategory PrimaryCategory(FeatureModelType type)
        {
            switch (type)
            {
                case FeatureModelType.BridgeDeckRailing:
                case FeatureModelType.TunnelPortal:
                case FeatureModelType.PlatformEdgeOrSurface:
                case FeatureModelType.LevelCrossing:
                case FeatureModelType.HighwayTurningCircle:
                case FeatureModelType.BarrierKerb:
                case FeatureModelType.RetainingWall:
                case FeatureModelType.WaterwayEmbankmentOrDam:
                    return FeatureVisualCategory.CivilConcrete;

                case FeatureModelType.RailwayTrack:
                case FeatureModelType.SubwayTrack:
                case FeatureModelType.PowerTower:
                case FeatureModelType.PowerPortal:
                case FeatureModelType.StreetLamp:
                case FeatureModelType.TrafficSign:
                case FeatureModelType.SurveillanceCamera:
                case FeatureModelType.UtilityMastOrAntenna:
                case FeatureModelType.BarrierGate:
                case FeatureModelType.BarrierBollard:
                case FeatureModelType.BarrierJerseyOrGuardRail:
                case FeatureModelType.Flagpole:
                case FeatureModelType.EntranceMarker:
                case FeatureModelType.TrafficMirror:
                    return FeatureVisualCategory.SteelMetal;

                case FeatureModelType.PierOrQuay:
                case FeatureModelType.Bench:
                case FeatureModelType.BarrierFence:
                case FeatureModelType.WasteBasket:
                    return FeatureVisualCategory.TimberWood;

                case FeatureModelType.BusStopPole:
                case FeatureModelType.BusShelter:
                case FeatureModelType.TollBoothOrGantry:
                case FeatureModelType.CrosswalkStripe:
                case FeatureModelType.RumbleStrip:
                case FeatureModelType.SpeedBump:
                case FeatureModelType.StreetCabinet:
                case FeatureModelType.TrafficSignal:
                case FeatureModelType.PowerSubstation:
                case FeatureModelType.PowerTransformer:
                    return FeatureVisualCategory.TransitAccent;

                case FeatureModelType.FireHydrant:
                case FeatureModelType.BarrierLiftGate:
                    return FeatureVisualCategory.SignalRed;

                case FeatureModelType.SpeedCamera:
                case FeatureModelType.ConstructionSite:
                    return FeatureVisualCategory.SignalAmber;

                case FeatureModelType.ChargingPoint:
                    return FeatureVisualCategory.SignalGreen;

                case FeatureModelType.RailwayStation:
                case FeatureModelType.StandaloneKioskOrShelter:
                case FeatureModelType.SolarOrWorksFacility:
                    return FeatureVisualCategory.GlassCanopy;

                case FeatureModelType.AirportRunwayTaxiway:
                case FeatureModelType.HelipadOrApron:
                case FeatureModelType.RoadMarkingArea:
                case FeatureModelType.ParkingSurface:
                    return FeatureVisualCategory.AsphaltPaving;

                case FeatureModelType.PowerPole:
                case FeatureModelType.StorageTankOrChimney:
                case FeatureModelType.WaterWellOrTap:
                    return FeatureVisualCategory.UtilityConcrete;

                case FeatureModelType.PowerLine:
                case FeatureModelType.PowerCableOrMinor:
                    return FeatureVisualCategory.PowerLineCable;

                case FeatureModelType.BuildingPartVolume:
                case FeatureModelType.BarrierWall:
                case FeatureModelType.GrandstandOrStadium:
                case FeatureModelType.CeremonialGateOrArch:
                case FeatureModelType.HistoricMonument:
                    return FeatureVisualCategory.BuildingPartWall;

                case FeatureModelType.AttachedPoiSign:
                case FeatureModelType.AdvertisingBoard:
                    return FeatureVisualCategory.PoiSignboard;

                case FeatureModelType.SportsPitchSurface:
                case FeatureModelType.PlaygroundZone:
                case FeatureModelType.GolfFeature:
                    return FeatureVisualCategory.SportsSurface;

                case FeatureModelType.WaterwayChannel:
                case FeatureModelType.SwimmingPool:
                    return FeatureVisualCategory.WaterSurface;

                case FeatureModelType.TreeSingle:
                case FeatureModelType.TreeRow:
                case FeatureModelType.ShrubCluster:
                case FeatureModelType.WoodlandCanopyArea:
                case FeatureModelType.BarrierHedge:
                    return FeatureVisualCategory.FoliageCanopy;

                case FeatureModelType.GrassOrFarmlandArea:
                case FeatureModelType.WetlandOrSandOrMudArea:
                case FeatureModelType.RockOrPeakOrSaddle:
                case FeatureModelType.CemeteryGround:
                    return FeatureVisualCategory.NaturalGround;

                default:
                    return FeatureVisualCategory.CivilConcrete;
            }
        }

        public static ResolvedFeatureDimensions ResolveDimensions(in FeatureRenderRequest req)
        {
            float v = DeterministicUnit(req.OsmId, 17u);
            float varScale = 0.88f + v * 0.24f;

            float defH = 2.0f;
            float defW = 1.5f;
            float defD = 1.5f;
            float defR = 0.5f;

            switch (req.ModelType)
            {
                case FeatureModelType.BridgeDeckRailing: defH = 1.2f; defW = 8.0f; defD = 1.0f; break;
                case FeatureModelType.TunnelPortal: defH = 6.2f; defW = 10.0f; defD = 3.0f; break;
                case FeatureModelType.RailwayTrack: defH = 0.25f; defW = 1.435f; defD = 1.0f; break;
                case FeatureModelType.SubwayTrack: defH = 0.25f; defW = 1.435f; defD = 1.0f; break;
                case FeatureModelType.RailwayStation: defH = 6.5f; defW = 10.0f; defD = 24.0f; break;
                case FeatureModelType.PlatformEdgeOrSurface: defH = 1.0f; defW = 3.5f; defD = 12.0f; break;
                case FeatureModelType.LevelCrossing: defH = 0.12f; defW = 4.2f; defD = 4.2f; break;
                case FeatureModelType.BusStopPole: defH = 2.8f; defW = 0.55f; defD = 0.18f; defR = 0.06f; break;
                case FeatureModelType.BusShelter: defH = 2.7f; defW = 3.8f; defD = 1.7f; defR = 0.06f; break;
                case FeatureModelType.AirportRunwayTaxiway: defH = 0.10f; defW = 30.0f; defD = 30.0f; break;
                case FeatureModelType.RoadMarkingArea: defH = 0.06f; defW = 6.0f; defD = 6.0f; break;
                case FeatureModelType.CrosswalkStripe: defH = 0.05f; defW = 3.2f; defD = 6.0f; break;
                case FeatureModelType.RumbleStrip: defH = 0.05f; defW = 3.5f; defD = 1.2f; break;
                case FeatureModelType.SpeedBump: defH = 0.12f; defW = 3.5f; defD = 0.7f; break;
                case FeatureModelType.TollBoothOrGantry: defH = 6.4f; defW = 10.0f; defD = 2.8f; break;
                case FeatureModelType.HighwayTurningCircle: defH = 0.08f; defW = 12.0f; defD = 12.0f; defR = 6.0f; break;
                case FeatureModelType.PierOrQuay: defH = 1.3f; defW = 3.8f; defD = 8.0f; break;

                case FeatureModelType.PowerPole: defH = 10.0f * varScale; defW = 2.0f; defD = 0.4f; defR = 0.22f; break;
                case FeatureModelType.PowerTower: defH = 26.0f * varScale; defW = 6.5f; defD = 6.5f; defR = 2.6f; break;
                case FeatureModelType.PowerLine: defH = 18.0f; defW = 0.12f; defD = 0.12f; defR = 0.08f; break;
                case FeatureModelType.PowerCableOrMinor: defH = 9.0f; defW = 0.08f; defD = 0.08f; defR = 0.05f; break;
                case FeatureModelType.PowerPortal: defH = 12.0f; defW = 8.0f; defD = 0.6f; defR = 0.25f; break;
                case FeatureModelType.PowerSubstation: defH = 4.8f; defW = 8.0f; defD = 8.0f; break;
                case FeatureModelType.PowerTransformer: defH = 2.6f; defW = 1.8f; defD = 1.4f; break;
                case FeatureModelType.StreetLamp: defH = 7.2f; defW = 1.4f; defD = 0.2f; defR = 0.10f; break;
                case FeatureModelType.StreetCabinet: defH = 1.55f; defW = 0.95f; defD = 0.55f; break;
                case FeatureModelType.TrafficSignal: defH = 5.6f; defW = 3.4f; defD = 0.45f; defR = 0.12f; break;
                case FeatureModelType.TrafficSign: defH = 2.8f; defW = 0.72f; defD = 0.08f; defR = 0.05f; break;
                case FeatureModelType.Bench: defH = 0.85f; defW = 1.9f; defD = 0.65f; break;
                case FeatureModelType.WasteBasket: defH = 0.95f; defW = 0.48f; defD = 0.48f; defR = 0.24f; break;
                case FeatureModelType.FireHydrant: defH = 0.88f; defW = 0.36f; defD = 0.36f; defR = 0.14f; break;
                case FeatureModelType.SurveillanceCamera: defH = 4.2f; defW = 0.4f; defD = 0.6f; defR = 0.06f; break;
                case FeatureModelType.UtilityMastOrAntenna: defH = 16.0f * varScale; defW = 1.2f; defD = 1.2f; defR = 0.35f; break;
                case FeatureModelType.StorageTankOrChimney: defH = 12.0f * varScale; defW = 5.5f; defD = 5.5f; defR = 2.75f; break;
                case FeatureModelType.BarrierFence: defH = 1.7f; defW = 0.14f; defD = 1.0f; break;
                case FeatureModelType.BarrierWall: defH = 2.2f; defW = 0.32f; defD = 1.0f; break;
                case FeatureModelType.BarrierGate: defH = 2.0f; defW = 3.4f; defD = 0.2f; break;
                case FeatureModelType.BarrierLiftGate: defH = 1.15f; defW = 4.2f; defD = 0.22f; break;
                case FeatureModelType.BarrierBollard: defH = 0.90f; defW = 0.22f; defD = 0.22f; defR = 0.11f; break;
                case FeatureModelType.BarrierKerb: defH = 0.18f; defW = 0.24f; defD = 1.0f; break;
                case FeatureModelType.BarrierHedge: defH = 1.4f; defW = 0.85f; defD = 1.0f; break;
                case FeatureModelType.BarrierJerseyOrGuardRail: defH = 0.95f; defW = 0.55f; defD = 1.0f; break;
                case FeatureModelType.RetainingWall: defH = 2.8f; defW = 0.75f; defD = 1.0f; break;
                case FeatureModelType.ChargingPoint: defH = 1.65f; defW = 0.55f; defD = 0.35f; break;
                case FeatureModelType.Flagpole: defH = 9.0f; defW = 1.4f; defD = 0.1f; defR = 0.08f; break;
                case FeatureModelType.EntranceMarker: defH = 2.4f; defW = 1.4f; defD = 0.28f; break;
                case FeatureModelType.TrafficMirror: defH = 2.4f; defW = 0.75f; defD = 0.12f; defR = 0.38f; break;
                case FeatureModelType.SpeedCamera: defH = 4.0f; defW = 0.42f; defD = 0.55f; defR = 0.08f; break;

                case FeatureModelType.BuildingPartVolume: defH = 9.6f; defW = 8.0f; defD = 8.0f; break;
                case FeatureModelType.AttachedPoiSign: defH = 0.85f; defW = 2.4f; defD = 0.16f; break;
                case FeatureModelType.StandaloneKioskOrShelter: defH = 3.0f; defW = 3.2f; defD = 2.6f; break;
                case FeatureModelType.SportsPitchSurface: defH = 0.08f; defW = 16.0f; defD = 24.0f; break;
                case FeatureModelType.PlaygroundZone: defH = 0.08f; defW = 10.0f; defD = 10.0f; break;
                case FeatureModelType.SwimmingPool: defH = 0.6f; defW = 10.0f; defD = 18.0f; break;
                case FeatureModelType.GrandstandOrStadium: defH = 7.5f; defW = 8.0f; defD = 18.0f; break;
                case FeatureModelType.CeremonialGateOrArch: defH = 7.8f; defW = 9.0f; defD = 1.8f; break;
                case FeatureModelType.HistoricMonument: defH = 4.6f; defW = 2.6f; defD = 2.6f; break;
                case FeatureModelType.AdvertisingBoard: defH = 4.5f; defW = 3.6f; defD = 0.25f; break;
                case FeatureModelType.SolarOrWorksFacility: defH = 3.2f; defW = 6.0f; defD = 4.0f; break;
                case FeatureModelType.ParkingSurface: defH = 0.06f; defW = 12.0f; defD = 18.0f; break;

                case FeatureModelType.WaterwayChannel: defH = 0.25f; defW = 4.5f; defD = 1.0f; break;
                case FeatureModelType.WaterwayEmbankmentOrDam: defH = 2.6f; defW = 3.2f; defD = 1.0f; break;
                case FeatureModelType.TreeSingle: defH = 7.5f * varScale; defW = 4.4f * varScale; defD = 4.4f * varScale; defR = 2.2f * varScale; break;
                case FeatureModelType.TreeRow: defH = 7.2f * varScale; defW = 4.0f * varScale; defD = 4.0f * varScale; defR = 2.0f * varScale; break;
                case FeatureModelType.ShrubCluster: defH = 1.3f * varScale; defW = 1.8f * varScale; defD = 1.8f * varScale; defR = 0.9f * varScale; break;
                case FeatureModelType.WoodlandCanopyArea: defH = 6.5f * varScale; defW = 8.0f; defD = 8.0f; defR = 2.6f; break;
                case FeatureModelType.GrassOrFarmlandArea: defH = 0.06f; defW = 8.0f; defD = 8.0f; break;
                case FeatureModelType.WetlandOrSandOrMudArea: defH = 0.06f; defW = 8.0f; defD = 8.0f; break;
                case FeatureModelType.RockOrPeakOrSaddle: defH = 1.9f * varScale; defW = 2.4f * varScale; defD = 2.2f * varScale; defR = 1.2f * varScale; break;
                case FeatureModelType.WaterWellOrTap: defH = 1.15f; defW = 1.4f; defD = 1.4f; defR = 0.7f; break;
                case FeatureModelType.GolfFeature: defH = 0.07f; defW = 10.0f; defD = 10.0f; break;
                case FeatureModelType.CemeteryGround: defH = 0.07f; defW = 10.0f; defD = 10.0f; break;
                case FeatureModelType.ConstructionSite: defH = 0.08f; defW = 10.0f; defD = 10.0f; break;
                case FeatureModelType.HelipadOrApron: defH = 0.12f; defW = 14.0f; defD = 14.0f; defR = 7.0f; break;
            }

            bool usedExplicitH = false;
            float height = defH;
            if (req.HeightIsExplicit && req.ExplicitHeightMeters > 0f && !float.IsNaN(req.ExplicitHeightMeters) && !float.IsInfinity(req.ExplicitHeightMeters))
            {
                height = req.ExplicitHeightMeters;
                usedExplicitH = true;
            }
            else if (req.LevelsAreExplicit && req.ExplicitLevels > 0f && !float.IsNaN(req.ExplicitLevels) && !float.IsInfinity(req.ExplicitLevels))
            {
                height = req.ExplicitLevels * DefaultMetersPerLevel;
                usedExplicitH = true;
            }

            bool usedExplicitW = false;
            float width = defW;
            if (req.WidthIsExplicit && req.ExplicitWidthMeters > 0f && !float.IsNaN(req.ExplicitWidthMeters) && !float.IsInfinity(req.ExplicitWidthMeters))
            {
                width = req.ExplicitWidthMeters;
                usedExplicitW = true;
            }

            float radius = usedExplicitW ? width * 0.5f : defR;
            return new ResolvedFeatureDimensions(height, width, defD, radius, usedExplicitH, usedExplicitW, v);
        }
    }
}
