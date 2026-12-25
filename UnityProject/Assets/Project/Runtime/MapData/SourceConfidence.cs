namespace Project.Runtime.MapData
{
    /// <summary>
    /// Provenance tracking for road attributes to avoid silent heuristic inferences.
    /// </summary>
    public enum SourceConfidence : byte
    {
        /// <summary>
        /// Explicitly tagged in source OpenStreetMap element (e.g. lanes=3, maxspeed=50).
        /// </summary>
        Explicit = 0,

        /// <summary>
        /// Inferred using highway classification, regional profile, or geometry heuristics.
        /// </summary>
        Inferred = 1,

        /// <summary>
        /// Overridden manually by user configuration or editor profile rules.
        /// </summary>
        Overridden = 2
    }
}
