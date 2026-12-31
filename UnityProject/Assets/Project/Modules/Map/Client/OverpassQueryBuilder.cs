using System;
using System.Text;
using Project.Foundation.Spatial;

namespace Project.Map.Client
{
    /// <summary>
    /// Constructs Overpass QL queries and WGS84 bounding boxes from a <see cref="GeoAreaRequest"/>.
    /// </summary>
    internal static class OverpassQueryBuilder
    {
        /// <summary>
        /// Builds the Overpass QL query string with an expanded buffer margin around the requested circle
        /// to prevent truncated ways from causing dead-ends at the boundary.
        /// </summary>
        public static string BuildOverpassQuery(GeoAreaRequest request)
        {
            // Expand radius by 20% (minimum +150m) to capture complete ways intersecting the boundary
            float queryRadius = Math.Max(request.RadiusMeters * 1.20f, request.RadiusMeters + 150.0f);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[out:xml][timeout:30];");
            sb.AppendLine("(");
            sb.AppendLine(FormattableString.Invariant($"  way[\"highway\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
            sb.AppendLine(FormattableString.Invariant($"  relation[\"type\"=\"restriction\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));

            if (request.IncludeBuildings)
            {
                sb.AppendLine(FormattableString.Invariant($"  way[\"building\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"building\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
            }

            if (request.IncludeVegetation)
            {
                sb.AppendLine(FormattableString.Invariant($"  way[\"natural\"~\"^(water|wood|scrub|grassland|heath|sand|beach)$\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"natural\"~\"^(water|wood|scrub|grassland)$\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"waterway\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"waterway\"=\"riverbank\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                // Fetch ALL urban zoning & land-area polygons (landuse, amenity, leisure)
                sb.AppendLine(FormattableString.Invariant($"  way[\"landuse\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"landuse\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"amenity\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"amenity\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"leisure\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"leisure\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"place\"=\"square\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"area:highway\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  node[\"natural\"=\"tree\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  way[\"natural\"=\"tree_row\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
            }

            sb.AppendLine(");");
            sb.AppendLine("(._; >;);");
            sb.AppendLine("out body;");

            return sb.ToString();
        }

        /// <summary>
        /// Computes the WGS84 bounding box (minLon, minLat, maxLon, maxLat) circumscribing the request circle.
        /// No extra buffer is needed for the OSM API: <c>/map</c> already returns every node of each way
        /// that touches the bbox, so boundary ways are complete.
        /// </summary>
        public static void ComputeBoundingBox(GeoAreaRequest request, out double minLon, out double minLat, out double maxLon, out double maxLat)
        {
            const double metersPerDegLat = 111320.0;
            double cosLat = Math.Max(0.01, Math.Cos(request.Latitude * Math.PI / 180.0));
            double dLat = request.RadiusMeters / metersPerDegLat;
            double dLon = request.RadiusMeters / (metersPerDegLat * cosLat);

            minLat = Math.Max(-90.0, request.Latitude - dLat);
            maxLat = Math.Min(90.0, request.Latitude + dLat);
            minLon = Math.Max(-180.0, request.Longitude - dLon);
            maxLon = Math.Min(180.0, request.Longitude + dLon);
        }
    }
}
