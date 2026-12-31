using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.Geometry.Core.Common;
using Project.Import.Osm;
using Project.Map.Osm;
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
            _triangulator = triangulator;
        }

        public async Task<ChunkBuildArtifact> BuildAsync(
            ChunkPayload payload,
            ChunkLodLevel targetLod,
            CancellationToken cancellationToken = default,
            bool includeStreets = true)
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
                    bool isLod0 = targetLod == ChunkLodLevel.Lod0;
                    var context = payload.BuildHaloContextNetwork();
                    ChunkBlueprintSet set = isLod0
                        ? ChunkMeshBlueprintGenerator.BuildLod0(
                            payload.OwnedNetwork,
                            context,
                            b.MinX, b.MaxX, b.MinZ, b.MaxZ,
                            cancellationToken,
                            _triangulator)
                        : ChunkMeshBlueprintGenerator.BuildLod1(
                            payload.OwnedNetwork,
                            b.MinX, b.MaxX, b.MinZ, b.MaxZ,
                            cancellationToken,
                            _triangulator, context, includeStreets);

                    cancellationToken.ThrowIfCancellationRequested();
                    if (isLod0 && includeStreets)
                        ChunkMeshBlueprintGenerator.PrepareStreetLots(set, context, b.MinX, b.MaxX, b.MinZ, b.MaxZ);

                    if (payload.RawFeatures != null && payload.RawFeatures.Count > 0)
                    {
                        List<FeatureRenderRequest> requests = ClassifyRawFeatures(payload.RawFeatures, cancellationToken);
                        FeatureMeshBuilder.BuildChunkFeatures(requests, set, isLod0, cancellationToken, _triangulator);
                        set.ComputeMetrics();
                    }

                    return new ChunkBuildArtifact(payload, targetLod, set);
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _concurrencyGate.Release();
            }
        }

        public static List<FeatureRenderRequest> ClassifyRawFeatures(
            IReadOnlyList<LosslessOsmFeatureRecord> rawFeatures,
            CancellationToken cancellationToken = default)
        {
            var requests = new List<FeatureRenderRequest>(rawFeatures.Count);
            for (int i = 0; i < rawFeatures.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LosslessOsmFeatureRecord record = rawFeatures[i];
                if (record == null) continue;

                ClassifiedFeature classified = FeatureClassification.Classify(record);
                requests.Add(ToRenderRequest(classified));
            }
            return requests;
        }

        public static FeatureRenderRequest ToRenderRequest(ClassifiedFeature classified)
        {
            return new FeatureRenderRequest
            {
                OsmKindName = classified.OsmKind.ToString(),
                OsmId = classified.OsmId,
                PartIndex = classified.PartIndex,
                ModelType = (FeatureModelType)(ushort)classified.ModelKind,
                Representation = (FeatureRepresentationType)(byte)classified.RepresentationKind,
                Reason = classified.Reason,
                ExplicitHeightMeters = classified.ExplicitHeightMeters,
                HeightIsExplicit = classified.HeightIsExplicit,
                ExplicitWidthMeters = classified.ExplicitWidthMeters,
                WidthIsExplicit = classified.WidthIsExplicit,
                ExplicitLevels = classified.ExplicitLevels,
                LevelsAreExplicit = classified.LevelsAreExplicit,
                ElevationMeters = classified.ElevationMeters,
                HasShelter = classified.HasShelter,
                OrientationDegrees = classified.OrientationDegrees,
                HasOrientation = classified.HasOrientation,
                IsLinearOrArea = classified.IsLinearOrArea,
                Layer = classified.Layer,
                ColorHexOrKey = classified.ColorHexOrKey,
                Rings = classified.Rings,
                RingRoles = classified.RingRoles
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _concurrencyGate.Dispose();
        }
    }
}
