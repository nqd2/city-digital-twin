using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Map.Cache;

namespace Project.Map.Client
{
    /// <summary>
    /// Resilient asynchronous client for downloading OpenStreetMap XML data (F-01).
    ///
    /// Strategy:
    ///  1. Local disk cache (offline / reproducible).
    ///  2. Overpass mirrors — one fast attempt each; HTTP 429/5xx and connection errors skip to the next mirror
    ///     instead of burning minutes on back-off against an overloaded server.
    ///  3. Official OSM API v0.6 <c>/api/0.6/map?bbox=</c> fallback. The bbox is split into tiles when the
    ///     server rejects it (node limit 50,000 / area limit 0.25 deg²) and the tiles are merged with ID dedup.
    ///  4. Stale cache, then a single aggregated error describing every endpoint that failed.
    /// </summary>
    public class OverpassClient : IOsmDataProvider
    {
        public const string UserAgent = OsmEndpointPolicy.UserAgent;

        private readonly IOsmCache _cache;
        private readonly OverpassHttpTransport _transport;

        /// <summary>Data source policy. Default: Auto (Overpass, then OSM API).</summary>
        public OsmDataSource Source { get; set; } = OsmDataSource.Auto;

        /// <summary>Per-attempt timeout for Overpass mirrors.</summary>
        public TimeSpan OverpassTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Per-tile timeout for the OSM API (unfiltered payloads are larger).</summary>
        public TimeSpan OsmApiTimeout { get; set; } = TimeSpan.FromSeconds(90);

        /// <summary>Endpoint that actually served the last successful request ("cache" when served from disk).</summary>
        public string LastUsedEndpoint { get; private set; }

        /// <summary>Optional human-readable status callback (invoked from a background thread).</summary>
        public Action<string> StatusCallback { get; set; }

        public OverpassClient(IOsmCache cache = null, HttpClient httpClient = null)
        {
            _cache = cache ?? new LocalOsmCache();
            _transport = new OverpassHttpTransport(httpClient);
        }

        /// <summary>
        /// Builds the Overpass QL query string with an expanded buffer margin around the requested circle.
        /// </summary>
        public static string BuildOverpassQuery(GeoAreaRequest request)
        {
            return OverpassQueryBuilder.BuildOverpassQuery(request);
        }

        /// <summary>
        /// Computes the WGS84 bounding box (minLon, minLat, maxLon, maxLat) circumscribing the request circle.
        /// </summary>
        public static void ComputeBoundingBox(GeoAreaRequest request, out double minLon, out double minLat, out double maxLon, out double maxLat)
        {
            OverpassQueryBuilder.ComputeBoundingBox(request, out minLon, out minLat, out maxLon, out maxLat);
        }

        /// <summary>
        /// Merges several OSM XML documents into one, de-duplicating nodes/ways/relations by ID.
        /// </summary>
        public static string MergeOsmDocuments(IList<string> documents, double minLon, double minLat, double maxLon, double maxLat)
        {
            return OsmDocumentMerger.MergeOsmDocuments(documents, minLon, minLat, maxLon, maxLat);
        }

        /// <summary>
        /// Retrieves OSM XML data for the given request. Checks local cache first; if missing or forced,
        /// fetches from the configured remote source(s), saves to cache, and returns raw XML.
        /// </summary>
        public async Task<string> FetchOsmDataAsync(GeoAreaRequest request, IProgress<float> progress = null, CancellationToken cancellationToken = default)
        {
            request.Validate();
            var errors = new List<string>();

            // 1. Local cache first unless force refresh requested
            if (!request.ForceRefresh && _cache.TryGetCachedOsm(request, out string cachedXml))
            {
                LastUsedEndpoint = "cache";
                Status("Loaded OSM data from local cache.");
                progress?.Report(1.0f);
                return cachedXml;
            }

            string xml = null;

            // 2. Overpass mirrors
            if (Source != OsmDataSource.OsmApi)
            {
                var overpassResult = await _transport.TryOverpassAsync(
                    request, OverpassTimeout, progress, errors, Status, cancellationToken).ConfigureAwait(false);
                if (overpassResult.Xml != null)
                {
                    xml = overpassResult.Xml;
                    LastUsedEndpoint = overpassResult.UsedEndpoint;
                }
            }

            // 3. Official OSM API v0.6 fallback
            if (xml == null && Source != OsmDataSource.Overpass)
            {
                var osmApiResult = await _transport.TryOsmApiAsync(
                    request, OsmApiTimeout, progress, errors, Status, cancellationToken).ConfigureAwait(false);
                if (osmApiResult.Xml != null)
                {
                    xml = osmApiResult.Xml;
                    LastUsedEndpoint = osmApiResult.UsedEndpoint;
                }
            }

            if (xml != null)
            {
                _cache.SaveToCache(request, xml);
                progress?.Report(1.0f);
                return xml;
            }

            // 4. Stale cache fallback (ForceRefresh was requested but every endpoint failed)
            if (_cache.TryGetCachedOsm(request, out string staleCache))
            {
                Debug.LogWarning("[OverpassClient] All remote sources failed; fell back to existing local cache.");
                LastUsedEndpoint = "cache (stale)";
                progress?.Report(1.0f);
                return staleCache;
            }

            throw new HttpRequestException(
                FormattableString.Invariant($"Could not download OSM data for ({request.Latitude:F5}, {request.Longitude:F5}, R={request.RadiusMeters:F0}m) from any source:\n - ") +
                string.Join("\n - ", errors));
        }

        private void Status(string message)
        {
            try
            {
                StatusCallback?.Invoke(message);
            }
            catch (Exception)
            {
                // Status reporting must never break the download.
            }
        }
    }
}
