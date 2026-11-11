// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficSimulationManager.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Authored for OSMTrafficSim ECS integration.
// Controls vehicle spawning, simulation lifecycle, and strict unmanaged BlobAsset disposal (M5-05, T-16).
// ==============================================================================

using System;
using Project.Runtime.MapData;
using Project.Runtime.Traffic.BVH;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// High-level runtime manager orchestrating traffic simulation:
    /// - Bakes canonical RoadNetworkData into unmanaged TrafficGraphBlob.
    /// - Spawns vehicle agents on valid directed lane centerlines.
    /// - Instantiates traffic light phase controllers for signaled junctions.
    /// - Enforces strict cleanup and BlobAsset disposal across scene reloads (T-16).
    /// </summary>
    public class TrafficSimulationManager : MonoBehaviour
    {
        [Header("Configuration")]
        [Tooltip("Canonical RoadNetworkAsset to simulate. If null, can be initialized via code.")]
        public RoadNetworkAsset NetworkAsset;

        [Range(5, 500)]
        [Tooltip("Number of vehicle agents to spawn.")]
        public int VehicleCount = 30;

        [Range(3f, 35f)]
        [Tooltip("Target cruise speed in meters per second.")]
        public float TargetSpeedMps = 11.1f; // ~40 km/h

        [Tooltip("Automatically start simulation in Start() if NetworkAsset is assigned.")]
        public bool AutoStart = true;

        [Header("Runtime Status")]
        [SerializeField] private bool _isInitialized = false;
        [SerializeField] private bool _isPaused = false;
        [SerializeField] private int _activeVehicleCount = 0;
        [SerializeField] private int _activeSignalCount = 0;

        private BlobAssetReference<TrafficGraphBlob> _graphBlob;
        private Entity _graphSingletonEntity = Entity.Null;
        private EntityArchetype _vehicleArchetype;
        private EntityArchetype _trafficLightArchetype;

        public bool IsInitialized => _isInitialized;
        public bool IsPaused => _isPaused;
        public int ActiveVehicleCount => _activeVehicleCount;
        public BlobAssetReference<TrafficGraphBlob> ActiveGraphBlob => _graphBlob;

        private void Start()
        {
            if (AutoStart && NetworkAsset != null && NetworkAsset.Data != null)
            {
                InitializeSimulation(NetworkAsset.Data);
            }
        }

        private void OnDestroy()
        {
            ClearSimulation();
        }

        private void OnDisable()
        {
            ClearSimulation();
        }

        /// <summary>
        /// Bakes the canonical road network, spawns vehicle agents, and starts simulation.
        /// Safely disposes any existing BlobAsset to prevent memory leaks (T-16).
        /// </summary>
        /// <param name="networkData">Canonical RoadNetworkData.</param>
        public void InitializeSimulation(RoadNetworkData networkData)
        {
            if (networkData == null || networkData.Lanes.Count == 0)
            {
                Debug.LogWarning("[TrafficSimulationManager] Cannot initialize simulation: RoadNetworkData is empty or has 0 lanes.");
                return;
            }

            // 1. Clear any existing simulation state
            ClearSimulation();

            var world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
            {
                Debug.LogError("[TrafficSimulationManager] World.DefaultGameObjectInjectionWorld is null. Ensure ECS is initialized.");
                return;
            }

            var em = world.EntityManager;

            // 2. Bake unmanaged BlobAsset
            _graphBlob = TrafficGraphBaker.Bake(networkData, Allocator.Persistent);

            // 3. Set Singleton TrafficGraphReference
            _graphSingletonEntity = em.CreateEntity(typeof(TrafficGraphReference));
            em.SetComponentData(_graphSingletonEntity, new TrafficGraphReference
            {
                Value = _graphBlob,
                IsValid = true
            });

            // 4. Initialize Archetypes
            _vehicleArchetype = em.CreateArchetype(
                typeof(VehicleData),
                typeof(LocalTransform),
                typeof(HitResult),
                typeof(BVHAABB),
                typeof(LocalToWorld));

            _trafficLightArchetype = em.CreateArchetype(
                typeof(TrafficLightData));

            // 5. Spawn Traffic Lights at signaled junctions
            int juncCount = networkData.Junctions.Count;
            _activeSignalCount = 0;
            for (int j = 0; j < juncCount; j++)
            {
                var junc = networkData.Junctions[j];
                if (junc.ControlType == TrafficControlType.TrafficSignal)
                {
                    var lightEntity = em.CreateEntity(_trafficLightArchetype);
                    em.SetComponentData(lightEntity, new TrafficLightData
                    {
                        JunctionIndex = j,
                        CycleTime = junc.SignalCycleTime > 0f ? junc.SignalCycleTime : 60.0f,
                        Countdown = (junc.SignalCycleTime > 0f ? junc.SignalCycleTime : 60.0f) * 0.5f,
                        ActivePhase = 0,
                        PhaseCount = 2,
                        IsRunning = true
                    });
                    _activeSignalCount++;
                }
            }

            // 6. Spawn Vehicles distributed evenly across valid lanes
            int laneCount = networkData.Lanes.Count;
            int spawnTarget = math.min(VehicleCount, laneCount * 5);
            _activeVehicleCount = 0;

            for (int i = 0; i < spawnTarget; i++)
            {
                int laneIndex = i % laneCount;
                var lane = networkData.Lanes[laneIndex];
                if (lane.Centerline == null || lane.Centerline.Length == 0) continue;

                float laneLength = math.max(1.0f, lane.Length);
                float normalizedPos = (float)(i / (double)spawnTarget);
                normalizedPos = math.clamp(normalizedPos, 0.05f, 0.95f);

                Vector3 spawnPos = lane.EntryPosition;
                Vector3 spawnFwd = lane.EntryForward;

                if (lane.Centerline.Length > 1)
                {
                    float targetDist = normalizedPos * laneLength;
                    EvaluateLanePolyline(lane.Centerline, targetDist, out spawnPos, out spawnFwd);
                }

                var vehicleEntity = em.CreateEntity(_vehicleArchetype);

                float speed = math.min(TargetSpeedMps, lane.SpeedLimitMps);
                speed *= Random.Range(0.85f, 1.0f);

                em.SetComponentData(vehicleEntity, new VehicleData(
                    (uint)(i + 1),
                    laneIndex,
                    (int)lane.ParentSegmentId,
                    speed,
                    (float3)spawnFwd,
                    normalizedPos,
                    (float)lane.TravelDirection,
                    (float3)spawnPos,
                    lane.RelativeLaneIndex,
                    50.0f));

                em.SetComponentData(vehicleEntity, new LocalTransform
                {
                    Position = (float3)spawnPos,
                    Rotation = quaternion.LookRotation((float3)spawnFwd, new float3(0, 1, 0)),
                    Scale = 1.0f
                });

                em.SetComponentData(vehicleEntity, new HitResult
                {
                    FrontHitDistance = 50.0f,
                    HitResultPacked = 0,
                    FrontEntityId = -1
                });

                float3 halfExtent = new float3(1.0f, 0.8f, 2.0f);
                em.SetComponentData(vehicleEntity, new BVHAABB
                {
                    Min = (float3)spawnPos - halfExtent,
                    Max = (float3)spawnPos + halfExtent
                });

                em.SetComponentData(vehicleEntity, new LocalToWorld
                {
                    Value = Matrix4x4.TRS(spawnPos, Quaternion.LookRotation(spawnFwd, Vector3.up), Vector3.one)
                });

                _activeVehicleCount++;
            }

            _isInitialized = true;
            _isPaused = false;
            Debug.Log($"[TrafficSimulationManager] Simulation initialized successfully: {_activeVehicleCount} vehicles spawned, {_activeSignalCount} signals active.");
        }

        /// <summary>
        /// Pauses or unpauses vehicle and signal simulation.
        /// </summary>
        public void TogglePause()
        {
            SetPaused(!_isPaused);
        }

        public void SetPaused(bool paused)
        {
            _isPaused = paused;
            var world = World.DefaultGameObjectInjectionWorld;
            if (world != null)
            {
                var vehicleSys = world.GetExistingSystemManaged<VehicleSimulationSystem>();
                vehicleSys?.SetPaused(_isPaused);

                var lightSys = world.GetExistingSystemManaged<TrafficLightCycleSystem>();
                lightSys?.SetPaused(_isPaused);
            }
        }

        /// <summary>
        /// Clears all entities and safely disposes unmanaged BlobAsset memory (M5-05, T-16).
        /// </summary>
        public void ClearSimulation()
        {
            var world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated)
            {
                var em = world.EntityManager;

                // Destroy vehicle entities
                var vehicleQuery = em.CreateEntityQuery(typeof(VehicleData));
                if (!vehicleQuery.IsEmptyIgnoreFilter)
                {
                    em.DestroyEntity(vehicleQuery);
                }

                // Destroy traffic light entities
                var lightQuery = em.CreateEntityQuery(typeof(TrafficLightData));
                if (!lightQuery.IsEmptyIgnoreFilter)
                {
                    em.DestroyEntity(lightQuery);
                }

                // Destroy singleton entity
                if (_graphSingletonEntity != Entity.Null && em.Exists(_graphSingletonEntity))
                {
                    em.DestroyEntity(_graphSingletonEntity);
                    _graphSingletonEntity = Entity.Null;
                }
            }

            // Dispose BlobAssetReference strictly
            if (_graphBlob.IsCreated)
            {
                _graphBlob.Dispose();
                _graphBlob = default;
            }

            _isInitialized = false;
            _isPaused = false;
            _activeVehicleCount = 0;
            _activeSignalCount = 0;
        }

        private static void EvaluateLanePolyline(Vector3[] pts, float dist, out Vector3 position, out Vector3 forward)
        {
            float accumulated = 0f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                float segLen = Vector3.Distance(pts[i], pts[i + 1]);
                if (accumulated + segLen >= dist || i == pts.Length - 2)
                {
                    float remaining = dist - accumulated;
                    float t = segLen > 0.001f ? Mathf.Clamp01(remaining / segLen) : 0f;
                    position = Vector3.Lerp(pts[i], pts[i + 1], t);
                    forward = (pts[i + 1] - pts[i]).normalized;
                    return;
                }
                accumulated += segLen;
            }

            position = pts[pts.Length - 1];
            forward = (pts[pts.Length - 1] - pts[pts.Length - 2]).normalized;
        }
    }
}
