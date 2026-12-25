using System.Collections.Generic;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Owns persistent cross-region lane-preparation & merge-gap commitments, per-trip driver
    /// refusals, per-trip goal issue counters, and physical-gap confirmation deduplication.
    /// </summary>
    internal sealed class CommitmentStore
    {
        private const int CommitmentPruneThreshold = 256;

        private readonly List<MesoCommitment> _commitments = new List<MesoCommitment>(64);
        private readonly Dictionary<ulong, int> _commitmentIndexById = new Dictionary<ulong, int>(64);
        private readonly HashSet<MesoRefusalKey> _refusals = new HashSet<MesoRefusalKey>();
        private readonly List<MesoRefusalKey> _refusalRemoveScratch = new List<MesoRefusalKey>(16);
        private readonly Dictionary<(int vehicleId, uint tripId, MesoGoalKind kind), int> _goalIssueCounts =
            new Dictionary<(int vehicleId, uint tripId, MesoGoalKind kind), int>(64);
        private readonly HashSet<ulong> _gapConfirmedCommitments = new HashSet<ulong>();

        private ulong _nextCoordinationId = 1UL;

        public int Count => _commitments.Count;
        public int RefusalCount => _refusals.Count;

        public MesoCommitment this[int index]
        {
            get => _commitments[index];
            set => _commitments[index] = value;
        }

        public void Reset()
        {
            _commitments.Clear();
            _commitmentIndexById.Clear();
            _refusals.Clear();
            _refusalRemoveScratch.Clear();
            _goalIssueCounts.Clear();
            _gapConfirmedCommitments.Clear();
            _nextCoordinationId = 1UL;
        }

        public bool TryGetActiveCommitment(ulong coordinationId, out MesoCommitment commitment)
        {
            if (_commitmentIndexById.TryGetValue(coordinationId, out int idx) &&
                idx >= 0 && idx < _commitments.Count &&
                _commitments[idx].IsActive)
            {
                commitment = _commitments[idx];
                return true;
            }
            commitment = default;
            return false;
        }

        public void GetActiveCommitments(List<MesoCommitment> output)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _commitments.Count; i++)
            {
                if (_commitments[i].IsActive)
                {
                    output.Add(_commitments[i]);
                }
            }
        }

        public void GetActiveCommitmentsForRegion(int regionId, List<MesoCommitment> output)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (c.IsActive && c.InvolvesRegion(regionId))
                {
                    output.Add(c);
                }
            }
        }

        public int CountActiveForRegion(int regionId)
        {
            int count = 0;
            for (int i = 0; i < _commitments.Count; i++)
            {
                if (_commitments[i].IsActive && _commitments[i].InvolvesRegion(regionId))
                    count++;
            }
            return count;
        }

        public int CountAllActive()
        {
            int count = 0;
            for (int i = 0; i < _commitments.Count; i++)
            {
                if (_commitments[i].IsActive) count++;
            }
            return count;
        }

        public bool HasRefusal(int vehicleId, uint tripId, ulong coordinationId, MesoGoalKind kind, ulong requestId = 0UL)
        {
            return _refusals.Contains(new MesoRefusalKey(vehicleId, tripId, coordinationId, requestId, kind));
        }

        public bool ContainsRefusal(in MesoRefusalKey key)
        {
            return _refusals.Contains(key);
        }

        public void AddRefusal(in MesoRefusalKey key)
        {
            _refusals.Add(key);
        }

        public bool TryMarkGapConfirmed(ulong coordinationId)
        {
            return _gapConfirmedCommitments.Add(coordinationId);
        }

        public void IncrementGoalIssueCount(int vehicleId, uint tripId, MesoGoalKind kind)
        {
            var key = (vehicleId, tripId, kind);
            _goalIssueCounts[key] = _goalIssueCounts.TryGetValue(key, out int prev) ? prev + 1 : 1;
        }

        public int GetGoalIssueCountForVehicle(int vehicleId, uint tripId, MesoGoalKind kind)
        {
            return _goalIssueCounts.TryGetValue((vehicleId, tripId, kind), out int count) ? count : 0;
        }

        public int FindOrCreateActiveCommitment(
            int requesterVehicleId,
            uint requesterTripId,
            int ownerRegionId,
            int targetLaneIndex,
            float initialPriorityScore,
            double simTime,
            double commitmentExpirySec)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (c.IsActive &&
                    c.RequesterVehicleId == requesterVehicleId &&
                    c.RequesterTripId == requesterTripId)
                {
                    return i;
                }
            }

            var created = new MesoCommitment
            {
                CoordinationId = _nextCoordinationId++,
                RequesterVehicleId = requesterVehicleId,
                RequesterTripId = requesterTripId,
                RequesterOwnerRegionId = ownerRegionId,
                HelperVehicleId = -1,
                HelperTripId = 0u,
                HelperOwnerRegionId = -1,
                OriginRegionId = ownerRegionId,
                TargetLaneIndex = targetLaneIndex,
                CreatedSimTimeSec = simTime,
                ExpirySimTimeSec = simTime + commitmentExpirySec,
                AccumulatedWaitSec = 0f,
                PriorityScore = initialPriorityScore,
                Status = MesoCommitmentStatus.Active,
                LastRequesterResponse = MesoGoalResponse.None,
                LastHelperResponse = MesoGoalResponse.None,
                PhysicalGapObserved = false
            };

            int idx = _commitments.Count;
            _commitments.Add(created);
            _commitmentIndexById[created.CoordinationId] = idx;
            return idx;
        }

        public void HandoffCommitmentsForVehicle(
            int vehicleId,
            uint tripId,
            int newOwnerRegionId,
            ref MesoTelemetrySnapshot telemetry)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (!c.IsActive) continue;

                bool changed = false;
                if (c.RequesterVehicleId == vehicleId && c.RequesterTripId == tripId)
                {
                    if (c.RequesterOwnerRegionId != newOwnerRegionId)
                    {
                        c.RequesterOwnerRegionId = newOwnerRegionId;
                        changed = true;
                    }
                }

                if (c.HelperVehicleId == vehicleId && c.HelperTripId == tripId)
                {
                    if (c.HelperOwnerRegionId != newOwnerRegionId)
                    {
                        c.HelperOwnerRegionId = newOwnerRegionId;
                        changed = true;
                    }
                }

                if (changed)
                {
                    _commitments[i] = c;
                    telemetry.CommitmentHandoffCount++;
                }
            }
        }

        public void FinalizeCommitmentsForDepartedVehicle(
            int vehicleId,
            uint oldTripId,
            double simTime,
            ref MesoTelemetrySnapshot telemetry,
            IMesoGoalDispatchSink sink)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (!c.IsActive) continue;

                if (c.RequesterVehicleId == vehicleId && c.RequesterTripId == oldTripId)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                    telemetry.ExpiredCommitmentCount++;
                    sink.RecordFeedback(new MesoGoalFeedback(
                        vehicleId, oldTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Expired, simTime, 0f, false));
                }
                else if (c.HelperVehicleId == vehicleId && c.HelperTripId == oldTripId)
                {
                    // Helper left/completed; release helper safely without canceling requester's commitment
                    c.HelperVehicleId = -1;
                    c.HelperTripId = 0u;
                    c.HelperOwnerRegionId = -1;
                    c.LastHelperResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                }
            }
        }

        public void RemoveRefusalsAndGoalCountsForTrip(int vehicleId, uint oldTripId)
        {
            // Zero-allocation removal using reusable scratch list
            if (_refusals.Count > 0)
            {
                _refusalRemoveScratch.Clear();
                foreach (MesoRefusalKey k in _refusals)
                {
                    if (k.VehicleId == vehicleId && k.TripId == oldTripId)
                    {
                        _refusalRemoveScratch.Add(k);
                    }
                }
                for (int i = 0; i < _refusalRemoveScratch.Count; i++)
                {
                    _refusals.Remove(_refusalRemoveScratch[i]);
                }
            }

            // Reclaim per-trip goal issue counters for retired trip (bounded lifetime)
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PrepareLaneLeft));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PrepareLaneRight));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.YieldForMergeGap));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PaceApproach));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.ClearJunction));
        }

        public void PruneInactiveIfNeeded()
        {
            if (_commitments.Count <= CommitmentPruneThreshold) return;

            int write = 0;
            for (int read = 0; read < _commitments.Count; read++)
            {
                MesoCommitment c = _commitments[read];
                if (c.IsActive)
                {
                    _commitments[write++] = c;
                }
                else
                {
                    _gapConfirmedCommitments.Remove(c.CoordinationId);
                }
            }

            if (write < _commitments.Count)
            {
                _commitments.RemoveRange(write, _commitments.Count - write);
                _commitmentIndexById.Clear();
                for (int i = 0; i < _commitments.Count; i++)
                {
                    _commitmentIndexById[_commitments[i].CoordinationId] = i;
                }
            }
        }
    }
}
