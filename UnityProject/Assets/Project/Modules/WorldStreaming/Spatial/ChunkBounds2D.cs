using System;
using UnityEngine;

namespace Project.WorldStreaming.Spatial
{
    /// <summary>
    /// Axis-aligned 2D chunk bounds on the XZ plane with deterministic half-open [Min, Max) ownership semantics.
    /// A point lying exactly on a shared border belongs exclusively to the higher-index chunk.
    /// </summary>
    public readonly struct ChunkBounds2D : IEquatable<ChunkBounds2D>
    {
        public readonly float MinX;
        public readonly float MaxX;
        public readonly float MinZ;
        public readonly float MaxZ;

        public ChunkBounds2D(float minX, float maxX, float minZ, float maxZ)
        {
            MinX = minX;
            MaxX = maxX;
            MinZ = minZ;
            MaxZ = maxZ;
        }

        public float SizeX => MaxX - MinX;
        public float SizeZ => MaxZ - MinZ;
        public Vector3 Center => new Vector3((MinX + MaxX) * 0.5f, 0f, (MinZ + MaxZ) * 0.5f);

        /// <summary>
        /// Half-open ownership check: MinX &lt;= x &lt; MaxX and MinZ &lt;= z &lt; MaxZ.
        /// </summary>
        public bool ContainsXZ(float x, float z)
        {
            return x >= MinX && x < MaxX && z >= MinZ && z < MaxZ;
        }

        public bool Contains(Vector3 worldPos) => ContainsXZ(worldPos.x, worldPos.z);

        public bool Intersects(ChunkBounds2D other)
        {
            return MinX < other.MaxX && MaxX > other.MinX &&
                   MinZ < other.MaxZ && MaxZ > other.MinZ;
        }

        public ChunkBounds2D Expand(float margin)
        {
            return new ChunkBounds2D(MinX - margin, MaxX + margin, MinZ - margin, MaxZ + margin);
        }

        public float DistanceSqToPointXZ(float x, float z)
        {
            float dx = 0f;
            if (x < MinX) dx = MinX - x;
            else if (x > MaxX) dx = x - MaxX;

            float dz = 0f;
            if (z < MinZ) dz = MinZ - z;
            else if (z > MaxZ) dz = z - MaxZ;

            return dx * dx + dz * dz;
        }

        public bool Equals(ChunkBounds2D other)
        {
            return MinX.Equals(other.MinX) && MaxX.Equals(other.MaxX) &&
                   MinZ.Equals(other.MinZ) && MaxZ.Equals(other.MaxZ);
        }

        public override bool Equals(object obj) => obj is ChunkBounds2D other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = MinX.GetHashCode();
                hash = (hash * 397) ^ MaxX.GetHashCode();
                hash = (hash * 397) ^ MinZ.GetHashCode();
                hash = (hash * 397) ^ MaxZ.GetHashCode();
                return hash;
            }
        }
    }
}
