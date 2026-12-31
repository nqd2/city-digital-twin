namespace Project.Traffic
{
    /// <summary>
    /// Stage 5 of TrafficGraphBuilder: precomputes 2D XZ conflict bitmasks between transitions
    /// sharing a junction via TrafficJunctionAnalyzer.
    /// </summary>
    internal static class TransitionConflictBuilder
    {
        public static void Populate(int junctionCount, in LaneTransitionTable transitions)
        {
            TrafficJunctionAnalyzer.PopulateConflictMasks(
                junctionCount,
                transitions.JuncTransLists,
                transitions.AllTransitions,
                transitions.AllCurvePts);
        }
    }
}
