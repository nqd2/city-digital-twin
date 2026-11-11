using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Resilient asynchronous Overpass API client for downloading OpenStreetMap XML data.
    /// Handles mirror failover, rate limiting (HTTP 429), gateway timeouts (HTTP 504),
    /// exponential backoff retry, and seamless integration with local disk cache (F-01).
    /// </summary>
    public class OverpassClient
    {
        private static readonly string[] OverpassMirrors = new[]
        {
            "https://overpass-api.de/api/interpreter",
            "https://lz4.overpass-api.de/api/interpreter",
            "https://overpass.kumi.systems/api/interpreter"
        };

        private readonly IOsmCache _cache;
        private readonly HttpClient _httpClient;

        public OverpassClient(IOsmCache cache = null, HttpClient httpClient = null)
        {
            _cache = cache ?? new LocalOsmCache();
            _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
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
            sb.AppendLine("[out:xml][timeout:35];");
            sb.AppendLine("(");
            sb.AppendLine(FormattableString.Invariant($"  way[\"highway\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
            sb.AppendLine(FormattableString.Invariant($"  relation[\"type\"=\"restriction\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));

            if (request.IncludeBuildings)
            {
                sb.AppendLine(FormattableString.Invariant($"  way[\"building\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
                sb.AppendLine(FormattableString.Invariant($"  relation[\"building\"](around:{queryRadius:F0},{request.Latitude:F6},{request.Longitude:F6});"));
            }

            sb.AppendLine(");");
            sb.AppendLine("(._; >;);");
            sb.AppendLine("out body;");

            return sb.ToString();
        }

        /// <summary>
        /// Retrieves OSM XML data for the given request. Checks local cache first; if missing or forced,
        /// fetches from Overpass API with retry/backoff, saves to cache, and returns raw XML.
        /// </summary>
        public async Task<string> FetchOsmDataAsync(GeoAreaRequest request, IProgress<float> progress = null, CancellationToken cancellationToken = default)
        {
            request.Validate();

            // 1. Check local cache first unless force refresh requested
            if (!request.ForceRefresh && _cache.TryGetCachedOsm(request, out string cachedXml))
            {
                progress?.Report(1.0f);
                return cachedXml;
            }

            // 2. Build Overpass query
            string query = BuildOverpassQuery(request);
            progress?.Report(0.1f);

            string xmlContent = null;
            Exception lastException = null;

            // 3. Mirror rotation and retry loop
            for (int mirrorIdx = 0; mirrorIdx < OverpassMirrors.Length; mirrorIdx++)
            {
                string endpoint = OverpassMirrors[mirrorIdx];
                int maxRetries = 2;

                for (int attempt = 0; attempt <= maxRetries; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        progress?.Report(0.2f + (mirrorIdx * 0.2f) + (attempt * 0.1f));

                        using (var content = new StringContent("data=" + Uri.EscapeDataString(query), Encoding.UTF8, "application/x-www-form-urlencoded"))
                        {
                            using (var response = await _httpClient.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false))
                            {
                                int statusCode = (int)response.StatusCode;

                                // Success
                                if (response.IsSuccessStatusCode)
                                {
                                    xmlContent = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                                    // Verify that response actually contains valid OSM XML
                                    if (!string.IsNullOrEmpty(xmlContent) && xmlContent.Contains("<osm"))
                                    {
                                        // Save to disk cache
                                        _cache.SaveToCache(request, xmlContent);
                                        progress?.Report(1.0f);
                                        return xmlContent;
                                    }
                                    else
                                    {
                                        throw new InvalidOperationException($"Overpass returned HTTP 200 but body did not contain valid OSM XML. Length: {xmlContent?.Length ?? 0}");
                                    }
                                }

                                // Rate-limiting (HTTP 429) or Gateway Timeout (HTTP 504) -> Back off
                                if (statusCode == 429 || statusCode == 504 || statusCode == 502)
                                {
                                    int delayMs = (int)(Math.Pow(2, attempt) * 1000) + new System.Random().Next(200, 800);
                                    Debug.LogWarning($"[OverpassClient] Mirror {endpoint} returned HTTP {statusCode}. Backing off {delayMs}ms (attempt {attempt + 1}/{maxRetries + 1})...");
                                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                                    continue;
                                }

                                response.EnsureSuccessStatusCode();
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastException = ex;
                        Debug.LogWarning($"[OverpassClient] Request to {endpoint} failed (attempt {attempt + 1}): {ex.Message}");

                        if (attempt < maxRetries)
                        {
                            int delayMs = (attempt + 1) * 1000;
                            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
            }

            // 4. Offline fallback if network fails but cache exists
            if (_cache.TryGetCachedOsm(request, out string staleCache))
            {
                Debug.LogWarning("[OverpassClient] Live query failed; successfully fell back to existing local cache.");
                progress?.Report(1.0f);
                return staleCache;
            }

            throw new HttpRequestException($"All Overpass mirrors failed to service the request for ({request.Latitude:F4}, {request.Longitude:F4}). Last error: {lastException?.Message}", lastException);
        }
    }
}
