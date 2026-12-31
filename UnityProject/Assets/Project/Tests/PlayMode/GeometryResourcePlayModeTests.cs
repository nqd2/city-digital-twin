using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    /// <summary>
    /// PlayMode deferred <see cref="Object.Destroy"/> lifecycle verification (Amendment #4):
    /// verifies zero double-destroy, multi-instance isolation, mesh replacement, branch destruction,
    /// and ClearHierarchy across frames in PlayMode.
    /// </summary>
    [TestFixture]
    [Category("Architecture")]
    public class GeometryResourcePlayModeTests
    {
        private sealed class PlayModeMaterialProvider : IRoadMaterialProvider, IEnvironmentMaterialProvider
        {
            private readonly Material _shared;

            public PlayModeMaterialProvider(Material shared)
            {
                _shared = shared;
            }

            public Material GetAsphaltMaterial() => _shared;
            public Material GetSidewalkMaterial() => _shared;
            public Material GetKerbMaterial() => _shared;
            public Material GetGroundPlaneMaterial() => _shared;
            public Material GetWaterLakeMaterial() => _shared;
            public Material GetWaterRiverMaterial() => _shared;
            public Material GetShoreKerbMaterial() => _shared;
            public Material GetParkMaterial() => _shared;
            public Material GetGrassMaterial() => _shared;
            public Material GetFlowerbedMaterial() => _shared;
            public Material GetPlazaMaterial() => _shared;
            public Material GetParkingMaterial() => _shared;
            public Material GetRoadAreaMaterial() => _shared;
            public Material GetTreeBarkMaterial() => _shared;
            public Material GetTreeFoliageMaterial() => _shared;
        }

        private Material _sharedMat;
        private PlayModeMaterialProvider _materials;

        [SetUp]
        public void SetUp()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                            ?? Shader.Find("Standard")
                            ?? Shader.Find("Sprites/Default");
            _sharedMat = new Material(shader) { name = "PlayMode_SharedMat" };
            _materials = new PlayModeMaterialProvider(_sharedMat);
        }

        [TearDown]
        public void TearDown()
        {
            if (_sharedMat != null)
            {
                Object.Destroy(_sharedMat);
                _sharedMat = null;
            }
        }

        [UnityTest]
        public IEnumerator PlayMode_DeferredDestroy_MultiInstanceBuildAndIdempotentDispose_ZeroDoubleDestroy()
        {
            Assert.IsTrue(Application.isPlaying, "PlayMode test must run while Application.isPlaying is true.");

            RoadNetworkData data = BuildTestRoadData();
            var sidewalkBuilder = new SidewalkSceneBuilder(_materials) { GenerateColliders = true };
            var envBuilder = new EnvironmentSceneBuilder(_materials) { GenerateColliders = true };

            IGeometryInstance swA = sidewalkBuilder.BuildInstance(data);
            IGeometryInstance swB = sidewalkBuilder.BuildInstance(data);
            IEnvironmentGeometryInstance env = envBuilder.BuildInstance(data);

            Assert.IsNotNull(swA?.Root);
            Assert.IsNotNull(swB?.Root);
            Assert.IsNotNull(env?.Root);

            GameObject rootA = swA.Root;
            MeshFilter[] filtersA = rootA.GetComponentsInChildren<MeshFilter>(true);
            MeshCollider[] collidersA = rootA.GetComponentsInChildren<MeshCollider>(true);
            Mesh[] meshesA = filtersA.Select(f => f.sharedMesh).Where(m => m != null).Distinct().ToArray();
            Mesh[] meshesB = swB.Root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).Where(m => m != null).Distinct().ToArray();

            Assert.Greater(meshesA.Length, 0);
            Assert.Greater(meshesB.Length, 0);

            // Dispose swA TWICE in the same frame while Unity deferred Destroy has not yet collected objects
            swA.Dispose();
            swA.Dispose();
            Assert.IsTrue(swA.IsDisposed);
            Assert.IsNull(swA.Root);

            // Component references must be detached immediately in the same frame
            foreach (var mf in filtersA) Assert.IsNull(mf.sharedMesh);
            foreach (var mc in collidersA) Assert.IsNull(mc.sharedMesh);

            // Advance 1 frame so Unity flushes deferred Object.Destroy
            yield return null;

            Assert.IsTrue(rootA == null, "Disposed PlayMode rootA must be destroyed after end-of-frame.");
            foreach (Mesh m in meshesA)
            {
                Assert.IsTrue(m == null, "Disposed PlayMode instance A owned meshes must be destroyed after end-of-frame.");
            }

            // Sibling swB, env, and shared material MUST remain completely intact
            Assert.IsFalse(swB.IsDisposed);
            Assert.IsTrue(swB.Root != null);
            foreach (Mesh m in meshesB)
            {
                Assert.IsTrue(m != null, "Sibling PlayMode instance B meshes must survive A's disposal.");
            }
            Assert.IsTrue(env.Root != null);
            Assert.IsTrue(_sharedMat != null, "Shared material must never be destroyed in PlayMode.");

            // Clean up remaining instances and verify across frame boundary
            GameObject rootB = swB.Root;
            GameObject rootEnv = env.Root;
            swB.Dispose();
            env.Dispose();

            yield return null;

            Assert.IsTrue(rootB == null);
            Assert.IsTrue(rootEnv == null);
            foreach (Mesh m in meshesB)
            {
                Assert.IsTrue(m == null);
            }
            Assert.IsTrue(_sharedMat != null);
        }

        [UnityTest]
        public IEnumerator PlayMode_ReplaceMesh_And_DestroyTrackedBranch_AcrossFrames_PreservesReferencedMeshes()
        {
            Assert.IsTrue(Application.isPlaying);

            var owner = new GeometryResourceOwner();
            var root = new GameObject("PlayModeReplaceRoot");
            owner.SetRoot(root);

            var primary = new GameObject("Primary");
            primary.transform.SetParent(root.transform, false);
            var mfPrimary = primary.AddComponent<MeshFilter>();
            var mcPrimary = primary.AddComponent<MeshCollider>();

            var branch = new GameObject("MarkingsBranch");
            branch.transform.SetParent(root.transform, false);
            var branchChild1 = new GameObject("BranchOnly");
            branchChild1.transform.SetParent(branch.transform, false);
            var mfBranchOnly = branchChild1.AddComponent<MeshFilter>();
            var branchChild2 = new GameObject("BranchSharedWithSibling");
            branchChild2.transform.SetParent(branch.transform, false);
            var mfBranchShared = branchChild2.AddComponent<MeshFilter>();

            var sibling = new GameObject("ExternalSibling");
            sibling.transform.SetParent(root.transform, false);
            var mfSibling = sibling.AddComponent<MeshFilter>();

            Mesh m1 = CreateTriangleMesh("PM_M1");
            Mesh m2Shared = CreateTriangleMesh("PM_M2_SharedOwned");
            Mesh m3BranchOnly = CreateTriangleMesh("PM_M3_BranchOnly");
            Mesh m4Replacement = CreateTriangleMesh("PM_M4_Replacement");

            owner.AttachMesh(mfPrimary, mcPrimary, m1, ownsMesh: true);
            owner.AttachMesh(mfBranchOnly, null, m3BranchOnly, ownsMesh: true);
            owner.AttachMesh(mfBranchShared, null, m2Shared, ownsMesh: true);
            owner.BindMeshConsumer(mfSibling, m2Shared, ownsMesh: true, isBorrowedBinding: true);
            mfSibling.sharedMesh = m2Shared;

            // Replace m1 on primary (MeshFilter + Borrowed MeshCollider) and destroy branch
            owner.ReplaceMesh(mfPrimary, mcPrimary, m4Replacement, ownsNewMesh: true);
            owner.DestroyTrackedBranch(branch);

            // Second Dispose-safety / double-destroy check after frame flush
            yield return null;

            Assert.IsTrue(m1 == null, "Replaced owned mesh m1 must be destroyed in PlayMode.");
            Assert.IsTrue(m3BranchOnly == null, "Unreferenced branch-only mesh m3 must be destroyed in PlayMode.");
            Assert.IsTrue(branch == null, "Destroyed branch GameObject must be destroyed in PlayMode.");
            Assert.IsTrue(m2Shared != null, "Multi-consumer owned mesh m2 must stay alive while sibling outside branch references it.");
            Assert.AreSame(m2Shared, mfSibling.sharedMesh);
            Assert.IsTrue(m4Replacement != null);
            Assert.AreSame(m4Replacement, mfPrimary.sharedMesh);
            Assert.AreSame(m4Replacement, mcPrimary.sharedMesh);

            int countBeforeDispose = owner.DestroyedObjectCount;
            owner.Dispose();
            int countAfterFirstDispose = owner.DestroyedObjectCount;
            owner.Dispose();
            Assert.AreEqual(countAfterFirstDispose, owner.DestroyedObjectCount, "Repeated Dispose in same PlayMode frame must not double-destroy.");
            Assert.Greater(countAfterFirstDispose, countBeforeDispose);

            yield return null;

            Assert.IsTrue(root == null);
            Assert.IsTrue(m2Shared == null);
            Assert.IsTrue(m4Replacement == null);
        }

        [UnityTest]
        public IEnumerator PlayMode_RoadSceneBuilderClear_SharedMeshFilterAndCollider_DestroysOnceAcrossFrame()
        {
            Assert.IsTrue(Application.isPlaying);

            var root = new GameObject("PlayModeClearRoot");
            var child = new GameObject("RoadSeg");
            child.transform.SetParent(root.transform, false);
            var mf = child.AddComponent<MeshFilter>();
            var mc = child.AddComponent<MeshCollider>();

            Mesh sharedBetweenFilterAndCollider = CreateTriangleMesh("PM_RoadSegMesh");
            mf.sharedMesh = sharedBetweenFilterAndCollider;
            mc.sharedMesh = sharedBetweenFilterAndCollider;

            RoadSceneBuilder.Clear(root);

            // Detached immediately before end-of-frame destruction
            Assert.IsNull(mf.sharedMesh);
            Assert.IsNull(mc.sharedMesh);

            yield return null;

            Assert.IsTrue(sharedBetweenFilterAndCollider == null, "Cleared mesh must be destroyed in PlayMode.");
            Assert.IsTrue(root == null, "Cleared root must be destroyed in PlayMode.");
        }

        private static Mesh CreateTriangleMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.forward });
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static RoadNetworkData BuildTestRoadData()
        {
            var data = new RoadNetworkData();
            data.Metadata.OriginLatitude = 21.0285;
            data.Metadata.OriginLongitude = 105.8542;
            data.Metadata.RadiusMeters = 100f;

            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 1,
                OsmWayId = 100,
                RoadName = "PlayMode Ave",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10f,
                ForwardWidth = 5f,
                BackwardWidth = 5f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 40) },
                OsmNodeIds = new ulong[] { 1, 2 }
            });
            return data;
        }
    }
}
