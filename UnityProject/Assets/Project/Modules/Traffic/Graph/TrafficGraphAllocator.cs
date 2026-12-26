using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 6a of TrafficGraphBuilder: allocates unmanaged TrafficGraphData buffers,
    /// copies flattened centerlines/transitions/curves, links nearby multi-node junctions (<16m),
    /// and delegates lane classification & reachability allocation to LaneReachabilityClassifier.
    /// </summary>
    internal static class TrafficGraphAllocator
    {
        public static TrafficGraphData Allocate(
            TrafficMapDescriptor mapDescriptor,
            Allocator allocator,
            in GraphIndexTable index,
            in LaneAdjacencyTable adjacency,
            in JunctionApproachTable approaches,
            in LaneCenterlineTable centerlines,
            in LaneTransitionTable transitions)
        {
            int laneCount = index.LaneCount;
            int segCount = index.SegmentCount;
            int juncCount = index.JunctionCount;

            var graph = new TrafficGraphData
            {
                OriginLatitude = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginLatitude : 0.0,
                OriginLongitude = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginLongitude : 0.0,
                OriginElevation = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginElevation : 0.0,
                ScaleCorrection = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.ScaleCorrection : 1.0f,
                BoundsMin = mapDescriptor.Metadata != null ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.min : float3.zero,
                BoundsMax = mapDescriptor.Metadata != null ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.max : float3.zero,
                SegmentCount = segCount,
                Lanes = new NativeArray<LaneData>(laneCount, allocator),
                LaneCenterlinePoints = new NativeArray<float3>(centerlines.AllCenterlinePts.Count, allocator),
                LaneCenterlineCumDist = new NativeArray<float>(centerlines.AllCenterlineCum.Count, allocator),
                Transitions = new NativeArray<LaneTransition>(transitions.AllTransitions.Count, allocator),
                TransitionCurvePoints = new NativeArray<float3>(transitions.AllCurvePts.Count, allocator),
                TransitionCurveCumDist = new NativeArray<float>(transitions.AllCurveCum.Count, allocator),
                Junctions = new NativeArray<JunctionData>(juncCount, allocator)
            };

            for (int i = 0; i < centerlines.AllCenterlinePts.Count; i++)
            {
                graph.LaneCenterlinePoints[i] = centerlines.AllCenterlinePts[i];
                graph.LaneCenterlineCumDist[i] = centerlines.AllCenterlineCum[i];
            }

            for (int i = 0; i < transitions.AllTransitions.Count; i++)
            {
                graph.Transitions[i] = transitions.AllTransitions[i];
            }

            for (int i = 0; i < transitions.AllCurvePts.Count; i++)
            {
                graph.TransitionCurvePoints[i] = transitions.AllCurvePts[i];
                graph.TransitionCurveCumDist[i] = transitions.AllCurveCum[i];
            }

            // Flatten junction incoming lanes and transition lists
            var flatJuncInc = new List<int>();
            var flatJuncTrans = new List<int>();
            int signaledCount = 0;

            for (int j = 0; j < juncCount; j++)
            {
                var srcJunc = mapDescriptor.Junctions[j];
                int incStart = flatJuncInc.Count;
                flatJuncInc.AddRange(approaches.JunctionIncomingList[j]);

                int trStart = flatJuncTrans.Count;
                flatJuncTrans.AddRange(transitions.JuncTransLists[j]);

                int signalIndex = -1;
                if (srcJunc.ControlKind == TrafficControlKind.TrafficSignal && approaches.JunctionIncomingList[j].Count > 0)
                {
                    signalIndex = signaledCount++;
                }

                // Find closest same-layer nearby junction within 16m (for complex multi-node intersections)
                int nearbyJunc = -1;
                float bestNearbySq = 16f * 16f;
                float3 jPos = (float3)srcJunc.Position;
                for (int o = 0; o < juncCount; o++)
                {
                    if (o == j) continue;
                    var otherJ = mapDescriptor.Junctions[o];
                    if (otherJ == null || otherJ.Layer != srcJunc.Layer) continue;
                    float dSq = math.distancesq(jPos.xz, ((float3)otherJ.Position).xz);
                    if (dSq < bestNearbySq)
                    {
                        bestNearbySq = dSq;
                        nearbyJunc = o;
                    }
                }

                graph.Junctions[j] = new JunctionData
                {
                    JunctionIndex = j,
                    JunctionId = srcJunc.JunctionId,
                    OsmNodeId = srcJunc.OsmNodeId,
                    Position = jPos,
                    Layer = srcJunc.Layer,
                    ControlType = (byte)srcJunc.ControlKind,
                    SignalCycleTime = srcJunc.SignalCycleTime > 0f ? srcJunc.SignalCycleTime : 60f,
                    SignalIndex = signalIndex,
                    PhaseCount = approaches.JunctionPhaseCount[j],
                    TransitionStart = trStart,
                    TransitionCount = transitions.JuncTransLists[j].Count,
                    IncomingLaneStart = incStart,
                    IncomingLaneCount = approaches.JunctionIncomingList[j].Count,
                    NearbyJunctionIndex = nearbyJunc
                };
            }

            graph.SignaledJunctionCount = signaledCount;
            graph.JunctionIncomingLanes = new NativeArray<int>(flatJuncInc.Count, allocator);
            for (int i = 0; i < flatJuncInc.Count; i++) graph.JunctionIncomingLanes[i] = flatJuncInc[i];

            graph.JunctionTransitionIndices = new NativeArray<int>(flatJuncTrans.Count, allocator);
            for (int i = 0; i < flatJuncTrans.Count; i++) graph.JunctionTransitionIndices[i] = flatJuncTrans[i];

            LaneReachabilityClassifier.PopulateLanesAndReachability(
                graph,
                mapDescriptor,
                allocator,
                in index,
                in adjacency,
                in approaches,
                in centerlines,
                in transitions);

            return graph;
        }
    }
}
