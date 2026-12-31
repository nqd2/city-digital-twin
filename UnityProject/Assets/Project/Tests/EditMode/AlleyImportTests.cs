using System.Collections.Generic;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using Unity.Collections;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public class AlleyImportTests
    {
        private const string Alley = "<tag k='service' v='alley'/>";
        private const string NoCars = "<tag k='motorcar' v='no'/>";
        private const string Bikes = "<tag k='motorcycle' v='yes'/>";
        private const VehicleTypeMask OrdinaryService = VehicleTypeMask.Motorbike | VehicleTypeMask.Car;

        [TestCase(Alley + NoCars + Bikes, 2f, VehicleTypeMask.Motorbike)]
        [TestCase(Alley + NoCars, 2f, VehicleTypeMask.Motorbike)]
        [TestCase(NoCars + Bikes, 2f, VehicleTypeMask.Motorbike)]
        [TestCase(Alley, 2.8f, OrdinaryService)]
        [TestCase(Bikes, 4.6f, OrdinaryService)]
        [TestCase("<tag k='service' v='driveway'/>", 4.6f, OrdinaryService)]
        [TestCase("", 4.6f, OrdinaryService)]
        public void VietnamProfile_InfersWidthAndAccessFromServiceEvidence(string tags, float width, VehicleTypeMask mask)
        {
            RoadNetworkData data = Import(tags);
            CanonicalRoadSegment seg = data.Segments[0];
            Assert.AreEqual(SourceConfidence.Inferred, seg.WidthConfidence);
            Assert.AreEqual(width, seg.TotalWidth, 0.001f);
            Assert.AreEqual(1, seg.ForwardLaneCount);
            Assert.AreEqual(1, seg.BackwardLaneCount);
            using (var graph = TrafficGraphBuilder.Build(new OsmRoadNetworkMapAdapter(data), Allocator.Temp))
            {
                Assert.AreEqual(2, graph.Lanes.Length);
                foreach (LaneData lane in graph.Lanes)
                {
                    Assert.AreEqual(mask, (VehicleTypeMask)lane.AllowedVehicleMask);
                    Assert.AreEqual(width / 2f, lane.Width, 0.001f);
                }
            }
        }

        [Test]
        public void ExplicitWidth_DoesNotRemoveMotorcarRestriction()
        {
            var data = Import(Alley + NoCars + Bikes + "<tag k='width' v='4.3'/><tag k='oneway' v='yes'/>");
            var seg = data.Segments[0];
            Assert.AreEqual(SourceConfidence.Explicit, seg.WidthConfidence);
            Assert.AreEqual(4.3f, seg.TotalWidth, 0.001f);
            Assert.IsFalse(seg.IsNarrowAlley);
            using (var graph = TrafficGraphBuilder.Build(new OsmRoadNetworkMapAdapter(data), Allocator.Temp))
            {
                Assert.AreEqual(1, graph.Lanes.Length);
                Assert.AreEqual(VehicleTypeMask.Motorbike, (VehicleTypeMask)graph.Lanes[0].AllowedVehicleMask);
            }
        }

        [Test]
        public void StrictProfile_PreservesLegacyServiceWidthAndAccess()
        {
            var data = Import(Alley + NoCars + Bikes, RoadWidthProfile.ProfileIdStrict);
            Assert.AreEqual(5f, data.Segments[0].TotalWidth, 0.001f);
            Assert.AreEqual(ServiceAlleyKind.None, data.Segments[0].AlleyKind);
            using (var graph = TrafficGraphBuilder.Build(new OsmRoadNetworkMapAdapter(data), Allocator.Temp))
            {
                Assert.AreEqual(2, graph.Lanes.Length);
                foreach (LaneData lane in graph.Lanes)
                    Assert.AreEqual(OrdinaryService, (VehicleTypeMask)lane.AllowedVehicleMask);
            }
        }

        [TestCase(Alley + NoCars, true)]
        [TestCase(Alley, true)]
        [TestCase(Alley + "<tag k='width' v='2.5'/>", true)]
        [TestCase(Alley + "<tag k='width' v='3.5'/>", false)]
        [TestCase("", false)]
        public void NarrowAlleys_OmitRaisedSidewalksAndCarMarkings(string tags, bool suppressed)
        {
            var data = Import(tags);
            var seg = data.Segments[0];
            var walks = SidewalkMeshBuilder.Build(data);
            Assert.AreEqual(suppressed, walks.Sidewalk.IsEmpty);
            Assert.AreEqual(suppressed, walks.Kerb.IsEmpty);
            var yellow = new MeshBlueprint();
            var white = new MeshBlueprint();
            var edge = new MeshBlueprint();
            RoadMarkingBuilder.EmitSegmentBoundaryMarkings(seg, new List<Vector3>(seg.Polyline), 0f, yellow, white, edge);
            Assert.AreEqual(suppressed, yellow.IsEmpty);
            Assert.IsTrue(white.IsEmpty && edge.IsEmpty);
        }

        [Test]
        public void StitchedEpoch_PreservesAccessOnBothSidesOfSplitAlley()
        {
            const string sideRoad = "<way id='20'><nd ref='2'/><nd ref='4'/><tag k='highway' v='service'/></way>";
            var data = Import(Alley + NoCars + Bikes, extraWay: sideRoad);
            var source = new RoadNetworkPartitionSource(data, new WorldChunkGrid(64f));
            var topology = new CrossChunkTopologyGraph();
            foreach (var coord in source.AvailableChunks)
                topology.RegisterChunk(source.LoadChunkAsync(coord).GetAwaiter().GetResult());
            Assert.Greater(source.AvailableChunks.Count, 1);
            using (var epoch = new TrafficGraphEpochBuilder().BuildEpoch(topology, source.AvailableChunks, Allocator.Temp))
            {
                Assert.NotNull(epoch);
                int alleyLanes = 0;
                foreach (LaneData lane in epoch.Graph.Lanes)
                {
                    bool alley = lane.OsmWayId == 10;
                    if (alley) alleyLanes++;
                    Assert.AreEqual(alley ? VehicleTypeMask.Motorbike : OrdinaryService, (VehicleTypeMask)lane.AllowedVehicleMask);
                }
                Assert.AreEqual(4, alleyLanes);
                Assert.AreEqual(6, epoch.Graph.Lanes.Length);
            }
        }

        private static RoadNetworkData Import(string tags, string profile = RoadWidthProfile.ProfileIdVietnamRealistic,
            string extraWay = "")
        {
            string xml = $@"<osm version='0.6'>
                <node id='1' lat='21.0' lon='105.807'/>
                <node id='2' lat='21.0' lon='105.808'/>
                <node id='3' lat='21.0' lon='105.809'/>
                <node id='4' lat='21.001' lon='105.808'/>
                <way id='10'><nd ref='1'/><nd ref='2'/><nd ref='3'/><tag k='highway' v='service'/>{tags}</way>
                {extraWay}
            </osm>";
            var request = new GeoAreaRequest(21.0, 105.808, 400f, false, false, profile);
            return new OsmToRoadNetworkParser().Parse(xml, request);
        }
    }
}
