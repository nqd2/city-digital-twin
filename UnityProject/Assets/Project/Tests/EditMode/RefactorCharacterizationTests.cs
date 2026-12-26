using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Geometry.Editor;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Phase 2 P0 regression characterization suite locking deterministic topology ordering,
    /// per-transition ConflictMask checksums (64-bit FNV-1a), procedural geometry metrics,
    /// and seeded RNG / spawn / multi-tick simulation checkpoints across all 7 TestData fixtures.
    /// Never uses string.GetHashCode() or any process-dependent hash.
    /// </summary>
    [TestFixture]
    [Category("Characterization")]
    public class RefactorCharacterizationTests
    {
        private const uint FixedSeed = 12345u;
        private const float FixedDt = 1f / 30f;
        private const float GlobalMaxSpeedMps = 15.0f;
        private const int TotalSimulationTicks = 120;
        private static readonly int[] CheckpointTicks = { 1, 10, 30, 60, 120 };

        private const double HoanKiemLat = 21.028511;
        private const double HoanKiemLon = 105.854444;
        private const double NguyenTraiLat = 20.995620;
        private const double NguyenTraiLon = 105.809100;

        // Locked against verified unmodified 2e58a23 Unity 2022.3.62f3 baseline.
        private const bool EnforceLockedGoldens = true;

        private readonly struct FixtureSpec
        {
            public readonly string Key;
            public readonly string RelativePath;
            public readonly GeoAreaRequest? Request;

            public FixtureSpec(string key, string relativePath, GeoAreaRequest? request = null)
            {
                Key = key;
                RelativePath = relativePath;
                Request = request;
            }
        }

        private static readonly FixtureSpec[] AllSevenFixtures =
        {
            new FixtureSpec("hanoi_hoankiem_r200", "OSM/hanoi_hoankiem_r200.osm", new GeoAreaRequest(HoanKiemLat, HoanKiemLon, 200f)),
            new FixtureSpec("nguyen_trai_r200", "OSM/nguyen_trai_r200.osm", new GeoAreaRequest(NguyenTraiLat, NguyenTraiLon, 200f)),
            new FixtureSpec("banned_turn", "Synthetic/banned_turn.osm"),
            new FixtureSpec("grade_separation", "Synthetic/grade_separation.osm"),
            new FixtureSpec("multilane_split", "Synthetic/multilane_split.osm"),
            new FixtureSpec("oneway_reverse", "Synthetic/oneway_reverse.osm"),
            new FixtureSpec("simple_crossroad", "Synthetic/simple_crossroad.osm")
        };

        /// <summary>
        /// Deterministic 64-bit FNV-1a hasher (process-independent, UTF-8, little-endian).
        /// </summary>
        private struct Fnv1a64
        {
            private const ulong OffsetBasis = 14695981039346656037UL;
            private const ulong Prime = 1099511628211UL;

            private ulong _hash;

            public static Fnv1a64 Create() => new Fnv1a64 { _hash = OffsetBasis };

            public ulong Value => _hash;

            public void AddByte(byte b)
            {
                _hash ^= b;
                _hash *= Prime;
            }

            public void AddBool(bool v) => AddByte(v ? (byte)1 : (byte)0);

            public void AddSByte(sbyte v) => AddByte(unchecked((byte)v));

            public void AddInt32(int v) => AddUInt32(unchecked((uint)v));

            public void AddUInt32(uint v)
            {
                AddByte((byte)(v & 0xFF));
                AddByte((byte)((v >> 8) & 0xFF));
                AddByte((byte)((v >> 16) & 0xFF));
                AddByte((byte)((v >> 24) & 0xFF));
            }

            public void AddInt64(long v) => AddUInt64(unchecked((ulong)v));

            public void AddUInt64(ulong v)
            {
                AddByte((byte)(v & 0xFF));
                AddByte((byte)((v >> 8) & 0xFF));
                AddByte((byte)((v >> 16) & 0xFF));
                AddByte((byte)((v >> 24) & 0xFF));
                AddByte((byte)((v >> 32) & 0xFF));
                AddByte((byte)((v >> 40) & 0xFF));
                AddByte((byte)((v >> 48) & 0xFF));
                AddByte((byte)((v >> 56) & 0xFF));
            }

            public void AddString(string s)
            {
                if (s == null)
                {
                    AddInt32(-1);
                    return;
                }

                byte[] bytes = Encoding.UTF8.GetBytes(s);
                AddInt32(bytes.Length);
                for (int i = 0; i < bytes.Length; i++)
                {
                    AddByte(bytes[i]);
                }
            }

            public void AddQuantized(float value, double scale = 1000.0)
            {
                if (float.IsNaN(value))
                {
                    AddInt32(int.MinValue);
                    return;
                }

                if (float.IsPositiveInfinity(value))
                {
                    AddInt32(int.MaxValue);
                    return;
                }

                if (float.IsNegativeInfinity(value))
                {
                    AddInt32(int.MinValue + 1);
                    return;
                }

                double scaled = Math.Round((double)value * scale, MidpointRounding.AwayFromZero);
                if (scaled == 0.0) scaled = 0.0; // Eliminate -0.0
                AddInt64((long)scaled);
            }

            public void AddQuantizedVector3(Vector3 v, double scale = 1000.0)
            {
                AddQuantized(v.x, scale);
                AddQuantized(v.y, scale);
                AddQuantized(v.z, scale);
            }
        }

        private sealed class TopologySnapshot
        {
            public string FixtureKey;
            public int SegmentCount;
            public int LaneCount;
            public int JunctionCount;
            public int RestrictionCount;
            public int BuildingCount;
            public int WaterBodyCount;
            public int LandAreaCount;
            public int TreeCount;
            public string SourceHash;
            public int GraphLaneCount;
            public int GraphTransitionCount;
            public int LaneAdjacencyCount;
            public ulong TopologyOrderHash;
            public ulong ConflictMaskHash;

            public string FormatGoldenLine()
            {
                return $"[GOLDEN_TOPOLOGY] {FixtureKey} | seg={SegmentCount} lane={LaneCount} junc={JunctionCount} restr={RestrictionCount} " +
                       $"bld={BuildingCount} water={WaterBodyCount} land={LandAreaCount} tree={TreeCount} " +
                       $"gLanes={GraphLaneCount} gTrans={GraphTransitionCount} adj={LaneAdjacencyCount} " +
                       $"srcHash={SourceHash} topo=0x{TopologyOrderHash:X16}UL conflict=0x{ConflictMaskHash:X16}UL";
            }
        }

        private sealed class GeometrySnapshot
        {
            public string FixtureKey;
            public int MeshCount;
            public int TotalVertices;
            public int TotalTriangles;
            public int RoadsVertices;
            public int RoadsTriangles;
            public int IntersectionsVertices;
            public int IntersectionsTriangles;
            public int MarkingsVertices;
            public int MarkingsTriangles;
            public int SidewalksVertices;
            public int SidewalksTriangles;
            public long BoundsMinXMm;
            public long BoundsMinYMm;
            public long BoundsMinZMm;
            public long BoundsMaxXMm;
            public long BoundsMaxYMm;
            public long BoundsMaxZMm;
            public ulong GeometryDigest;

            public string FormatGoldenLine()
            {
                return $"[GOLDEN_GEOMETRY] {FixtureKey} | meshes={MeshCount} verts={TotalVertices} tris={TotalTriangles} " +
                       $"roads=({RoadsVertices},{RoadsTriangles}) inter=({IntersectionsVertices},{IntersectionsTriangles}) " +
                       $"mark=({MarkingsVertices},{MarkingsTriangles}) sw=({SidewalksVertices},{SidewalksTriangles}) " +
                       $"boundsMm=({BoundsMinXMm},{BoundsMinYMm},{BoundsMinZMm})..({BoundsMaxXMm},{BoundsMaxYMm},{BoundsMaxZMm}) " +
                       $"digest=0x{GeometryDigest:X16}UL";
            }
        }

        private struct TickCheckpointSnapshot
        {
            public int Tick;
            public int ActiveCount;
            public int CompletedTrips;
            public int ReachableDestinations;
            public uint RngState;
            public uint TripCounter;
            public ulong StateChecksum;

            public string FormatGoldenLine(string fixtureKey)
            {
                return $"[GOLDEN_SIM_TICK] {fixtureKey} tick={Tick} | active={ActiveCount} completed={CompletedTrips} " +
                       $"reachable={ReachableDestinations} rng=0x{RngState:X8}u trips={TripCounter}u state=0x{StateChecksum:X16}UL";
            }
        }

        private sealed class SimulationSnapshot
        {
            public string FixtureKey;
            public int TargetVehicles;
            public int InitialActiveCount;
            public int InitialReachableDestinations;
            public uint InitialRngState;
            public uint InitialTripCounter;
            public ulong InitialSpawnHash;
            public TickCheckpointSnapshot[] Checkpoints;

            public string FormatInitialGoldenLine()
            {
                return $"[GOLDEN_SIM_INIT] {FixtureKey} | target={TargetVehicles} active={InitialActiveCount} " +
                       $"reachable={InitialReachableDestinations} rng=0x{InitialRngState:X8}u trips={InitialTripCounter}u " +
                       $"spawn=0x{InitialSpawnHash:X16}UL";
            }
        }

        // =========================================================================
        // 1. ALL 7 FIXTURES — DETERMINISTIC TOPOLOGY ORDERING & CONFLICTMASK CHECKSUM
        // =========================================================================

        [Test]
        [Description("Characterizes deterministic topology ordering, counts, adjacencies, turn restrictions, and FNV-1a ConflictMask checksum across all 7 TestData fixtures.")]
        public void AllSevenFixtures_TopologyOrderingAndConflictMasks_AreBitForBitDeterministic()
        {
            Assert.AreEqual(7, AllSevenFixtures.Length, "Must characterize all 7 TestData fixtures.");

            foreach (FixtureSpec spec in AllSevenFixtures)
            {
                TopologySnapshot run1 = CaptureTopologySnapshot(spec);
                TopologySnapshot run2 = CaptureTopologySnapshot(spec);

                TestContext.Out.WriteLine(run1.FormatGoldenLine());

                // Basic structural sanity
                Assert.Greater(run1.SegmentCount, 0, $"[{spec.Key}] Must parse at least one segment.");
                Assert.Greater(run1.LaneCount, 0, $"[{spec.Key}] Must parse at least one lane.");
                Assert.AreEqual(run1.LaneCount, run1.GraphLaneCount, $"[{spec.Key}] Graph lane count must match canonical lane count.");
                if (spec.Request.HasValue)
                {
                    Assert.IsFalse(string.IsNullOrEmpty(run1.SourceHash), $"[{spec.Key}] Request-backed SourceHash must be populated.");
                    Assert.AreEqual(64, run1.SourceHash.Length, $"[{spec.Key}] Request-backed SourceHash must be 64-char SHA-256 hex.");
                }

                // Strict determinism across two independent parse + TrafficGraphBuilder runs
                AssertTopologySnapshotsEqual(spec.Key, run1, run2);

                if (EnforceLockedGoldens)
                {
                    AssertLockedTopologyGolden(run1);
                }
            }
        }

        // =========================================================================
        // 2. GEOMETRY BASELINE — simple_crossroad.osm & multilane_split.osm
        // =========================================================================

        [Test]
        [Description("Characterizes deterministic road, intersection, marking, and sidewalk geometry vertex/triangle counts and quantized bounds.")]
        public void GeometryBaseline_SimpleCrossroadAndMultilaneSplit_AreDeterministic()
        {
            FixtureSpec[] geometryFixtures =
            {
                new FixtureSpec("simple_crossroad", "Synthetic/simple_crossroad.osm"),
                new FixtureSpec("multilane_split", "Synthetic/multilane_split.osm")
            };

            foreach (FixtureSpec spec in geometryFixtures)
            {
                GeometrySnapshot run1 = CaptureGeometrySnapshot(spec);
                GeometrySnapshot run2 = CaptureGeometrySnapshot(spec);

                TestContext.Out.WriteLine(run1.FormatGoldenLine());

                Assert.Greater(run1.MeshCount, 0, $"[{spec.Key}] Geometry generation must create meshes.");
                Assert.Greater(run1.TotalVertices, 0, $"[{spec.Key}] Geometry must contain vertices.");
                Assert.Greater(run1.TotalTriangles, 0, $"[{spec.Key}] Geometry must contain triangles.");
                Assert.Greater(run1.RoadsVertices, 0, $"[{spec.Key}] Roads branch must contain vertices.");
                Assert.Greater(run1.SidewalksVertices, 0, $"[{spec.Key}] Sidewalks branch must contain vertices.");

                AssertGeometrySnapshotsEqual(spec.Key, run1, run2);

                if (EnforceLockedGoldens)
                {
                    AssertLockedGeometryGolden(run1);
                }
            }
        }

        // =========================================================================
        // 3. DETERMINISTIC RNG, SPAWN ORDERING & SIMULATION CHECKPOINTS (1, 10, 30, 60, 120)
        // =========================================================================

        [Test]
        [Description("Characterizes exact RNG state, spawn ordering, and simulation checkpoints at ticks 1, 10, 30, 60, 120 on nguyen_trai_r200.osm and simple_crossroad.osm.")]
        public void SimulationBaseline_NguyenTraiAndSimpleCrossroad_Seed12345_CheckpointsAreDeterministic()
        {
            var simCases = new[]
            {
                (Spec: new FixtureSpec("nguyen_trai_r200", "OSM/nguyen_trai_r200.osm", new GeoAreaRequest(NguyenTraiLat, NguyenTraiLon, 200f)), TargetVehicles: 48, RandomizeInitialFleet: true),
                (Spec: new FixtureSpec("simple_crossroad", "Synthetic/simple_crossroad.osm"), TargetVehicles: 16, RandomizeInitialFleet: false)
            };

            foreach (var simCase in simCases)
            {
                SimulationSnapshot run1 = CaptureSimulationSnapshot(simCase.Spec, simCase.TargetVehicles, simCase.RandomizeInitialFleet);
                SimulationSnapshot run2 = CaptureSimulationSnapshot(simCase.Spec, simCase.TargetVehicles, simCase.RandomizeInitialFleet);

                TestContext.Out.WriteLine(run1.FormatInitialGoldenLine());
                for (int i = 0; i < run1.Checkpoints.Length; i++)
                {
                    TestContext.Out.WriteLine(run1.Checkpoints[i].FormatGoldenLine(simCase.Spec.Key));
                }

                Assert.Greater(run1.InitialActiveCount, 0, $"[{simCase.Spec.Key}] Initial fleet must spawn vehicles.");
                Assert.AreNotEqual(0u, run1.InitialRngState, $"[{simCase.Spec.Key}] Initial RNG state must be non-zero.");
                Assert.Greater(run1.InitialTripCounter, 0u, $"[{simCase.Spec.Key}] Initial trip counter must advance.");
                Assert.AreEqual(CheckpointTicks.Length, run1.Checkpoints.Length);

                AssertSimulationSnapshotsEqual(simCase.Spec.Key, run1, run2);

                if (EnforceLockedGoldens)
                {
                    AssertLockedSimulationGolden(run1);
                }
            }
        }

        // =========================================================================
        // SNAPSHOT CAPTURE HELPERS
        // =========================================================================

        private static TopologySnapshot CaptureTopologySnapshot(FixtureSpec spec)
        {
            string fullPath = FindTestDataFile(spec.RelativePath);
            var parser = new OsmToRoadNetworkParser();
            RoadNetworkData data = parser.ParseFile(fullPath, spec.Request);
            Assert.IsNotNull(data, $"[{spec.Key}] Parsed RoadNetworkData was null.");

            Fnv1a64 topoHash = Fnv1a64.Create();
            Fnv1a64 conflictHash = Fnv1a64.Create();

            // 1. Canonical Segments (exact list order)
            topoHash.AddInt32(data.Segments.Count);
            for (int i = 0; i < data.Segments.Count; i++)
            {
                CanonicalRoadSegment seg = data.Segments[i];
                topoHash.AddInt64(seg.SegmentId);
                topoHash.AddUInt64(seg.OsmWayId);
                topoHash.AddInt32(seg.SubSegmentIndex);
                topoHash.AddInt32((int)seg.RoadClass);
                topoHash.AddInt32((int)seg.Oneway);
                topoHash.AddInt32(seg.ForwardLaneCount);
                topoHash.AddInt32(seg.BackwardLaneCount);
                topoHash.AddInt32(seg.TotalLaneCount);
                topoHash.AddQuantized(seg.TotalWidth);
                topoHash.AddQuantized(seg.ForwardWidth);
                topoHash.AddQuantized(seg.BackwardWidth);
                topoHash.AddQuantized(seg.SpeedLimitMps);
                topoHash.AddQuantized(seg.Length);
                topoHash.AddSByte(seg.Layer);
                topoHash.AddBool(seg.IsBridge);
                topoHash.AddBool(seg.IsTunnel);
                topoHash.AddBool(seg.IsRoundabout);

                topoHash.AddInt32(seg.ForwardLaneIds.Count);
                for (int k = 0; k < seg.ForwardLaneIds.Count; k++)
                {
                    topoHash.AddString(seg.ForwardLaneIds[k]);
                }

                topoHash.AddInt32(seg.BackwardLaneIds.Count);
                for (int k = 0; k < seg.BackwardLaneIds.Count; k++)
                {
                    topoHash.AddString(seg.BackwardLaneIds[k]);
                }
            }

            // 2. Canonical Lanes (exact list order + successor/predecessor adjacency ordering)
            topoHash.AddInt32(data.Lanes.Count);
            for (int i = 0; i < data.Lanes.Count; i++)
            {
                CanonicalLane lane = data.Lanes[i];
                topoHash.AddString(lane.LaneId);
                topoHash.AddInt64(lane.ParentSegmentId);
                topoHash.AddUInt64(lane.OsmWayId);
                topoHash.AddInt32(lane.RelativeLaneIndex);
                topoHash.AddInt32(lane.TravelDirection);
                topoHash.AddQuantized(lane.Width);
                topoHash.AddQuantized(lane.Length);
                topoHash.AddQuantized(lane.SpeedLimitMps);
                topoHash.AddInt32((int)lane.TurnMask);

                topoHash.AddInt32(lane.SuccessorLaneIds.Count);
                for (int k = 0; k < lane.SuccessorLaneIds.Count; k++)
                {
                    topoHash.AddString(lane.SuccessorLaneIds[k]);
                }

                topoHash.AddInt32(lane.PredecessorLaneIds.Count);
                for (int k = 0; k < lane.PredecessorLaneIds.Count; k++)
                {
                    topoHash.AddString(lane.PredecessorLaneIds[k]);
                }
            }

            // 3. Canonical Junctions (exact list order + turn connections ordering)
            topoHash.AddInt32(data.Junctions.Count);
            for (int i = 0; i < data.Junctions.Count; i++)
            {
                CanonicalJunction junc = data.Junctions[i];
                topoHash.AddUInt64(junc.JunctionId);
                topoHash.AddUInt64(junc.OsmNodeId);
                topoHash.AddSByte(junc.Layer);
                topoHash.AddInt32((int)junc.ControlType);

                topoHash.AddInt32(junc.ConnectedSegmentIds.Count);
                for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
                {
                    topoHash.AddInt64(junc.ConnectedSegmentIds[k]);
                }

                topoHash.AddInt32(junc.IncomingLaneIds.Count);
                for (int k = 0; k < junc.IncomingLaneIds.Count; k++)
                {
                    topoHash.AddString(junc.IncomingLaneIds[k]);
                }

                topoHash.AddInt32(junc.OutgoingLaneIds.Count);
                for (int k = 0; k < junc.OutgoingLaneIds.Count; k++)
                {
                    topoHash.AddString(junc.OutgoingLaneIds[k]);
                }

                topoHash.AddInt32(junc.TurnConnections.Count);
                for (int k = 0; k < junc.TurnConnections.Count; k++)
                {
                    LaneTurnConnection conn = junc.TurnConnections[k];
                    topoHash.AddString(conn.ConnectionId);
                    topoHash.AddString(conn.FromLaneId);
                    topoHash.AddString(conn.ToLaneId);
                    topoHash.AddInt32((int)conn.TurnType);
                    topoHash.AddQuantized(conn.Length);
                }
            }

            // 4. Turn Restrictions (exact list order)
            topoHash.AddInt32(data.Restrictions.Count);
            for (int i = 0; i < data.Restrictions.Count; i++)
            {
                TurnRestriction r = data.Restrictions[i];
                topoHash.AddUInt64(r.RelationId);
                topoHash.AddInt32((int)r.RestrictionType);
                topoHash.AddUInt64(r.FromWayId);
                topoHash.AddUInt64(r.ViaNodeId);
                topoHash.AddUInt64(r.ToWayId);
                topoHash.AddBool(r.IsBanned);
            }

            // 5. Unmanaged TrafficGraphData (lane indices, adjacencies, junctions, transition order & ConflictMasks)
            int graphLaneCount;
            int graphTransitionCount;
            int laneAdjacencyCount = 0;

            using (TrafficGraphData graph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(data), Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated, $"[{spec.Key}] TrafficGraphData failed to build.");
                graphLaneCount = graph.Lanes.Length;
                graphTransitionCount = graph.Transitions.Length;

                topoHash.AddInt32(graph.Lanes.Length);
                for (int i = 0; i < graph.Lanes.Length; i++)
                {
                    LaneData ld = graph.Lanes[i];
                    if (ld.AdjacentLeftLaneIndex >= 0) laneAdjacencyCount++;
                    if (ld.AdjacentRightLaneIndex >= 0) laneAdjacencyCount++;

                    topoHash.AddInt32(ld.LaneIndex);
                    topoHash.AddInt32(ld.SegmentIndex);
                    topoHash.AddInt64(ld.ParentSegmentId);
                    topoHash.AddUInt64(ld.OsmWayId);
                    topoHash.AddInt32(ld.RelativeLaneIndex);
                    topoHash.AddInt32(ld.TravelDirection);
                    topoHash.AddQuantized(ld.Width);
                    topoHash.AddQuantized(ld.Length);
                    topoHash.AddInt32(ld.DownstreamJunctionIndex);
                    topoHash.AddInt32(ld.UpstreamJunctionIndex);
                    topoHash.AddInt32(ld.AdjacentLeftLaneIndex);
                    topoHash.AddInt32(ld.AdjacentRightLaneIndex);
                    topoHash.AddInt32(ld.TransitionStart);
                    topoHash.AddInt32(ld.TransitionCount);
                    topoHash.AddByte(ld.ApproachGroup);
                    topoHash.AddByte(ld.AllowedVehicleMask);
                    topoHash.AddByte(ld.Flags);
                    topoHash.AddSByte(ld.Layer);
                }

                topoHash.AddInt32(graph.Junctions.Length);
                for (int i = 0; i < graph.Junctions.Length; i++)
                {
                    JunctionData jd = graph.Junctions[i];
                    topoHash.AddInt32(jd.JunctionIndex);
                    topoHash.AddUInt64(jd.JunctionId);
                    topoHash.AddUInt64(jd.OsmNodeId);
                    topoHash.AddSByte(jd.Layer);
                    topoHash.AddByte(jd.ControlType);
                    topoHash.AddInt32(jd.SignalIndex);
                    topoHash.AddInt32(jd.PhaseCount);
                    topoHash.AddInt32(jd.TransitionStart);
                    topoHash.AddInt32(jd.TransitionCount);
                    topoHash.AddInt32(jd.IncomingLaneStart);
                    topoHash.AddInt32(jd.IncomingLaneCount);
                }

                // Exact ordered per-transition ConflictMask FNV-1a 64-bit checksum
                conflictHash.AddInt32(graph.Transitions.Length);
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    conflictHash.AddInt32(tr.TransitionIndex);
                    conflictHash.AddInt32(tr.FromLaneIndex);
                    conflictHash.AddInt32(tr.ToLaneIndex);
                    conflictHash.AddInt32(tr.JunctionIndex);
                    conflictHash.AddInt32(tr.LocalJunctionTransitionIndex);
                    conflictHash.AddByte(tr.TurnType);
                    conflictHash.AddByte(tr.ApproachGroup);
                    conflictHash.AddByte(tr.PriorityRank);
                    conflictHash.AddUInt64(tr.ConflictMask);
                    conflictHash.AddQuantized(tr.CurveLength);
                }
            }

            return new TopologySnapshot
            {
                FixtureKey = spec.Key,
                SegmentCount = data.Segments.Count,
                LaneCount = data.Lanes.Count,
                JunctionCount = data.Junctions.Count,
                RestrictionCount = data.Restrictions.Count,
                BuildingCount = data.Buildings != null ? data.Buildings.Count : 0,
                WaterBodyCount = data.WaterBodies != null ? data.WaterBodies.Count : 0,
                LandAreaCount = data.LandAreas != null ? data.LandAreas.Count : 0,
                TreeCount = data.Trees != null ? data.Trees.Count : 0,
                SourceHash = spec.Request.HasValue ? (data.Metadata.SourceHash ?? string.Empty) : "<no-request>",
                GraphLaneCount = graphLaneCount,
                GraphTransitionCount = graphTransitionCount,
                LaneAdjacencyCount = laneAdjacencyCount,
                TopologyOrderHash = topoHash.Value,
                ConflictMaskHash = conflictHash.Value
            };
        }

        private static GeometrySnapshot CaptureGeometrySnapshot(FixtureSpec spec)
        {
            string fullPath = FindTestDataFile(spec.RelativePath);
            RoadNetworkData data = new OsmToRoadNetworkParser().ParseFile(fullPath, spec.Request);

            var generator = new RoadGeometryGenerator
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true,
                GenerateSidewalks = true,
                GenerateBuildings = false,
                AutoFillStreetBuildings = false,
                GenerateWater = false,
                GenerateLandAreas = false,
                GenerateTrees = false,
                GenerateGroundPlane = false
            };

            GameObject root = null;
            try
            {
                root = generator.Generate(data);
                Assert.IsNotNull(root, $"[{spec.Key}] RoadGeometryGenerator.Generate returned null.");

                MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
                var entries = new List<(string RelPath, MeshFilter Filter)>(filters.Length);
                for (int i = 0; i < filters.Length; i++)
                {
                    if (filters[i].sharedMesh == null) continue;
                    entries.Add((GetRelativeHierarchyPath(root.transform, filters[i].transform), filters[i]));
                }

                entries.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));

                var snap = new GeometrySnapshot { FixtureKey = spec.Key };
                Fnv1a64 digest = Fnv1a64.Create();
                digest.AddInt32(entries.Count);

                Bounds combined = default;
                bool hasBounds = false;

                for (int i = 0; i < entries.Count; i++)
                {
                    string relPath = entries[i].RelPath;
                    MeshFilter mf = entries[i].Filter;
                    Mesh mesh = mf.sharedMesh;

                    int verts = mesh.vertexCount;
                    int tris = 0;
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        tris += (int)(mesh.GetIndexCount(s) / 3u);
                    }

                    Bounds worldBounds = TransformBounds(mf.transform, mesh.bounds);
                    if (!hasBounds)
                    {
                        combined = worldBounds;
                        hasBounds = true;
                    }
                    else
                    {
                        combined.Encapsulate(worldBounds.min);
                        combined.Encapsulate(worldBounds.max);
                    }

                    snap.MeshCount++;
                    snap.TotalVertices += verts;
                    snap.TotalTriangles += tris;

                    if (relPath.StartsWith("Roads/", StringComparison.Ordinal) || relPath == "Roads")
                    {
                        snap.RoadsVertices += verts;
                        snap.RoadsTriangles += tris;
                    }
                    else if (relPath.StartsWith("Intersections/", StringComparison.Ordinal) || relPath == "Intersections")
                    {
                        snap.IntersectionsVertices += verts;
                        snap.IntersectionsTriangles += tris;
                    }
                    else if (relPath.StartsWith("Markings/", StringComparison.Ordinal) || relPath == "Markings")
                    {
                        snap.MarkingsVertices += verts;
                        snap.MarkingsTriangles += tris;
                    }
                    else if (relPath.StartsWith("Sidewalks/", StringComparison.Ordinal) || relPath == "Sidewalks")
                    {
                        snap.SidewalksVertices += verts;
                        snap.SidewalksTriangles += tris;
                    }

                    digest.AddString(relPath);
                    digest.AddInt32(verts);
                    digest.AddInt32(tris);
                    digest.AddQuantizedVector3(worldBounds.min);
                    digest.AddQuantizedVector3(worldBounds.max);
                }

                snap.BoundsMinXMm = QuantizeMm(combined.min.x);
                snap.BoundsMinYMm = QuantizeMm(combined.min.y);
                snap.BoundsMinZMm = QuantizeMm(combined.min.z);
                snap.BoundsMaxXMm = QuantizeMm(combined.max.x);
                snap.BoundsMaxYMm = QuantizeMm(combined.max.y);
                snap.BoundsMaxZMm = QuantizeMm(combined.max.z);
                snap.GeometryDigest = digest.Value;

                return snap;
            }
            finally
            {
                RoadGeometryGenerator.Clear(root);
            }
        }

        private static SimulationSnapshot CaptureSimulationSnapshot(FixtureSpec spec, int targetVehicles, bool randomizeInitialFleet)
        {
            string fullPath = FindTestDataFile(spec.RelativePath);
            RoadNetworkData data = new OsmToRoadNetworkParser().ParseFile(fullPath, spec.Request);
            TrafficMapDescriptor mapDescriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(data);

            TrafficConfig cfg = TrafficConfig.Default;
            cfg.RandomSeed = FixedSeed;
            cfg.RandomizeInitialFleet = randomizeInitialFleet;
            cfg.StrictBoundaryToBoundaryFlow = false;

            using (var engine = new TrafficSimulationEngine(
                mapDescriptor,
                targetVehicles,
                GlobalMaxSpeedMps,
                cfg,
                initialCapacity: 256,
                spawnInitialFleet: true))
            {
                var snap = new SimulationSnapshot
                {
                    FixtureKey = spec.Key,
                    TargetVehicles = targetVehicles,
                    InitialActiveCount = engine.Metrics.ActiveVehicles,
                    InitialReachableDestinations = CountReachableDestinations(engine.State),
                    InitialRngState = ReadEngineRngState(engine),
                    InitialTripCounter = ReadEngineTripCounter(engine),
                    InitialSpawnHash = ComputeSpawnSequenceHash(engine.State),
                    Checkpoints = new TickCheckpointSnapshot[CheckpointTicks.Length]
                };

                int nextCheckpointIdx = 0;
                for (int tick = 1; tick <= TotalSimulationTicks; tick++)
                {
                    engine.Step(FixedDt);

                    if (nextCheckpointIdx < CheckpointTicks.Length && tick == CheckpointTicks[nextCheckpointIdx])
                    {
                        snap.Checkpoints[nextCheckpointIdx] = new TickCheckpointSnapshot
                        {
                            Tick = tick,
                            ActiveCount = engine.Metrics.ActiveVehicles,
                            CompletedTrips = engine.Metrics.TotalCompletedTrips,
                            ReachableDestinations = CountReachableDestinations(engine.State),
                            RngState = ReadEngineRngState(engine),
                            TripCounter = ReadEngineTripCounter(engine),
                            StateChecksum = ComputeTickStateHash(engine.State)
                        };
                        nextCheckpointIdx++;
                    }
                }

                return snap;
            }
        }

        private static ulong ComputeSpawnSequenceHash(TrafficSimulationState state)
        {
            Fnv1a64 hash = Fnv1a64.Create();
            int cap = state.Capacity;
            for (int slot = 0; slot < cap; slot++)
            {
                if (state.Active[slot] == 0) continue;

                VehicleKinematics kin = state.Kinematics[slot];
                VehicleRouteHeader hdr = state.RouteHeaders[slot];
                VehicleBehaviorState beh = state.Behavior[slot];

                // Ordered spawn record: (slot, type, laneIdx, subLaneIdx, quantizedDist, destLaneIdx, tripId)
                hash.AddInt32(slot);
                hash.AddByte((byte)state.Types[slot]);
                hash.AddInt32(kin.LaneIndex);
                hash.AddByte(kin.SubLaneIndex);
                hash.AddQuantized(kin.DistanceAlongLane);
                hash.AddInt32(hdr.DestinationLaneIndex);
                hash.AddUInt32(beh.TripId);
            }

            return hash.Value;
        }

        private static ulong ComputeTickStateHash(TrafficSimulationState state)
        {
            Fnv1a64 hash = Fnv1a64.Create();
            int cap = state.Capacity;
            for (int slot = 0; slot < cap; slot++)
            {
                if (state.Active[slot] == 0) continue;

                VehicleKinematics kin = state.Kinematics[slot];
                VehicleBehaviorState beh = state.Behavior[slot];

                // Quantized (pos.x, pos.z, fwd.x, fwd.z, speed, laneIdx, transitionIdx) + slot/type/tripId
                hash.AddInt32(slot);
                hash.AddByte((byte)state.Types[slot]);
                hash.AddUInt32(beh.TripId);
                hash.AddQuantized(kin.Position.x);
                hash.AddQuantized(kin.Position.z);
                hash.AddQuantized(kin.Forward.x);
                hash.AddQuantized(kin.Forward.z);
                hash.AddQuantized(kin.Speed);
                hash.AddInt32(kin.LaneIndex);
                hash.AddInt32(kin.TransitionIndex);
            }

            return hash.Value;
        }

        private static int CountReachableDestinations(TrafficSimulationState state)
        {
            int reachable = 0;
            int cap = state.Capacity;
            for (int slot = 0; slot < cap; slot++)
            {
                if (state.Active[slot] == 0) continue;
                VehicleRouteHeader hdr = state.RouteHeaders[slot];
                if (hdr.RouteLength > 0 && hdr.DestinationLaneIndex >= 0)
                {
                    reachable++;
                }
            }

            return reachable;
        }

        private static uint ReadEngineRngState(TrafficSimulationEngine engine)
        {
            FieldInfo f = typeof(TrafficSimulationEngine).GetField("_rng", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(f, "TrafficSimulationEngine._rng field not found.");
            var rng = (Unity.Mathematics.Random)f.GetValue(engine);
            return rng.state;
        }

        private static uint ReadEngineTripCounter(TrafficSimulationEngine engine)
        {
            FieldInfo f = typeof(TrafficSimulationEngine).GetField("_tripCounter", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(f, "TrafficSimulationEngine._tripCounter field not found.");
            return (uint)f.GetValue(engine);
        }

        // =========================================================================
        // EQUALITY & GOLDEN ASSERTIONS
        // =========================================================================

        private static void AssertTopologySnapshotsEqual(string key, TopologySnapshot expected, TopologySnapshot actual)
        {
            Assert.AreEqual(expected.SegmentCount, actual.SegmentCount, $"[{key}] SegmentCount drift.");
            Assert.AreEqual(expected.LaneCount, actual.LaneCount, $"[{key}] LaneCount drift.");
            Assert.AreEqual(expected.JunctionCount, actual.JunctionCount, $"[{key}] JunctionCount drift.");
            Assert.AreEqual(expected.RestrictionCount, actual.RestrictionCount, $"[{key}] RestrictionCount drift.");
            Assert.AreEqual(expected.BuildingCount, actual.BuildingCount, $"[{key}] BuildingCount drift.");
            Assert.AreEqual(expected.WaterBodyCount, actual.WaterBodyCount, $"[{key}] WaterBodyCount drift.");
            Assert.AreEqual(expected.LandAreaCount, actual.LandAreaCount, $"[{key}] LandAreaCount drift.");
            Assert.AreEqual(expected.TreeCount, actual.TreeCount, $"[{key}] TreeCount drift.");
            Assert.AreEqual(expected.SourceHash, actual.SourceHash, $"[{key}] SourceHash drift.");
            Assert.AreEqual(expected.GraphLaneCount, actual.GraphLaneCount, $"[{key}] GraphLaneCount drift.");
            Assert.AreEqual(expected.GraphTransitionCount, actual.GraphTransitionCount, $"[{key}] GraphTransitionCount drift.");
            Assert.AreEqual(expected.LaneAdjacencyCount, actual.LaneAdjacencyCount, $"[{key}] LaneAdjacencyCount drift.");
            Assert.AreEqual(expected.TopologyOrderHash, actual.TopologyOrderHash, $"[{key}] TopologyOrderHash drift.");
            Assert.AreEqual(expected.ConflictMaskHash, actual.ConflictMaskHash, $"[{key}] ConflictMaskHash drift.");
        }

        private static void AssertGeometrySnapshotsEqual(string key, GeometrySnapshot expected, GeometrySnapshot actual)
        {
            Assert.AreEqual(expected.MeshCount, actual.MeshCount, $"[{key}] MeshCount drift.");
            Assert.AreEqual(expected.TotalVertices, actual.TotalVertices, $"[{key}] TotalVertices drift.");
            Assert.AreEqual(expected.TotalTriangles, actual.TotalTriangles, $"[{key}] TotalTriangles drift.");
            Assert.AreEqual(expected.RoadsVertices, actual.RoadsVertices, $"[{key}] RoadsVertices drift.");
            Assert.AreEqual(expected.RoadsTriangles, actual.RoadsTriangles, $"[{key}] RoadsTriangles drift.");
            Assert.AreEqual(expected.IntersectionsVertices, actual.IntersectionsVertices, $"[{key}] IntersectionsVertices drift.");
            Assert.AreEqual(expected.IntersectionsTriangles, actual.IntersectionsTriangles, $"[{key}] IntersectionsTriangles drift.");
            Assert.AreEqual(expected.MarkingsVertices, actual.MarkingsVertices, $"[{key}] MarkingsVertices drift.");
            Assert.AreEqual(expected.MarkingsTriangles, actual.MarkingsTriangles, $"[{key}] MarkingsTriangles drift.");
            Assert.AreEqual(expected.SidewalksVertices, actual.SidewalksVertices, $"[{key}] SidewalksVertices drift.");
            Assert.AreEqual(expected.SidewalksTriangles, actual.SidewalksTriangles, $"[{key}] SidewalksTriangles drift.");
            Assert.AreEqual(expected.BoundsMinXMm, actual.BoundsMinXMm, $"[{key}] BoundsMinX drift.");
            Assert.AreEqual(expected.BoundsMinYMm, actual.BoundsMinYMm, $"[{key}] BoundsMinY drift.");
            Assert.AreEqual(expected.BoundsMinZMm, actual.BoundsMinZMm, $"[{key}] BoundsMinZ drift.");
            Assert.AreEqual(expected.BoundsMaxXMm, actual.BoundsMaxXMm, $"[{key}] BoundsMaxX drift.");
            Assert.AreEqual(expected.BoundsMaxYMm, actual.BoundsMaxYMm, $"[{key}] BoundsMaxY drift.");
            Assert.AreEqual(expected.BoundsMaxZMm, actual.BoundsMaxZMm, $"[{key}] BoundsMaxZ drift.");
            Assert.AreEqual(expected.GeometryDigest, actual.GeometryDigest, $"[{key}] GeometryDigest drift.");
        }

        private static void AssertSimulationSnapshotsEqual(string key, SimulationSnapshot expected, SimulationSnapshot actual)
        {
            Assert.AreEqual(expected.InitialActiveCount, actual.InitialActiveCount, $"[{key}] InitialActiveCount drift.");
            Assert.AreEqual(expected.InitialReachableDestinations, actual.InitialReachableDestinations, $"[{key}] InitialReachableDestinations drift.");
            Assert.AreEqual(expected.InitialRngState, actual.InitialRngState, $"[{key}] InitialRngState drift.");
            Assert.AreEqual(expected.InitialTripCounter, actual.InitialTripCounter, $"[{key}] InitialTripCounter drift.");
            Assert.AreEqual(expected.InitialSpawnHash, actual.InitialSpawnHash, $"[{key}] InitialSpawnHash drift.");

            Assert.AreEqual(expected.Checkpoints.Length, actual.Checkpoints.Length);
            for (int i = 0; i < expected.Checkpoints.Length; i++)
            {
                TickCheckpointSnapshot e = expected.Checkpoints[i];
                TickCheckpointSnapshot a = actual.Checkpoints[i];
                Assert.AreEqual(e.Tick, a.Tick);
                Assert.AreEqual(e.ActiveCount, a.ActiveCount, $"[{key}@t{e.Tick}] ActiveCount drift.");
                Assert.AreEqual(e.CompletedTrips, a.CompletedTrips, $"[{key}@t{e.Tick}] CompletedTrips drift.");
                Assert.AreEqual(e.ReachableDestinations, a.ReachableDestinations, $"[{key}@t{e.Tick}] ReachableDestinations drift.");
                Assert.AreEqual(e.RngState, a.RngState, $"[{key}@t{e.Tick}] RngState drift.");
                Assert.AreEqual(e.TripCounter, a.TripCounter, $"[{key}@t{e.Tick}] TripCounter drift.");
                Assert.AreEqual(e.StateChecksum, a.StateChecksum, $"[{key}@t{e.Tick}] StateChecksum drift.");
            }
        }

        private static readonly Dictionary<string, TopologySnapshot> LockedTopologyGoldens =
            new Dictionary<string, TopologySnapshot>(StringComparer.Ordinal)
            {
                ["hanoi_hoankiem_r200"] = new TopologySnapshot
                {
                    FixtureKey = "hanoi_hoankiem_r200",
                    SegmentCount = 322, LaneCount = 685, JunctionCount = 206, RestrictionCount = 0,
                    BuildingCount = 56, WaterBodyCount = 1, LandAreaCount = 125, TreeCount = 295,
                    SourceHash = "8a57287ed61719a4237065002cb5abd4b41880eb1d9ab44e2793c5d370f92f30",
                    GraphLaneCount = 685, GraphTransitionCount = 259, LaneAdjacencyCount = 178,
                    TopologyOrderHash = 0x703463102BEBC534UL,
                    ConflictMaskHash = 0xF4143B67EE6305A0UL
                },
                ["nguyen_trai_r200"] = new TopologySnapshot
                {
                    FixtureKey = "nguyen_trai_r200",
                    SegmentCount = 81, LaneCount = 214, JunctionCount = 40, RestrictionCount = 0,
                    BuildingCount = 23, WaterBodyCount = 0, LandAreaCount = 4, TreeCount = 0,
                    SourceHash = "413244983fa90a6d60f263b48986b377823d9bd76f447fe14f56b71fb29a858d",
                    GraphLaneCount = 214, GraphTransitionCount = 216, LaneAdjacencyCount = 140,
                    TopologyOrderHash = 0x07E02A3342534F07UL,
                    ConflictMaskHash = 0x799D398327CBE105UL
                },
                ["banned_turn"] = new TopologySnapshot
                {
                    FixtureKey = "banned_turn",
                    SegmentCount = 4, LaneCount = 6, JunctionCount = 1, RestrictionCount = 1,
                    BuildingCount = 0, WaterBodyCount = 0, LandAreaCount = 0, TreeCount = 0,
                    SourceHash = "<no-request>",
                    GraphLaneCount = 6, GraphTransitionCount = 3, LaneAdjacencyCount = 4,
                    TopologyOrderHash = 0x04915578D82AE44FUL,
                    ConflictMaskHash = 0x25BCE12B3143ACBDUL
                },
                ["grade_separation"] = new TopologySnapshot
                {
                    FixtureKey = "grade_separation",
                    SegmentCount = 2, LaneCount = 4, JunctionCount = 0, RestrictionCount = 0,
                    BuildingCount = 0, WaterBodyCount = 0, LandAreaCount = 0, TreeCount = 0,
                    SourceHash = "<no-request>",
                    GraphLaneCount = 4, GraphTransitionCount = 0, LaneAdjacencyCount = 0,
                    TopologyOrderHash = 0x5837FC3573BEF107UL,
                    ConflictMaskHash = 0x4D25767F9DCE13F5UL
                },
                ["multilane_split"] = new TopologySnapshot
                {
                    FixtureKey = "multilane_split",
                    SegmentCount = 4, LaneCount = 6, JunctionCount = 1, RestrictionCount = 0,
                    BuildingCount = 0, WaterBodyCount = 0, LandAreaCount = 0, TreeCount = 0,
                    SourceHash = "<no-request>",
                    GraphLaneCount = 6, GraphTransitionCount = 3, LaneAdjacencyCount = 2,
                    // S06 bug fix: dedicated left-turn bay (turn:lanes:forward="left|through;right") no longer tapers into straight exit lane.
                    TopologyOrderHash = 0x64C83A19D60A21DFUL,
                    ConflictMaskHash = 0x70F1C13E80BA1FA7UL
                },
                ["oneway_reverse"] = new TopologySnapshot
                {
                    FixtureKey = "oneway_reverse",
                    SegmentCount = 4, LaneCount = 6, JunctionCount = 4, RestrictionCount = 0,
                    BuildingCount = 0, WaterBodyCount = 0, LandAreaCount = 0, TreeCount = 0,
                    SourceHash = "<no-request>",
                    GraphLaneCount = 6, GraphTransitionCount = 4, LaneAdjacencyCount = 0,
                    TopologyOrderHash = 0xD237F5DACC3F9BFEUL,
                    ConflictMaskHash = 0xE4E393ABD2B69C53UL
                },
                ["simple_crossroad"] = new TopologySnapshot
                {
                    FixtureKey = "simple_crossroad",
                    SegmentCount = 4, LaneCount = 8, JunctionCount = 1, RestrictionCount = 0,
                    BuildingCount = 0, WaterBodyCount = 0, LandAreaCount = 0, TreeCount = 0,
                    SourceHash = "<no-request>",
                    GraphLaneCount = 8, GraphTransitionCount = 12, LaneAdjacencyCount = 0,
                    TopologyOrderHash = 0xC82AAA60037DADA2UL,
                    ConflictMaskHash = 0x0B0EA236FA4D5597UL
                }
            };

        private static readonly Dictionary<string, GeometrySnapshot> LockedGeometryGoldens =
            new Dictionary<string, GeometrySnapshot>(StringComparer.Ordinal)
            {
                ["simple_crossroad"] = new GeometrySnapshot
                {
                    FixtureKey = "simple_crossroad",
                    MeshCount = 10, TotalVertices = 15340, TotalTriangles = 7650,
                    RoadsVertices = 368, RoadsTriangles = 184,
                    IntersectionsVertices = 4, IntersectionsTriangles = 2,
                    MarkingsVertices = 736, MarkingsTriangles = 368,
                    SidewalksVertices = 14232, SidewalksTriangles = 7096,
                    BoundsMinXMm = -100665, BoundsMinYMm = -2, BoundsMinZMm = -111318,
                    BoundsMaxXMm = 121783, BoundsMaxYMm = 220, BoundsMaxZMm = 111321,
                    GeometryDigest = 0xB24C0C1AF7F0B5C2UL
                },
                ["multilane_split"] = new GeometrySnapshot
                {
                    FixtureKey = "multilane_split",
                    MeshCount = 11, TotalVertices = 15824, TotalTriangles = 7892,
                    RoadsVertices = 500, RoadsTriangles = 250,
                    IntersectionsVertices = 4, IntersectionsTriangles = 2,
                    MarkingsVertices = 832, MarkingsTriangles = 416,
                    SidewalksVertices = 14488, SidewalksTriangles = 7224,
                    BoundsMinXMm = -100665, BoundsMinYMm = -2, BoundsMinZMm = -111318,
                    BoundsMaxXMm = 121783, BoundsMaxYMm = 220, BoundsMaxZMm = 111321,
                    GeometryDigest = 0xBBF2DF20F9A2D9D7UL
                }
            };

        private static readonly Dictionary<string, SimulationSnapshot> LockedSimulationGoldens =
            new Dictionary<string, SimulationSnapshot>(StringComparer.Ordinal)
            {
                ["nguyen_trai_r200"] = new SimulationSnapshot
                {
                    FixtureKey = "nguyen_trai_r200",
                    TargetVehicles = 48,
                    InitialActiveCount = 48,
                    InitialReachableDestinations = 48,
                    InitialRngState = 0x99864527u,
                    InitialTripCounter = 89u,
                    InitialSpawnHash = 0x79225B6867D25024UL,
                    Checkpoints = new[]
                    {
                        // S06 bug fix: SpatialHitboxGrid prevents non-overlapping parallel side-by-side stop-line deadlocks (RNG/trip/spawn order unchanged).
                        new TickCheckpointSnapshot { Tick = 1, ActiveCount = 48, CompletedTrips = 0, ReachableDestinations = 48, RngState = 0x99864527u, TripCounter = 89u, StateChecksum = 0x4C63DE209AB652FEUL },
                        new TickCheckpointSnapshot { Tick = 10, ActiveCount = 48, CompletedTrips = 0, ReachableDestinations = 48, RngState = 0x99864527u, TripCounter = 89u, StateChecksum = 0x575591A25B9090FFUL },
                        new TickCheckpointSnapshot { Tick = 30, ActiveCount = 48, CompletedTrips = 0, ReachableDestinations = 48, RngState = 0x99864527u, TripCounter = 89u, StateChecksum = 0x848E1A6AA208A3A4UL },
                        new TickCheckpointSnapshot { Tick = 60, ActiveCount = 48, CompletedTrips = 0, ReachableDestinations = 48, RngState = 0x99864527u, TripCounter = 89u, StateChecksum = 0xC0EC3A926435EC3BUL },
                        new TickCheckpointSnapshot { Tick = 120, ActiveCount = 48, CompletedTrips = 1, ReachableDestinations = 48, RngState = 0x0773A592u, TripCounter = 91u, StateChecksum = 0xADBC349BBFF2494BUL }
                    }
                },
                ["simple_crossroad"] = new SimulationSnapshot
                {
                    FixtureKey = "simple_crossroad",
                    TargetVehicles = 16,
                    InitialActiveCount = 16,
                    InitialReachableDestinations = 16,
                    InitialRngState = 0x9D63C7A1u,
                    InitialTripCounter = 32u,
                    InitialSpawnHash = 0x345E302CC4A37CAFUL,
                    Checkpoints = new[]
                    {
                        new TickCheckpointSnapshot { Tick = 1, ActiveCount = 16, CompletedTrips = 0, ReachableDestinations = 16, RngState = 0x9D63C7A1u, TripCounter = 32u, StateChecksum = 0xEDDC3361F1C85272UL },
                        new TickCheckpointSnapshot { Tick = 10, ActiveCount = 16, CompletedTrips = 0, ReachableDestinations = 16, RngState = 0x9D63C7A1u, TripCounter = 32u, StateChecksum = 0x0E8A20FAADDB199FUL },
                        new TickCheckpointSnapshot { Tick = 30, ActiveCount = 16, CompletedTrips = 0, ReachableDestinations = 16, RngState = 0x9D63C7A1u, TripCounter = 32u, StateChecksum = 0x22A1B742EFA31739UL },
                        new TickCheckpointSnapshot { Tick = 60, ActiveCount = 16, CompletedTrips = 0, ReachableDestinations = 16, RngState = 0x9D63C7A1u, TripCounter = 32u, StateChecksum = 0x00CB79B3550A386AUL },
                        new TickCheckpointSnapshot { Tick = 120, ActiveCount = 16, CompletedTrips = 0, ReachableDestinations = 16, RngState = 0x9D63C7A1u, TripCounter = 32u, StateChecksum = 0xE6FA1C0521E27FC7UL }
                    }
                }
            };

        private static void AssertLockedTopologyGolden(TopologySnapshot actual)
        {
            Assert.IsTrue(
                LockedTopologyGoldens.TryGetValue(actual.FixtureKey, out TopologySnapshot expected),
                $"Missing locked topology golden for '{actual.FixtureKey}'.");
            AssertTopologySnapshotsEqual($"GOLDEN:{actual.FixtureKey}", expected, actual);
        }

        private static void AssertLockedGeometryGolden(GeometrySnapshot actual)
        {
            Assert.IsTrue(
                LockedGeometryGoldens.TryGetValue(actual.FixtureKey, out GeometrySnapshot expected),
                $"Missing locked geometry golden for '{actual.FixtureKey}'.");
            AssertGeometrySnapshotsEqual($"GOLDEN:{actual.FixtureKey}", expected, actual);
        }

        private static void AssertLockedSimulationGolden(SimulationSnapshot actual)
        {
            Assert.IsTrue(
                LockedSimulationGoldens.TryGetValue(actual.FixtureKey, out SimulationSnapshot expected),
                $"Missing locked simulation golden for '{actual.FixtureKey}'.");
            AssertSimulationSnapshotsEqual($"GOLDEN:{actual.FixtureKey}", expected, actual);
        }

        // =========================================================================
        // PATH & BOUNDS UTILITIES
        // =========================================================================

        private static string FindTestDataFile(string relativePath)
        {
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
            string current = Application.dataPath;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(current); i++)
            {
                string candidate = Path.Combine(current, "TestData", normalized);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                current = Path.GetDirectoryName(current);
            }

            current = Directory.GetCurrentDirectory();
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(current); i++)
            {
                string candidate = Path.Combine(current, "TestData", normalized);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                current = Path.GetDirectoryName(current);
            }

            throw new FileNotFoundException($"Cannot locate TestData fixture: TestData/{relativePath}");
        }

        private static string GetRelativeHierarchyPath(Transform root, Transform node)
        {
            var parts = new List<string>();
            Transform cur = node;
            while (cur != null && cur != root)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }

            parts.Reverse();
            return string.Join("/", parts);
        }

        private static Bounds TransformBounds(Transform t, Bounds localBounds)
        {
            Vector3 min = localBounds.min;
            Vector3 max = localBounds.max;

            Vector3 p0 = t.TransformPoint(new Vector3(min.x, min.y, min.z));
            var world = new Bounds(p0, Vector3.zero);
            world.Encapsulate(t.TransformPoint(new Vector3(max.x, min.y, min.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(min.x, max.y, min.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(max.x, max.y, min.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(min.x, min.y, max.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(max.x, min.y, max.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(min.x, max.y, max.z)));
            world.Encapsulate(t.TransformPoint(new Vector3(max.x, max.y, max.z)));
            return world;
        }

        private static long QuantizeMm(float value)
        {
            double scaled = Math.Round((double)value * 1000.0, MidpointRounding.AwayFromZero);
            if (scaled == 0.0) scaled = 0.0;
            return (long)scaled;
        }
    }
}
