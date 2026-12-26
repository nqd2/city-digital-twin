using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Project.Foundation.Spatial;

namespace Project.Map.Client
{
    /// <summary>
    /// Managed HTTP transport for Overpass mirror queries and recursive tiled OSM API v0.6 downloads.
    /// Falls back to <see cref="CurlFallbackTransport"/> when Unity's managed TLS/DNS fails.
    /// </summary>
    internal class OverpassHttpTransport
    {
        private readonly HttpClient _httpClient;
        private readonly bool _hasCustomHttpClient;

        public OverpassHttpTransport(HttpClient httpClient = null)
        {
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
                _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", OsmEndpointPolicy.UserAgent);
            }
            if (!_httpClient.DefaultRequestHeaders.Contains("Accept"))
            {
                _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/xml, text/xml, */*;q=0.8");
            }
        }

        public async Task<(string Xml, string UsedEndpoint)> TryOverpassAsync(
            GeoAreaRequest request,
            TimeSpan timeout,
            IProgress<float> progress,
            List<string> errors,
            Action<string> reportStatus,
            CancellationToken ct)
        {
            string query = OverpassQueryBuilder.BuildOverpassQuery(request);
            string[] mirrors = OsmEndpointPolicy.OverpassMirrors;

            for (int i = 0; i < mirrors.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                string endpoint = mirrors[i];
                progress?.Report(0.05f + 0.35f * i / mirrors.Length);
                reportStatus?.Invoke($"Overpass: requesting {OsmEndpointPolicy.Host(endpoint)} ({i + 1}/{mirrors.Length})...");

                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(timeout);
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

                            reportStatus?.Invoke($"Overpass: received {body.Length / 1024} KB from {OsmEndpointPolicy.Host(endpoint)}.");
                            return (body, endpoint);
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        Fail(errors, endpoint, $"timed out after {timeout.TotalSeconds:F0}s");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (!_hasCustomHttpClient && CurlFallbackTransport.ShouldTryNativeCurlFallback(ex))
                        {
                            reportStatus?.Invoke($"Overpass: retrying {OsmEndpointPolicy.Host(endpoint)} via native TLS...");
                            var curlRes = await CurlFallbackTransport.TryCurlPostOverpassAsync(endpoint, query, timeoutCts.Token).ConfigureAwait(false);
                            if (curlRes.Success)
                            {
                                reportStatus?.Invoke($"Overpass: received {curlRes.Body.Length / 1024} KB from {OsmEndpointPolicy.Host(endpoint)}.");
                                return (curlRes.Body, endpoint + " (curl)");
                            }
                            Fail(errors, endpoint, $"{OsmEndpointPolicy.Describe(ex)} | curl fallback: {curlRes.Error}");
                        }
                        else
                        {
                            Fail(errors, endpoint, OsmEndpointPolicy.Describe(ex));
                        }
                    }
                }
            }

            return (null, null);
        }

        public async Task<(string Xml, string UsedEndpoint)> TryOsmApiAsync(
            GeoAreaRequest request,
            TimeSpan timeout,
            IProgress<float> progress,
            List<string> errors,
            Action<string> reportStatus,
            CancellationToken ct)
        {
            OverpassQueryBuilder.ComputeBoundingBox(request, out double minLon, out double minLat, out double maxLon, out double maxLat);
            reportStatus?.Invoke("OSM API v0.6: downloading map bbox...");
            progress?.Report(0.45f);

            var tiles = new List<string>();
            try
            {
                await FetchOsmApiBBoxAsync(minLon, minLat, maxLon, maxLat, 0, timeout, tiles, progress, reportStatus, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Fail(errors, OsmEndpointPolicy.OsmApiMapEndpoint, $"timed out after {timeout.TotalSeconds:F0}s");
                return (null, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Fail(errors, OsmEndpointPolicy.OsmApiMapEndpoint, OsmEndpointPolicy.Describe(ex));
                return (null, null);
            }

            string usedEndpoint = OsmEndpointPolicy.OsmApiMapEndpoint + (tiles.Count > 1 ? $" ({tiles.Count} tiles)" : "");
            progress?.Report(0.9f);

            if (tiles.Count == 1) return (tiles[0], usedEndpoint);

            reportStatus?.Invoke($"OSM API v0.6: merging {tiles.Count} tiles...");
            string merged = OsmDocumentMerger.MergeOsmDocuments(tiles, minLon, minLat, maxLon, maxLat);
            return (merged, usedEndpoint);
        }

        private async Task FetchOsmApiBBoxAsync(
            double minLon,
            double minLat,
            double maxLon,
            double maxLat,
            int depth,
            TimeSpan timeout,
            List<string> results,
            IProgress<float> progress,
            Action<string> reportStatus,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            double area = (maxLon - minLon) * (maxLat - minLat);
            bool mustSplit = area > OsmEndpointPolicy.OsmApiMaxAreaDeg2;

            if (!mustSplit)
            {
                string url = string.Format(CultureInfo.InvariantCulture, "{0}?bbox={1:F6},{2:F6},{3:F6},{4:F6}",
                    OsmEndpointPolicy.OsmApiMapEndpoint, minLon, minLat, maxLon, maxLat);

                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(timeout);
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
                        if (!_hasCustomHttpClient && CurlFallbackTransport.ShouldTryNativeCurlFallback(httpEx))
                        {
                            reportStatus?.Invoke("OSM API v0.6: local DNS/TLS failed, resolving via DoH & native TLS...");
                            var curlRes = await CurlFallbackTransport.TryFetchOsmApiViaCurlWithDoHAsync(url, timeoutCts.Token).ConfigureAwait(false);
                            if (curlRes.Success)
                            {
                                results.Add(curlRes.Body);
                                reportStatus?.Invoke($"OSM API v0.6: received tile {results.Count} ({curlRes.Body.Length / 1024} KB via DoH).");
                                progress?.Report(Math.Min(0.85f, 0.45f + 0.05f * results.Count));
                                return;
                            }
                            if (curlRes.StatusCode == 400 && depth < OsmEndpointPolicy.OsmApiMaxSplitDepth)
                            {
                                mustSplit = true;
                            }
                            else
                            {
                                throw new HttpRequestException($"{OsmEndpointPolicy.Describe(httpEx)} | DoH/curl fallback: {curlRes.Error}", httpEx);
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
                                reportStatus?.Invoke($"OSM API v0.6: received tile {results.Count} ({body.Length / 1024} KB).");
                                progress?.Report(Math.Min(0.85f, 0.45f + 0.05f * results.Count));
                                return;
                            }

                            // HTTP 400: "You requested too many nodes (limit is 50000)" or area too large -> split
                            if (status == 400 && depth < OsmEndpointPolicy.OsmApiMaxSplitDepth)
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

            if (depth >= OsmEndpointPolicy.OsmApiMaxSplitDepth)
            {
                throw new InvalidOperationException("Requested area is too large for the OSM API even after tiling. Reduce the radius.");
            }

            double midLon = (minLon + maxLon) * 0.5;
            double midLat = (minLat + maxLat) * 0.5;
            reportStatus?.Invoke($"OSM API v0.6: area too dense, splitting into 4 tiles (depth {depth + 1})...");

            await FetchOsmApiBBoxAsync(minLon, minLat, midLon, midLat, depth + 1, timeout, results, progress, reportStatus, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(midLon, minLat, maxLon, midLat, depth + 1, timeout, results, progress, reportStatus, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(minLon, midLat, midLon, maxLat, depth + 1, timeout, results, progress, reportStatus, ct).ConfigureAwait(false);
            await FetchOsmApiBBoxAsync(midLon, midLat, maxLon, maxLat, depth + 1, timeout, results, progress, reportStatus, ct).ConfigureAwait(false);
        }

        private static void Fail(List<string> errors, string endpoint, string reason)
        {
            string line = $"{OsmEndpointPolicy.Host(endpoint)}: {reason}";
            errors.Add(line);
            Debug.LogWarning($"[OverpassClient] {line}");
        }
    }
}
