using Project.Foundation.Spatial;

namespace Project.Map.Cache
{
    /// <summary>
    /// Interface for local OpenStreetMap raw XML caching.
    /// </summary>
    public interface IOsmCache
    {
        string GetCacheKey(GeoAreaRequest request);
        bool TryGetCachedOsm(GeoAreaRequest request, out string xmlContent);
        void SaveToCache(GeoAreaRequest request, string xmlContent);
        bool HasValidCache(GeoAreaRequest request);
        void ClearCache();
    }
}
