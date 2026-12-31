using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>Road-only entry point for callers without a full map. Reuse a BuildingClearanceMap for batches.</summary>
    public static class BuildingRoadClearanceClipper
    {
        public const float DefaultClearanceMarginMeters = 0.25f;
        public const float MinRetainedAreaSqMeters = 6f;
        public const float ElevatedClearanceMinHeight = 2.5f;

        /// <summary>
        /// Elevated viaduct/metro stations (e.g. OSM <c>layer=3</c> <c>building=transportation</c> on the
        /// Nguyen Trai / Tran Phu median) have no rendered railway viaduct in this scene and no serialized
        /// <c>min_height</c> in the offline chunk store; extruding them from ground level creates solid blocks
        /// in the middle of arterial medians.
        /// </summary>
        public static bool IsUnsupportedElevatedStructure(CanonicalBuilding building)
        {
            if (building == null || building.Layer <= 0 || building.MinHeight >= ElevatedClearanceMinHeight) return false;
            string t = building.BuildingType;
            if (string.IsNullOrEmpty(t)) return false;
            return t.Equals("transportation", System.StringComparison.OrdinalIgnoreCase)
                || t.Equals("train_station", System.StringComparison.OrdinalIgnoreCase)
                || t.Equals("station", System.StringComparison.OrdinalIgnoreCase)
                || t.Equals("bridge", System.StringComparison.OrdinalIgnoreCase)
                || t.Equals("viaduct", System.StringComparison.OrdinalIgnoreCase)
                || t.Equals("roof", System.StringComparison.OrdinalIgnoreCase);
        }

        public static Vector3[] ClipAgainstRoads(
            CanonicalBuilding building,
            Vector3[] cleanPts,
            IReadOnlyList<CanonicalRoadSegment> roadSegments,
            out bool wasClipped,
            float clearanceMargin = -1f)
        {
            wasClipped = false;
            if (building == null || cleanPts == null || cleanPts.Length < 3 || roadSegments == null || roadSegments.Count == 0)
                return cleanPts;

            var map = new BuildingClearanceMap(roadSegments, clearanceMargin);
            return map.Clip(building, cleanPts, out wasClipped);
        }

        public static float GetPreferredSidewalkMargin(CanonicalRoadSegment seg)
        {
            float walk = seg == null ? 0f : SidewalkMetrics.GetSidewalkWidth(seg);
            return walk > 0f ? SidewalkMetrics.KerbWidth + walk : DefaultClearanceMarginMeters;
        }
    }
}
