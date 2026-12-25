using System;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Reconciles per-vehicle Voronoi region ownership each step, retires commitments/refusals
    /// when a vehicle departs or its slot recycles to a new trip, and hands off active shared
    /// commitments cleanly across region boundaries.
    /// </summary>
    internal sealed class VehicleHandoffService
    {
        private readonly RegionOwnershipTracker _ownershipTracker;
        private readonly CommitmentStore _commitmentStore;

        public VehicleHandoffService(RegionOwnershipTracker ownershipTracker, CommitmentStore commitmentStore)
        {
            _ownershipTracker = ownershipTracker ?? throw new ArgumentNullException(nameof(ownershipTracker));
            _commitmentStore = commitmentStore ?? throw new ArgumentNullException(nameof(commitmentStore));
        }

        public void ReconcileOwnershipAndHandoffs(
            TrafficGraphData graph,
            TrafficSimulationState state,
            double simTime,
            MesoGoal[] vehicleGoals,
            ref MesoTelemetrySnapshot telemetry,
            IMesoGoalDispatchSink sink)
        {
            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                byte active = state.Active[v];
                uint tripId = active != 0 ? state.Behavior[v].TripId : 0u;
                uint prevTripId = _ownershipTracker.GetVehicleTripId(v);
                int prevOwner = _ownershipTracker.GetVehicleOwnerRegion(v);

                // Slot became inactive or was recycled for a new trip
                if (active == 0 || (prevTripId != 0u && prevTripId != tripId))
                {
                    if (prevTripId != 0u)
                    {
                        _commitmentStore.FinalizeCommitmentsForDepartedVehicle(v, prevTripId, simTime, ref telemetry, sink);
                        _commitmentStore.RemoveRefusalsAndGoalCountsForTrip(v, prevTripId);
                    }

                    _ownershipTracker.ClearVehicle(v, active != 0 ? tripId : 0u);
                    if (v < vehicleGoals.Length)
                    {
                        vehicleGoals[v] = MesoGoal.None;
                    }
                    prevOwner = -1;
                }

                if (active == 0)
                    continue;

                VehicleKinematics kin = state.Kinematics[v];
                int newOwner = _ownershipTracker.ResolveOwnerRegion(graph, in kin);
                _ownershipTracker.SetVehicleOwnership(v, tripId, newOwner);

                if (prevOwner >= 0 && newOwner >= 0 && prevOwner != newOwner)
                {
                    telemetry.OwnershipTransferCount++;
                    _commitmentStore.HandoffCommitmentsForVehicle(v, tripId, newOwner, ref telemetry);
                }
            }
        }
    }
}
