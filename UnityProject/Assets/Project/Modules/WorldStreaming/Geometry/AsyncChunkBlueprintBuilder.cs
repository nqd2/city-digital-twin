using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Geometry.Core.Common;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;

namespace Project.WorldStreaming.Geometry
{
    public sealed class ChunkBuildArtifact
    {
        public ChunkPayload Payload { get; }
        public ChunkLodLevel TargetLod { get; }
        public ChunkBlueprintSet Blueprints { get; }

        public ChunkBuildArtifact(ChunkPayload payload, ChunkLodLevel targetLod, ChunkBlueprintSet blueprints)
        {
            Payload = payload;
            TargetLod = targetLod;
            Blueprints = blueprints;
        }
    }

    /// <summary>
    /// Concurrency-capped background worker pipeline that executes pure C# <see cref="ChunkMeshBlueprintGenerator"/>
    /// off the Unity main thread with cooperative cancellation.
    /// </summary>
    public sealed class AsyncChunkBlueprintBuilder : IDisposable
    {
        private readonly SemaphoreSlim _concurrencyGate;
        private readonly IPolygonTriangulator2D _triangulator;
        private bool _disposed;

        public int MaxConcurrentBuilds { get; }

        public AsyncChunkBlueprintBuilder(int maxConcurrentBuilds = 2, IPolygonTriangulator2D triangulator = null)
        {
            MaxConcurrentBuilds = Math.Max(1, maxConcurrentBuilds);
            _concurrencyGate = new SemaphoreSlim(MaxConcurrentBuilds, MaxConcurrentBuilds);
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
        }

        public async Task<ChunkBuildArtifact> BuildAsync(
            ChunkPayload payload,
            ChunkLodLevel targetLod,
            CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AsyncChunkBlueprintBuilder));
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (targetLod == ChunkLodLevel.Unloaded)
                throw new ArgumentException("TargetLod must be Lod0 or Lod1.", nameof(targetLod));

            await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var b = payload.Bounds;
                    ChunkBlueprintSet set = targetLod == ChunkLodLevel.Lod0
                        ? ChunkMeshBlueprintGenerator.BuildLod0(
                            payload.OwnedNetwork,
                            payload.BuildHaloContextNetwork(),
                            b.MinX, b.MaxX, b.MinZ, b.MaxZ,
                            cancellationToken,
                            _triangulator)
                        : ChunkMeshBlueprintGenerator.BuildLod1(
                            payload.OwnedNetwork,
                            b.MinX, b.MaxX, b.MinZ, b.MaxZ,
                            cancellationToken,
                            _triangulator);

                    return new ChunkBuildArtifact(payload, targetLod, set);
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _concurrencyGate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _concurrencyGate.Dispose();
        }
    }
}
