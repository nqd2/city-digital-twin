using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Diagnostics.Editor.Experiments;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Traffic.Meso;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Integration and paired-comparison EditMode tests for Voronoi Meso coordination
    /// on the real Nguyen Trai 400 m OSM road network asset (ODbL, © OpenStreetMap contributors).
    /// Covers region clustering/ownership, overpass layer separation, simulation stability,
    /// cross-region handoffs, and matched meso-off vs meso-on comparisons (fixed and adaptive signals).
    /// </summary>
    public class NguyenTraiMesoTests
    {
        private const string AssetPath = "Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset";
        private const uint TestSeed = 20261224u;
        private const float FixedStepSec = 1f / 30f;
        private const float GlobalMaxSpeedMps = 14.0f;

        private static TrafficMapDescriptor LoadNguyenTrai400mMap()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(AssetPath);
            Assert.IsNotNull(asset, $"Missing road network asset at '{AssetPath}'.");
            Assert.IsNotNull(asset.Data, "RoadNetworkAsset.Data is null.");

            TrafficMapDescriptor map = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data);
            Assert.IsNotNull(map, "OsmRoadNetworkMapAdapter.ToMapDescriptor returned null.");
            Assert.Greater(map.Lanes.Count, 100, "Expected real Nguyen Trai 400m asset to contain >100 lanes.");
            Assert.Greater(map.Junctions.Count, 10, "Expected real Nguyen Trai 400m asset to contain >10 junctions.");
            return map;
        }

        private static TrafficConfig CreateBaseConfig(bool adaptiveSignals, uint seed = TestSeed)
        {
            TrafficConfig cfg = TrafficConfig.Default;
            cfg.Profile = TrafficProfile.VietnamUrban;
            cfg.EnableAdaptiveSignals = adaptiveSignals;
            cfg.EnableDynamicLaneSelection = true;
            cfg.EnableCongestionRouting = true;
            cfg.EnableBlockedJunctionCheck = true;
            cfg.EnablePriorityRules = true;
            cfg.RandomizeInitialFleet = true;
            cfg.StrictBoundaryToBoundaryFlow = true;
            cfg.RandomSeed = seed;
            return cfg;
        }

        [Test]
        public void VoronoiPartition_NguyenTrai400m_ValidClustersCoverageAndLayerSeparation()
        {
            TrafficMapDescriptor map = LoadNguyenTrai400mMap();

            using (var graph = TrafficGraphBuilder.Build(map, Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated);

                VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);
                Assert.Greater(regionMap.RegionCount, 0, "Real Nguyen Trai graph must produce at least one Voronoi region.");

                int multiNodeClusters = 0;
                int signaledRegions = 0;
                int maxClusterSize = 0;
                var layerSet = new HashSet<sbyte>();

                for (int j = 0; j < graph.Junctions.Length; j++)
                    layerSet.Add(graph.Junctions[j].Layer);

                // Every cluster's member junctions must share the exact same layer (no overpass merged with ground road).
                for (int r = 0; r < regionMap.RegionCount; r++)
                {
                    VoronoiRegionCluster cluster = regionMap.GetRegion(r);
                    Assert.GreaterOrEqual(cluster.JunctionCount, 1);
                    if (cluster.JunctionCount > 1) multiNodeClusters++;
                    if (cluster.JunctionCount > maxClusterSize) maxClusterSize = cluster.JunctionCount;
                    if (cluster.HasTrafficSignal) signaledRegions++;

                    for (int k = 0; k < cluster.JunctionCount; k++)
                    {
                        int jIdx = regionMap.GetClusterJunctionAt(r, k);
                        Assert.AreEqual(r, regionMap.GetClusterRegionForJunction(jIdx));
                        Assert.AreEqual(
                            cluster.Layer,
                            graph.Junctions[jIdx].Layer,
                            $"Region {r} merged junction {jIdx} from a different layer (overpass leak).");
                    }

                    // Neighbor adjacency must be strictly symmetric and never self-referential.
                    for (int n = 0; n < cluster.NeighborCount; n++)
                    {
                        int neighborId = regionMap.GetNeighborAt(r, n);
                        Assert.AreNotEqual(r, neighborId, $"Region {r} lists itself as a neighbor.");
                        Assert.IsTrue(
                            regionMap.AreNeighbors(neighborId, r),
                            $"Neighbor relation is asymmetric between regions {r} and {neighborId}.");
                    }
                }

                // Verify lane coverage, O(1) lookup consistency, and exact undirected road-length bisector identity.
                int drivableCount = 0;
                int ownedDrivableCount = 0;
                int splitLaneCount = 0;
                int unownedDifferentLayerCount = 0;

                for (int l = 0; l < graph.Lanes.Length; l++)
                {
                    LaneData lane = graph.Lanes[l];
                    if ((VehicleTypeMask)lane.AllowedVehicleMask == VehicleTypeMask.None)
                        continue;

                    drivableCount++;
                    LaneVoronoiPartition part = regionMap.GetLanePartition(l);
                    Assert.AreEqual(l, part.LaneIndex);
                    Assert.AreEqual(lane.Length, part.LaneLength, 1e-4f);

                    int ownerStart = regionMap.GetOwnerRegion(l, 0f);
                    int ownerEnd = regionMap.GetOwnerRegion(l, lane.Length);

                    if (ownerStart >= 0 || ownerEnd >= 0)
                    {
                        ownedDrivableCount++;
                        Assert.GreaterOrEqual(part.SplitDistance, 0f);
                        Assert.LessOrEqual(part.SplitDistance, part.LaneLength + 1e-4f);

                        if (part.IsSplit)
                        {
                            splitLaneCount++;
                            Assert.AreNotEqual(part.UpstreamRegionId, part.DownstreamRegionId);
                            Assert.AreEqual(part.UpstreamRegionId, ownerStart);
                            Assert.AreEqual(part.DownstreamRegionId, ownerEnd);
                            Assert.AreEqual(part.UpstreamRegionId, regionMap.GetOwnerRegion(l, math.max(0f, part.SplitDistance - 0.01f)));
                            Assert.AreEqual(part.DownstreamRegionId, regionMap.GetOwnerRegion(l, math.min(lane.Length, part.SplitDistance + 0.01f)));

                            // Undirected road-length bisector identity.
                            float distFromUp = part.UpstreamEndDistanceToRegion + part.SplitDistance;
                            float distFromDown = part.DownstreamEndDistanceToRegion + (part.LaneLength - part.SplitDistance);
                            Assert.AreEqual(distFromUp, distFromDown, 0.05f, $"Lane {l} split violates midpoint equality.");

                            // Every split lane must expose a matching boundary edge.
                            Assert.IsTrue(regionMap.TryGetBoundaryEdge(l, out RegionBoundaryEdge edge));
                            Assert.AreEqual(part.UpstreamRegionId, edge.FromRegionId);
                            Assert.AreEqual(part.DownstreamRegionId, edge.ToRegionId);
                            Assert.AreEqual(part.SplitDistance, edge.SplitDistance, 1e-3f);
                        }
                    }
                    else if (lane.Layer != 0)
                    {
                        unownedDifferentLayerCount++;
                    }
                }

                // Verify MesoFlowTracker classifies real transitions cleanly.
                var tracker = new MesoFlowTracker(graph, regionMap);
                Assert.AreEqual(graph.Transitions.Length, tracker.MovementCount);

                int dedicatedLanes = 0;
                int sharedLanes = 0;
                for (int l = 0; l < graph.Lanes.Length; l++)
                {
                    if (graph.Lanes[l].TransitionCount <= 0) continue;
                    if (tracker.IsLaneDedicated(l)) dedicatedLanes++;
                    else sharedLanes++;
                }

                float coveragePct = drivableCount > 0 ? (100f * ownedDrivableCount / drivableCount) : 0f;
                Assert.Greater(coveragePct, 50f, "Majority of connected drivable lanes on Nguyen Trai 400m should be assigned to a Voronoi region.");
                Assert.Greater(splitLaneCount, 0, "Multi-region real map should contain split lanes across region boundaries.");
                Assert.Greater(regionMap.BoundaryEdgeCount, 0);

                Debug.Log(
                    $"[NguyenTraiMesoTests] Coverage: junctions={graph.Junctions.Length} (layers={layerSet.Count}), " +
                    $"regions={regionMap.RegionCount} (signaled={signaledRegions}, multiNodeClusters={multiNodeClusters}, maxCluster={maxClusterSize}), " +
                    $"drivableLanes={drivableCount}, owned={ownedDrivableCount} ({coveragePct:F1}%), " +
                    $"splitLanes={splitLaneCount}, boundaryEdges={regionMap.BoundaryEdgeCount}, " +
                    $"unownedElevatedLanes={unownedDifferentLayerCount}, " +
                    $"dedicatedOutLanes={dedicatedLanes}, sharedOutLanes={sharedLanes}, movements={tracker.MovementCount}");
            }
        }

        [Test]
        public void Simulation_NguyenTrai400m_FixedSignals_MesoOffVsOn_ProgressStabilityAndHandoffs()
        {
            RunMatchedFleetComparison(adaptiveSignals: false, fleetSize: 160, simDurationSec: 20f);
        }

        [Test]
        public void Simulation_NguyenTrai400m_AdaptiveSignals_MesoOffVsOn_ProgressStabilityAndHandoffs()
        {
            RunMatchedFleetComparison(adaptiveSignals: true, fleetSize: 160, simDurationSec: 20f);
        }

        [Test]
        public void PairedFixedSchedule_NguyenTrai400m_FixedSignals_ReportsHonestMetrics()
        {
            RunPairedMultiRegionSchedule(adaptiveSignals: false, tripsPerRoute: 3, maxRoutes: 6);
        }

        [Test]
        public void PairedFixedSchedule_NguyenTrai400m_AdaptiveSignals_ReportsHonestMetrics()
        {
            RunPairedMultiRegionSchedule(adaptiveSignals: true, tripsPerRoute: 3, maxRoutes: 6);
        }

        private static void RunMatchedFleetComparison(bool adaptiveSignals, int fleetSize, float simDurationSec)
        {
            TrafficMapDescriptor map = LoadNguyenTrai400mMap();
            TrafficConfig config = CreateBaseConfig(adaptiveSignals, TestSeed);
            int totalSteps = Math.Max(30, Mathf.RoundToInt(simDurationSec / FixedStepSec));
            string modeLabel = adaptiveSignals ? "AdaptiveSignals" : "FixedSignals";

            FleetRunSummary offSummary = RunDenseFleetArm(map, config, fleetSize, totalSteps, enableMeso: false);
            FleetRunSummary onSummary = RunDenseFleetArm(map, config, fleetSize, totalSteps, enableMeso: true);

            // Both arms must progress cleanly without numerical instability.
            Assert.Greater(offSummary.AvgSpeedKmh, 0f, $"{modeLabel} Meso-OFF produced zero average speed.");
            Assert.Greater(onSummary.AvgSpeedKmh, 0f, $"{modeLabel} Meso-ON produced zero average speed.");
            Assert.Greater(onSummary.RegionCount, 0);
            Assert.AreEqual(0, onSummary.OwnerMismatchSamples, $"{modeLabel} violated single-owner invariant during live simulation.");
            Assert.AreEqual(0, onSummary.NonFiniteVehicleSamples, $"{modeLabel} Meso-ON produced NaN/Infinity kinematics.");
            Assert.AreEqual(0, offSummary.NonFiniteVehicleSamples, $"{modeLabel} Meso-OFF produced NaN/Infinity kinematics.");
            Assert.AreEqual(0, onSummary.SharedLanePacingViolations, $"{modeLabel} paced a vehicle on a shared lane.");

            // Signal config must not be mutated by meso controller.
            Assert.AreEqual(adaptiveSignals, onSummary.ConfigAdaptiveAfterRun);

            Debug.Log(
                $"[NguyenTraiMesoTests] DenseFleet ({modeLabel}, fleet={fleetSize}, steps={totalSteps}, dur={simDurationSec:F1}s, seed={TestSeed}):\n" +
                $"  OFF: active={offSummary.ActiveVehicles}, completed={offSummary.CompletedTrips}, avgSpeed={offSummary.AvgSpeedKmh:F2} km/h, " +
                $"stopped={offSummary.StoppedPercent:F1}%, waitingSig={offSummary.WaitingSignalVehicles}, blockedJunc={offSummary.BlockedJunctionVehicles}\n" +
                $"  ON : active={onSummary.ActiveVehicles}, completed={onSummary.CompletedTrips}, avgSpeed={onSummary.AvgSpeedKmh:F2} km/h, " +
                $"stopped={onSummary.StoppedPercent:F1}%, waitingSig={onSummary.WaitingSignalVehicles}, blockedJunc={onSummary.BlockedJunctionVehicles}\n" +
                $"  MesoTelemetry: regions={onSummary.RegionCount}, ownershipTransfers={onSummary.Telemetry.OwnershipTransferCount}, " +
                $"commitmentHandoffs={onSummary.Telemetry.CommitmentHandoffCount}, activeGoals={onSummary.Telemetry.ActiveGoalCount}, " +
                $"accepted={onSummary.Telemetry.AcceptedCount}, deferredUnsafe={onSummary.Telemetry.DeferredUnsafeCount}, " +
                $"rejectedUnwilling={onSummary.Telemetry.RejectedUnwillingCount}, refusalSuppressed={onSummary.Telemetry.RefusalSuppressedCount}, " +
                $"pacingIssued={onSummary.Telemetry.PacingGoalsIssuedCount}, pacingSuppressedShared={onSummary.Telemetry.PacingSuppressedSharedLaneCount}, " +
                $"gapConfirms={onSummary.Telemetry.PhysicalGapConfirmCount}, maxDischarge={onSummary.MaxObservedDischargeRate:F2} veh/s, " +
                $"maxQueueLen={onSummary.MaxObservedQueueLengthMeters:F1} m\n" +
                $"  Caveat: AutoManageDemand keeps ActiveVehicles near {fleetSize}; this dense-fleet check validates stability/progress/handoffs, " +
                $"not the fixed-schedule A/B delay gate.");
        }

        private struct FleetRunSummary
        {
            public int ActiveVehicles;
            public int CompletedTrips;
            public float AvgSpeedKmh;
            public float StoppedPercent;
            public int WaitingSignalVehicles;
            public int BlockedJunctionVehicles;
            public int RegionCount;
            public int OwnerMismatchSamples;
            public int NonFiniteVehicleSamples;
            public int SharedLanePacingViolations;
            public float MaxObservedDischargeRate;
            public float MaxObservedQueueLengthMeters;
            public bool ConfigAdaptiveAfterRun;
            public MesoTelemetrySnapshot Telemetry;
        }

        private static FleetRunSummary RunDenseFleetArm(
            TrafficMapDescriptor map,
            TrafficConfig config,
            int fleetSize,
            int totalSteps,
            bool enableMeso)
        {
            var summary = new FleetRunSummary();
            using (var engine = new TrafficSimulationEngine(
                       map,
                       targetVehicleCount: fleetSize,
                       globalMaxSpeedMps: GlobalMaxSpeedMps,
                       config: config,
                       initialCapacity: fleetSize + 128,
                       spawnInitialFleet: true))
            {
                VoronoiMesoCoordinator coordinator = null;
                if (enableMeso)
                {
                    VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
                    coordinator = new VoronoiMesoCoordinator(engine.Graph, regionMap, MesoCoordinatorOptions.Default);
                    engine.SetMesoCoordinator(coordinator);
                    summary.RegionCount = regionMap.RegionCount;
                }

                int[] prevExpectedOwner = enableMeso ? new int[engine.State.Capacity] : null;
                int[] prevLane = enableMeso ? new int[engine.State.Capacity] : null;
                uint[] prevTripIds = enableMeso ? new uint[engine.State.Capacity] : null;
                bool hasPrevOwners = false;

                for (int step = 0; step < totalSteps; step++)
                {
                    engine.Step(FixedStepSec);

                    if (coordinator != null)
                    {
                        // StepRegions ran at the start of this step using the end state of step-1.
                        // Therefore coordinator.GetVehicleOwnerRegion(v) MUST exactly match prevExpectedOwner[v]
                        // for every vehicle that stayed active with the same TripId.
                        CheckOwnershipAndKinematics(
                            engine,
                            coordinator,
                            prevExpectedOwner,
                            prevLane,
                            prevTripIds,
                            hasPrevOwners,
                            checkKinematics: (step % 30) == 29 || step == totalSteps - 1,
                            ref summary);
                        hasPrevOwners = true;
                    }
                    else if ((step % 30) == 29 || step == totalSteps - 1)
                    {
                        CheckKinematicsOnly(engine, ref summary);
                    }
                }

                TrafficSimulationMetrics m = engine.Metrics;
                summary.ActiveVehicles = m.ActiveVehicles;
                summary.CompletedTrips = m.TotalCompletedTrips;
                summary.AvgSpeedKmh = m.AverageSpeedKmh;
                summary.StoppedPercent = m.StoppedPercent;
                summary.WaitingSignalVehicles = m.WaitingSignalVehicles;
                summary.BlockedJunctionVehicles = m.BlockedJunctionVehicles;
                summary.ConfigAdaptiveAfterRun = engine.Config.EnableAdaptiveSignals;

                if (coordinator != null)
                {
                    summary.Telemetry = coordinator.Telemetry;
                    for (int t = 0; t < coordinator.FlowTracker.MovementCount; t++)
                    {
                        MovementFlowStats fs = coordinator.FlowTracker.GetMovementStats(t);
                        if (fs.DischargeRateVehPerSec > summary.MaxObservedDischargeRate)
                            summary.MaxObservedDischargeRate = fs.DischargeRateVehPerSec;
                        if (fs.QueueLengthMeters > summary.MaxObservedQueueLengthMeters)
                            summary.MaxObservedQueueLengthMeters = fs.QueueLengthMeters;
                    }
                }
            }

            return summary;
        }

        private static void CheckKinematicsOnly(TrafficSimulationEngine engine, ref FleetRunSummary summary)
        {
            TrafficSimulationState state = engine.State;
            for (int v = 0; v < state.Capacity; v++)
            {
                if (state.Active[v] == 0) continue;
                VehicleKinematics kin = state.Kinematics[v];
                if (!math.isfinite(kin.Speed) ||
                    !math.isfinite(kin.DistanceAlongLane) ||
                    !math.isfinite(kin.Position.x) ||
                    !math.isfinite(kin.Position.y) ||
                    !math.isfinite(kin.Position.z))
                {
                    summary.NonFiniteVehicleSamples++;
                }
            }
        }

        private static void CheckOwnershipAndKinematics(
            TrafficSimulationEngine engine,
            VoronoiMesoCoordinator coordinator,
            int[] prevExpectedOwner,
            int[] prevLane,
            uint[] prevTripIds,
            bool hasPrevOwners,
            bool checkKinematics,
            ref FleetRunSummary summary)
        {
            TrafficSimulationState state = engine.State;
            double simTime = engine.SimulationTimeSec;
            int regionCount = coordinator.RegionMap.RegionCount;

            for (int v = 0; v < state.Capacity; v++)
            {
                if (state.Active[v] == 0)
                {
                    prevTripIds[v] = 0u;
                    prevExpectedOwner[v] = -1;
                    prevLane[v] = -1;
                    continue;
                }

                VehicleKinematics kin = state.Kinematics[v];
                uint tripId = state.Behavior[v].TripId;

                if (checkKinematics)
                {
                    if (!math.isfinite(kin.Speed) ||
                        !math.isfinite(kin.DistanceAlongLane) ||
                        !math.isfinite(kin.Position.x) ||
                        !math.isfinite(kin.Position.y) ||
                        !math.isfinite(kin.Position.z))
                    {
                        summary.NonFiniteVehicleSamples++;
                    }
                }

                int owner = coordinator.GetVehicleOwnerRegion(v);
                if (owner < -1 || owner >= regionCount)
                {
                    summary.OwnerMismatchSamples++;
                }
                else if (hasPrevOwners && prevTripIds[v] == tripId && tripId != 0u && owner != prevExpectedOwner[v])
                {
                    summary.OwnerMismatchSamples++;
                }

                if (hasPrevOwners &&
                    prevTripIds[v] == tripId &&
                    prevLane[v] >= 0 &&
                    prevLane[v] < engine.Graph.Lanes.Length &&
                    coordinator.TryGetVehicleGoal(v, tripId, simTime, out MesoGoal goal) &&
                    goal.Kind == MesoGoalKind.PaceApproach &&
                    !coordinator.FlowTracker.IsLaneDedicated(prevLane[v]))
                {
                    summary.SharedLanePacingViolations++;
                }

                prevTripIds[v] = tripId;
                prevLane[v] = kin.TransitionIndex < 0 ? kin.LaneIndex : -1;
                prevExpectedOwner[v] = kin.TransitionIndex >= 0
                    ? coordinator.RegionMap.GetOwnerRegionForTransition(engine.Graph, kin.TransitionIndex)
                    : coordinator.RegionMap.GetOwnerRegion(kin.LaneIndex, kin.DistanceAlongLane);
            }
        }

        private static void RunPairedMultiRegionSchedule(bool adaptiveSignals, int tripsPerRoute, int maxRoutes)
        {
            TrafficMapDescriptor map = LoadNguyenTrai400mMap();
            string modeLabel = adaptiveSignals ? "AdaptiveSignals" : "FixedSignals";

            List<int[]> multiRegionRoutes;
            using (var graph = TrafficGraphBuilder.Build(map, Allocator.Temp))
            {
                VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);
                multiRegionRoutes = DiscoverMultiRegionBoundaryRoutes(graph, regionMap, maxRoutes);
            }

            if (multiRegionRoutes.Count == 0)
            {
                Assert.Ignore("No multi-region boundary-to-boundary routes discovered on NguyenTrai400mRoadNetwork.");
                return;
            }

            var schedule = new List<ScheduledTripSpec>();
            int schedIdx = 0;
            for (int wave = 0; wave < tripsPerRoute; wave++)
            {
                for (int r = 0; r < multiRegionRoutes.Count; r++)
                {
                    int[] route = multiRegionRoutes[r];
                    uint tripHash = (uint)(schedIdx + 1);
                    schedule.Add(new ScheduledTripSpec
                    {
                        ScheduleIndex = schedIdx,
                        ScheduledTimeSec = wave * 3.0 + r * 0.6,
                        OriginLaneIndex = route[0],
                        DestinationLaneIndex = route[route.Length - 1],
                        MovementId = r,
                        MovementLabel = $"NT_Route_{r}({route[0]}->{route[route.Length - 1]})",
                        VehicleType = (schedIdx % 3 == 0) ? VehicleType.Car : VehicleType.Motorbike,
                        SubLaneIndex = (byte)(schedIdx % 3),
                        SpeedPreference = 1.0f,
                        CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(TestSeed, tripHash),
                        RecklessFlag = 0,
                        ExplicitRoute = route
                    });
                    schedIdx++;
                }
            }

            TrafficConfig baseCfg = CreateBaseConfig(adaptiveSignals, TestSeed);
            baseCfg.RandomizeInitialFleet = false;

            var expCfg = new PairedExperimentConfig
            {
                DeltaTimeSec = FixedStepSec,
                GlobalMaxSpeedMps = GlobalMaxSpeedMps,
                CutoffSimTimeSec = 35.0,
                MaxDrainHorizonSec = 95.0,
                VehicleCapacity = 128,
                ForceFixedTimeSignals = !adaptiveSignals
            };

            PairedComparisonResult res = PairedExperimentRunner.RunPaired(
                map,
                baseCfg,
                schedule,
                expCfg,
                engine =>
                {
                    var regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
                    return new VoronoiMesoCoordinator(engine.Graph, regionMap, MesoCoordinatorOptions.Default);
                },
                coord => ((VoronoiMesoCoordinator)coord).Telemetry);

            Assert.AreEqual(schedule.Count, res.Baseline.TotalScheduledTrips);
            Assert.AreEqual(schedule.Count, res.Treatment.TotalScheduledTrips);
            Assert.Greater(res.Baseline.CompletedTrips, 0, $"{modeLabel} Baseline completed 0 scheduled trips.");
            Assert.Greater(res.Treatment.CompletedTrips, 0, $"{modeLabel} Treatment completed 0 scheduled trips.");
            Assert.IsFalse(double.IsNaN(res.Baseline.TotalDelaySec) || double.IsInfinity(res.Baseline.TotalDelaySec));
            Assert.IsFalse(double.IsNaN(res.Treatment.TotalDelaySec) || double.IsInfinity(res.Treatment.TotalDelaySec));

            string outcomeNote = (res.HasIncompleteTripsAfterDrain || res.Baseline.DisappearedEarlyCount > 0 || res.Treatment.DisappearedEarlyCount > 0)
                ? "INCONCLUSIVE (incomplete trips after drain and/or early disappearances observed; do not treat as pass)."
                : "Complete paired smoke comparison (lightly loaded, not a statistically powered congestion A/B gate).";

            var diag = new System.Text.StringBuilder();
            AppendAbnormalTripDiagnostics(diag, "Base", res.Baseline, schedule, map);
            AppendAbnormalTripDiagnostics(diag, "Treat", res.Treatment, schedule, map);

            Debug.Log(
                $"[NguyenTraiMesoTests] PairedSchedule ({modeLabel}, routes={multiRegionRoutes.Count}, trips={schedule.Count}):\n" +
                res.FormatReport() +
                $"  TreatmentMeso: transfers={res.Treatment.MesoTelemetry.OwnershipTransferCount}, " +
                $"handoffs={res.Treatment.MesoTelemetry.CommitmentHandoffCount}, " +
                $"pacingIssued={res.Treatment.MesoTelemetry.PacingGoalsIssuedCount}, " +
                $"pacingSuppressedShared={res.Treatment.MesoTelemetry.PacingSuppressedSharedLaneCount}\n" +
                diag +
                $"  Verdict: {outcomeNote}");
        }

        private static void AppendAbnormalTripDiagnostics(
            System.Text.StringBuilder sb,
            string armLabel,
            ExperimentRunResult run,
            List<ScheduledTripSpec> schedule,
            TrafficMapDescriptor map)
        {
            for (int i = 0; i < run.TripOutcomes.Count; i++)
            {
                TripOutcomeRecord rec = run.TripOutcomes[i];
                if (rec.IsCompleted && rec.ReachedIntendedDestination)
                    continue;

                ScheduledTripSpec spec = schedule[rec.ScheduleIndex];
                long destSeg = (spec.DestinationLaneIndex >= 0 && spec.DestinationLaneIndex < map.Lanes.Count)
                    ? map.Lanes[spec.DestinationLaneIndex].ParentSegmentId
                    : -1L;
                long finalSeg = (rec.FinalLaneIndex >= 0 && rec.FinalLaneIndex < map.Lanes.Count)
                    ? map.Lanes[rec.FinalLaneIndex].ParentSegmentId
                    : -1L;
                string sameSegFlag = (destSeg >= 0 && destSeg == finalSeg) ? "SAME_SEG_EXIT" : "DIFF_SEG";
                string kind = !rec.IsCompleted ? "INCOMPLETE" : "EARLY_DISAPPEAR";
                sb.AppendLine(
                    $"  [{armLabel} {kind}] idx={rec.ScheduleIndex} move={rec.MovementId} type={spec.VehicleType} " +
                    $"orig={spec.OriginLaneIndex} dest={spec.DestinationLaneIndex}(seg={destSeg}) " +
                    $"final={rec.FinalLaneIndex}(seg={finalSeg},{sameSegFlag}) " +
                    $"ff={rec.FreeFlowTravelTimeSec:F1}s actual={rec.ActualOrCensoredTravelTimeSec:F1}s delay={rec.DelaySec:F1}s");
            }
        }

        private static List<int[]> DiscoverMultiRegionBoundaryRoutes(
            TrafficGraphData graph,
            VoronoiRegionMap regionMap,
            int maxRoutes)
        {
            var routes = new List<int[]>();
            var usedPairs = new HashSet<long>();
            int laneCount = graph.Lanes.Length;
            var parent = new int[laneCount];
            var visited = new int[laneCount];
            var queue = new Queue<int>(64);
            int stamp = 0;

            for (int e = 0; e < graph.BoundaryEntryLanes.Length && routes.Count < maxRoutes; e++)
            {
                int startLane = graph.BoundaryEntryLanes[e];
                if (startLane < 0 || startLane >= laneCount) continue;
                int startRegion = regionMap.GetOwnerRegion(startLane, 0f);
                if (startRegion < 0) continue;

                stamp++;
                queue.Clear();
                queue.Enqueue(startLane);
                visited[startLane] = stamp;
                parent[startLane] = -1;

                int foundExit = -1;
                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    LaneData lane = graph.Lanes[cur];

                    if (cur != startLane && (lane.Flags & (byte)LaneFlags.BoundaryExit) != 0)
                    {
                        int endRegion = regionMap.GetOwnerRegion(cur, lane.Length);
                        if (endRegion >= 0 && endRegion != startRegion)
                        {
                            long pairKey = ((long)startLane << 32) | (uint)cur;
                            if (usedPairs.Add(pairKey))
                            {
                                foundExit = cur;
                                break;
                            }
                        }
                    }

                    int tEnd = lane.TransitionStart + lane.TransitionCount;
                    for (int t = lane.TransitionStart; t < tEnd; t++)
                    {
                        int next = graph.Transitions[t].ToLaneIndex;
                        if (next < 0 || next >= laneCount || visited[next] == stamp)
                            continue;

                        visited[next] = stamp;
                        parent[next] = cur;
                        queue.Enqueue(next);
                    }
                }

                if (foundExit >= 0)
                {
                    var path = new List<int>();
                    int step = foundExit;
                    while (step >= 0)
                    {
                        path.Add(step);
                        step = parent[step];
                        if (path.Count > TrafficSimulationState.MaxRouteLength)
                        {
                            path.Clear();
                            break;
                        }
                    }
                    if (path.Count >= 2)
                    {
                        path.Reverse();
                        if (path[0] == startLane)
                        {
                            routes.Add(path.ToArray());
                        }
                    }
                }
            }

            return routes;
        }
    }
}
