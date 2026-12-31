using System;
using System.Text;

namespace Project.Map.Client
{
    /// <summary>
    /// Remote OSM endpoint catalogue, tiling limits, and diagnostic formatting helpers.
    /// </summary>
    internal static class OsmEndpointPolicy
    {
        public const string UserAgent = "OSM2Unity-TrafficSim/1.0 (Unity Editor tool; +https://github.com/rwth-irt/osm2unity)";

        public static readonly string[] OverpassMirrors = new[]
        {
            // Priority 1: VK Maps Overpass + Turbo (56 cores, 384GB RAM, no rate limit, fast & reliable)
            "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
            // Priority 2: Private.coffee Overpass + Turbo (formerly kumi.systems; 4x 20 cores, 256GB RAM)
            "https://overpass.private.coffee/api/interpreter",
            // Priority 3: FOSSGIS Main Overpass instance (often overloaded; keep as fallback)
            "https://overpass-api.de/api/interpreter",
            "https://lz4.overpass-api.de/api/interpreter"
        };

        public const string OsmApiMapEndpoint = "https://api.openstreetmap.org/api/0.6/map";

        /// <summary>OSM API v0.6 rejects bbox requests larger than 0.25 square degrees.</summary>
        public const double OsmApiMaxAreaDeg2 = 0.25;

        /// <summary>Maximum recursive 2x2 splits when the OSM API reports too many nodes (4^3 = 64 tiles max).</summary>
        public const int OsmApiMaxSplitDepth = 3;

        public static string Host(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out Uri u) ? u.Host : url;
        }

        /// <summary>Flattens an exception chain so the real cause (DNS, TLS, connection reset) is visible.</summary>
        public static string Describe(Exception ex)
        {
            if (ex == null) return string.Empty;

            var sb = new StringBuilder(ex.Message);
            Exception inner = ex.InnerException;
            int guard = 0;
            while (inner != null && guard++ < 4)
            {
                sb.Append(" -> ").Append(inner.Message);
                inner = inner.InnerException;
            }
            return sb.ToString();
        }
    }
}
