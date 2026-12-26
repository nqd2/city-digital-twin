using System;
using System.Security.Cryptography;
using System.Text;
using Project.Foundation.Spatial;

namespace Project.Map.Cache
{
    /// <summary>
    /// Computes deterministic SHA-256 request cache keys for OpenStreetMap area requests.
    /// Keeps cache-key formatting and hashing strictly inside <c>Project.Map.Cache</c>
    /// rather than <c>Project.Foundation</c> / <see cref="GeoAreaRequest"/>.
    /// </summary>
    public static class OsmRequestCacheKey
    {
        /// <summary>
        /// Computes the lowercase 64-character SHA-256 hex cache key for <paramref name="request"/>,
        /// preserving exact existing precision and field semantics (<c>lat:F6</c>, <c>lon:F6</c>,
        /// <c>rad:F0</c>, <c>bld</c>, <c>veg</c>).
        /// </summary>
        public static string Compute(GeoAreaRequest request)
        {
            string payload = FormattableString.Invariant(
                $"lat:{request.Latitude:F6}_lon:{request.Longitude:F6}_rad:{request.RadiusMeters:F0}_bld:{(request.IncludeBuildings ? 1 : 0)}_veg:{(request.IncludeVegetation ? 1 : 0)}");

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }
}
