// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficLightCycleSystem.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Adapted from maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// Redesigned to support multi-phase canonical junction traffic lights (F-06, T-13).
// ==============================================================================

using Unity.Burst;
using Unity.Entities;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// ECS system cycling traffic light phases (Green/Yellow/Red) across signaled junctions.
    /// Runs before vehicle simulation so vehicles see up-to-date signal states each frame.
    /// </summary>
    [UpdateBefore(typeof(VehicleSimulationSystem))]
    public partial class TrafficLightCycleSystem : SystemBase
    {
        private bool _isRunning = true;

        public void SetPaused(bool isPaused)
        {
            _isRunning = !isPaused;
        }

        protected override void OnCreate()
        {
            _isRunning = true;
        }

        protected override void OnUpdate()
        {
            if (!_isRunning) return;

            float dt = SystemAPI.Time.DeltaTime;
            var job = new TrafficLightCycleJob
            {
                DeltaTime = dt
            };

            Dependency = job.ScheduleParallel(Dependency);
        }

        [BurstCompile]
        public partial struct TrafficLightCycleJob : IJobEntity
        {
            public float DeltaTime;

            public void Execute(ref TrafficLightData light)
            {
                if (!light.IsRunning || light.PhaseCount <= 1) return;

                light.Countdown -= DeltaTime;
                if (light.Countdown <= 0f)
                {
                    float phaseDuration = light.CycleTime > 0f ? (light.CycleTime / light.PhaseCount) : 15.0f;
                    light.Countdown = phaseDuration;
                    light.ActivePhase = (light.ActivePhase + 1) % light.PhaseCount;
                }
            }
        }
    }
}
