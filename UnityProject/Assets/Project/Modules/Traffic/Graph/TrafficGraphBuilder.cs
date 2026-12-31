using System;
using Unity.Collections;

namespace Project.Traffic
{
    /// <summary>
    /// Clean-room compiler converting a map-agnostic TrafficMapDescriptor (or ITrafficMapSource)
    /// into an unmanaged, Burst-ready TrafficGraphData via a linear 6-stage pipeline:
    ///   1. TrafficGraphIndexBuilder    — contiguous ID maps, junction lookups, vehicular flags
    ///   2. LaneAdjacencyBuilder        — same-direction left/right neighbor links & group ranks
    ///   3. JunctionApproachClassifier  — opposing heading-axis clustering into signal groups (0..3)
    ///   4a. LaneCenterlineBuilder      — junction setback trimming & same-axis width tapering
    ///   4b. LaneTransitionBuilder      — legal turn pruning, fallbacks & Bezier curve synthesis
    ///   5. TransitionConflictBuilder   — 2D XZ conflict bitmask population
    ///   6. TrafficGraphAllocator       — unmanaged NativeArray allocation & DeadEndTrap reachability
    /// </summary>
    public static class TrafficGraphBuilder
    {
        public static bool IsNonVehicularRoadClass(TrafficRoadClass rc)
        {
            return rc == TrafficRoadClass.Footway ||
                   rc == TrafficRoadClass.Pedestrian ||
                   rc == TrafficRoadClass.Cycleway;
        }

        public static TrafficGraphData Build(ITrafficMapSource mapSource, Allocator allocator = Allocator.Persistent)
        {
            if (mapSource == null)
            {
                throw new ArgumentNullException(nameof(mapSource), "Cannot build TrafficGraphData from null ITrafficMapSource.");
            }
            return Build(mapSource.BuildMapDescriptor(), allocator);
        }

        public static TrafficGraphData Build(TrafficMapDescriptor mapDescriptor, Allocator allocator = Allocator.Persistent)
        {
            if (mapDescriptor == null)
            {
                throw new ArgumentNullException(nameof(mapDescriptor), "Cannot build TrafficGraphData from null TrafficMapDescriptor.");
            }

            GraphIndexTable index = TrafficGraphIndexBuilder.Build(mapDescriptor);
            LaneAdjacencyTable adjacency = LaneAdjacencyBuilder.Build(mapDescriptor, in index);
            JunctionApproachTable approaches = JunctionApproachClassifier.Build(mapDescriptor, in index);
            LaneCenterlineTable centerlines = LaneCenterlineBuilder.Build(mapDescriptor, in index, in adjacency, in approaches);
            LaneTransitionTable transitions = LaneTransitionBuilder.Build(mapDescriptor, in index, in adjacency, in approaches, in centerlines);
            TransitionConflictBuilder.Populate(index.JunctionCount, in transitions);

            return TrafficGraphAllocator.Allocate(
                mapDescriptor,
                allocator,
                in index,
                in adjacency,
                in approaches,
                in centerlines,
                in transitions);
        }
    }
}
