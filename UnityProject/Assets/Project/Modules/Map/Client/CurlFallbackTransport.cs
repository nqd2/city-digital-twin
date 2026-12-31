using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Project.Map.Client
{
    /// <summary>
    /// Outcome of a native curl fallback request.
    /// </summary>
    internal struct CurlResult
    {
        public bool Success;
        public int StatusCode;
        public string Body;
        public string Error;
    }

    /// <summary>
    /// Native <c>curl</c> + DNS-over-HTTPS fallback transport for environments where Unity's managed TLS/DNS stack fails.
    /// </summary>
    internal static class CurlFallbackTransport
    {
        private static string _cachedOsmApiIp;

        public static bool ShouldTryNativeCurlFallback(Exception ex)
        {
            string full = OsmEndpointPolicy.Describe(ex);
            return full.IndexOf("UNITYTLS", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("SecureChannelFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Authentication", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("TrustFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("NameResolutionFailure", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Ssl", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("ConnectFailure", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string GetCurlExecutablePath()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string sysCurl = Path.Combine(Environment.SystemDirectory, "curl.exe");
                if (File.Exists(sysCurl)) return sysCurl;
                return "curl.exe";
            }
            return "curl";
        }

        public static async Task<CurlResult> TryCurlPostOverpassAsync(string endpoint, string query, CancellationToken ct)
        {
            string bodyFile = Path.GetTempFileName();
            try
            {
                File.WriteAllText(bodyFile, "data=" + Uri.EscapeDataString(query), Encoding.UTF8);
                string args = string.Format(
                    CultureInfo.InvariantCulture,
                    "--compressed -sS --max-time 30 -X POST -A \"{0}\" -H \"Accept: application/xml, text/xml, */*;q=0.8\" -H \"Content-Type: application/x-www-form-urlencoded\" --data-binary \"@{1}\" \"{2}\"",
                    OsmEndpointPolicy.UserAgent, bodyFile, endpoint);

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

        public static async Task<CurlResult> TryFetchOsmApiViaCurlWithDoHAsync(string url, CancellationToken ct)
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
                resolveFlag, OsmEndpointPolicy.UserAgent, url);

            var res = await RunCurlAsync(args, 95, ct).ConfigureAwait(false);
            if (!res.Success) return res;

            if (string.IsNullOrEmpty(res.Body) || !res.Body.Contains("<osm"))
            {
                return new CurlResult { StatusCode = res.StatusCode, Error = $"HTTP {res.StatusCode} body is not OSM XML (length {res.Body?.Length ?? 0})" };
            }

            return res;
        }

        public static async Task<string> ResolveHostViaDoHAsync(string host, CancellationToken ct)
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

        public static async Task<CurlResult> RunCurlAsync(string arguments, int maxWaitSeconds, CancellationToken ct)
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
