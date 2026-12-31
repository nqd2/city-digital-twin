using System;
using UnityEngine;

namespace Project.WorldStreaming.Residency
{
    /// <summary>
    /// Frame-time and memory residency caps enforced by <see cref="WorldStreamingController"/>.
    /// </summary>
    [Serializable]
    public struct ChunkResourceBudget
    {
        [Tooltip("Maximum Unity main-thread milliseconds spent uploading chunk meshes per frame.")]
        public float FrameUploadBudgetMs;

        [Tooltip("Maximum concurrent background worker blueprint builds.")]
        public int MaxConcurrentWorkerBuilds;

        [Tooltip("Maximum resident chunks kept alive simultaneously before LRU eviction.")]
        public int MaxResidentChunks;

        [Tooltip("Maximum estimated resident mesh memory in bytes before LRU eviction.")]
        public long MaxResidentMeshBytes;

        [Tooltip("Maximum chunk instances disposed per frame to prevent teardown spikes.")]
        public int MaxDisposalsPerFrame;

        public static ChunkResourceBudget Default => new ChunkResourceBudget
        {
            FrameUploadBudgetMs = 2.0f,
            MaxConcurrentWorkerBuilds = 2,
            MaxResidentChunks = 64,
            MaxResidentMeshBytes = 256L * 1024L * 1024L,
            MaxDisposalsPerFrame = 4
        };

        public void Validate()
        {
            FrameUploadBudgetMs = Mathf.Clamp(FrameUploadBudgetMs, 0.2f, 33.0f);
            MaxConcurrentWorkerBuilds = Math.Max(1, MaxConcurrentWorkerBuilds);
            MaxResidentChunks = Math.Max(1, MaxResidentChunks);
            MaxResidentMeshBytes = Math.Max(1024L * 1024L, MaxResidentMeshBytes);
            MaxDisposalsPerFrame = Math.Max(1, MaxDisposalsPerFrame);
        }
    }
}
