using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Foundation.Spatial;

namespace Project.Map.Client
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
    /// Contract for retrieving raw OpenStreetMap XML data for a geographic area.
    /// </summary>
    public interface IOsmDataProvider
    {
        Task<string> FetchOsmDataAsync(GeoAreaRequest request, IProgress<float> progress = null, CancellationToken cancellationToken = default);
    }
}
