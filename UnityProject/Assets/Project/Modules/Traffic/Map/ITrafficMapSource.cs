namespace Project.Traffic
{
    /// <summary>
    /// Map-agnostic source interface that produces a TrafficMapDescriptor
    /// for TrafficGraphBuilder and TrafficSimulationEngine.
    /// </summary>
    public interface ITrafficMapSource
    {
        TrafficMapDescriptor BuildMapDescriptor();
    }
}
