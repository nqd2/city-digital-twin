using Project.RoadNetwork;
using UnityEngine;

namespace Project.WorldStreaming.Spatial
{
    /// <summary>
    /// Deterministic single-owner spatial assignment rules using half-open [Min, Max) chunk bounds.
    /// Guarantees every canonical feature belongs to exactly one <see cref="ChunkCoord"/> across seams.
    /// </summary>
    public static class ChunkFeatureOwnerRule
    {
        public static Vector3 GetAnchorPoint(CanonicalRoadSegment segment)
        {
            if (segment?.Polyline == null || segment.Polyline.Length == 0)
            {
                return Vector3.zero;
            }

            if (segment.Polyline.Length == 1)
            {
                return segment.Polyline[0];
            }

            // Deterministic polyline midpoint (exact arc-length midpoint if positive length, else endpoints average).
            float totalLen = 0f;
            for (int i = 1; i < segment.Polyline.Length; i++)
            {
                totalLen += Vector3.Distance(segment.Polyline[i - 1], segment.Polyline[i]);
            }

            if (totalLen <= 1e-4f)
            {
                return (segment.Polyline[0] + segment.Polyline[segment.Polyline.Length - 1]) * 0.5f;
            }

            float halfLen = totalLen * 0.5f;
            float accum = 0f;
            for (int i = 1; i < segment.Polyline.Length; i++)
            {
                float segLen = Vector3.Distance(segment.Polyline[i - 1], segment.Polyline[i]);
                if (accum + segLen >= halfLen && segLen > 1e-6f)
                {
                    float t = (halfLen - accum) / segLen;
                    return Vector3.Lerp(segment.Polyline[i - 1], segment.Polyline[i], t);
                }
                accum += segLen;
            }

            return segment.Polyline[segment.Polyline.Length / 2];
        }

        public static Vector3 GetAnchorPoint(CanonicalJunction junction)
        {
            return junction != null ? junction.Position : Vector3.zero;
        }

        public static Vector3 GetAnchorPoint(CanonicalBuilding building)
        {
            return building != null ? building.Center : Vector3.zero;
        }

        public static Vector3 GetAnchorPoint(CanonicalWaterBody water)
        {
            if (water == null) return Vector3.zero;
            Vector3[] pts = water.IsArea ? water.OuterPolygonLocal : water.CenterlineLocal;
            return ComputeCentroid(pts);
        }

        public static Vector3 GetAnchorPoint(CanonicalLandArea land)
        {
            return land != null ? ComputeCentroid(land.OuterPolygonLocal) : Vector3.zero;
        }

        public static Vector3 GetAnchorPoint(CanonicalTree tree)
        {
            return tree != null ? tree.Position : Vector3.zero;
        }

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalRoadSegment segment) =>
            grid.WorldToChunk(GetAnchorPoint(segment));

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalJunction junction) =>
            grid.WorldToChunk(GetAnchorPoint(junction));

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalBuilding building) =>
            grid.WorldToChunk(GetAnchorPoint(building));

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalWaterBody water) =>
            grid.WorldToChunk(GetAnchorPoint(water));

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalLandArea land) =>
            grid.WorldToChunk(GetAnchorPoint(land));

        public static ChunkCoord GetOwnerChunk(WorldChunkGrid grid, CanonicalTree tree) =>
            grid.WorldToChunk(GetAnchorPoint(tree));

        private static Vector3 ComputeCentroid(Vector3[] points)
        {
            if (points == null || points.Length == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < points.Length; i++)
            {
                sum += points[i];
            }
            return sum / points.Length;
        }
    }
}
