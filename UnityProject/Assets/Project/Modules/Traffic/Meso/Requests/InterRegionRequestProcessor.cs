using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Manages bounded inter-region advisory requests (e.g., downstream region B requesting
    /// upstream region A to pace dedicated-lane demand), including TTL expiry, deduplicated
    /// per-step upserts, and immediate withdrawal once downstream congestion clears.
    /// </summary>
    internal sealed class InterRegionRequestProcessor
    {
        private readonly struct RequestEdgeKey : IEquatable<RequestEdgeKey>
        {
            public readonly int FromRegionId;
            public readonly int ToRegionId;
            public readonly int TargetIncomingLaneIndex;
            public readonly MesoRequestKind Kind;

            public RequestEdgeKey(int fromRegionId, int toRegionId, int targetIncomingLaneIndex, MesoRequestKind kind)
            {
                FromRegionId = fromRegionId;
                ToRegionId = toRegionId;
                TargetIncomingLaneIndex = targetIncomingLaneIndex;
                Kind = kind;
            }

            public bool Equals(RequestEdgeKey other)
            {
                return FromRegionId == other.FromRegionId &&
                       ToRegionId == other.ToRegionId &&
                       TargetIncomingLaneIndex == other.TargetIncomingLaneIndex &&
                       Kind == other.Kind;
            }

            public override bool Equals(object obj) => obj is RequestEdgeKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = FromRegionId;
                    h = (h * 397) ^ ToRegionId;
                    h = (h * 397) ^ TargetIncomingLaneIndex;
                    h = (h * 397) ^ (int)Kind;
                    return h;
                }
            }
        }

        private readonly VoronoiRegionMap _regionMap;
        private readonly List<InterRegionRequest> _requests = new List<InterRegionRequest>(64);
        private readonly HashSet<RequestEdgeKey> _refreshedRequestKeys = new HashSet<RequestEdgeKey>(32);
        private readonly Dictionary<RequestEdgeKey, int> _requestIndexByEdgeKey = new Dictionary<RequestEdgeKey, int>(64);
        private ulong _nextRequestId = 1UL;

        public int Count => _requests.Count;
        public InterRegionRequest this[int index] => _requests[index];

        public InterRegionRequestProcessor(VoronoiRegionMap regionMap)
        {
            _regionMap = regionMap ?? throw new ArgumentNullException(nameof(regionMap));
        }

        public void Reset()
        {
            _requests.Clear();
            _refreshedRequestKeys.Clear();
            _requestIndexByEdgeKey.Clear();
            _nextRequestId = 1UL;
        }

        public void BeginStepAndExpire(double simTime)
        {
            _refreshedRequestKeys.Clear();
            for (int i = _requests.Count - 1; i >= 0; i--)
            {
                if (!_requests[i].IsActiveAt(simTime))
                {
                    _requests.RemoveAt(i);
                }
            }
            RebuildRequestIndex();
        }

        /// <summary>
        /// Withdraws stale PaceApproachDemand requests immediately once downstream recovers
        /// so green discharge is never choked by lingering TTLs.
        /// </summary>
        public void WithdrawUnrefreshedPacingRequests()
        {
            for (int i = _requests.Count - 1; i >= 0; i--)
            {
                InterRegionRequest req = _requests[i];
                if (req.Kind == MesoRequestKind.PaceApproachDemand &&
                    !_refreshedRequestKeys.Contains(ComputeRequestEdgeKey(
                        req.FromRegionId, req.ToRegionId, req.TargetIncomingLaneIndex, req.Kind)))
                {
                    _requests.RemoveAt(i);
                }
            }
            RebuildRequestIndex();
        }

        public void EmitUpstreamPacingRequests(
            TrafficGraphData graph,
            int fromRegionId,
            int incomingLaneIdx,
            int exitLaneIdx,
            float incomingTailClearance,
            float severity,
            float speedFactor,
            double simTime,
            in MesoCoordinatorOptions options)
        {
            if (incomingLaneIdx < 0 || incomingLaneIdx >= graph.Lanes.Length) return;

            // Check if the incoming lane itself spans from an upstream region A into fromRegionId B
            if (_regionMap.TryGetBoundaryEdge(incomingLaneIdx, out RegionBoundaryEdge edge) &&
                edge.ToRegionId == fromRegionId &&
                edge.FromRegionId >= 0 &&
                edge.FromRegionId != fromRegionId)
            {
                UpsertInterRegionRequest(
                    edge.FromRegionId, fromRegionId, incomingLaneIdx, exitLaneIdx,
                    0UL, MesoRequestKind.PaceApproachDemand, severity, speedFactor, simTime, options.RequestExpirySec);
            }

            // Only propagate pacing upstream across the upstream junction (e.g., west_0 before A)
            // when incomingLaneIdx itself is running low on tail clearance and threatens spillback into A!
            if (incomingTailClearance >= options.UpstreamSpillbackClearanceMeters)
                return;

            LaneData targetLane = graph.Lanes[incomingLaneIdx];
            if (targetLane.UpstreamJunctionIndex >= 0 && targetLane.UpstreamJunctionIndex < graph.Junctions.Length)
            {
                JunctionData upJ = graph.Junctions[targetLane.UpstreamJunctionIndex];
                int end = upJ.IncomingLaneStart + upJ.IncomingLaneCount;
                for (int i = upJ.IncomingLaneStart; i < end; i++)
                {
                    int predLaneIdx = graph.JunctionIncomingLanes[i];
                    if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, predLaneIdx, incomingLaneIdx) >= 0)
                    {
                        int predRegion = _regionMap.GetOwnerRegion(predLaneIdx, 0f);
                        if (predRegion >= 0 && predRegion != fromRegionId)
                        {
                            UpsertInterRegionRequest(
                                predRegion, fromRegionId, predLaneIdx, exitLaneIdx,
                                0UL, MesoRequestKind.PaceApproachDemand, severity, speedFactor, simTime, options.RequestExpirySec);
                        }
                    }
                }
            }
        }

        public void GetActiveRequestsForRegion(int regionId, List<InterRegionRequest> output, double simTimeSec)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _requests.Count; i++)
            {
                InterRegionRequest r = _requests[i];
                if (r.ToRegionId == regionId && r.IsActiveAt(simTimeSec))
                {
                    output.Add(r);
                }
            }
        }

        public int CountActiveForRegion(int regionId, double simTimeSec)
        {
            int count = 0;
            for (int i = 0; i < _requests.Count; i++)
            {
                if (_requests[i].ToRegionId == regionId && _requests[i].IsActiveAt(simTimeSec))
                    count++;
            }
            return count;
        }

        public int CountAllActive(double simTimeSec)
        {
            int count = 0;
            for (int i = 0; i < _requests.Count; i++)
            {
                if (_requests[i].IsActiveAt(simTimeSec)) count++;
            }
            return count;
        }

        private void UpsertInterRegionRequest(
            int toRegionId,
            int fromRegionId,
            int targetIncomingLane,
            int targetExitLane,
            ulong relatedCoordId,
            MesoRequestKind kind,
            float severity,
            float speedFactor,
            double simTime,
            double requestExpirySec)
        {
            RequestEdgeKey key = ComputeRequestEdgeKey(fromRegionId, toRegionId, targetIncomingLane, kind);
            bool alreadyRefreshedThisStep = !_refreshedRequestKeys.Add(key);
            if (_requestIndexByEdgeKey.TryGetValue(key, out int existingIdx) &&
                existingIdx >= 0 && existingIdx < _requests.Count)
            {
                InterRegionRequest existing = _requests[existingIdx];
                existing.TargetExitLaneIndex = targetExitLane;
                existing.RelatedCoordinationId = relatedCoordId;
                if (alreadyRefreshedThisStep)
                {
                    existing.Severity = math.max(existing.Severity, severity);
                    existing.RecommendedSpeedFactor = math.min(existing.RecommendedSpeedFactor, speedFactor);
                }
                else
                {
                    existing.Severity = severity;
                    existing.RecommendedSpeedFactor = speedFactor;
                }
                existing.ExpirySimTimeSec = simTime + requestExpirySec;
                _requests[existingIdx] = existing;
                return;
            }

            var req = new InterRegionRequest
            {
                RequestId = _nextRequestId++,
                FromRegionId = fromRegionId,
                ToRegionId = toRegionId,
                TargetIncomingLaneIndex = targetIncomingLane,
                TargetExitLaneIndex = targetExitLane,
                RelatedCoordinationId = relatedCoordId,
                Kind = kind,
                Severity = severity,
                RecommendedSpeedFactor = speedFactor,
                IssuedSimTimeSec = simTime,
                ExpirySimTimeSec = simTime + requestExpirySec
            };
            _requestIndexByEdgeKey[key] = _requests.Count;
            _requests.Add(req);
        }

        private void RebuildRequestIndex()
        {
            _requestIndexByEdgeKey.Clear();
            for (int i = 0; i < _requests.Count; i++)
            {
                InterRegionRequest r = _requests[i];
                RequestEdgeKey key = ComputeRequestEdgeKey(r.FromRegionId, r.ToRegionId, r.TargetIncomingLaneIndex, r.Kind);
                _requestIndexByEdgeKey[key] = i;
            }
        }

        private static RequestEdgeKey ComputeRequestEdgeKey(int fromRegionId, int toRegionId, int targetIncomingLane, MesoRequestKind kind)
        {
            return new RequestEdgeKey(fromRegionId, toRegionId, targetIncomingLane, kind);
        }
    }
}
