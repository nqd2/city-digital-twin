using System;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Topology
{
    /// <summary>
    /// Represents a cross-chunk road endpoint connecting a segment owned by <see cref="SegmentOwnerChunk"/>
    /// to a canonical junction owned by <see cref="JunctionOwnerChunk"/> (or external to the segment's chunk).
    /// </summary>
    public readonly struct BoundaryPort : IEquatable<BoundaryPort>
    {
        public readonly ulong JunctionId;
        public readonly long SegmentId;
        public readonly ChunkCoord SegmentOwnerChunk;
        public readonly ChunkCoord JunctionOwnerChunk;
        public readonly bool IsStitched;

        public BoundaryPort(
            ulong junctionId,
            long segmentId,
            ChunkCoord segmentOwnerChunk,
            ChunkCoord junctionOwnerChunk,
            bool isStitched)
        {
            JunctionId = junctionId;
            SegmentId = segmentId;
            SegmentOwnerChunk = segmentOwnerChunk;
            JunctionOwnerChunk = junctionOwnerChunk;
            IsStitched = isStitched;
        }

        public bool Equals(BoundaryPort other)
        {
            return JunctionId == other.JunctionId &&
                   SegmentId == other.SegmentId &&
                   SegmentOwnerChunk == other.SegmentOwnerChunk &&
                   JunctionOwnerChunk == other.JunctionOwnerChunk &&
                   IsStitched == other.IsStitched;
        }

        public override bool Equals(object obj) => obj is BoundaryPort other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = JunctionId.GetHashCode();
                hash = (hash * 397) ^ SegmentId.GetHashCode();
                hash = (hash * 397) ^ SegmentOwnerChunk.GetHashCode();
                hash = (hash * 397) ^ JunctionOwnerChunk.GetHashCode();
                return hash;
            }
        }
    }
}
