using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Which remote service is used to acquire OSM XML for a GeoAreaRequest.
    /// </summary>
    public enum OsmDataSource
    {
        /// <summary>Try Overpass mirrors first (filtered, small payload); fall back to the official OSM API v0.6.</summary>
        Auto = 0,
        /// <summary>Overpass API mirrors only.</summary>
        Overpass = 1,
        /// <summary>Official OpenStreetMap API v0.6 <c>/map?bbox=</c> only (unfiltered, tiled when the area is too large).</summary>
        OsmApi = 2
    }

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
    public class OverpassClient
    {
        public const string UserAgent = "OSM2Unity-TrafficSim/1.0 (Unity Editor tool; +https://github.com/rwth-irt/osm2unity)";

        private static readonly string[] OverpassMirrors = new[]
        {
            // Priority 1: VK Maps Overpass + Turbo (56 cores, 384GB RAM, no rate limit, fast & reliable)
            "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
            // Priority 2: Private.coffee Overpass + Turbo (formerly kumi.systems; 4x 20 cores, 256GB RAM)
            "https://overpass.private.coffee/api/interpreter",
            // Priority 3: FOSSGIS Main Overpass instance (often overloaded; keep as fallback)
            "https://overpass-api.de/api/interpreter",
            "https://lz4.overpass-api.de/api/interpreter"
        };

        private const string OsmApiMapEndpoint = "https://api.openstreetmap.org/api/0.6/map";

        /// <summary>OSM API v0.6 rejects bbox requests larger than 0.25 square degrees.</summary>
        private const double OsmApiMaxAreaDeg2 = 0.25;

        /// <summary>Maximum recursive 2x2 splits when the OSM API reports too many nodes (4^3 = 64 tiles max).</summary>
        private const int OsmApiMaxSplitDepth = 3;

        private readonly IOsmCache _cache;
        private readonly HttpClient _httpClient;
        private readonly bool _hasCustomHttpClient;
        private static string _cachedOsmApiIp;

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

            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (Exception)
            {
                // Not supported on every scripting backend; the platform default is used instead.
            }

            if (httpClient != null)
            {
                _httpClient = httpClient;
                _hasCustomHttpClient = true;
            }
            else
            {
                var handler = new HttpClientHandler
                {
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
                };
                // Per-request timeouts are enforced with CancellationTokenSource.
                _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
                _hasCustomHttpClient = false;
            }

            // Both Overpass and the OSM API usage policies require an identifying User-Agent.
            if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            }
            if (!_httpClient.DefaultRequestHeaders.Contains("Accept"))
            {
                _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/xml, text/xml, */*;q=0.8");
            }
        }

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
                xml = await TryOverpassAsync(request, progress, errors, cancellationToken).ConfigureAwait(false);
            }

            // 3. Official OSM API v0.6 fallback
            if (xml == null && Source != OsmDataSource.Overpass)
            {
                xml = await TryOsmApiAsync(request, progress, errors, cancellationToken).ConfigureAwait(false);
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

        private async Task<string> TryOverpassAsync(GeoAreaRequest request, IProgress<float> progress, List<string> errors, CancellationToken ct)
        {
            string query = BuildOverpassQuery(request);

            for (int i = 0; i < OverpassMirrors.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                string endpoint = OverpassMirrors[i];
                progress?.Report(0.05f + 0.35f * i / OverpassMirrors.Length);
                Status($"Overpass: requesting {Host(endpoint)} ({i + 1}/{OverpassMirrors.Length})...");

                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(OverpassTimeout);
                    try
                    {
                        using (var content = new StringContent("data=" + Uri.EscapeDataString(query), Encoding.UTF8, "application/x-www-form-urlencoded"))
                        using (var response = await _httpClient.PostAsync(endpoint, content, timeoutCts.Token).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            if (!response.IsSuccessStatusCode)
                            {
                                Fail(errors, endpoint, $"HTTP {status} {response.ReasonPhrase}");
                                continue; // 429 / 5xx: an overloaded mirror will not recover within seconds
                            }

                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (string.IsNullOrEmpty(body) || !body.Contains("<osm"))
                            {
                                Fail(errors, endpoint, $"HTTP 200 but body is not OSM XML (length {body?.Length ?? 0})");
                                continue;
                            }

                            // Overpass reports query timeouts / memory exhaustion as HTTP 200 + <remark>; data is incomplete.
                            int remarkIdx = body.IndexOf("<remark>", StringComparison.Ordinal);
                            if (remarkIdx >= 0 && body.IndexOf("error", remarkIdx, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                Fail(errors, endpoint, "Overpass runtime error remark (incomplete result)");
                                continue;
                            }

                            LastUsedEndpoint = endpoint;
                            Status($"Overpass: received {body.Length / 1024} KB from {Host(endpoint)}.");
                            return body;
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        Fail(errors, endpoint, $"timed out after {OverpassTimeout.TotalSeconds:F0}s");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (!_hasCustomHttpClient && ShouldTryNativeCurlFallback(ex))
                        {
                            Status($"Overpass: retrying {Host(endpoint)} via native TLS...");
                            var curlRes = await TryCurlPostOverpassAsync(endpoint, query, timeoutCts.Token).ConfigureAwait(false);
                            if (curlRes.Success)
                            {
                                LastUsedEndpoint = endpoint + " (curl)";
                                Status($"Overpass: received {curlRes.Body.Length / 1024} KB from {Host(endpoint)}.");
                                return curlRes.Body;
                            }
                            Fail(errors, endpoint, $"{Describe(ex)} | curl fallback: {curlRes.Error}");
                        }
                        else
                        {
                            Fail(errors, endpoint, Describe(ex));
                        }
                    }
                }
            }

            return null;
        }

        private async Task<string> TryOsmApiAsync(GeoAreaRequest request, IProgress<float> progress, List<string> errors, CancellationToken ct)
        {
            ComputeBoundingBox(request, out double minLon, out double minLat, out double maxLon, out double maxLat);
            Status("OSM API v0.6: downloading map bbox...");
            progress?.Report(0.45f);

            var tiles = new List<string>();
            try
            {
                await FetchOsmApiBBoxAsync(minLon, minLat, maxLon, maxLat, 0, tiles, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Fail(errors, OsmApiMapEndpoint, $"timed out after {OsmApiTimeout.TotalSeconds:F0}s");
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Fail(errors, OsmApiMapEndpoint, Describe(ex));
                return null;
            }

            LastUsedEndpoint = OsmApiMapEndpoint + (tiles.Count > 1 ? $" ({tiles.Count} tiles)" : "");
            progress?.Report(0.9f);

            if (tiles.Count == 1) return tiles[0];

            Status($"OSM API v0.6: merging {tiles.Count} tiles...");
            return MergeOsmDocuments(tiles, minLon, minLat, maxLon, maxLat);
        }

        private async Task FetchOsmApiBBoxAsync(double minLon, double minLat, double maxLon, double maxLat, int depth,
            List<string> results, IProgress<float> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            double area = (maxLon - minLon) * (maxLat - minLat);
            bool mustSplit = area > OsmApiMaxAreaDeg2;

            if (!mustSplit)
            {
                string url = string.Format(CultureInfo.InvariantCulture, "{0}?bbox={1:F6},{2:F6},{3:F6},{4:F6}",
                    OsmApiMapEndpoint, minLon, minLat, maxLon, maxLat);

                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(OsmApiTimeout);
                    HttpResponseMessage response = null;
                    Exception httpEx = null;
                    try
                    {
                        response = await _httpClient.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        httpEx = ex;
                    }

                    if (httpEx != null)
                    {
                        if (!_hasCustomHttpClient && ShouldTryNativeCurlFallback(httpEx))
                        {
                            Status("OSM API v0.6: local DNS/TLS failed, resolving via DoH & native TLS...");
                            var curlRes = await TryFetchOsmApiViaCurlWithDoHAsync(url, timeoutCts.Token).ConfigureAwait(false);
                            if (curlRes.Success)
                            {
                                results.Add(curlRes.Body);
                                Status($"OSM API v0.6: received tile {results.Count} ({curlRes.Body.Length / 1024} KB via DoH).");
                                progress?.Report(Math.Min(0.85f, 0.45f + 0.05f * results.Count));
                                return;
                            }
                            if (curlRes.StatusCode == 400 && depth < OsmApiMaxSplitDepth)
                            {
                                mustSplit = true;
                            }
                            else
                            {
                                throw new HttpRequestException($"{Describe(httpEx)} | DoH/curl fallback: {curlRes.Error}", httpEx);
                            }
                        }
                        else
                        {
                            throw httpEx;
                        }
                    }
                    else
                    {
                        using (response)
                        {
                            int status = (int)response.StatusCode;

                            if (response.IsSuccessStatusCode)
                            {
                                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                if (string.IsNullOrEmpty(body) || !body.Contains("<osm"))
                                {
                                    throw new InvalidOperationException($"OSM API returned HTTP 200 but body is not OSM XML (length {body?.Length ?? 0}).");
                                }

                                results.Add(body);
                                Status($"OSM API v0.6: received tile {results.Count} ({body.Length / 1024} KB).");
                                progress?.Report(Math.Min(0.85f, 0.45f + 0.05f * results.Count));
                                return;
                            }

                            // HTTP 400: "You requested too many nodes (limit is 50000)" or area too large -> split
                            if (status == 400 && depth < OsmApiMaxSplitDepth)
                            {
                                mustSplit = true;
                            }
                            else
                            {
                                string reason = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                if (reason != null && reason.Length > 200) reason = reason.Substring(0, 200);
                                string hint = status == 509 || status == 429
                                    ? " (OSM API bandwidth/rate limit reached — wait a few minutes or use the local cache)"
                                    : status == 400 ? " (area too dense — reduce the radius)" : "";
                                throw new HttpRequestException($"HTTP {status} {response.ReasonPhrase}: {reason?.Trim()}{hint}");
                            }
                        }
                    }
                }
            }

            if (depth >= OsmApiMaxSplitDepth)
            {
                throw new InvalidOperationException("Requested area is too large for the OSM API even after tiling. Reduce the radius.");
            }

            double midLon = (minLon + maxLon) * 0.5;
            double midLat = (minLat + maxLat) * 0.5;
            Status($"OSM API v0.6: area too dense, splitting into 4 tiles (depth {depth + 1})...");

            await FetchOsmApiBBoxAsync(minLon, minLat, midLon, midLat, depth + 1, results, progress, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(midLon, minLat, maxLon, midLat, depth + 1, results, progress, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(minLon, midLat, midLon, maxLat, depth + 1, results, progress, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(midLon, midLat, maxLon, maxLat, depth + 1, results, progress, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Merges several OSM XML documents into one, de-duplicating nodes/ways/relations by ID
        /// (elements shared across tile borders appear in more than one tile).
        /// </summary>
        public static string MergeOsmDocuments(IList<string> documents, double minLon, double minLat, double maxLon, double maxLat)
        {
            var merged = new XmlDocument();
            merged.AppendChild(merged.CreateXmlDeclaration("1.0", "UTF-8", null));
            XmlElement root = merged.CreateElement("osm");
            root.SetAttribute("version", "0.6");
            root.SetAttribute("generator", "OSM2Unity OverpassClient tile merge");
            root.SetAttribute("copyright", "OpenStreetMap and contributors");
            root.SetAttribute("license", "http://opendatacommons.org/licenses/odbl/1-0/");
            merged.AppendChild(root);

            XmlElement bounds = merged.CreateElement("bounds");
            bounds.SetAttribute("minlat", minLat.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("minlon", minLon.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("maxlat", maxLat.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("maxlon", maxLon.ToString("F7", CultureInfo.InvariantCulture));
            root.AppendChild(bounds);

            var seen = new HashSet<string>();
            var buckets = new Dictionary<string, List<XmlNode>>
            {
                { "node", new List<XmlNode>() },
                { "way", new List<XmlNode>() },
                { "relation", new List<XmlNode>() }
            };

            foreach (string xml in documents)
            {
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                XmlNode osm = doc.SelectSingleNode("/osm");
                if (osm == null) continue;

                foreach (XmlNode child in osm.ChildNodes)
                {
                    if (child.NodeType != XmlNodeType.Element) continue;
                    if (!buckets.TryGetValue(child.Name, out var list)) continue;

                    string id = child.Attributes?["id"]?.Value;
                    if (id == null || !seen.Add(child.Name + ":" + id)) continue;

                    list.Add(merged.ImportNode(child, true));
                }
            }

            foreach (string kind in new[] { "node", "way", "relation" })
            {
                foreach (XmlNode n in buckets[kind]) root.AppendChild(n);
            }

            return merged.OuterXml;
        }

        private void Fail(List<string> errors, string endpoint, string reason)
        {
            string line = $"{Host(endpoint)}: {reason}";
            errors.Add(line);
            Debug.LogWarning($"[OverpassClient] {line}");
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

        private static string Host(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out Uri u) ? u.Host : url;
        }

        /// <summary>Flattens an exception chain so the real cause (DNS, TLS, connection reset) is visible.</summary>
        private static string Describe(Exception ex)
        {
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

        // ------------------------------------------------------------------ Native Curl & DoH Fallback
        private struct CurlResult
        {
            public bool Success;
            public int StatusCode;
            public string Body;
            public string Error;
        }

        private static bool ShouldTryNativeCurlFallback(Exception ex)
        {
            string full = Describe(ex);
            return full.IndexOf("UNITYTLS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("SecureChannelFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Authentication", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("TrustFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("NameResolutionFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Ssl", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("ConnectFailure", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetCurlExecutablePath()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string sysCurl = Path.Combine(Environment.SystemDirectory, "curl.exe");
                if (File.Exists(sysCurl)) return sysCurl;
                return "curl.exe";
            }
            return "curl";
        }

        private static async Task<CurlResult> TryCurlPostOverpassAsync(string endpoint, string query, CancellationToken ct)
        {
            string bodyFile = Path.GetTempFileName();
            try
            {
                File.WriteAllText(bodyFile, "data=" + Uri.EscapeDataString(query), Encoding.UTF8);
                string args = string.Format(
                    CultureInfo.InvariantCulture,
                    "--compressed -sS --max-time 30 -X POST -A \"{0}\" -H \"Accept: application/xml, text/xml, */*;q=0.8\" -H \"Content-Type: application/x-www-form-urlencoded\" --data-binary \"@{1}\" \"{2}\"",
                    UserAgent, bodyFile, endpoint);

                var res = await RunCurlAsync(args, 35, ct).ConfigureAwait(false);
                if (!res.Success) return res;

                if (string.IsNullOrEmpty(res.Body) || !res.Body.Contains("<osm"))
                {
                    return new CurlResult { Error = $"HTTP {res.StatusCode} body is not OSM XML (length {res.Body?.Length ?? 0})" };
                }

                int remarkIdx = res.Body.IndexOf("<remark>", StringComparison.Ordinal);
                if (remarkIdx >= 0 && res.Body.IndexOf("error", remarkIdx, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new CurlResult { Error = "Overpass runtime error remark (incomplete result)" };
                }

                return res;
            }
            finally
            {
                try { if (File.Exists(bodyFile)) File.Delete(bodyFile); } catch { }
            }
        }

        private static async Task<CurlResult> TryFetchOsmApiViaCurlWithDoHAsync(string url, CancellationToken ct)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return new CurlResult { Error = "Invalid URL" };
            }

            string host = uri.Host;
            int port = uri.Port > 0 ? uri.Port : 443;

            string ip = _cachedOsmApiIp;
            if (string.IsNullOrEmpty(ip))
            {
                ip = await ResolveHostViaDoHAsync(host, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(ip))
                {
                    _cachedOsmApiIp = ip;
                }
            }

            string resolveFlag = !string.IsNullOrEmpty(ip)
                ? string.Format(CultureInfo.InvariantCulture, "--resolve \"{0}:{1}:{2}\" ", host, port, ip)
                : "";

            string args = string.Format(
                CultureInfo.InvariantCulture,
                "--compressed -sS --max-time 90 {0}-A \"{1}\" \"{2}\"",
                resolveFlag, UserAgent, url);

            var res = await RunCurlAsync(args, 95, ct).ConfigureAwait(false);
            if (!res.Success) return res;

            if (string.IsNullOrEmpty(res.Body) || !res.Body.Contains("<osm"))
            {
                return new CurlResult { StatusCode = res.StatusCode, Error = $"HTTP {res.StatusCode} body is not OSM XML (length {res.Body?.Length ?? 0})" };
            }

            return res;
        }

        private static async Task<string> ResolveHostViaDoHAsync(string host, CancellationToken ct)
        {
            string[] dohUrls =
            {
                $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A",
                $"https://dns.google/resolve?name={Uri.EscapeDataString(host)}&type=A"
            };

            foreach (string dohUrl in dohUrls)
            {
                ct.ThrowIfCancellationRequested();
                string args = $"--compressed -sS --max-time 8 -H \"Accept: application/dns-json\" \"{dohUrl}\"";
                var res = await RunCurlAsync(args, 10, ct).ConfigureAwait(false);
                if (!res.Success || string.IsNullOrEmpty(res.Body)) continue;

                var m = Regex.Match(res.Body, "\"type\"\\s*:\\s*1\\s*,[^}]*\"data\"\\s*:\\s*\"(\\d{1,3}(?:\\.\\d{1,3}){3})\"");
                if (m.Success)
                {
                    return m.Groups[1].Value;
                }
            }

            return null;
        }

        private static async Task<CurlResult> RunCurlAsync(string arguments, int maxWaitSeconds, CancellationToken ct)
        {
            string outFile = Path.GetTempFileName();
            string curlExe = GetCurlExecutablePath();
            string fullArgs = $"-o \"{outFile}\" -w \"%{{http_code}}\" {arguments}";

            try
            {
                using (var proc = new Process())
                {
                    proc.StartInfo = new ProcessStartInfo
                    {
                        FileName = curlExe,
                        Arguments = fullArgs,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };

                    proc.Start();

                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();

                    using (ct.Register(() =>
                    {
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                    }))
                    {
                        await Task.Run(() => proc.WaitForExit(maxWaitSeconds * 1000), ct).ConfigureAwait(false);
                    }

                    ct.ThrowIfCancellationRequested();

                    if (!proc.HasExited)
                    {
                        try { proc.Kill(); } catch { }
                        return new CurlResult { Error = $"curl timed out after {maxWaitSeconds}s" };
                    }

                    string stdout = await stdoutTask.ConfigureAwait(false);
                    string stderr = await stderrTask.ConfigureAwait(false);

                    int.TryParse(stdout?.Trim(), out int statusCode);

                    if (proc.ExitCode != 0)
                    {
                        return new CurlResult
                        {
                            StatusCode = statusCode,
                            Error = string.IsNullOrWhiteSpace(stderr) ? $"curl exit code {proc.ExitCode}" : stderr.Trim()
                        };
                    }

                    if (statusCode < 200 || statusCode >= 300)
                    {
                        string errBody = File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : "";
                        if (errBody.Length > 200) errBody = errBody.Substring(0, 200);
                        return new CurlResult
                        {
                            StatusCode = statusCode,
                            Error = $"HTTP {statusCode}: {errBody.Trim()}"
                        };
                    }

                    string body = File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : "";
                    return new CurlResult
                    {
                        Success = true,
                        StatusCode = statusCode,
                        Body = body
                    };
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new CurlResult { Error = ex.Message };
            }
            finally
            {
                try { if (File.Exists(outFile)) File.Delete(outFile); } catch { }
            }
        }
    }
}
