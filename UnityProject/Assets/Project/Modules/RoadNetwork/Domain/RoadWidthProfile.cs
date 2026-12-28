using System;
using UnityEngine;

namespace Project.RoadNetwork
{
    /// <summary>
    /// Selects how inferred road lane counts and carriageway widths are resolved when OSM lacks explicit width/lanes tags.
    /// </summary>
    public enum RoadWidthCalibrationMode : byte
    {
        /// <summary>Original strict OSM defaults (preserves legacy unit test baselines).</summary>
        StrictOsm = 0,

        /// <summary>
        /// Calibrated urban street profile (Vietnam / Hanoi realistic):
        /// preserves explicit width= tags and explicit multi-lane counts while widening untagged
        /// Primary/Secondary/Tertiary/Residential/Service streets to match real-world urban proportions.
        /// </summary>
        VietnamUrbanRealistic = 1
    }

    public static class RoadWidthProfile
    {
        public const string ProfileIdStrict = "Default";
        public const string ProfileIdVietnamRealistic = "VN_Realistic";
        internal const float SharedAlleyWidthMeters = 2.8f;
        private const float MotorbikeAlleyWidthMeters = 2.0f;

        public static RoadWidthCalibrationMode ResolveMode(string profileId)
        {
            if (string.IsNullOrEmpty(profileId)) return RoadWidthCalibrationMode.StrictOsm;
            if (profileId.Equals(ProfileIdVietnamRealistic, StringComparison.OrdinalIgnoreCase) ||
                profileId.Equals("VietnamUrbanRealistic", StringComparison.OrdinalIgnoreCase))
            {
                return RoadWidthCalibrationMode.VietnamUrbanRealistic;
            }
            return RoadWidthCalibrationMode.StrictOsm;
        }

        public static int GetDefaultTotalLanes(RoadClass roadClass, OnewayType oneway, RoadWidthCalibrationMode mode)
        {
            if (mode == RoadWidthCalibrationMode.StrictOsm)
            {
                return roadClass.GetDefaultTotalLanes();
            }

            bool isOneWay = oneway != OnewayType.TwoWay;
            switch (roadClass)
            {
                case RoadClass.Motorway:
                    return isOneWay ? 3 : 6;
                case RoadClass.MotorwayLink:
                    return 2;
                case RoadClass.Trunk:
                case RoadClass.Primary:
                    return isOneWay ? 3 : 4;
                case RoadClass.TrunkLink:
                case RoadClass.PrimaryLink:
                    return isOneWay ? 2 : 2;
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return isOneWay ? 2 : 2;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                    return isOneWay ? 2 : 2;
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return isOneWay ? 1 : 2;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return isOneWay ? 1 : 2;
                default:
                    return roadClass.GetDefaultTotalLanes();
            }
        }

        /// <summary>
        /// Resolves inferred carriageway total width in meters when OSM has no explicit width= tag.
        /// Explicit width= tags are always honored verbatim by the caller before invoking this fallback.
        /// </summary>
        public static float ResolveInferredWidth(
            RoadClass roadClass,
            OnewayType oneway,
            int totalLanes,
            bool hasExplicitLanes,
            RoadWidthCalibrationMode mode,
            float widthScaleMultiplier = 1.0f,
            ServiceAlleyKind alleyKind = ServiceAlleyKind.None)
        {
            float clampedScale = Mathf.Clamp(widthScaleMultiplier, 0.7f, 1.8f);

            if (mode == RoadWidthCalibrationMode.StrictOsm)
            {
                return totalLanes * roadClass.GetDefaultLaneWidth() * clampedScale;
            }

            bool isTwoWay = oneway == OnewayType.TwoWay;
            float baseLaneW = roadClass.GetDefaultLaneWidth();
            float rawFromLanes = totalLanes * baseLaneW;

            float minFloor;
            switch (roadClass)
            {
                case RoadClass.Motorway:
                    minFloor = isTwoWay ? 18.0f : 11.25f;
                    break;
                case RoadClass.Trunk:
                case RoadClass.Primary:
                    minFloor = isTwoWay ? 14.0f : 9.5f;
                    break;
                case RoadClass.TrunkLink:
                case RoadClass.PrimaryLink:
                    minFloor = isTwoWay ? 9.0f : 6.0f;
                    break;
                case RoadClass.Secondary:
                    minFloor = isTwoWay ? 11.0f : 7.5f;
                    break;
                case RoadClass.SecondaryLink:
                    minFloor = isTwoWay ? 8.0f : 5.5f;
                    break;
                case RoadClass.Tertiary:
                    minFloor = isTwoWay ? 9.5f : 6.5f;
                    break;
                case RoadClass.TertiaryLink:
                    minFloor = isTwoWay ? 7.5f : 5.0f;
                    break;
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    minFloor = isTwoWay ? 8.0f : 5.2f;
                    break;
                // Estimates for the entire shared surface, not a width per travel direction.
                case RoadClass.Service when alleyKind == ServiceAlleyKind.MotorbikeOnly:
                    return MotorbikeAlleyWidthMeters * clampedScale;
                case RoadClass.Service when alleyKind == ServiceAlleyKind.Shared:
                    return SharedAlleyWidthMeters * clampedScale;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    // Ordinary service roads and living streets keep the urban defaults.
                    if (!hasExplicitLanes)
                    {
                        float alleyW = isTwoWay ? 4.6f : 4.0f;
                        return alleyW * clampedScale;
                    }
                    minFloor = isTwoWay ? 4.6f : 3.8f;
                    break;
                case RoadClass.Pedestrian:
                    minFloor = 4.5f;
                    break;
                case RoadClass.Footway:
                    return 2.0f * clampedScale;
                case RoadClass.Cycleway:
                    return 2.2f * clampedScale;
                default:
                    minFloor = rawFromLanes;
                    break;
            }

            // When lanes= is explicitly specified (e.g., Nguyen Trai primary lanes=5 -> 17.5m,
            // Nguyen Tuan tertiary lanes=4 -> 12.0m), honor lane-derived width unless below urban floor.
            float resolved = hasExplicitLanes
                ? Mathf.Max(rawFromLanes, isTwoWay ? minFloor * 0.85f : minFloor * 0.75f)
                : Mathf.Max(rawFromLanes, minFloor);

            return resolved * clampedScale;
        }
    }
}
