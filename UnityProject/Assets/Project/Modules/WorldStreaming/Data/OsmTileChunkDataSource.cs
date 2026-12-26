using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Asynchronous <see cref="IChunkDataSource"/> backed by <see cref="IOsmDataProvider"/>
    /// (e.g. <see cref="OverpassClient"/> + <c>LocalOsmCache</c>) and <see cref="OsmImportService"/>.
    /// Projects every fetched tile into the grid's shared <see cref="CoordinateTransform"/> and extracts
    /// strictly single-owner features plus 1-ring boundary halo.
    /// </summary>
    public sealed class OsmTileChunkDataSource : IChunkDataSource
    {
        private readonly IOsmDataProvider _osmProvider;
        private readonly OsmImportService _importService;
        private readonly float _haloPaddingMeters;
        private readonly bool _includeBuildings;
        private readonly bool _includeVegetation;
        private readonly string _profileId;

        public WorldChunkGrid Grid { get; }

        public OsmTileChunkDataSource(
            WorldChunkGrid grid,
            IOsmDataProvider osmProvider,
            OsmImportService importService = null,
            float haloPaddingMeters = 48.0f,
            bool includeBuildings = true,
            bool includeVegetation = true,
            string profileId = "Default")
        {
            Grid = grid ?? throw new ArgumentNullException(nameof(grid));
            if (grid.WorldOrigin == null)
            {
                throw new ArgumentException("WorldChunkGrid must have a non-null WorldOrigin for OsmTileChunkDataSource.", nameof(grid));
            }

            _osmProvider = osmProvider ?? throw new ArgumentNullException(nameof(osmProvider));
            _importService = importService ?? new OsmImportService();
            _haloPaddingMeters = Math.Max(0f, haloPaddingMeters);
            _includeBuildings = includeBuildings;
            _includeVegetation = includeVegetation;
            _profileId = string.IsNullOrEmpty(profileId) ? "Default" : profileId;
        }

        public bool CanProvideChunk(ChunkCoord coord) => true;

        public async Task<ChunkPayload> LoadChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            GeoAreaRequest request = Grid.BuildGeoAreaRequest(
                coord,
                _haloPaddingMeters,
                _includeBuildings,
                _includeVegetation,
                _profileId);

            string xml = await _osmProvider.FetchOsmDataAsync(request, progress: null, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(xml))
            {
                return new ChunkPayload(coord, Grid.GetChunkBounds(coord), new RoadNetworkData());
            }

            RoadNetworkData tileNetwork = _importService.ImportXml(xml, request, Grid.WorldOrigin);
            cancellationToken.ThrowIfCancellationRequested();

            return RoadNetworkPartitionSource.ExtractSingleChunk(tileNetwork, Grid, coord);
        }
    }
}
