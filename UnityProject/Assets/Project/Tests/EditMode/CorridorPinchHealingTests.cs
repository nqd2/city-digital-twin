using NUnit.Framework;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public sealed class CorridorPinchHealingTests
    {
        private static CanonicalRoadSegment MakeOnewayPrimary(long id, Vector3 a, Vector3 b, float width)
        {
            return new CanonicalRoadSegment
            {
                SegmentId = id,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                TotalWidth = width,
                ForwardWidth = width,
                BackwardWidth = 0f,
                Layer = 0,
                Polyline = new[] { a, b }
            };
        }

        [Test]
        public void RoadWidthTaperSolver_HealsShortPinchedArterialBetweenTwoWiderContinuations()
        {
            var data = new RoadNetworkData();
            var segA = MakeOnewayPrimary(101, new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 60f), 14.0f);
            var segPinch = MakeOnewayPrimary(102, new Vector3(0f, 0f, 60f), new Vector3(0f, 0f, 82f), 6.0f);
            var segC = MakeOnewayPrimary(103, new Vector3(0f, 0f, 82f), new Vector3(0f, 0f, 150f), 14.0f);
            data.Segments.Add(segA);
            data.Segments.Add(segPinch);
            data.Segments.Add(segC);

            var j1 = new CanonicalJunction { JunctionId = 1, Position = new Vector3(0f, 0f, 60f), Layer = 0 };
            j1.ConnectedSegmentIds.Add(101);
            j1.ConnectedSegmentIds.Add(102);
            var j2 = new CanonicalJunction { JunctionId = 2, Position = new Vector3(0f, 0f, 82f), Layer = 0 };
            j2.ConnectedSegmentIds.Add(102);
            j2.ConnectedSegmentIds.Add(103);
            data.Junctions.Add(j1);
            data.Junctions.Add(j2);
            data.BuildIndexes();

            var solver = RoadWidthTaperSolver.Build(data);

            // Pinched middle connector is widened to match the 14m corridor (7m left + 7m right)
            solver.EvaluateOffsets(102, 11f, 22f, 3f, 3f, out float pLeft, out float pRight);
            Assert.AreEqual(7.0f, pLeft, 0.05f, "Short pinched connector should heal to corridor half-width.");
            Assert.AreEqual(7.0f, pRight, 0.05f, "Short pinched connector should heal to corridor half-width.");

            // Upstream and downstream 14m segments must NOT pinch down at the junctions
            Assert.IsFalse(solver.HasTaper(101), "Upstream 14m segment must not taper down into a healed pinch.");
            Assert.IsFalse(solver.HasTaper(103), "Downstream 14m segment must not taper down into a healed pinch.");
        }

        [Test]
        public void RoadWidthTaperSolver_DoesNotTaperArterialTowardShallowSlipRoad_WhenStraightContinuationMatchesWidth()
        {
            var data = new RoadNetworkData();
            var segA = MakeOnewayPrimary(201, new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 70f), 17.5f);
            var segB = MakeOnewayPrimary(202, new Vector3(0f, 0f, 70f), new Vector3(0f, 0f, 140f), 17.5f);
            // Shallow ~18-degree slip road (dot ~ 0.95 >= SameAxisMinDot) joining the same junction
            var slip = new CanonicalRoadSegment
            {
                SegmentId = 203,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.Forward,
                TotalWidth = 7.5f,
                ForwardWidth = 7.5f,
                BackwardWidth = 0f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 70f), new Vector3(-11f, 0f, 103f) }
            };
            data.Segments.Add(segA);
            data.Segments.Add(segB);
            data.Segments.Add(slip);

            var j = new CanonicalJunction { JunctionId = 10, Position = new Vector3(0f, 0f, 70f), Layer = 0 };
            j.ConnectedSegmentIds.Add(201);
            j.ConnectedSegmentIds.Add(202);
            j.ConnectedSegmentIds.Add(203);
            data.Junctions.Add(j);
            data.BuildIndexes();

            var solver = RoadWidthTaperSolver.Build(data);

            Assert.IsFalse(solver.HasTaper(201), "Main 17.5m arterial must not taper toward a shallow 7.5m slip road when straight 17.5m continuation exists.");
            Assert.IsFalse(solver.HasTaper(202), "Downstream 17.5m arterial must not taper.");
        }
    }
}
