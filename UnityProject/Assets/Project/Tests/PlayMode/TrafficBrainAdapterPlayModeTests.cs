using System.Collections;
using System.Collections.Generic;
using BrainFrameWork;
using NUnit.Framework;
using Project.Bootstrap;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.TrafficAI.BrainAdapter;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    /// <summary>
    /// End-to-end PlayMode integration tests verifying TrafficSimulationManager + BrainRuntime +
    /// TrafficBrainHost on both standalone TrafficMapBuilder maps and OSM RoadNetworkData maps,
    /// including active movement, BrainDecisionTelemetry accumulation, zero errors, and leak-free Destroy.
    /// </summary>
    [TestFixture]
    public class TrafficBrainAdapterPlayModeTests
    {
        private GameObject _hostObj;

        [TearDown]
        public void TearDown()
        {
            if (_hostObj != null)
            {
                Object.DestroyImmediate(_hostObj);
                _hostObj = null;
            }
        }

        private static RoadNetworkData CreateSyntheticOsmCrossroad()
        {
            var net = new RoadNetworkData();
            net.Metadata.OriginLatitude = 21.028511;
            net.Metadata.OriginLongitude = 105.854444;
            net.Metadata.RadiusMeters = 100f;

            void AddArm(long segId, ulong wayId, Vector3 start, Vector3 end, out CanonicalLane fwd, out CanonicalLane bwd)
            {
                Vector3 dir = (end - start).normalized;
                Vector3 right = new Vector3(dir.z, 0f, -dir.x);

                net.Segments.Add(new CanonicalRoadSegment
                {
                    SegmentId = segId,
                    OsmWayId = wayId,
                    RoadClass = RoadClass.Primary,
                    Oneway = OnewayType.TwoWay,
                    ForwardLaneCount = 1,
                    BackwardLaneCount = 1,
                    TotalWidth = 7.0f,
                    SpeedLimitMps = 13.9f,
                    PolylineLocal = new[] { start, end }
                });

                Vector3 f0 = start + right * 1.75f;
                Vector3 f1 = end + right * 1.75f;
                fwd = new CanonicalLane
                {
                    LaneId = $"osm_{segId}_fwd",
                    ParentSegmentId = segId,
                    OsmWayId = wayId,
                    RelativeLaneIndex = 0,
                    TravelDirection = 1,
                    Width = 3.5f,
                    SpeedLimitMps = 13.9f,
                    TurnMask = TurnDirection.All,
                    Centerline = new[] { f0, (f0 + f1) * 0.5f, f1 },
                    Length = Vector3.Distance(f0, f1),
                    SuccessorLaneIds = new List<string>(),
                    PredecessorLaneIds = new List<string>()
                };

                Vector3 b0 = end - right * 1.75f;
                Vector3 b1 = start - right * 1.75f;
                bwd = new CanonicalLane
                {
                    LaneId = $"osm_{segId}_bwd",
                    ParentSegmentId = segId,
                    OsmWayId = wayId,
                    RelativeLaneIndex = 0,
                    TravelDirection = -1,
                    Width = 3.5f,
                    SpeedLimitMps = 13.9f,
                    TurnMask = TurnDirection.All,
                    Centerline = new[] { b0, (b0 + b1) * 0.5f, b1 },
                    Length = Vector3.Distance(b0, b1),
                    SuccessorLaneIds = new List<string>(),
                    PredecessorLaneIds = new List<string>()
                };

                net.Lanes.Add(fwd);
                net.Lanes.Add(bwd);
            }

            AddArm(1, 101UL, new Vector3(-75f, 0f, 0f), new Vector3(-8f, 0f, 0f), out CanonicalLane wIn, out CanonicalLane wOut);
            AddArm(2, 102UL, new Vector3(8f, 0f, 0f), new Vector3(75f, 0f, 0f), out CanonicalLane eOut, out CanonicalLane eIn);
            AddArm(3, 103UL, new Vector3(0f, 0f, -75f), new Vector3(0f, 0f, -8f), out CanonicalLane sIn, out CanonicalLane sOut);
            AddArm(4, 104UL, new Vector3(0f, 0f, 8f), new Vector3(0f, 0f, 75f), out CanonicalLane nOut, out CanonicalLane nIn);

            var junc = new CanonicalJunction
            {
                JunctionId = 1UL,
                OsmNodeId = 1UL,
                Position = Vector3.zero,
                ControlType = TrafficControlType.TrafficSignal,
                SignalCycleTime = 36f
            };
            net.Junctions.Add(junc);

            void Link(CanonicalLane from, CanonicalLane to, TurnDirection turn)
            {
                from.SuccessorLaneIds.Add(to.LaneId);
                to.PredecessorLaneIds.Add(from.LaneId);
                if (!junc.IncomingLaneIds.Contains(from.LaneId)) junc.IncomingLaneIds.Add(from.LaneId);
                if (!junc.OutgoingLaneIds.Contains(to.LaneId)) junc.OutgoingLaneIds.Add(to.LaneId);
                junc.TurnConnections.Add(new LaneTurnConnection
                {
                    ConnectionId = LaneTurnConnection.GenerateId(from.LaneId, to.LaneId),
                    FromLaneId = from.LaneId,
                    ToLaneId = to.LaneId,
                    TurnType = turn,
                    CurveGeometry = new[] { from.ExitPosition, Vector3.zero, to.EntryPosition },
                    Length = Vector3.Distance(from.ExitPosition, to.EntryPosition)
                });
            }

            Link(wIn, eOut, TurnDirection.Straight);
            Link(wIn, nOut, TurnDirection.Left);
            Link(wIn, sOut, TurnDirection.Right);

            Link(eIn, wOut, TurnDirection.Straight);
            Link(eIn, sOut, TurnDirection.Left);
            Link(eIn, nOut, TurnDirection.Right);

            Link(sIn, nOut, TurnDirection.Straight);
            Link(sIn, wOut, TurnDirection.Left);
            Link(sIn, eOut, TurnDirection.Right);

            Link(nIn, sOut, TurnDirection.Straight);
            Link(nIn, eOut, TurnDirection.Left);
            Link(nIn, wOut, TurnDirection.Right);

            net.BuildIndexes();
            return net;
        }

        private GameObject CreateHostRig(out TrafficSimulationManager manager, out BrainRuntime runtime, out TrafficBrainHost host)
        {
            _hostObj = new GameObject("PlayMode_TrafficBrainHost");
            manager = _hostObj.AddComponent<TrafficSimulationManager>();
            manager.AutoStart = false;
            manager.VehicleCount = 24;
            manager.TargetSpeedMps = 13.5f;
            manager.FixedStepSec = 1f / 30f;
            manager.RenderVehicles = true;

            runtime = _hostObj.AddComponent<BrainRuntime>();
            host = _hostObj.AddComponent<TrafficBrainHost>();
            host.SimulationManager = manager;
            host.UseBuiltInDemoPreset = true;
            host.DecisionIntervalSec = 0.05f;
            host.EnableStaggeredUpdates = true;
            host.EnableLongitudinalScope = true;
            host.EnableLateralScope = true;
            host.EnableRoutingScope = true;

            return _hostObj;
        }

        private static IEnumerator RunAndVerifySimulation(
            GameObject hostObj,
            TrafficSimulationManager manager,
            TrafficBrainHost host)
        {
            Assert.IsTrue(manager.IsInitialized, "TrafficSimulationManager must be initialized.");
            Assert.IsTrue(host.IsBound, "TrafficBrainHost must be bound to TrafficSimulationManager.");
            Assert.IsNotNull(host.Provider, "BrainFrameworkDecisionProvider must be created.");
            Assert.IsNotNull(host.Telemetry, "BrainDecisionTelemetry must be available.");
            Assert.Greater(manager.ActiveVehicleCount, 0, "Vehicles must spawn on the network.");

            TrafficSimulationEngine engineRef = manager.Engine;

            // Record initial positions so we can verify actual vehicle displacement
            var initialPositions = new Dictionary<int, float3>();
            for (int i = 0; i < engineRef.State.Capacity; i++)
            {
                if (engineRef.State.Active[i] != 0)
                {
                    initialPositions[i] = engineRef.State.Kinematics[i].Position;
                }
            }

            // Run for 60 PlayMode frames
            for (int frame = 0; frame < 60; frame++)
            {
                yield return null;
            }

            // Guard against ultra-fast headless frames where 60 frames took less than one FixedStepSec + DecisionIntervalSec
            int guardIterations = 0;
            while ((engineRef.StepIndex < 10 || host.Telemetry.TotalSteps == 0) && guardIterations < 20)
            {
                yield return new WaitForSeconds(0.05f);
                guardIterations++;
            }

            int movingOrDisplaced = 0;
            for (int i = 0; i < engineRef.State.Capacity; i++)
            {
                if (engineRef.State.Active[i] == 0) continue;
                VehicleKinematics kin = engineRef.State.Kinematics[i];
                Assert.IsFalse(float.IsNaN(kin.Speed));
                Assert.GreaterOrEqual(kin.Speed, 0f);

                bool displaced = initialPositions.TryGetValue(i, out float3 startPos) &&
                                 math.distance(startPos, kin.Position) > 0.25f;
                if (kin.Speed > 0.1f || displaced)
                {
                    movingOrDisplaced++;
                }
            }

            Assert.Greater(movingOrDisplaced, 0, "Active vehicles must move during 60 PlayMode frames.");
            Assert.Greater(host.Telemetry.TotalSteps, 0L, "BrainDecisionTelemetry.TotalSteps must be > 0.");
            Assert.AreEqual(0L, host.Telemetry.TotalErrors, "BrainDecisionTelemetry.TotalErrors must be 0.");

            // Destroy GameObject and verify clean leak-free disposal on OnDestroy
            TrafficGraphData graphRef = engineRef.Graph;
            TrafficSimulationState stateRef = engineRef.State;
            Object.Destroy(hostObj);
            yield return null;
            yield return null;

            Assert.IsFalse(engineRef.IsInitialized, "Engine must be disposed when host GameObject is destroyed.");
            Assert.IsNull(engineRef.Graph, "Disposed engine must clear Graph reference on Destroy.");
            Assert.IsFalse(graphRef.IsCreated, "Unmanaged Graph NativeArrays must be disposed on Destroy.");
            Assert.IsNull(engineRef.State, "Disposed engine must clear State reference on Destroy.");
            Assert.IsFalse(stateRef.IsCreated, "Unmanaged State NativeArrays must be disposed on Destroy.");
        }

        [UnityTest]
        [Description("Runs TrafficSimulationManager + BrainRuntime + TrafficBrainHost for 60 frames on a standalone TrafficMapBuilder network")]
        public IEnumerator TrafficBrainHost_OnTrafficMapBuilderNetwork_Runs60FramesAndDisposesCleanly()
        {
            GameObject hostObj = CreateHostRig(
                out TrafficSimulationManager manager,
                out BrainRuntime runtime,
                out TrafficBrainHost host);

            // Allow Awake/Start to bind host + demo preset scopes
            yield return null;

            Assert.IsNotNull(runtime);
            Assert.IsTrue(runtime.HasScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal));
            Assert.IsTrue(runtime.HasScope<BrainContext, LateralCommand>(TrafficScopeIds.Lateral));
            Assert.IsTrue(runtime.HasScope<BrainContext, RoutingCommand>(TrafficScopeIds.Routing));

            TrafficMapDescriptor map = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 80f,
                lanesPerDirection: 2,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.TrafficSignal,
                signalCycleTime: 36f);

            manager.InitializeSimulation(map);
            yield return RunAndVerifySimulation(hostObj, manager, host);
            _hostObj = null;
        }

        [UnityTest]
        [Description("Runs TrafficSimulationManager + BrainRuntime + TrafficBrainHost for 60 frames on a synthetic OSM RoadNetworkData via OsmRoadNetworkMapAdapter")]
        public IEnumerator TrafficBrainHost_OnSyntheticOsmRoadNetwork_Runs60FramesAndDisposesCleanly()
        {
            GameObject hostObj = CreateHostRig(
                out TrafficSimulationManager manager,
                out BrainRuntime runtime,
                out TrafficBrainHost host);

            // Allow Awake/Start to bind host + demo preset scopes
            yield return null;

            Assert.IsNotNull(runtime);
            RoadNetworkData osmNetwork = CreateSyntheticOsmCrossroad();
            Assert.IsNotNull(osmNetwork);

            // Uses TrafficSimulationManager.InitializeSimulation(RoadNetworkData) -> OsmRoadNetworkMapAdapter.ToMapDescriptor
            manager.InitializeSimulation(osmNetwork);
            yield return RunAndVerifySimulation(hostObj, manager, host);
            _hostObj = null;
        }
    }
}
