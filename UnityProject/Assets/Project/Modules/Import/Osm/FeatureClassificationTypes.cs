using System;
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
}
