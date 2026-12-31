using System;
using System.Collections.Generic;
using Project.Traffic.Meso;
using Unity.Collections;

namespace Project.Traffic
{
    internal readonly struct PreparedEpochSwap
    {
        public readonly TrafficGraphData NewGraph;
        public readonly TrafficSimulationState CandidateState;
        public readonly TrafficPathfinder CandidatePathfinder;
        public readonly IMesoCoordinator CandidateMeso;
        public readonly TrafficWorldObservationProvider CandidateObservationProvider;
        public readonly Unity.Mathematics.Random CandidateRng;
        public readonly uint CandidateTripCounter;
        public readonly int MigratedVehicles;
        public readonly int RetiredVehicles;

        public PreparedEpochSwap(
            TrafficGraphData newGraph,
            TrafficSimulationState candidateState,
            TrafficPathfinder candidatePathfinder,
            IMesoCoordinator candidateMeso,
            TrafficWorldObservationProvider candidateObservationProvider,
            Unity.Mathematics.Random candidateRng,
            uint candidateTripCounter,
            int migratedVehicles,
            int retiredVehicles)
        {
            NewGraph = newGraph;
            CandidateState = candidateState;
            CandidatePathfinder = candidatePathfinder;
            CandidateMeso = candidateMeso;
            CandidateObservationProvider = candidateObservationProvider;
            CandidateRng = candidateRng;
            CandidateTripCounter = candidateTripCounter;
            MigratedVehicles = migratedVehicles;
            RetiredVehicles = retiredVehicles;
        }
    }

    /// <summary>
    /// Stateless transactional preparer for step-boundary traffic graph epoch swaps.
    /// Builds and validates candidate state, pathfinder, signals, vehicles, and Meso coordinator
    /// without mutating live engine RNG, TripId counter, providers, or native buffers on rejection or failure.
    /// </summary>
    internal static class TrafficEpochMigrator
    {
        public static bool TryPrepareSwap(
            TrafficGraphData currentGraph,
            TrafficSimulationState currentState,
            TrafficGraphData newGraph,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            TrafficFleetSpawner fleetSpawner,
            Unity.Mathematics.Random currentRng,
            uint currentTripCounter,
            Func<TrafficGraphData, IMesoCoordinator> mesoRebuildFactory,
            out PreparedEpochSwap prepared,
            out TrafficGraphMigrationResult rejectedResult)
        {
            prepared = default;
            rejectedResult = default;

            int oldCap = currentState.Capacity;
            int newLaneCount = newGraph.Lanes.Length;
            Dictionary<CanonicalLaneKey, int> newLaneMap = CanonicalLaneKeyIndex.BuildLaneLookup(newGraph);
            List<VehicleEpochSnapshot> snapshots = EpochSnapshotCapturer.CaptureVehicles(currentGraph, currentState);
            Dictionary<ulong, SignalEpochSnapshot> signalSnapshots = EpochSnapshotCapturer.CaptureSignals(currentGraph, currentState);

            // Isolate RNG and trip counter while preparing candidate state so rollback is 100% side-effect-free.
            Unity.Mathematics.Random candidateRng = currentRng;
            uint candidateTripCounter = currentTripCounter;

            TrafficSimulationState candidateState = null;
            TrafficPathfinder candidatePathfinder = null;
            IMesoCoordinator candidateMeso = null;
            TrafficWorldObservationProvider candidateObs = null;

            try
            {
                candidateState = new TrafficSimulationState(newGraph, config, oldCap, Allocator.Persistent);
                candidatePathfinder = new TrafficPathfinder(newLaneCount, Allocator.Persistent);
                EpochSnapshotCapturer.RestoreSignals(newGraph, candidateState, signalSnapshots);

                int migrated = 0;
                int retired = 0;
                int nextSlot = 0;

                for (int i = 0; i < snapshots.Count; i++)
                {
                    VehicleEpochSnapshot snap = snapshots[i];
                    if (nextSlot >= candidateState.Capacity)
                    {
                        retired++;
                        continue;
                    }

                    bool restored = VehicleMigrationMap.TryRestoreVehicle(
                        in snap,
                        newGraph,
                        candidateState,
                        newLaneMap,
                        in config,
                        fleetSpawner,
                        ref candidateRng,
                        nextSlot,
                        out string rejectReason);

                    if (rejectReason != null)
                    {
                        // Candidate graph violates active junction traversal continuity -> abort and rollback cleanly!
                        candidatePathfinder.Dispose();
                        candidateState.Dispose();
                        newGraph.Dispose();
                        rejectedResult = TrafficGraphMigrationResult.Rejected(
                            currentGraph.Lanes.Length,
                            currentGraph.Junctions.Length,
                            rejectReason);
                        return false;
                    }

                    if (restored)
                    {
                        migrated++;
                        nextSlot++;
                    }
                    else
                    {
                        retired++;
                    }
                }

                if (mesoRebuildFactory != null)
                {
                    candidateMeso = mesoRebuildFactory(newGraph);
                }

                candidateObs = new TrafficWorldObservationProvider(newGraph, candidateState, config, globalMaxSpeedMps);

                prepared = new PreparedEpochSwap(
                    newGraph,
                    candidateState,
                    candidatePathfinder,
                    candidateMeso,
                    candidateObs,
                    candidateRng,
                    candidateTripCounter,
                    migrated,
                    retired);
                return true;
            }
            catch
            {
                candidateState?.Dispose();
                candidatePathfinder?.Dispose();
                newGraph.Dispose();
                throw;
            }
        }
    }
}
