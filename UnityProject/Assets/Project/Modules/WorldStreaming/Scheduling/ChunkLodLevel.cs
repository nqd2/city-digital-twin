namespace Project.WorldStreaming.Scheduling
{
    /// <summary>
    /// Visual residency level for a streamed chunk.
    /// </summary>
    public enum ChunkLodLevel : byte
    {
        /// <summary>Not resident in scene (disposed).</summary>
        Unloaded = 0,

        /// <summary>Mid-distance batched proxy geometry (simplified road ribbons + single combined building proxy mesh, no markings/sidewalks/trees/colliders).</summary>
        Lod1 = 1,

        /// <summary>Full near-field detail (roads, markings, sidewalks/kerbs, hybrid buildings, trees, environment).</summary>
        Lod0 = 2
    }
}
