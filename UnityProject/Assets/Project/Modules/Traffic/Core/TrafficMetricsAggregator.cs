namespace Project.Traffic
{
    /// <summary>
    /// Stateless zero-allocation aggregator for per-step TrafficSimulationMetrics snapshots.
    /// </summary>
    internal static class TrafficMetricsAggregator
    {
        public static TrafficSimulationMetrics Compute(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int targetVehicleCount,
            int totalCompletedTrips,
            int pendingPathRequests,
            double simulationTimeSec,
            float lastStepMs)
        {
            int active = 0, moto = 0, car = 0, truck = 0, bus = 0;
            int stopped = 0, waitSig = 0, blocked = 0;
            float sumSpeed = 0f;

            for (int i = 0; i < state.Capacity; i++)
            {
                if (state.Active[i] == 0) continue;
                active++;
                switch (state.Types[i])
                {
                    case VehicleType.Motorbike: moto++; break;
                    case VehicleType.Car: car++; break;
                    case VehicleType.Truck: truck++; break;
                    case VehicleType.Bus: bus++; break;
                }

                float spd = state.Kinematics[i].Speed;
                sumSpeed += spd;
                if (spd < 0.5f) stopped++;

                byte ts = state.Behavior[i].TransitState;
                if (ts == (byte)VehicleTransitState.WaitingSignal) waitSig++;
                else if (ts == (byte)VehicleTransitState.BlockedJunction) blocked++;
            }

            float sumRel = 0f;
            int laneCount = graph.Lanes.Length;
            for (int l = 0; l < laneCount; l++)
            {
                sumRel += state.LaneStats[l].RelativeMeanSpeed;
            }

            return new TrafficSimulationMetrics
            {
                ActiveVehicles = active,
                TargetVehicles = targetVehicleCount,
                MotorbikeCount = moto,
                CarCount = car,
                TruckCount = truck,
                BusCount = bus,
                StoppedVehicles = stopped,
                WaitingSignalVehicles = waitSig,
                BlockedJunctionVehicles = blocked,
                SignaledJunctionCount = graph.SignaledJunctionCount,
                TotalCompletedTrips = totalCompletedTrips,
                PendingPathRequests = pendingPathRequests,
                AverageSpeedMps = active > 0 ? sumSpeed / active : 0f,
                AverageRelativeSpeed = laneCount > 0 ? sumRel / laneCount : 1f,
                LastStepDurationMs = lastStepMs,
                SimulationTimeSec = simulationTimeSec
            };
        }
    }
}
