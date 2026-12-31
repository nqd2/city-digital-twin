using System;
using UnityEngine;

namespace Project.WorldStreaming.Scheduling
{
    /// <summary>
    /// Hysteresis-guarded ring radii and velocity prefetch settings for visual chunk streaming
    /// and independent traffic simulation residency.
    /// </summary>
    [Serializable]
    public struct ChunkResidencyPolicy
    {
        [Tooltip("Distance from anchor within which chunks enter LOD0 (full detail).")]
        public float Lod0RadiusMeters;

        [Tooltip("Distance from anchor within which chunks enter LOD1 (batched proxy).")]
        public float Lod1RadiusMeters;

        [Tooltip("Extra exit distance margin preventing thrashing when hovering near a ring edge.")]
        public float HysteresisMarginMeters;

        [Tooltip("Seconds of velocity lookahead used for predictive chunk prefetching.")]
        public float PrefetchLookaheadSeconds;

        [Tooltip("Minimum horizontal anchor speed (m/s) before predictive prefetch bias activates.")]
        public float PrefetchMinSpeedMps;

        [Tooltip("Priority score reduction (higher priority) applied to chunks aligned with travel direction.")]
        public float PrefetchPriorityBonus;

        [Tooltip("Distance from anchor within which chunks enter the active traffic simulation window.")]
        public float SimEnterRadiusMeters;

        [Tooltip("Distance from anchor beyond which chunks leave the active traffic simulation window.")]
        public float SimExitRadiusMeters;

        public static ChunkResidencyPolicy Default => new ChunkResidencyPolicy
        {
            Lod0RadiusMeters = 320f,
            Lod1RadiusMeters = 768f,
            HysteresisMarginMeters = 48f,
            PrefetchLookaheadSeconds = 3.0f,
            PrefetchMinSpeedMps = 4.0f,
            PrefetchPriorityBonus = 180f,
            SimEnterRadiusMeters = 384f,
            SimExitRadiusMeters = 460f
        };

        public void Validate()
        {
            Lod0RadiusMeters = Mathf.Max(32f, Lod0RadiusMeters);
            Lod1RadiusMeters = Mathf.Max(Lod0RadiusMeters, Lod1RadiusMeters);
            HysteresisMarginMeters = Mathf.Max(0f, HysteresisMarginMeters);
            PrefetchLookaheadSeconds = Mathf.Clamp(PrefetchLookaheadSeconds, 0f, 15f);
            PrefetchMinSpeedMps = Mathf.Max(0.5f, PrefetchMinSpeedMps);
            PrefetchPriorityBonus = Mathf.Max(0f, PrefetchPriorityBonus);
            SimEnterRadiusMeters = Mathf.Max(32f, SimEnterRadiusMeters);
            SimExitRadiusMeters = Mathf.Max(SimEnterRadiusMeters + HysteresisMarginMeters, SimExitRadiusMeters);
        }
    }
}
