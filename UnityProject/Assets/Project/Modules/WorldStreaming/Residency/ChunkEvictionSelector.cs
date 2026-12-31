using System;
using System.Collections.Generic;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Residency
{
    /// <summary>
    /// Immutable snapshot of a resident chunk's eviction-priority attributes.
    /// </summary>
    internal readonly struct ChunkEvictionCandidate
    {
        public readonly ChunkCoord Coord;
        public readonly bool IsDesired;
        public readonly bool IsVisible;
        public readonly ChunkLodLevel Lod;
        public readonly long LastTouchedTick;

        public ChunkEvictionCandidate(
            ChunkCoord coord,
            bool isDesired,
            bool isVisible,
            ChunkLodLevel lod,
            long lastTouchedTick)
        {
            Coord = coord;
            IsDesired = isDesired;
            IsVisible = isVisible;
            Lod = lod;
            LastTouchedTick = lastTouchedTick;
        }
    }

    /// <summary>
    /// Stateless deterministic LRU eviction-priority policy for resident chunks.
    /// Eviction order: non-desired first, then behind-camera (non-visible) before visible,
    /// then lower detail (LOD1 before LOD0), then oldest <see cref="ChunkEvictionCandidate.LastTouchedTick"/>,
    /// with coordinate comparison as deterministic tie-breaker.
    /// </summary>
    internal static class ChunkEvictionSelector
    {
        public static bool ExceedsBudget(
            int residentCount,
            long estimatedResidentBytes,
            in ChunkResourceBudget budget)
        {
            return residentCount > 1 &&
                   (residentCount > budget.MaxResidentChunks ||
                    estimatedResidentBytes > budget.MaxResidentMeshBytes);
        }

        public static bool ShouldEvictBefore(
            in ChunkEvictionCandidate candidate,
            in ChunkEvictionCandidate currentBest)
        {
            if (candidate.IsDesired != currentBest.IsDesired)
                return !candidate.IsDesired;
            if (candidate.IsVisible != currentBest.IsVisible)
                return !candidate.IsVisible;
            if (candidate.Lod != currentBest.Lod)
                return candidate.Lod < currentBest.Lod;
            if (candidate.LastTouchedTick != currentBest.LastTouchedTick)
                return candidate.LastTouchedTick < currentBest.LastTouchedTick;
            return candidate.Coord.CompareTo(currentBest.Coord) < 0;
        }

        public static bool TrySelectVictim(
            IReadOnlyList<ChunkEvictionCandidate> candidates,
            ChunkCoord protectedAnchorChunk,
            out ChunkCoord victimCoord)
        {
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));

            bool hasVictim = false;
            ChunkEvictionCandidate best = default;

            for (int i = 0; i < candidates.Count; i++)
            {
                ChunkEvictionCandidate candidate = candidates[i];
                if (candidate.Coord == protectedAnchorChunk) continue;
                if (!hasVictim || ShouldEvictBefore(in candidate, in best))
                {
                    best = candidate;
                    hasVictim = true;
                }
            }

            victimCoord = hasVictim ? best.Coord : default;
            return hasVictim;
        }
    }
}
