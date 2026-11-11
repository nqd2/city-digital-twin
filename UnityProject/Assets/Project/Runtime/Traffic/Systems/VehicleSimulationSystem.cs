// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: VehicleSimulationSystem.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Adapted from maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// Redesigned to traverse unmanaged TrafficGraphBlob lane centerlines with BVH sensing and signal compliance (F-06, T-13, T-17).
// ==============================================================================

using Project.Runtime.Traffic.BVH;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Core vehicle simulation system running Burst-compiled parallel jobs:
    /// 1. Rebuilds CPU LBVH spatial partition for fast obstacle detection.
    /// 2. Performs parallel spatial queries for car-following distance keeping.
    /// 3. Advances vehicles strictly along canonical lane centerlines, respecting turn restrictions and signals.
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(TrafficLightCycleSystem))]
    public partial class VehicleSimulationSystem : SystemBase
    {
        private BVHConstructor _bvhConstructor;
        private NativeArray<Random> _rdGens;
        private EntityQuery _vehicleQuery;
        private EntityQuery _trafficLightQuery;
        private bool _isRunning = true;
        private int _allocatedCapacity = 0;

        public void SetPaused(bool isPaused)
        {
            _isRunning = !isPaused;
        }

        public bool IsRunning => _isRunning;

        protected override void OnCreate()
        {
            _allocatedCapacity = 512;
            _bvhConstructor = new BVHConstructor(_allocatedCapacity);
            _rdGens = TrafficMathUtils.GetRandomizerPerThread();

            _vehicleQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadWrite<LocalTransform>(),
                    ComponentType.ReadWrite<VehicleData>(),
                    ComponentType.ReadWrite<BVHAABB>(),
                    ComponentType.ReadWrite<HitResult>()
                }
            });

            _trafficLightQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<TrafficLightData>()
                }
            });

            _isRunning = true;
        }

        protected override void OnDestroy()
        {
            if (_bvhConstructor != null)
            {
                _bvhConstructor.Dispose();
                _bvhConstructor = null;
            }

            if (_rdGens.IsCreated)
            {
                _rdGens.Dispose();
            }
        }

        protected override void OnUpdate()
        {
            if (!_isRunning) return;
            if (_vehicleQuery.IsEmptyIgnoreFilter) return;
            if (!SystemAPI.HasSingleton<TrafficGraphReference>()) return;

            var graphRef = SystemAPI.GetSingleton<TrafficGraphReference>();
            if (!graphRef.IsValid || !graphRef.Value.IsCreated) return;

            int vehicleCount = _vehicleQuery.CalculateEntityCount();
            if (vehicleCount == 0) return;

            // Resize BVH constructor if capacity exceeded
            if (vehicleCount > _allocatedCapacity)
            {
                _bvhConstructor.Dispose();
                _allocatedCapacity = TrafficMathUtils.GetNextHighestPowerOf2(vehicleCount);
                _bvhConstructor = new BVHConstructor(_allocatedCapacity);
            }

            // Extract native arrays for jobs
            var vehicleAABBs = _vehicleQuery.ToComponentDataArray<BVHAABB>(Allocator.TempJob);
            var vehicleDataArray = _vehicleQuery.ToComponentDataArray<VehicleData>(Allocator.TempJob);
            var hitResultsArray = _vehicleQuery.ToComponentDataArray<HitResult>(Allocator.TempJob);
            var trafficLightsArray = _trafficLightQuery.ToComponentDataArray<TrafficLightData>(Allocator.TempJob);

            var deps = Dependency;

            // 1. Rebuild CPU BVH
            deps = _bvhConstructor.Calculate(deps, vehicleAABBs);

            // 2. Sense Environment (Car-following proximity search via BVH)
            deps = new SenseEnvironmentJob
            {
                VehicleData = vehicleDataArray,
                BVHArray = _bvhConstructor.BVHArray,
                HitResult = hitResultsArray,
                HalfBVHArrayLength = _bvhConstructor.BVHArray.Length / 2
            }.Schedule(vehicleCount, 64, deps);

            // 3. Move Vehicles along directed lane centerlines
            deps = new VehicleMoveJob
            {
                Graph = graphRef.Value,
                HitResults = hitResultsArray,
                TrafficLights = trafficLightsArray,
                RdGens = _rdGens,
                DeltaTime = SystemAPI.Time.DeltaTime
            }.ScheduleParallel(_vehicleQuery, deps);

            Dependency = deps;
        }

        // ==============================================================================
        // Jobs
        // ==============================================================================

        [BurstCompile]
        public struct SenseEnvironmentJob : IJobParallelFor
        {
            [ReadOnly]
            [NativeDisableParallelForRestriction]
            public NativeArray<BVHNode> BVHArray;

            [ReadOnly]
            [NativeDisableParallelForRestriction]
            [DeallocateOnJobCompletion]
            public NativeArray<VehicleData> VehicleData;

            [NativeDisableParallelForRestriction]
            public NativeArray<HitResult> HitResult;

            public int HalfBVHArrayLength;

            public void Execute(int i)
            {
                int leafIdx = HalfBVHArrayLength + i;
                if (leafIdx >= BVHArray.Length) return;

                int entityId = BVHArray[leafIdx].EntityId;
                if (entityId < 0 || entityId >= HitResult.Length) return;

                HitResult[entityId] = new HitResult { FrontHitDistance = 50.0f, HitResultPacked = 0, FrontEntityId = -1 };
                float3 forward = VehicleData[entityId].Forward;
                float3 position = VehicleData[entityId].Position;

                QueryBVHNode(0, leafIdx, forward, position, entityId);
            }

            private void QueryBVHNode(int nodeIdx, int leafIdx, float3 forward, float3 position, int myEntityId)
            {
                if (nodeIdx < 0 || nodeIdx >= BVHArray.Length) return;

                BVHNode node = BVHArray[nodeIdx];
                if (node.IsValid == 0) return;

                float3 center = (node.aabb.Min + node.aabb.Max) * 0.5f;
                float3 toward = center - position;
                float manhattanDist = math.abs(toward.x) + math.abs(toward.z);

                bool isOverlap = TrafficMathUtils.AABBToAABBOverlap(node.aabb, BVHArray[leafIdx].aabb);
                if (!isOverlap && manhattanDist > 150.0f) return;

                // Leaf node check
                if (node.LeftNodeIndex < 0)
                {
                    int otherEntityId = node.EntityId;
                    if (otherEntityId == myEntityId || otherEntityId < 0) return;

                    float distance = math.length(toward);
                    if (distance > 0.001f)
                    {
                        toward /= distance;
                        float cosAngle = math.dot(toward, forward);
                        bool isFront = distance < 50.0f && cosAngle > 0.95f;
                        bool isSide = distance < 5.0f && math.abs(cosAngle) > 0.1f;

                        if (isFront && distance < HitResult[myEntityId].FrontHitDistance)
                        {
                            var hr = HitResult[myEntityId];
                            hr.FrontHitDistance = distance;
                            hr.HitResultPacked |= 0x1;
                            hr.FrontEntityId = otherEntityId;
                            HitResult[myEntityId] = hr;
                        }

                        if (isSide)
                        {
                            var hr = HitResult[myEntityId];
                            hr.HitResultPacked |= (cosAngle > 0 ? 0x2 : 0x4);
                            HitResult[myEntityId] = hr;
                        }
                    }
                }
                else
                {
                    int left = node.LeftNodeIndex;
                    int right = node.RightNodeIndex;
                    if (left != leafIdx) QueryBVHNode(left, leafIdx, forward, position, myEntityId);
                    if (right != leafIdx) QueryBVHNode(right, leafIdx, forward, position, myEntityId);
                }
            }
        }

        [BurstCompile]
        public partial struct VehicleMoveJob : IJobEntity
        {
            [ReadOnly]
            public BlobAssetReference<TrafficGraphBlob> Graph;

            [ReadOnly]
            [DeallocateOnJobCompletion]
            public NativeArray<HitResult> HitResults;

            [ReadOnly]
            [DeallocateOnJobCompletion]
            public NativeArray<TrafficLightData> TrafficLights;

            [NativeDisableParallelForRestriction]
            public NativeArray<Random> RdGens;

            [NativeSetThreadIndex]
            private int _threadIndex;

            public float DeltaTime;

            public void Execute(
                ref LocalTransform transform,
                ref VehicleData vehicle,
                ref BVHAABB bvhAabb,
                ref HitResult hitResult)
            {
                ref var graph = ref Graph.Value;
                if (graph.Lanes.Length == 0) return;

                var rand = RdGens[_threadIndex];

                // 1. Validate Lane Index
                int laneIdx = vehicle.LaneIndex;
                if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                {
                    laneIdx = rand.NextInt(0, graph.Lanes.Length);
                    vehicle.LaneIndex = laneIdx;
                    vehicle.CurrentLanePos = 0f;
                }

                ref var lane = ref graph.Lanes[laneIdx];
                float laneLength = math.max(0.1f, lane.Length);
                float maxSpeed = math.max(3.0f, lane.SpeedLimitMps);

                // 2. Car-Following Speed Adjustment
                float currentSpeed = vehicle.Speed;
                float distAhead = hitResult.FrontHitDistance;
                float prevDistAhead = vehicle.HitDistAhead;
                float distClosingRate = (prevDistAhead - distAhead) / math.max(0.001f, DeltaTime);

                // Emergency stop if closer than 5m
                if (distAhead < 5.0f && (hitResult.HitResultPacked & 0x1) != 0)
                {
                    currentSpeed = 0f;
                }
                else if ((hitResult.HitResultPacked & 0x1) != 0 && distClosingRate > 0f)
                {
                    // Decelerate smoothly
                    currentSpeed -= math.max(2.0f * DeltaTime, distClosingRate * 0.4f);
                }
                else if (currentSpeed < maxSpeed)
                {
                    // Accelerate smoothly
                    currentSpeed += 2.0f * DeltaTime;
                }

                currentSpeed = math.clamp(currentSpeed, 0f, maxSpeed);

                // 3. Traffic Light / Red Signal Check (F-06, T-13)
                float distToExit = laneLength * (1.0f - vehicle.CurrentLanePos);
                if (distToExit < 15.0f && lane.DownstreamJunctionIndex >= 0)
                {
                    int juncIdx = lane.DownstreamJunctionIndex;
                    if (juncIdx < graph.Nodes.Length)
                    {
                        ref var node = ref graph.Nodes[juncIdx];
                        // If junction is controlled by traffic signals
                        if (node.ControlType == 1) // TrafficSignal
                        {
                            // Find traffic light entity matching this junction
                            bool hasGreen = true;
                            for (int t = 0; t < TrafficLights.Length; t++)
                            {
                                if (TrafficLights[t].JunctionIndex == juncIdx)
                                {
                                    // In multi-phase junctions, incoming approaches alternate
                                    int activePhase = TrafficLights[t].ActivePhase;
                                    int phaseCount = math.max(1, TrafficLights[t].PhaseCount);
                                    // Assign approach phase based on relative lane index or modulo
                                    int approachPhase = (lane.RelativeLaneIndex + laneIdx) % phaseCount;
                                    hasGreen = (approachPhase == activePhase);
                                    break;
                                }
                            }

                            if (!hasGreen)
                            {
                                // Stop safely at stop line
                                currentSpeed = 0f;
                            }
                        }
                    }
                }

                // 4. Advance Along Centerline
                float stepDist = currentSpeed * DeltaTime;
                float currentDist = vehicle.CurrentLanePos * laneLength;
                float nextDist = currentDist + stepDist;

                if (nextDist < laneLength)
                {
                    // Still on this lane: interpolate position & forward along centerline
                    vehicle.CurrentLanePos = nextDist / laneLength;
                    EvaluateCenterline(ref lane, nextDist, out float3 newPos, out float3 newFwd);
                    vehicle.Position = newPos;
                    vehicle.Forward = newFwd;
                    vehicle.Speed = currentSpeed;
                    vehicle.HitDistAhead = distAhead;
                }
                else
                {
                    // Reached end of lane: transition to legal successor
                    int succCount = lane.SuccessorLaneIndices.Length;
                    if (succCount > 0)
                    {
                        int nextLaneIdx = lane.SuccessorLaneIndices[rand.NextInt(0, succCount)];
                        vehicle.LaneIndex = nextLaneIdx;
                        vehicle.CurrentLanePos = 0f;
                        ref var nextLane = ref graph.Lanes[nextLaneIdx];
                        vehicle.Position = nextLane.EntryPosition;
                        vehicle.Forward = nextLane.EntryForward;
                        vehicle.Speed = currentSpeed;
                        vehicle.HitDistAhead = distAhead;
                    }
                    else
                    {
                        // Map boundary / dead-end: respawn onto random lane
                        int randLaneIdx = rand.NextInt(0, graph.Lanes.Length);
                        vehicle.LaneIndex = randLaneIdx;
                        vehicle.CurrentLanePos = 0f;
                        ref var rLane = ref graph.Lanes[randLaneIdx];
                        vehicle.Position = rLane.EntryPosition;
                        vehicle.Forward = rLane.EntryForward;
                        vehicle.Speed = maxSpeed * 0.5f;
                        vehicle.HitDistAhead = 50f;
                    }
                }

                // 5. Update Transform & BVH AABB
                float3 fwd = vehicle.Forward;
                if (math.lengthsq(fwd) < 0.0001f) fwd = new float3(0, 0, 1);
                fwd = math.normalize(fwd);

                transform.Position = vehicle.Position;
                transform.Rotation = quaternion.LookRotation(fwd, new float3(0, 1, 0));
                transform.Scale = 1.0f;

                float3 halfExtent = new float3(1.0f, 0.8f, 2.0f);
                bvhAabb.Min = vehicle.Position - halfExtent;
                bvhAabb.Max = vehicle.Position + halfExtent;

                RdGens[_threadIndex] = rand;
            }

            private static void EvaluateCenterline(ref BlobTrafficLane lane, float dist, out float3 position, out float3 forward)
            {
                int ptCount = lane.Centerline.Length;
                if (ptCount == 0)
                {
                    position = lane.EntryPosition;
                    forward = lane.EntryForward;
                    return;
                }
                if (ptCount == 1)
                {
                    position = lane.Centerline[0];
                    forward = lane.EntryForward;
                    return;
                }

                float accumulated = 0f;
                for (int i = 0; i < ptCount - 1; i++)
                {
                    float3 p0 = lane.Centerline[i];
                    float3 p1 = lane.Centerline[i + 1];
                    float segLen = math.distance(p0, p1);

                    if (accumulated + segLen >= dist || i == ptCount - 2)
                    {
                        float remaining = dist - accumulated;
                        float t = segLen > 0.001f ? math.clamp(remaining / segLen, 0f, 1f) : 0f;
                        position = math.lerp(p0, p1, t);
                        float3 dir = p1 - p0;
                        forward = math.lengthsq(dir) > 0.0001f ? math.normalize(dir) : lane.EntryForward;
                        return;
                    }

                    accumulated += segLen;
                }

                position = lane.ExitPosition;
                forward = lane.ExitForward;
            }
        }
    }
}
