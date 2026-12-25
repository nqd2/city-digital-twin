using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Base BrainSelector&lt;BrainContext&gt; providing per-vehicle hysteresis (minimum dwell time)
    /// to eliminate frame-to-frame brain chattering on threshold boundaries while still allowing
    /// immediate urgent overrides (e.g., red light or imminent collision) and automatic state
    /// resets whenever a vehicle slot starts a new trip (TripId changes).
    /// </summary>
    [Serializable]
    public abstract class HysteresisBrainSelectorBase : BrainSelector<BrainContext>
    {
        private struct VehicleSelectionState
        {
            public uint TripId;
            public string SelectedBrainId;
            public double LastSwitchTimeSec;
        }

        [SerializeField, Min(0f)]
        protected float minDwellSeconds = 1.0f;

        private Dictionary<int, VehicleSelectionState> _vehicleStates;

        /// <summary>
        /// Minimum simulated time in seconds a non-urgent brain choice must remain active
        /// before switching to another brain.
        /// </summary>
        public float MinDwellSeconds
        {
            get => minDwellSeconds;
            set => minDwellSeconds = Mathf.Max(0f, value);
        }

        /// <summary>
        /// Optional custom clock source (useful in unit tests using custom IWorldSnapshot mocks).
        /// When null, reads SimulationTimeSec from the active TrafficWorldSnapshot, falling back to Time.timeAsDouble.
        /// </summary>
        public Func<double> TimeProvider { get; set; }

        public sealed override string Select(
            BrainContext observation,
            IReadOnlyList<string> brainIds)
        {
            if (observation == null || brainIds == null || brainIds.Count == 0)
                return null;

            if (_vehicleStates == null)
                _vehicleStates = new Dictionary<int, VehicleSelectionState>();

            EgoObservation ego = observation.Read(TrafficQueries.Ego);
            double nowSec = ResolveCurrentTimeSec(observation.SnapshotId);

            string currentBrainId = null;
            double lastSwitchTimeSec = nowSec;
            bool hasExistingState = false;

            if (_vehicleStates.TryGetValue(ego.VehicleId, out VehicleSelectionState existing))
            {
                if (existing.TripId == ego.TripId &&
                    existing.SelectedBrainId != null &&
                    ContainsBrainId(brainIds, existing.SelectedBrainId))
                {
                    currentBrainId = existing.SelectedBrainId;
                    lastSwitchTimeSec = existing.LastSwitchTimeSec;
                    hasExistingState = true;
                }
            }

            string desiredBrainId = EvaluateDesiredBrain(observation, brainIds, currentBrainId, out bool isUrgent);

            if (hasExistingState && string.Equals(desiredBrainId, currentBrainId, StringComparison.Ordinal))
            {
                return currentBrainId;
            }

            double elapsed = nowSec - lastSwitchTimeSec;
            bool clockWentBackwards = elapsed < 0.0;
            bool dwellSatisfied = minDwellSeconds <= 0f || elapsed >= minDwellSeconds || clockWentBackwards;

            if (isUrgent || currentBrainId == null || dwellSatisfied)
            {
                _vehicleStates[ego.VehicleId] = new VehicleSelectionState
                {
                    TripId = ego.TripId,
                    SelectedBrainId = desiredBrainId,
                    LastSwitchTimeSec = nowSec
                };
                return desiredBrainId;
            }

            return currentBrainId;
        }

        /// <summary>
        /// Evaluates the desired brain ID for the current observation.
        /// Set isUrgent = true to bypass minDwellSeconds immediately for safety-critical events.
        /// </summary>
        protected abstract string EvaluateDesiredBrain(
            BrainContext context,
            IReadOnlyList<string> brainIds,
            string currentBrainId,
            out bool isUrgent);

        /// <summary>
        /// Clears all per-vehicle hysteresis tracking state (for clean test or session resets).
        /// </summary>
        public void ResetState()
        {
            if (_vehicleStates != null)
            {
                _vehicleStates.Clear();
            }
        }

        protected static bool ContainsBrainId(IReadOnlyList<string> brainIds, string targetId)
        {
            if (brainIds == null || string.IsNullOrEmpty(targetId))
                return false;

            for (int i = 0; i < brainIds.Count; i++)
            {
                if (string.Equals(brainIds[i], targetId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        protected static string PickIfRegistered(
            IReadOnlyList<string> brainIds,
            string preferredId,
            string fallbackId = null)
        {
            if (brainIds == null || brainIds.Count == 0)
                return null;

            if (ContainsBrainId(brainIds, preferredId))
                return preferredId;

            if (!string.IsNullOrEmpty(fallbackId) && ContainsBrainId(brainIds, fallbackId))
                return fallbackId;

            return brainIds[0];
        }

        private double ResolveCurrentTimeSec(string snapshotId)
        {
            if (TimeProvider != null)
                return TimeProvider();

            if (TrafficSnapshotClock.TryGetSimulationTime(snapshotId, out double simTime))
                return simTime;

            return Time.timeAsDouble;
        }
    }
}
