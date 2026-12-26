using System;
using System.Collections.Generic;
using Project.Foundation.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Spatial
{
    /// <summary>
    /// Deterministic square metric spatial partition grid on the XZ plane anchored to a single
    /// world <see cref="CoordinateTransform"/>. Default chunk size is 256m x 256m.
    /// </summary>
    public sealed class WorldChunkGrid
    {
        public const float DefaultChunkSizeMeters = 256.0f;

        public float ChunkSizeMeters { get; }
        public CoordinateTransform WorldOrigin { get; }

        public WorldChunkGrid(float chunkSizeMeters = DefaultChunkSizeMeters, CoordinateTransform worldOrigin = null)
        {
            if (float.IsNaN(chunkSizeMeters) || chunkSizeMeters <= 1.0f)
            {
                throw new ArgumentOutOfRangeException(nameof(chunkSizeMeters), "ChunkSizeMeters must be > 1.0m.");
            }

            ChunkSizeMeters = chunkSizeMeters;
            WorldOrigin = worldOrigin;
        }

        public ChunkCoord WorldToChunk(Vector3 worldPos)
        {
            return WorldToChunkXZ(worldPos.x, worldPos.z);
        }

        public ChunkCoord WorldToChunkXZ(float x, float z)
        {
            int cx = Mathf.FloorToInt(x / ChunkSizeMeters);
            int cz = Mathf.FloorToInt(z / ChunkSizeMeters);
            return new ChunkCoord(cx, cz);
        }

        public ChunkBounds2D GetChunkBounds(ChunkCoord coord)
        {
            float minX = coord.X * ChunkSizeMeters;
            float minZ = coord.Z * ChunkSizeMeters;
            return new ChunkBounds2D(minX, minX + ChunkSizeMeters, minZ, minZ + ChunkSizeMeters);
        }

        public Vector3 GetChunkCenter(ChunkCoord coord)
        {
            return new Vector3((coord.X + 0.5f) * ChunkSizeMeters, 0f, (coord.Z + 0.5f) * ChunkSizeMeters);
        }

        /// <summary>
        /// Computes a <see cref="GeoAreaRequest"/> covering the chunk plus an optional halo padding
        /// in meters so Overpass/OSM queries fetch boundary-crossing ways intact.
        /// </summary>
        public GeoAreaRequest BuildGeoAreaRequest(
            ChunkCoord coord,
            float haloPaddingMeters = 32.0f,
            bool includeBuildings = true,
            bool includeVegetation = true,
            string profileId = "Default")
        {
            if (WorldOrigin == null)
            {
                throw new InvalidOperationException("WorldChunkGrid requires a WorldOrigin CoordinateTransform to build geo requests.");
            }

            Vector3 center = GetChunkCenter(coord);
            WorldOrigin.Inverse(center, out double lat, out double lon);
            // Circumradius of the padded square chunk so Overpass bbox covers all 4 corners + halo.
            float halfSide = (ChunkSizeMeters * 0.5f) + Mathf.Max(0f, haloPaddingMeters);
            float circumRadius = halfSide * 1.41421356f;
            return new GeoAreaRequest(lat, lon, circumRadius, includeBuildings, includeVegetation, profileId);
        }

        /// <summary>
        /// Populates <paramref name="results"/> with all chunks within Chebyshev distance &lt;= <paramref name="radiusChunks"/>
        /// in deterministic sorted order.
        /// </summary>
        public void CollectChunksInRadius(ChunkCoord center, int radiusChunks, List<ChunkCoord> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            if (radiusChunks < 0) return;

            for (int x = center.X - radiusChunks; x <= center.X + radiusChunks; x++)
            {
                for (int z = center.Z - radiusChunks; z <= center.Z + radiusChunks; z++)
                {
                    results.Add(new ChunkCoord(x, z));
                }
            }
        }
    }
}
