using System;

namespace Project.WorldStreaming.Spatial
{
    /// <summary>
    /// Immutable 2D integer grid coordinate identifying a square world streaming chunk on the XZ plane.
    /// Completely independent of Voronoi simulation regions.
    /// </summary>
    [Serializable]
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>, IComparable<ChunkCoord>
    {
        public readonly int X;
        public readonly int Z;

        public ChunkCoord(int x, int z)
        {
            X = x;
            Z = z;
        }

        public int ChebyshevDistanceTo(ChunkCoord other)
        {
            int dx = Math.Abs(X - other.X);
            int dz = Math.Abs(Z - other.Z);
            return dx > dz ? dx : dz;
        }

        public int ManhattanDistanceTo(ChunkCoord other)
        {
            return Math.Abs(X - other.X) + Math.Abs(Z - other.Z);
        }

        public float EuclideanDistanceSqTo(ChunkCoord other)
        {
            float dx = X - other.X;
            float dz = Z - other.Z;
            return dx * dx + dz * dz;
        }

        public ChunkCoord Offset(int dx, int dz) => new ChunkCoord(X + dx, Z + dz);

        public bool Equals(ChunkCoord other) => X == other.X && Z == other.Z;

        public override bool Equals(object obj) => obj is ChunkCoord other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (X * 397) ^ Z;
            }
        }

        public int CompareTo(ChunkCoord other)
        {
            int cmp = X.CompareTo(other.X);
            return cmp != 0 ? cmp : Z.CompareTo(other.Z);
        }

        public static bool operator ==(ChunkCoord left, ChunkCoord right) => left.Equals(right);
        public static bool operator !=(ChunkCoord left, ChunkCoord right) => !left.Equals(right);

        public override string ToString() => $"({X},{Z})";
    }
}
