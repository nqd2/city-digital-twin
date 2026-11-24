using System;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Normalized functional road classification derived from the OSM "highway" key.
    /// </summary>
    public enum RoadClass : byte
    {
        Motorway = 0,
        MotorwayLink = 1,
        Trunk = 2,
        TrunkLink = 3,
        Primary = 4,
        PrimaryLink = 5,
        Secondary = 6,
        SecondaryLink = 7,
        Tertiary = 8,
        TertiaryLink = 9,
        Unclassified = 10,
        Residential = 11,
        LivingStreet = 12,
        Service = 13,
        Pedestrian = 14,
        Track = 15,
        Footway = 16,
        Cycleway = 17,
        Other = 255
    }

    /// <summary>
    /// Helper utilities for RoadClass parsing and default attribute fallback lookup.
    /// </summary>
    public static class RoadClassExtensions
    {
        public static RoadClass ParseHighwayTag(string highwayValue)
        {
            if (string.IsNullOrEmpty(highwayValue)) return RoadClass.Other;

            switch (highwayValue.Trim().ToLowerInvariant())
            {
                case "motorway": return RoadClass.Motorway;
                case "motorway_link": return RoadClass.MotorwayLink;
                case "trunk": return RoadClass.Trunk;
                case "trunk_link": return RoadClass.TrunkLink;
                case "primary": return RoadClass.Primary;
                case "primary_link": return RoadClass.PrimaryLink;
                case "secondary": return RoadClass.Secondary;
                case "secondary_link": return RoadClass.SecondaryLink;
                case "tertiary": return RoadClass.Tertiary;
                case "tertiary_link": return RoadClass.TertiaryLink;
                case "unclassified": return RoadClass.Unclassified;
                case "residential": return RoadClass.Residential;
                case "living_street": return RoadClass.LivingStreet;
                case "service": return RoadClass.Service;
                case "pedestrian": return RoadClass.Pedestrian;
                case "track": return RoadClass.Track;
                case "footway":
                case "path":
                case "steps":
                case "bridleway":
                    return RoadClass.Footway;
                case "cycleway":
                    return RoadClass.Cycleway;
                default: return RoadClass.Other;
            }
        }

        public static float GetDefaultLaneWidth(this RoadClass roadClass)
        {
            switch (roadClass)
            {
                case RoadClass.Motorway:
                case RoadClass.MotorwayLink:
                    return 3.75f;
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                    return 3.50f;
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return 3.25f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Unclassified:
                    return 3.00f;
                case RoadClass.Residential:
                    return 2.75f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                case RoadClass.Track:
                    return 2.50f;
                case RoadClass.Footway:
                    return 1.80f;
                case RoadClass.Cycleway:
                    return 2.00f;
                default:
                    return 3.00f;
            }
        }

        public static float GetDefaultSpeedLimitMps(this RoadClass roadClass)
        {
            // Speeds in meters per second (km/h / 3.6)
            switch (roadClass)
            {
                case RoadClass.Motorway:
                    return 120.0f / 3.6f; // ~33.33 m/s
                case RoadClass.MotorwayLink:
                    return 60.0f / 3.6f;  // ~16.67 m/s
                case RoadClass.Trunk:
                    return 100.0f / 3.6f; // ~27.78 m/s
                case RoadClass.TrunkLink:
                    return 50.0f / 3.6f;  // ~13.89 m/s
                case RoadClass.Primary:
                    return 80.0f / 3.6f;  // ~22.22 m/s
                case RoadClass.PrimaryLink:
                    return 40.0f / 3.6f;  // ~11.11 m/s
                case RoadClass.Secondary:
                    return 60.0f / 3.6f;  // ~16.67 m/s
                case RoadClass.SecondaryLink:
                    return 40.0f / 3.6f;  // ~11.11 m/s
                case RoadClass.Tertiary:
                    return 50.0f / 3.6f;  // ~13.89 m/s
                case RoadClass.TertiaryLink:
                    return 30.0f / 3.6f;  // ~8.33 m/s
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 30.0f / 3.6f;  // ~8.33 m/s
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return 15.0f / 3.6f;  // ~4.17 m/s
                default:
                    return 30.0f / 3.6f;
            }
        }

        public static int GetDefaultTotalLanes(this RoadClass roadClass)
        {
            switch (roadClass)
            {
                case RoadClass.Motorway:
                    return 2;
                case RoadClass.MotorwayLink:
                    return 1;
                case RoadClass.Trunk:
                case RoadClass.Primary:
                case RoadClass.Secondary:
                case RoadClass.Tertiary:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 2; // 1 fwd + 1 bwd
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                case RoadClass.Track:
                case RoadClass.Pedestrian:
                case RoadClass.Footway:
                case RoadClass.Cycleway:
                    return 1;
                default:
                    return 2;
            }
        }

        public static bool IsDriveable(this RoadClass roadClass)
        {
            return roadClass != RoadClass.Pedestrian
                && roadClass != RoadClass.Track
                && roadClass != RoadClass.Footway
                && roadClass != RoadClass.Cycleway
                && roadClass != RoadClass.Other;
        }
    }
}
