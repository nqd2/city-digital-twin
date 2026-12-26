using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Project.Foundation.Spatial;

namespace Project.Map.Cache
{
    [Serializable]
    internal class CacheMetadata
    {
        public string CacheKey;
        public double Latitude;
        public double Longitude;
        public float RadiusMeters;
        public bool IncludeBuildings;
        public string CreatedUtc;
        public long FileSizeBytes;
    }

    /// <summary>
    /// File-based local cache for Overpass API OSM XML responses.
    /// Stores files indexed by SHA-256 request fingerprint to enable deterministic offline reproduction.
    /// </summary>
    public class LocalOsmCache : IOsmCache
    {
        private readonly string _cacheDirectory;

        public string CacheDirectory => _cacheDirectory;

        public LocalOsmCache(string customCachePath = null)
        {
            if (!string.IsNullOrEmpty(customCachePath))
            {
                _cacheDirectory = customCachePath;
            }
            else
            {
                // In Editor, place under Assets/Project/Cache/OSM; in Player, use persistentDataPath
                string root = Application.isEditor
                    ? Path.Combine(Application.dataPath, "Project", "Cache", "OSM")
                    : Path.Combine(Application.persistentDataPath, "OSMCache");

                _cacheDirectory = root;
            }

            if (!Directory.Exists(_cacheDirectory))
            {
                Directory.CreateDirectory(_cacheDirectory);
            }
        }

        public string GetCacheKey(GeoAreaRequest request)
        {
            return ComputeCacheKey(request);
        }

        public static string ComputeCacheKey(GeoAreaRequest request)
        {
            // Normalize floats to fixed precision strings
            string payload = FormattableString.Invariant(
                $"lat:{request.Latitude:F6}_lon:{request.Longitude:F6}_rad:{request.RadiusMeters:F0}_bld:{(request.IncludeBuildings ? 1 : 0)}_veg:{(request.IncludeVegetation ? 1 : 0)}");

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public bool TryGetCachedOsm(GeoAreaRequest request, out string xmlContent)
        {
            xmlContent = null;
            string key = GetCacheKey(request);
            string filePath = Path.Combine(_cacheDirectory, $"{key}.osm");

            if (File.Exists(filePath))
            {
                try
                {
                    xmlContent = File.ReadAllText(filePath);
                    if (!string.IsNullOrEmpty(xmlContent) && xmlContent.Contains("<osm"))
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[LocalOsmCache] Failed reading cached file {filePath}: {ex.Message}");
                }
            }

            return false;
        }

        public void SaveToCache(GeoAreaRequest request, string xmlContent)
        {
            if (string.IsNullOrEmpty(xmlContent)) return;

            string key = GetCacheKey(request);
            string filePath = Path.Combine(_cacheDirectory, $"{key}.osm");
            string metaPath = Path.Combine(_cacheDirectory, $"{key}.meta.json");

            try
            {
                File.WriteAllText(filePath, xmlContent, Encoding.UTF8);

                var metadata = new CacheMetadata
                {
                    CacheKey = key,
                    Latitude = request.Latitude,
                    Longitude = request.Longitude,
                    RadiusMeters = request.RadiusMeters,
                    IncludeBuildings = request.IncludeBuildings,
                    CreatedUtc = DateTime.UtcNow.ToString("o"),
                    FileSizeBytes = new FileInfo(filePath).Length
                };

                string metaJson = JsonUtility.ToJson(metadata, true);
                File.WriteAllText(metaPath, metaJson, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LocalOsmCache] Failed writing cache {filePath}: {ex.Message}");
            }
        }

        public bool HasValidCache(GeoAreaRequest request)
        {
            string key = GetCacheKey(request);
            string filePath = Path.Combine(_cacheDirectory, $"{key}.osm");
            return File.Exists(filePath) && new FileInfo(filePath).Length > 100;
        }

        public void ClearCache()
        {
            try
            {
                if (Directory.Exists(_cacheDirectory))
                {
                    var files = Directory.GetFiles(_cacheDirectory);
                    foreach (var f in files)
                    {
                        File.Delete(f);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LocalOsmCache] Failed clearing cache: {ex.Message}");
            }
        }
    }
}
