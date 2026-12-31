using System.IO;
using NUnit.Framework;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Materials;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class ChunkLodGeometryTests
    {
        private sealed class SharedTestRoadMaterials : IRoadMaterialProvider
        {
            public readonly Material Asphalt;
            public readonly Material Sidewalk;
            public readonly Material Kerb;

            public SharedTestRoadMaterials()
            {
                Shader s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                Asphalt = new Material(s) { name = "SharedTestAsphalt" };
                Sidewalk = new Material(s) { name = "SharedTestSidewalk" };
                Kerb = new Material(s) { name = "SharedTestKerb" };
            }

            public Material GetAsphaltMaterial() => Asphalt;
            public Material GetSidewalkMaterial() => Sidewalk;
            public Material GetKerbMaterial() => Kerb;

            public void Destroy()
            {
                Object.DestroyImmediate(Asphalt);
                Object.DestroyImmediate(Sidewalk);
                Object.DestroyImmediate(Kerb);
            }
        }

        [Test]
        public void StreamingLand_StaysBetweenGroundAndAdjacentSurfaceRoads()
        {
            var network = new RoadNetworkData();
            var polygon = new[] { Vector3.zero, Vector3.forward * 8, new Vector3(8, 0, 8), Vector3.right * 8 };
            foreach (LandAreaKind kind in System.Enum.GetValues(typeof(LandAreaKind)))
            {
                if (kind != LandAreaKind.ResidentialBlock)
                    network.LandAreas.Add(new CanonicalLandArea { Kind = kind, OuterPolygonLocal = polygon });
            }

            // Even a land-only chunk can overlap a neighbour's road crossing its boundary.
            var chunk = ChunkMeshBlueprintGenerator.BuildLod0(network, null, 0, 4, 0, 4);
            Assert.AreEqual(network.LandAreas.Count, chunk.LandAreas.Count);
            foreach (var land in chunk.LandAreas)
            {
                Assert.IsFalse(land.Value.IsEmpty);
                foreach (Vector3 vertex in land.Value.Vertices)
                {
                    Assert.Greater(vertex.y, chunk.GroundPlane.Vertices[0].y, land.Key.ToString());
                    Assert.Less(vertex.y, 0f, land.Key.ToString());
                }
            }
        }

        [Test]
        public void GroundUvs_UseMetresAcrossNeighbouringLods()
        {
            var data = new RoadNetworkData();
            var west = ChunkMeshBlueprintGenerator.BuildLod0(data, null, -128, 0, 128, 256);
            var east = ChunkMeshBlueprintGenerator.BuildLod1(data, 0, 128, 128, 256);
            foreach (var plane in new[] { west.GroundPlane, east.GroundPlane })
            {
                Assert.AreEqual(plane.Vertices.Count, plane.Uvs.Count);
                for (int i = 0; i < plane.Vertices.Count; i++)
                {
                    Vector3 v = plane.Vertices[i];
                    Assert.AreEqual(new Vector2(v.x, v.z), plane.Uvs[i]);
                }
            }
        }

        [Test]
        public void Sidewalk_StopsBeforeHaloRoadWithoutDuplicatingIt()
        {
            var owned = new RoadNetworkData();
            owned.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 1, RoadClass = RoadClass.Residential, TotalWidth = 6,
                Polyline = new[] { Vector3.back * 30, Vector3.zero }
            });
            var crossing = new CanonicalRoadSegment
            {
                SegmentId = 2, RoadClass = RoadClass.Primary, TotalWidth = 12,
                Polyline = new[] { Vector3.left * 30, Vector3.right * 30 }
            };
            var context = new RoadNetworkData();
            context.Segments.AddRange(owned.Segments);
            context.Segments.Add(crossing);
            var chunk = ChunkMeshBlueprintGenerator.BuildLod0(owned, context, -32, 32, -32, 0);
            Assert.AreEqual(1, chunk.RoadRibbons.Count);
            Assert.IsNotNull(chunk.Sidewalk);
            foreach (Vector3 vertex in chunk.Sidewalk.Vertices)
                Assert.LessOrEqual(vertex.z, -crossing.TotalWidth * 0.5f);
        }

        [Test]
        public void UploadLod0AndLod1_Lod1IsLighter_AndDisposePreservesSharedMaterials()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(256f);
            var source = new RoadNetworkPartitionSource(network, grid);

            ChunkPayload densest = null;
            foreach (ChunkCoord coord in source.AvailableChunks)
            {
                ChunkPayload p = source.LoadChunkAsync(coord).GetAwaiter().GetResult();
                if (densest == null || p.OwnedNetwork.Segments.Count > densest.OwnedNetwork.Segments.Count)
                {
                    densest = p;
                }
            }
            Assert.IsNotNull(densest);

            var sharedMats = new SharedTestRoadMaterials();
            var providers = new ChunkMaterialProviders { Roads = sharedMats };
            var rootHost = new GameObject("TestStreamingRoot");

            try
            {
                using (var bpBuilder = new AsyncChunkBlueprintBuilder(1))
                {
                    ChunkBuildArtifact lod0Art = bpBuilder.BuildAsync(densest, ChunkLodLevel.Lod0).GetAwaiter().GetResult();
                    ChunkBuildArtifact lod1Art = bpBuilder.BuildAsync(densest, ChunkLodLevel.Lod1).GetAwaiter().GetResult();

                    ChunkGeometryInstance lod0Inst;
                    using (var job0 = new ChunkUploadJob(lod0Art, rootHost.transform, providers))
                    {
                        lod0Inst = job0.CompleteAll();
                    }

                    ChunkGeometryInstance lod1Inst;
                    using (var job1 = new ChunkUploadJob(lod1Art, rootHost.transform, providers))
                    {
                        lod1Inst = job1.CompleteAll();
                    }

                    int lod0Renderers = lod0Inst.Root.GetComponentsInChildren<MeshRenderer>(true).Length;
                    int lod1Renderers = lod1Inst.Root.GetComponentsInChildren<MeshRenderer>(true).Length;

                    Assert.Greater(lod0Renderers, lod1Renderers, "LOD1 must use strictly fewer MeshRenderers than LOD0.");
                    Assert.Greater(lod0Inst.OwnedMeshCount, 0);
                    Assert.Greater(lod1Inst.OwnedMeshCount, 0);

                    // Dispose both instances
                    lod0Inst.Dispose();
                    lod1Inst.Dispose();

                    // Idempotent double-dispose
                    lod0Inst.Dispose();
                    lod1Inst.Dispose();

                    Assert.IsTrue(lod0Inst.IsDisposed);
                    Assert.IsTrue(lod1Inst.IsDisposed);
                    Assert.AreEqual(0, lod0Inst.OwnedMeshCount);
                    Assert.AreEqual(0, lod1Inst.OwnedMeshCount);
                    Assert.AreEqual(0, rootHost.transform.childCount, "All chunk roots must be destroyed on Dispose.");

                    // Shared materials MUST survive chunk disposal!
                    Assert.IsTrue(sharedMats.Asphalt != null, "Shared asphalt material must not be destroyed.");
                    Assert.IsTrue(sharedMats.Sidewalk != null, "Shared sidewalk material must not be destroyed.");
                    Assert.IsTrue(sharedMats.Kerb != null, "Shared kerb material must not be destroyed.");
                }
            }
            finally
            {
                Object.DestroyImmediate(rootHost);
                sharedMats.Destroy();
            }
        }
    }
}
