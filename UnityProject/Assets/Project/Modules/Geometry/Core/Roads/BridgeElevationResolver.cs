using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Distinguishes flat street-level river/canal bridges (OSM <c>bridge=yes, layer=1</c> connected
    /// directly to <c>layer=0</c> streets without crossing over another vehicular road, such as
    /// Cau Trang over Song Nhue) from true grade-separated road overpasses/flyovers.
    /// </summary>
    public static class BridgeElevationResolver
    {
        private const float EndpointConnectTolSq = 2.25f; // 1.5 m XZ endpoint tolerance

        public static sbyte ResolveEffectiveLayer(CanonicalRoadSegment seg, RoadNetworkData context)
        {
            return ResolveEffectiveLayer(seg, context?.Segments);
        }

        public static sbyte ResolveEffectiveLayer(CanonicalRoadSegment seg, IReadOnlyList<CanonicalRoadSegment> allSegments)
        {
            if (seg == null) return 0;
            if (!seg.IsBridge || seg.Layer != 1) return seg.Layer;
            return IsGroundLevelWaterBridge(seg, allSegments) ? (sbyte)0 : seg.Layer;
        }

        public static float ResolveRoadElevation(
            CanonicalRoadSegment seg,
            IReadOnlyList<CanonicalRoadSegment> allSegments,
            float layerElevationStep = 5.0f)
        {
            return ResolveEffectiveLayer(seg, allSegments) * layerElevationStep;
        }

        /// <summary>
        /// Returns true when a <c>layer=1</c> bridge segment connects directly at either end to a
        /// <c>layer=0</c> vehicular road and does NOT cross over any <c>layer=0</c> vehicular road's interior.
        /// Such bridges in OSM represent flat street-level crossings over waterways (water sits at -0.18 m).
        /// </summary>
        public static bool IsGroundLevelWaterBridge(CanonicalRoadSegment seg, IReadOnlyList<CanonicalRoadSegment> allSegments)
        {
            if (seg == null || !seg.IsBridge || seg.Layer != 1 || seg.Polyline == null || seg.Polyline.Length < 2)
                return false;
            if (allSegments == null || allSegments.Count == 0)
                return false;

            Vector3 start = seg.Polyline[0];
            Vector3 end = seg.Polyline[seg.Polyline.Length - 1];

            // Compute XZ AABB of the bridge for fast rejection
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < seg.Polyline.Length; i++)
            {
                Vector3 p = seg.Polyline[i];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
            minX -= 2f; maxX += 2f; minZ -= 2f; maxZ += 2f;

            bool connectsToGroundRoad = false;
            for (int s = 0; s < allSegments.Count; s++)
            {
                var other = allSegments[s];
                if (other == null || other.SegmentId == seg.SegmentId || other.Layer != 0 || other.IsTunnel)
                    continue;
                if (!IsVehicular(other) || other.Polyline == null || other.Polyline.Length < 2)
                    continue;

                Vector3 oStart = other.Polyline[0];
                Vector3 oEnd = other.Polyline[other.Polyline.Length - 1];

                bool sharesEndpoint =
                    SqrDistXZ(start, oStart) <= EndpointConnectTolSq ||
                    SqrDistXZ(start, oEnd) <= EndpointConnectTolSq ||
                    SqrDistXZ(end, oStart) <= EndpointConnectTolSq ||
                    SqrDistXZ(end, oEnd) <= EndpointConnectTolSq;

                if (sharesEndpoint)
                {
                    connectsToGroundRoad = true;
                    continue;
                }

                // Quick AABB overlap check before interior crossing test
                if (!PolylineOverlapsAabb(other.Polyline, minX, maxX, minZ, maxZ))
                    continue;

                // If this bridge crosses OVER a layer=0 vehicular road's interior, it is a real overpass!
                if (PolylinesCrossInteriorXZ(seg.Polyline, other.Polyline))
                {
                    return false;
                }
            }

            return connectsToGroundRoad;
        }

        private static bool IsVehicular(CanonicalRoadSegment seg)
        {
            return seg.RoadClass != RoadClass.Footway
                && seg.RoadClass != RoadClass.Cycleway
                && seg.RoadClass != RoadClass.Pedestrian
                && seg.RoadClass != RoadClass.Track
                && seg.RoadClass != RoadClass.Other;
        }

        private static float SqrDistXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        private static bool PolylineOverlapsAabb(Vector3[] poly, float minX, float maxX, float minZ, float maxZ)
        {
            float oMinX = float.MaxValue, oMaxX = float.MinValue, oMinZ = float.MaxValue, oMaxZ = float.MinValue;
            for (int i = 0; i < poly.Length; i++)
            {
                Vector3 p = poly[i];
                if (p.x < oMinX) oMinX = p.x;
                if (p.x > oMaxX) oMaxX = p.x;
                if (p.z < oMinZ) oMinZ = p.z;
                if (p.z > oMaxZ) oMaxZ = p.z;
            }
            return oMinX <= maxX && oMaxX >= minX && oMinZ <= maxZ && oMaxZ >= minZ;
        }

        private static bool PolylinesCrossInteriorXZ(Vector3[] a, Vector3[] b)
        {
            for (int i = 1; i < a.Length; i++)
            {
                Vector2 a0 = new Vector2(a[i - 1].x, a[i - 1].z);
                Vector2 a1 = new Vector2(a[i].x, a[i].z);
                for (int j = 1; j < b.Length; j++)
                {
                    Vector2 b0 = new Vector2(b[j - 1].x, b[j - 1].z);
                    Vector2 b1 = new Vector2(b[j].x, b[j].z);
                    if (SegmentsCrossInterior(a0, a1, b0, b1))
                        return true;
                }
            }
            return false;
        }

        private static bool SegmentsCrossInterior(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1)
        {
            Vector2 r = a1 - a0;
            Vector2 s = b1 - b0;
            float denom = r.x * s.y - r.y * s.x;
            if (Mathf.Abs(denom) < 1e-5f) return false;

            Vector2 qp = b0 - a0;
            float t = (qp.x * s.y - qp.y * s.x) / denom;
            float u = (qp.x * r.y - qp.y * r.x) / denom;
            return t > 0.03f && t < 0.97f && u > 0.03f && u < 0.97f;
        }
    }
}
