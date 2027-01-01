using System;
using System.Collections.Generic;
using Project.Foundation.Rendering;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Scheduling
{
    public readonly struct ChunkScheduleRequest : IComparable<ChunkScheduleRequest>
    {
        public readonly ChunkCoord Coord;
        public readonly ChunkLodLevel TargetLod;
        public readonly float PriorityScore; // Lower = higher priority

        public ChunkScheduleRequest(ChunkCoord coord, ChunkLodLevel targetLod, float priorityScore)
        {
            Coord = coord;
            TargetLod = targetLod;
            PriorityScore = priorityScore;
        }

        public int CompareTo(ChunkScheduleRequest other)
        {
            int cmp = PriorityScore.CompareTo(other.PriorityScore);
            return cmp != 0 ? cmp : Coord.CompareTo(other.Coord);
        }
    }

    public sealed class ChunkSchedulePlan
    {
        public readonly List<ChunkScheduleRequest> DesiredActive = new List<ChunkScheduleRequest>();
        public readonly List<ChunkCoord> ToUnload = new List<ChunkCoord>();

        public void Clear()
        {
            DesiredActive.Clear();
            ToUnload.Clear();
        }
    }

    /// <summary>
    /// Pure deterministic chunk scheduler supporting hysteresis LOD bands and velocity-projected
    /// predictive prefetch along the anchor's travel vector.
    /// </summary>
    public sealed class ChunkPriorityScheduler
    {
        public const float AltitudeLodGraceMeters = 25f;

        private readonly List<ChunkCoord> _candidateScratch = new List<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _evaluatedScratch = new HashSet<ChunkCoord>();

        public static ChunkLodLevel EvaluateDesiredLod(
            ChunkCoord coord,
            ChunkLodLevel currentLod,
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy)
        {
            float distXZ = ComputeEffectiveDistanceXZ(coord, anchor, grid, in policy);
            float altitude = Mathf.Max(0f, anchor.Position.y - AltitudeLodGraceMeters);
            float distLod0 = altitude > 0f ? Mathf.Sqrt(distXZ * distXZ + altitude * altitude) : distXZ;

            float lod0Enter = policy.Lod0RadiusMeters;
            float lod0Exit = policy.Lod0RadiusMeters + policy.HysteresisMarginMeters;
            float lod1Enter = policy.Lod1RadiusMeters;
            float lod1Exit = policy.Lod1RadiusMeters + policy.HysteresisMarginMeters;

            switch (currentLod)
            {
                case ChunkLodLevel.Lod0:
                    if (distLod0 <= lod0Exit) return ChunkLodLevel.Lod0;
                    return distXZ <= lod1Exit ? ChunkLodLevel.Lod1 : ChunkLodLevel.Unloaded;

                case ChunkLodLevel.Lod1:
                    if (distLod0 <= lod0Enter) return ChunkLodLevel.Lod0;
                    return distXZ <= lod1Exit ? ChunkLodLevel.Lod1 : ChunkLodLevel.Unloaded;

                default: // Unloaded
                    if (distLod0 <= lod0Enter) return ChunkLodLevel.Lod0;
                    return distXZ <= lod1Enter ? ChunkLodLevel.Lod1 : ChunkLodLevel.Unloaded;
            }
        }

        public static float ComputePriorityScore(
            ChunkCoord coord,
            ChunkLodLevel targetLod,
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy)
        {
            Vector3 center = grid.GetChunkCenter(coord);
            float dx = center.x - anchor.Position.x;
            float dz = center.z - anchor.Position.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);

            float score = dist;

            // Prioritize LOD0 over LOD1 at comparable distance
            if (targetLod == ChunkLodLevel.Lod0)
            {
                score -= 64f;
            }

            // FOV-prioritized streaming: chunks inside the active camera frustum load and upgrade to LOD0 first;
            // chunks strictly behind the camera wait behind visible chunks.
            var cullCtx = CameraCullingContext.Current;
            if (cullCtx != null && cullCtx.IsValid)
            {
                float half = grid.ChunkSizeMeters * 0.5f;
                bool inFov = cullCtx.TestAabbInCameraFrustum(
                    new Vector3(center.x, 30f, center.z),
                    new Vector3(half, 60f, half),
                    pad: 8f);
                score += inFov ? -130f : 90f;
            }

            // Velocity-projected predictive prefetch bonus
            Vector2 velXZ = new Vector2(anchor.Velocity.x, anchor.Velocity.z);
            float speed = velXZ.magnitude;
            if (speed >= policy.PrefetchMinSpeedMps && dist > 1e-3f)
            {
                Vector2 velDir = velXZ / speed;
                Vector2 toChunk = new Vector2(dx, dz) / dist;
                float alignment = Vector2.Dot(velDir, toChunk); // [-1, +1]
                if (alignment > 0f)
                {
                    score -= alignment * policy.PrefetchPriorityBonus;
                }
            }

            return score;
        }

        public void BuildPlan(
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy,
            IReadOnlyDictionary<ChunkCoord, ChunkLodLevel> currentStates,
            Func<ChunkCoord, bool> canProvideChunk,
            ChunkSchedulePlan plan)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            plan.Clear();
            _evaluatedScratch.Clear();

            ChunkCoord anchorChunk = grid.WorldToChunk(anchor.Position);
            float maxQueryRadius = policy.Lod1RadiusMeters + policy.HysteresisMarginMeters +
                                   ComputePrefetchReach(anchor, in policy) + grid.ChunkSizeMeters;
            int radiusChunks = Mathf.Clamp(Mathf.CeilToInt(maxQueryRadius / grid.ChunkSizeMeters), 1, 64);

            grid.CollectChunksInRadius(anchorChunk, radiusChunks, _candidateScratch);

            for (int i = 0; i < _candidateScratch.Count; i++)
            {
                ChunkCoord coord = _candidateScratch[i];
                _evaluatedScratch.Add(coord);

                ChunkLodLevel currentLod = currentStates != null && currentStates.TryGetValue(coord, out var state)
                    ? state
                    : ChunkLodLevel.Unloaded;

                ChunkLodLevel desired = EvaluateDesiredLod(coord, currentLod, anchor, grid, in policy);
                if (desired == ChunkLodLevel.Unloaded)
                {
                    if (currentLod != ChunkLodLevel.Unloaded)
                    {
                        plan.ToUnload.Add(coord);
                    }
                    continue;
                }

                if (canProvideChunk != null && !canProvideChunk(coord))
                {
                    continue;
                }

                float priority = ComputePriorityScore(coord, desired, anchor, grid, in policy);
                plan.DesiredActive.Add(new ChunkScheduleRequest(coord, desired, priority));
            }

            // Any currently tracked chunk outside the candidate scan radius must unload.
            if (currentStates != null)
            {
                foreach (var kv in currentStates)
                {
                    if (kv.Value != ChunkLodLevel.Unloaded && !_evaluatedScratch.Contains(kv.Key))
                    {
                        plan.ToUnload.Add(kv.Key);
                    }
                }
            }

            plan.DesiredActive.Sort();
            plan.ToUnload.Sort();
        }

        private static float ComputeEffectiveDistanceXZ(
            ChunkCoord coord,
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy)
        {
            ChunkBounds2D bounds = grid.GetChunkBounds(coord);
            float distNow = Mathf.Sqrt(bounds.DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));

            Vector2 velXZ = new Vector2(anchor.Velocity.x, anchor.Velocity.z);
            float speed = velXZ.magnitude;
            if (speed < policy.PrefetchMinSpeedMps || policy.PrefetchLookaheadSeconds <= 0f)
            {
                return distNow;
            }

            float reach = Mathf.Min(speed * policy.PrefetchLookaheadSeconds, policy.Lod1RadiusMeters);
            Vector2 dir = velXZ / speed;
            Vector3 predicted = anchor.Position + new Vector3(dir.x, 0f, dir.y) * reach;
            float distAhead = Mathf.Sqrt(bounds.DistanceSqToPointXZ(predicted.x, predicted.z));
            return Mathf.Min(distNow, distAhead);
        }

        private static float ComputePrefetchReach(StreamingAnchorState anchor, in ChunkResidencyPolicy policy)
        {
            Vector2 velXZ = new Vector2(anchor.Velocity.x, anchor.Velocity.z);
            float speed = velXZ.magnitude;
            if (speed < policy.PrefetchMinSpeedMps || policy.PrefetchLookaheadSeconds <= 0f) return 0f;
            return Mathf.Min(speed * policy.PrefetchLookaheadSeconds, policy.Lod1RadiusMeters);
        }
    }
}
