using System.Threading;
using System.Threading.Tasks;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Asynchronous provider of single-owner <see cref="ChunkPayload"/> slices for a <see cref="WorldChunkGrid"/>.
    /// Implementations may partition an in-memory/local <c>RoadNetworkData</c> deterministically
    /// or fetch/cache OSM tiles on demand.
    /// </summary>
    public interface IChunkDataSource
    {
        WorldChunkGrid Grid { get; }

        /// <summary>
        /// Fast synchronous hint indicating whether this source may have data for <paramref name="coord"/>.
        /// Offline partition sources return false outside their dataset footprint; live sources return true.
        /// </summary>
        bool CanProvideChunk(ChunkCoord coord);

        /// <summary>
        /// Loads the canonical single-owner payload + 1-ring boundary halo for <paramref name="coord"/>.
        /// Must be safe to invoke from a background worker thread.
        /// </summary>
        Task<ChunkPayload> LoadChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default);
    }
}
