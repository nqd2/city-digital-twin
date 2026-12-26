using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Osm;
using Project.RoadNetwork;

namespace Project.Import.Osm
{
    /// <summary>
    /// Constructs <see cref="MapMetadata"/> for OSM imports with explicit separation between
    /// request <see cref="MapMetadata.CacheKey"/>, payload <see cref="MapMetadata.SourceContentHash"/>,
    /// and <see cref="MapMetadata.DatasetVersion"/> while preserving exact backward-compatible
    /// <see cref="MapMetadata.SourceHash"/> semantics.
    /// </summary>
    public static class MapMetadataFactory
    {
        public const string CurrentDatasetVersion = "osm-v1";

        /// <summary>
        /// Creates canonical <see cref="MapMetadata"/> from an already-parsed <see cref="OsmRawDocument"/>
        /// and its raw OSM XML source text.
        /// </summary>
        public static MapMetadata Create(
            OsmRawDocument rawDoc,
            string osmXml,
            GeoAreaRequest? request = null,
            string datasetVersion = CurrentDatasetVersion)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            string cacheKey = request.HasValue
                ? OsmRequestCacheKey.Compute(request.Value)
                : string.Empty;

            string sourceContentHash = ComputeContentHash(osmXml);

            // Preserve exact legacy SourceHash semantics so cached .asset files and P0 goldens remain intact.
            string legacySourceHash = request.HasValue
                ? cacheKey
                : (osmXml ?? string.Empty).GetHashCode().ToString("x8");

            return CreateFromDigests(
                rawDoc,
                legacySourceHash,
                cacheKey,
                sourceContentHash,
                request,
                datasetVersion);
        }

        /// <summary>
        /// Creates canonical <see cref="MapMetadata"/> from precomputed provenance digests.
        /// </summary>
        public static MapMetadata CreateFromDigests(
            OsmRawDocument rawDoc,
            string legacySourceHash,
            string cacheKey,
            string sourceContentHash,
            GeoAreaRequest? request = null,
            string datasetVersion = CurrentDatasetVersion)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            return new MapMetadata
            {
                SourceHash = legacySourceHash ?? string.Empty,
                CacheKey = cacheKey ?? string.Empty,
                SourceContentHash = sourceContentHash ?? string.Empty,
                DatasetVersion = string.IsNullOrEmpty(datasetVersion) ? CurrentDatasetVersion : datasetVersion,
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                OriginLatitude = rawDoc.OriginLatitude,
                OriginLongitude = rawDoc.OriginLongitude,
                RadiusMeters = request.HasValue
                    ? request.Value.RadiusMeters
                    : Mathf.Max(rawDoc.LocalBounds.extents.x, rawDoc.LocalBounds.extents.z),
                ScaleCorrection = rawDoc.ScaleCorrectionFactor,
                BoundingBoxLocal = rawDoc.LocalBounds
            };
        }

        /// <summary>
        /// Computes a deterministic lowercase 64-character SHA-256 hex digest of UTF-8 OSM XML text.
        /// </summary>
        public static string ComputeContentHash(string osmXml)
        {
            if (string.IsNullOrEmpty(osmXml)) return string.Empty;

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(osmXml));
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
