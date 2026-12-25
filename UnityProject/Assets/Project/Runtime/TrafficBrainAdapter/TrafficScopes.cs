using System;
using BrainFrameWork;
using Project.Traffic.Framework;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Inspector-configurable longitudinal control scope discovered automatically by BrainRuntimeEditor.
    /// </summary>
    [Serializable]
    public sealed class TrafficLongitudinalScope : ConfiguredBrainScope<BrainContext, LongitudinalCommand>
    {
        public TrafficLongitudinalScope()
        {
        }
    }

    /// <summary>
    /// Inspector-configurable lateral control scope discovered automatically by BrainRuntimeEditor.
    /// </summary>
    [Serializable]
    public sealed class TrafficLateralScope : ConfiguredBrainScope<BrainContext, LateralCommand>
    {
        public TrafficLateralScope()
        {
        }
    }

    /// <summary>
    /// Inspector-configurable routing control scope discovered automatically by BrainRuntimeEditor.
    /// </summary>
    [Serializable]
    public sealed class TrafficRoutingScope : ConfiguredBrainScope<BrainContext, RoutingCommand>
    {
        public TrafficRoutingScope()
        {
        }
    }
}
