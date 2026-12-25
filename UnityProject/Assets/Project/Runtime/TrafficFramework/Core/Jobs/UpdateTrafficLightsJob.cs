using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Stage 2 (Burst Parallel):
    /// Advances signaled junctions through Green -> Yellow -> AllRed -> Next Phase.
    /// Supports both Fixed-Time and TM:PE-inspired Adaptive Flow/Wait switching (TimedTrafficLightsStep).
    /// </summary>
    [BurstCompile]
    public struct UpdateTrafficLightsJob : IJobParallelFor
    {
        public float DeltaTime;
        public byte EnableAdaptiveSignals;
        public float MinGreenTime;
        public float MaxGreenTime;
        public float YellowTime;
        public float AllRedTime;
        public float WaitFlowBalance;

        [ReadOnly] public NativeArray<JunctionData> Junctions;
        [ReadOnly] public NativeArray<int> JunctionIncomingLanes;
        [ReadOnly] public NativeArray<LaneData> Lanes;
        [ReadOnly] public NativeArray<LaneTrafficStats> LaneStats;

        public NativeArray<JunctionLightState> JunctionLights;

        public void Execute(int signalIdx)
        {
            JunctionLightState light = JunctionLights[signalIdx];
            if (light.PhaseCount <= 1)
            {
                light.PhaseElapsed += DeltaTime;
                light.CurrentColor = (byte)SignalColor.Green;
                JunctionLights[signalIdx] = light;
                return;
            }

            light.MinGreenTime = math.max(3f, MinGreenTime);
            light.MaxGreenTime = math.max(light.MinGreenTime + 2f, MaxGreenTime);
            light.YellowTime = math.max(1.0f, YellowTime);
            light.AllRedTime = math.max(0.2f, AllRedTime);
            light.WaitFlowBalance = math.max(0.1f, WaitFlowBalance);

            light.PhaseElapsed += DeltaTime;
            SignalColor color = (SignalColor)light.CurrentColor;

            if (color == SignalColor.Green)
            {
                bool shouldSwitch = light.PhaseElapsed >= light.MaxGreenTime;

                // Measure Flow (green lanes) vs Wait (red lanes) for adaptive switching & telemetry
                float greenFlow = 0f;
                int greenLaneCount = 0;
                float redWait = 0f;
                int redLaneCount = 0;

                int jIdx = light.JunctionIndex;
                if (jIdx >= 0 && jIdx < Junctions.Length)
                {
                    JunctionData jd = Junctions[jIdx];
                    int end = jd.IncomingLaneStart + jd.IncomingLaneCount;
                    for (int k = jd.IncomingLaneStart; k < end; k++)
                    {
                        int laneIdx = JunctionIncomingLanes[k];
                        LaneData lane = Lanes[laneIdx];
                        LaneTrafficStats stats = LaneStats[laneIdx];
                        int group = lane.ApproachGroup % light.PhaseCount;

                        if (group == light.ActivePhase)
                        {
                            greenFlow += stats.FlowCount;
                            greenLaneCount++;
                        }
                        else
                        {
                            redWait += stats.WaitingCount;
                            redLaneCount++;
                        }
                    }
                }

                float meanGreenFlow = greenLaneCount > 0 ? (greenFlow / greenLaneCount) : 0f;
                float meanRedWait = redLaneCount > 0 ? (redWait / redLaneCount) : 0f;
                light.LastGreenFlow = meanGreenFlow;
                light.LastRedWait = meanRedWait;

                if (!shouldSwitch && EnableAdaptiveSignals != 0 && light.PhaseElapsed >= light.MinGreenTime)
                {
                    // TM:PE-inspired Wait/Flow balance condition:
                    // Switch early if green approaches have no active flow while red has waiting vehicles,
                    // or if weighted red waiting demand exceeds active green flow.
                    if ((meanGreenFlow <= 0.05f && meanRedWait > 0f) ||
                        (meanRedWait * light.WaitFlowBalance > meanGreenFlow + 0.35f))
                    {
                        shouldSwitch = true;
                    }
                }

                if (shouldSwitch)
                {
                    light.CurrentColor = (byte)SignalColor.Yellow;
                    light.PhaseElapsed = 0f;
                }
            }
            else if (color == SignalColor.Yellow)
            {
                if (light.PhaseElapsed >= light.YellowTime)
                {
                    if (light.AllRedTime > 0.05f)
                    {
                        light.CurrentColor = (byte)SignalColor.AllRed;
                        light.PhaseElapsed = 0f;
                    }
                    else
                    {
                        light.ActivePhase = (light.ActivePhase + 1) % light.PhaseCount;
                        light.CurrentColor = (byte)SignalColor.Green;
                        light.PhaseElapsed = 0f;
                    }
                }
            }
            else // AllRed or Red
            {
                if (light.PhaseElapsed >= light.AllRedTime)
                {
                    light.ActivePhase = (light.ActivePhase + 1) % light.PhaseCount;
                    light.CurrentColor = (byte)SignalColor.Green;
                    light.PhaseElapsed = 0f;
                }
            }

            JunctionLights[signalIdx] = light;
        }
    }
}
