using System.Collections.Generic;
using NUnit.Framework;
using Project.Traffic;
using Project.Traffic.Meso;

namespace Project.Tests.EditMode
{
    public class MesoStateOwnershipTests
    {
        [Test]
        public void HandoffAndGapTransitions_PreserveWaitAndCountFirstConfirmationOnly()
        {
            var store = new CommitmentStore();
            var telemetry = new MesoStepTelemetryCollector();
            int index = store.FindOrCreateActiveCommitment(1, 10u, 0, 4, 1f, 2d, 8d);
            store.AccumulateWait(index, 0.25f);
            store.UpdateProgress(index, 5, 2f);
            store.AssignHelper(index, 2, 12u, 0);
            store.HandoffCommitmentsForVehicle(1, 10u, 1, telemetry);
            Assert.AreEqual(1, store[index].RequesterOwnerRegionId);
            Assert.AreEqual(0, store[index].HelperOwnerRegionId);
            Assert.AreEqual(0.25f, store[index].AccumulatedWaitSec);
            Assert.AreEqual(5, store[index].TargetLaneIndex);
            Assert.AreEqual(2f, store[index].PriorityScore);
            store.RecordPhysicalGapObserved(index, telemetry);
            store.RecordDeferredUnsafe(index, telemetry);
            Assert.IsFalse(store[index].PhysicalGapObserved);
            Assert.AreEqual(MesoGoalResponse.DeferredUnsafe, store[index].LastRequesterResponse);
            store.RecordPhysicalGapObserved(index, telemetry);
            Assert.IsTrue(store[index].PhysicalGapObserved);
            Assert.AreEqual(1, telemetry.Snapshot.PhysicalGapConfirmCount);
            Assert.AreEqual(1, telemetry.Snapshot.DeferredUnsafeCount);
            Assert.AreEqual(1, telemetry.Snapshot.CommitmentHandoffCount);
            Assert.IsTrue(store.TryComplete(index, telemetry, resolveHelper: true));
            Assert.IsFalse(store.TryComplete(index, telemetry, resolveHelper: true));
            Assert.AreEqual(MesoGoalResponse.Completed, store[index].LastHelperResponse);
            Assert.AreEqual(1, telemetry.Snapshot.CompletedCommitmentCount);
        }

        [Test]
        public void HelperReleaseAndRequesterExpiry_HaveDistinctResponseSemantics()
        {
            var store = new CommitmentStore();
            var telemetry = new MesoStepTelemetryCollector();
            int index = store.FindOrCreateActiveCommitment(1, 10u, 0, 4, 1f, 2d, 8d);
            store.AssignHelper(index, 2, 12u, 0);
            store.ClearHelper(index, departed: false);
            Assert.IsFalse(store[index].HasHelper);
            Assert.AreEqual(MesoGoalResponse.Accepted, store[index].LastHelperResponse);
            store.AssignHelper(index, 3, 13u, 0);
            store.ClearHelper(index, departed: true);
            Assert.AreEqual(MesoGoalResponse.Expired, store[index].LastHelperResponse);
            Assert.IsTrue(store[index].IsActive);
            store.AssignHelper(index, 4, 14u, 0);
            store.Expire(index, telemetry, resolveHelper: false);
            Assert.AreEqual(MesoGoalResponse.Accepted, store[index].LastHelperResponse);
            Assert.AreEqual(MesoCommitmentStatus.Expired, store[index].Status);
            Assert.AreEqual(1, telemetry.Snapshot.ExpiredCommitmentCount);
        }

        [Test]
        public void DispatchSink_OwnsGoalSlotsIndependentlyOfTripAndExpiryFiltering()
        {
            using var engine = CreateEngine();
            var coordinator = new VoronoiMesoCoordinator(engine.Graph);
            var step = new MesoStepContext(engine.Graph, engine.State, engine.Config, 14f, 0, 0d, 0.1f, default);
            coordinator.StepRegions(in step);
            IMesoGoalDispatchSink sink = coordinator;
            Assert.IsFalse(sink.HasActiveGoal(0));
            sink.AssignGoal(new MesoGoal(0, 7u, 1UL, 0, -1, MesoGoalKind.PaceApproach, 4f, 0, 0d, 1d, 0f, 1f));
            Assert.IsTrue(coordinator.TryGetVehicleGoal(0, 7u, 0.5d, out _));
            Assert.IsFalse(coordinator.TryGetVehicleGoal(0, 7u, 2d, out _));
            Assert.IsTrue(sink.HasActiveGoal(0));
            sink.ClearGoal(0);
            Assert.IsFalse(sink.HasActiveGoal(0));
            Assert.IsFalse(coordinator.TryGetVehicleGoal(0, 7u, 0.5d, out _));
            Assert.AreEqual(1, coordinator.GetGoalIssueCountForVehicle(0, 7u, MesoGoalKind.PaceApproach));
        }

        [Test]
        public void RegionEvaluation_RunsOnceInMapOrderEvenWithoutPacingOrLanePreparation()
        {
            using var engine = CreateEngine();
            var options = MesoCoordinatorOptions.Default;
            options.EnableFlowPacing = options.EnableLanePreparation = options.EnableGapCooperation = false;
            var coordinator = new VoronoiMesoCoordinator(engine.Graph, options: options);
            var policy = new RecordingPolicy();
            coordinator.SetDefaultRegionPolicy(policy);
            var step = new MesoStepContext(engine.Graph, engine.State, engine.Config, 14f, 7, 1d, 0.1f, default);
            coordinator.StepRegions(in step);
            Assert.GreaterOrEqual(coordinator.RegionMap.RegionCount, 2);
            Assert.AreEqual(coordinator.RegionMap.RegionCount, policy.Regions.Count);
            for (int i = 0; i < policy.Regions.Count; i++) Assert.AreEqual(i, policy.Regions[i]);
            Assert.AreEqual(0, coordinator.Telemetry.PacingGoalsIssuedCount);
        }

        private static TrafficSimulationEngine CreateEngine()
        {
            var corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(TwoJunctionCorridorOptions.DedicatedBay(200f));
            return new TrafficSimulationEngine(corridor.Map, 0, 14f, TrafficConfig.Default,
                initialCapacity: 64, spawnInitialFleet: false);
        }

        private sealed class RecordingPolicy : IMesoRegionPolicy
        {
            public readonly List<int> Regions = new List<int>();
            public MesoRegionPolicyOutput EvaluateRegion(in MesoRegionPolicyInput input)
            {
                Regions.Add(input.RegionId);
                return new MesoRegionPolicyOutput(true, false, 0.5f, 1f);
            }
        }
    }
}
