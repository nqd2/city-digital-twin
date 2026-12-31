using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture]
    [Category("Architecture")]
    public class ResourceOwnershipTests
    {
        private sealed class FakeTrimAtlas : ITrimAtlasProvider
        {
            public Rect GetUvRect(TrimRegion region) => new Rect(0.05f, 0.05f, 0.2f, 0.2f);
            public Color GetVertexColor(TrimRegion region, Color? roofTint = null) => roofTint ?? Color.white;
        }

        private sealed class FakeSharedMaterialProvider :
            IRoadMaterialProvider,
            IEnvironmentMaterialProvider,
            IBuildingMaterialProvider
        {
            private readonly Material _sharedMat;
            public ITrimAtlasProvider TrimAtlas { get; } = new FakeTrimAtlas();

            public FakeSharedMaterialProvider(Material sharedMat)
            {
                _sharedMat = sharedMat;
            }

            public Material GetAsphaltMaterial() => _sharedMat;
            public Material GetSidewalkMaterial() => _sharedMat;
            public Material GetKerbMaterial() => _sharedMat;
            public Material GetGroundPlaneMaterial() => _sharedMat;
            public Material GetWaterLakeMaterial() => _sharedMat;
            public Material GetWaterRiverMaterial() => _sharedMat;
            public Material GetShoreKerbMaterial() => _sharedMat;
            public Material GetParkMaterial() => _sharedMat;
            public Material GetGrassMaterial() => _sharedMat;
            public Material GetFlowerbedMaterial() => _sharedMat;
            public Material GetPlazaMaterial() => _sharedMat;
            public Material GetParkingMaterial() => _sharedMat;
            public Material GetRoadAreaMaterial() => _sharedMat;
            public Material GetTreeBarkMaterial() => _sharedMat;
            public Material GetTreeFoliageMaterial() => _sharedMat;
            public Material GetFacadeKitMaterial() => _sharedMat;
        }

        private sealed class FakeCachedVariantProvider :
            IBuildingVariantCatalog,
            IBuildingVariantMeshProvider,
            IBuildingPrefabProvider
        {
            private readonly List<BuildingVariantSpec> _specs;
            public readonly Mesh CachedTemplateMesh;
            public readonly GameObject SharedPrefab;
            public int AcquireCount;

            public FakeCachedVariantProvider(Mesh templateMesh, GameObject sharedPrefab)
            {
                CachedTemplateMesh = templateMesh;
                SharedPrefab = sharedPrefab;
                _specs = new List<BuildingVariantSpec>
                {
                    new BuildingVariantSpec(
                        libraryIndex: 0,
                        variantId: "tube_test_01",
                        type: "tube",
                        archetype: "tube",
                        floors: 3,
                        frontage: 4.5f,
                        depth: 10.0f,
                        height: 10.5f,
                        exposed: "F",
                        top: "flat",
                        roofColor: "red",
                        ground: "shop",
                        depthScale: new Vector2(0.75f, 1.25f))
                };
            }

            public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants() => _specs;

            public GameObject GetBuildingVariantPrefab(int libraryIndex)
                => libraryIndex == 0 ? SharedPrefab : null;

            public Mesh AcquireTwoSubmeshVariantMesh(int libraryIndex, float scaleX, float scaleZ, out bool callerOwnsMesh)
            {
                // Deliberately return provider-shared cached template mesh (callerOwnsMesh = false)
                AcquireCount++;
                callerOwnsMesh = false;
                return libraryIndex == 0 ? CachedTemplateMesh : null;
            }
        }

        private sealed class ThrowOnNthTriangulate : IPolygonTriangulator2D
        {
            private readonly int _failOnCall;
            private int _calls;

            public ThrowOnNthTriangulate(int failOnCall)
            {
                _failOnCall = failOnCall;
            }

            public TriangulationResult2D Triangulate(IReadOnlyList<Vector2> outerRing, IReadOnlyList<IReadOnlyList<Vector2>> holes = null)
            {
                _calls++;
                if (_calls >= _failOnCall)
                {
                    throw new InvalidOperationException($"Simulated triangulation failure on call #{_calls}");
                }
                return EarClippingTriangulator2D.Instance.Triangulate(outerRing, holes);
            }
        }

        private Material _sharedMat;
        private FakeSharedMaterialProvider _materialProvider;

        [SetUp]
        public void SetUp()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                            ?? Shader.Find("Standard")
                            ?? Shader.Find("Sprites/Default");
            _sharedMat = new Material(shader) { name = "ResourceOwnershipTests_SharedMat" };
            _materialProvider = new FakeSharedMaterialProvider(_sharedMat);
        }

        [TearDown]
        public void TearDown()
        {
            if (_sharedMat != null)
            {
                UnityEngine.Object.DestroyImmediate(_sharedMat);
                _sharedMat = null;
            }
        }

        [Test]
        public void GeometryInstanceContract_IsGenericAndSeparatesDomainReferences()
        {
            var baseProps = typeof(IGeometryInstance).GetProperties();
            var basePropNames = baseProps.Select(p => p.Name).OrderBy(n => n).ToArray();
            CollectionAssert.AreEqual(new[] { "IsDisposed", "Root" }, basePropNames,
                "IGeometryInstance must stay strictly generic with no road/building/environment-specific properties.");
            Assert.IsTrue(typeof(IDisposable).IsAssignableFrom(typeof(IGeometryInstance)));

            Assert.IsTrue(typeof(IGeometryInstance).IsAssignableFrom(typeof(IRoadGeometryInstance)));
            Assert.IsTrue(typeof(IGeometryInstance).IsAssignableFrom(typeof(IBuildingGeometryInstance)));
            Assert.IsTrue(typeof(IGeometryInstance).IsAssignableFrom(typeof(IEnvironmentGeometryInstance)));

            Assert.AreEqual(typeof(RoadSceneReferences), typeof(IRoadGeometryInstance).GetProperty("References")?.PropertyType);
            Assert.AreEqual(typeof(BuildingSceneReferences), typeof(IBuildingGeometryInstance).GetProperty("References")?.PropertyType);
            Assert.AreEqual(typeof(EnvironmentSceneReferences), typeof(IEnvironmentGeometryInstance).GetProperty("References")?.PropertyType);
        }

        [Test]
        public void MultiInstanceCoexistence_DisposingOneLeavesSiblingIntact()
        {
            RoadNetworkData data = BuildSyntheticNetworkData();
            var sidewalkBuilder = new SidewalkSceneBuilder(_materialProvider) { GenerateColliders = true };

            using (IGeometryInstance instA = sidewalkBuilder.BuildInstance(data))
            using (IGeometryInstance instB = sidewalkBuilder.BuildInstance(data))
            {
                Assert.IsNotNull(instA?.Root);
                Assert.IsNotNull(instB?.Root);
                Assert.AreNotSame(instA.Root, instB.Root);

                Mesh[] meshesA = instA.Root.GetComponentsInChildren<MeshFilter>(true).Select(mf => mf.sharedMesh).Where(m => m != null).ToArray();
                Mesh[] meshesB = instB.Root.GetComponentsInChildren<MeshFilter>(true).Select(mf => mf.sharedMesh).Where(m => m != null).ToArray();
                Assert.Greater(meshesA.Length, 0);
                Assert.Greater(meshesB.Length, 0);

                instA.Dispose();

                Assert.IsTrue(instA.IsDisposed);
                Assert.IsNull(instA.Root);
                foreach (Mesh m in meshesA)
                {
                    Assert.IsTrue(m == null, "Disposed instance A owned meshes must be destroyed.");
                }

                Assert.IsFalse(instB.IsDisposed);
                Assert.IsNotNull(instB.Root);
                foreach (Mesh m in meshesB)
                {
                    Assert.IsTrue(m != null, "Sibling instance B owned meshes must remain alive.");
                }
                Assert.IsTrue(_sharedMat != null, "Shared catalog material must never be destroyed.");
            }
        }

        [Test]
        public void Dispose_IsIdempotent_DoesNotDoubleDestroy()
        {
            var owner = new GeometryResourceOwner();
            var root = new GameObject("IdempotentRoot");
            owner.SetRoot(root);

            var mf = root.AddComponent<MeshFilter>();
            var mc = root.AddComponent<MeshCollider>();
            Mesh mesh = CreateTestTriangleMesh("OwnedTri");
            Material mat = new Material(_sharedMat) { name = "OwnedMat" };
            owner.RegisterOwnedMaterial(mat);
            owner.AttachMesh(mf, mc, mesh, ownsMesh: true);

            owner.Dispose();
            int countAfterFirst = owner.DestroyedObjectCount;
            Assert.IsTrue(owner.IsDisposed);
            Assert.IsTrue(mesh == null);
            Assert.IsTrue(mat == null);
            Assert.IsTrue(root == null);
            Assert.AreEqual(3, countAfterFirst, "Exactly 3 owned objects (Mesh, Material, Root GameObject) should be destroyed once.");

            Assert.DoesNotThrow(() => owner.Dispose());
            Assert.DoesNotThrow(() => owner.Dispose());
            Assert.AreEqual(countAfterFirst, owner.DestroyedObjectCount, "Repeated Dispose() calls must be no-ops.");
        }

        [Test]
        public void PartialBuildFailure_CleansUpAllAlreadyAllocatedMeshesMaterialsAndGameObjects()
        {
            RoadNetworkData data = BuildSyntheticNetworkData();

            // Warmup builders so Unity internal resources are initialized before snapshot
            using (var warmEnv = new EnvironmentSceneBuilder(_materialProvider).BuildInstance(data)) { }
            using (var warmBld = new BuildingSceneBuilder(_materialProvider) { StyleMode = BuildingStyleMode.LegacySolidColors }
                .BuildInstance(data.Buildings)) { }

            HashSet<int> meshBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>());
            HashSet<int> matBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Material>());

            // 1. EnvironmentSceneBuilder throws during water/land triangulation after BaseGroundPlane was already built
            var failingEnvBuilder = new EnvironmentSceneBuilder(_materialProvider, new ThrowOnNthTriangulate(failOnCall: 1));
            Assert.Throws<InvalidOperationException>(() => failingEnvBuilder.BuildInstance(data));

            // 2. BuildingSceneBuilder throws on 2nd building after 1st building mesh + legacy fallback materials were allocated
            var failingBldBuilder = new BuildingSceneBuilder(_materialProvider, triangulator: new ThrowOnNthTriangulate(failOnCall: 2))
            {
                StyleMode = BuildingStyleMode.LegacySolidColors
            };
            Assert.Throws<InvalidOperationException>(() => failingBldBuilder.BuildInstance(data.Buildings, propagateErrors: true));

            List<Mesh> leakedMeshes = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>(), meshBaseline);
            List<Material> leakedMats = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Material>(), matBaseline);

            Assert.IsEmpty(leakedMeshes, $"Partial-build failures leaked meshes: {string.Join(", ", leakedMeshes.Select(m => m.name))}");
            Assert.IsEmpty(leakedMats, $"Partial-build failures leaked materials: {string.Join(", ", leakedMats.Select(m => m.name))}");
            Assert.IsNull(GameObject.Find("Environment"), "Partial-build failure must not leave orphan Environment root.");
            Assert.IsNull(GameObject.Find("Buildings"), "Partial-build failure must not leave orphan Buildings root.");
        }

        [Test]
        public void ReplaceMesh_DestroysOwnedOldMeshOnce_AndLeavesZeroLeaks()
        {
            HashSet<int> meshBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>());

            using (var owner = new GeometryResourceOwner())
            {
                var root = new GameObject("ReplaceMeshRoot");
                owner.SetRoot(root);
                var mf = root.AddComponent<MeshFilter>();
                var mc = root.AddComponent<MeshCollider>();

                Mesh m1 = CreateTestTriangleMesh("Replace_M1");
                Mesh m2 = CreateTestTriangleMesh("Replace_M2");

                owner.AttachMesh(mf, mc, m1, ownsMesh: true);
                Assert.AreEqual(ResourceOwnershipKind.Owned, owner.GetMeshOwnership(m1));
                Assert.AreEqual(ResourceOwnershipKind.Borrowed, owner.GetConsumerBindingKind(mc));
                Assert.AreEqual(2, owner.GetMeshReferenceCount(m1));

                owner.ReplaceMesh(mf, mc, m2, ownsNewMesh: true);
                Assert.IsTrue(m1 == null, "Replaced owned mesh m1 must be destroyed immediately.");
                Assert.AreSame(m2, mf.sharedMesh);
                Assert.AreSame(m2, mc.sharedMesh);
                Assert.AreEqual(2, owner.GetMeshReferenceCount(m2));

                owner.ReplaceMesh(mf, mc, null, ownsNewMesh: false);
                Assert.IsTrue(m2 == null, "Replacing owned mesh m2 with null must destroy m2.");
                Assert.IsNull(mf.sharedMesh);
                Assert.IsNull(mc.sharedMesh);
            }

            List<Mesh> leakedMeshes = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>(), meshBaseline);
            Assert.IsEmpty(leakedMeshes, "ReplaceMesh lifecycle must leak zero meshes.");
        }

        [Test]
        public void MultiConsumerMeshRefSafety_StaysAliveWhileReferenced_DestroyedOnceWhenLastReleases()
        {
            using (var owner = new GeometryResourceOwner())
            {
                var root = new GameObject("MultiConsumerRoot");
                owner.SetRoot(root);

                var childA = new GameObject("ConsumerA");
                childA.transform.SetParent(root.transform, false);
                var mfA = childA.AddComponent<MeshFilter>();
                var mcA = childA.AddComponent<MeshCollider>();

                var childB = new GameObject("ConsumerB");
                childB.transform.SetParent(root.transform, false);
                var mfB = childB.AddComponent<MeshFilter>();

                Mesh sharedOwnedMesh = CreateTestTriangleMesh("MultiConsumerOwnedMesh");
                owner.AttachMesh(mfA, mcA, sharedOwnedMesh, ownsMesh: true);
                owner.BindMeshConsumer(mfB, sharedOwnedMesh, ownsMesh: true, isBorrowedBinding: true);
                mfB.sharedMesh = sharedOwnedMesh;

                Assert.AreEqual(3, owner.GetMeshReferenceCount(sharedOwnedMesh));

                // Replace ConsumerA (MeshFilter + MeshCollider) with a brand new mesh
                Mesh replacementMesh = CreateTestTriangleMesh("ReplacementMesh");
                owner.ReplaceMesh(mfA, mcA, replacementMesh, ownsNewMesh: true);

                // sharedOwnedMesh MUST stay alive because ConsumerB still references it!
                Assert.IsTrue(sharedOwnedMesh != null, "Owned mesh must stay alive while another consumer still references it.");
                Assert.AreEqual(1, owner.GetMeshReferenceCount(sharedOwnedMesh));
                Assert.AreSame(sharedOwnedMesh, mfB.sharedMesh);

                int destroysBeforeFinalRelease = owner.DestroyedObjectCount;

                // Now release the final consumer (ConsumerB) -> sharedOwnedMesh is destroyed ONCE
                owner.ReplaceMesh(mfB, null, null, ownsNewMesh: false);
                Assert.IsTrue(sharedOwnedMesh == null, "Owned mesh must be destroyed once the last consumer releases it.");
                Assert.AreEqual(destroysBeforeFinalRelease + 1, owner.DestroyedObjectCount);
            }
        }

        [Test]
        public void SharedAndPersistentResources_AreNeverDestroyedOnReplaceBranchDestroyOrDispose()
        {
            Mesh sharedMesh = CreateTestTriangleMesh("SharedMesh");
            Mesh persistentMesh = CreateTestTriangleMesh("PersistentMesh");
            Material sharedMat = new Material(_sharedMat) { name = "SharedMat" };
            Material persistentMat = new Material(_sharedMat) { name = "PersistentMat" };

            try
            {
                bool IsPersistent(UnityEngine.Object obj) => ReferenceEquals(obj, persistentMesh) || ReferenceEquals(obj, persistentMat);

                using (var owner = new GeometryResourceOwner(IsPersistent))
                {
                    var root = new GameObject("ProtectedResourcesRoot");
                    owner.SetRoot(root);

                    // Even if someone tries to register a persistent asset as Owned, Persistent wins!
                    Assert.AreEqual(ResourceOwnershipKind.Persistent, owner.RegisterOwnedMesh(persistentMesh));
                    Assert.AreEqual(ResourceOwnershipKind.Persistent, owner.RegisterOwnedMaterial(persistentMat));
                    Assert.AreEqual(ResourceOwnershipKind.Shared, owner.RegisterSharedMesh(sharedMesh));
                    Assert.AreEqual(ResourceOwnershipKind.Shared, owner.RegisterSharedMaterial(sharedMat));

                    var branch = new GameObject("Branch");
                    branch.transform.SetParent(root.transform, false);
                    var mf = branch.AddComponent<MeshFilter>();
                    var mc = branch.AddComponent<MeshCollider>();

                    owner.AttachMesh(mf, mc, sharedMesh, ownsMesh: false);
                    owner.ReplaceMesh(mf, mc, persistentMesh, ownsNewMesh: true);
                    Assert.IsTrue(sharedMesh != null, "Shared mesh must never be destroyed on ReplaceMesh.");

                    owner.DestroyTrackedBranch(branch);
                    Assert.IsTrue(persistentMesh != null, "Persistent mesh must never be destroyed on DestroyTrackedBranch.");
                }

                Assert.IsTrue(sharedMesh != null, "Shared mesh must survive Dispose.");
                Assert.IsTrue(persistentMesh != null, "Persistent mesh must survive Dispose.");
                Assert.IsTrue(sharedMat != null, "Shared material must survive Dispose.");
                Assert.IsTrue(persistentMat != null, "Persistent material must survive Dispose.");
            }
            finally
            {
                if (sharedMesh != null) UnityEngine.Object.DestroyImmediate(sharedMesh);
                if (persistentMesh != null) UnityEngine.Object.DestroyImmediate(persistentMesh);
                if (sharedMat != null) UnityEngine.Object.DestroyImmediate(sharedMat);
                if (persistentMat != null) UnityEngine.Object.DestroyImmediate(persistentMat);
            }
        }

        [Test]
        public void CachedTemplateAndPrefabResources_StayAliveWhileReferencedAndAfterInstanceDisposal()
        {
            Mesh cachedTemplate = CreateTwoSubmeshBoxMesh("CachedTubeTemplate");
            var sharedPrefab = new GameObject("SharedTubePrefab");
            sharedPrefab.AddComponent<MeshFilter>().sharedMesh = cachedTemplate;
            sharedPrefab.AddComponent<MeshRenderer>().sharedMaterial = _sharedMat;

            try
            {
                var provider = new FakeCachedVariantProvider(cachedTemplate, sharedPrefab);
                RoadNetworkData data = BuildSyntheticNetworkData();

                // Add a rectangular tube-house footprint eligible for HanoiHybrid variant lookup:
                // Road runs along X=0 (Z=0..80), so facade faces -X -> Z span is frontage (4.5m), X span is lotDepth (10m).
                data.Buildings.Add(new CanonicalBuilding
                {
                    OsmWayId = 9001,
                    Name = "TubeLot",
                    BuildingType = "residential",
                    BuildingLevels = 3,
                    Height = 10.5f,
                    FootprintLocal = new[]
                    {
                        new Vector3(12f, 0f, 50f),
                        new Vector3(22f, 0f, 50f),
                        new Vector3(22f, 0f, 54.5f),
                        new Vector3(12f, 0f, 54.5f)
                    }
                });

                var buildingBuilder = new BuildingSceneBuilder(_materialProvider, provider, provider)
                {
                    StyleMode = BuildingStyleMode.HanoiHybrid,
                    RoadSegments = data.Segments
                };

                var streetLotBuilder = new StreetLotSceneBuilder(provider, provider);

                using (var bld1 = buildingBuilder.BuildInstance(data.Buildings))
                using (var bld2 = buildingBuilder.BuildInstance(data.Buildings))
                using (var lots1 = streetLotBuilder.BuildInstance(data, baseElevationY: 0.15f, hasSidewalks: true))
                {
                    Assert.IsNotNull(bld1.Root);
                    Assert.IsNotNull(bld2.Root);
                    Assert.GreaterOrEqual(provider.AcquireCount, 2, "Expected both HanoiHybrid building instances to acquire cached template mesh.");

                    bld1.Dispose();
                    Assert.IsTrue(cachedTemplate != null, "Provider cached template mesh must stay alive after disposing consumer 1.");
                    Assert.IsTrue(sharedPrefab != null, "Shared prefab asset must stay alive after disposing consumer 1.");
                    Assert.IsFalse(bld2.IsDisposed);
                }

                Assert.IsTrue(cachedTemplate != null, "Provider cached template mesh must stay alive after all instances dispose.");
                Assert.IsTrue(sharedPrefab != null, "Shared prefab must stay alive after all instances dispose.");
            }
            finally
            {
                if (sharedPrefab != null) UnityEngine.Object.DestroyImmediate(sharedPrefab);
                if (cachedTemplate != null) UnityEngine.Object.DestroyImmediate(cachedTemplate);
            }
        }

        [Test]
        public void TenConsecutiveCycles_AllRuntimeBuilders_LeakZeroMeshesAndZeroMaterials()
        {
            RoadNetworkData data = BuildSyntheticNetworkData();

            var sidewalkBuilder = new SidewalkSceneBuilder(_materialProvider) { GenerateColliders = true };
            var buildingProceduralBuilder = new BuildingSceneBuilder(_materialProvider) { StyleMode = BuildingStyleMode.HanoiProceduralOnly };
            var buildingLegacyBuilder = new BuildingSceneBuilder(_materialProvider) { StyleMode = BuildingStyleMode.LegacySolidColors };
            var envBuilder = new EnvironmentSceneBuilder(_materialProvider) { GenerateColliders = true };
            var treeBuilder = new TreeSceneBuilder(_materialProvider);

            void RunSingleCycle()
            {
                using (var sw = sidewalkBuilder.BuildInstance(data))
                using (var bProc = buildingProceduralBuilder.BuildInstance(data.Buildings))
                using (var bLeg = buildingLegacyBuilder.BuildInstance(data.Buildings))
                using (var env = envBuilder.BuildInstance(data))
                using (var trees = treeBuilder.BuildInstance(data))
                {
                    Assert.IsNotNull(sw.Root);
                    Assert.IsNotNull(bProc.Root);
                    Assert.IsNotNull(bLeg.Root);
                    Assert.IsNotNull(env.Root);
                    Assert.IsNotNull(trees.Root);
                }
            }

            // Warmup 1 cycle so lazy Unity shader/internal allocations settle before baseline snapshot
            RunSingleCycle();

            HashSet<int> meshBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>());
            HashSet<int> matBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Material>());

            for (int cycle = 0; cycle < 10; cycle++)
            {
                RunSingleCycle();
            }

            List<Mesh> leakedMeshes = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>(), meshBaseline);
            List<Material> leakedMats = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Material>(), matBaseline);

            Assert.IsEmpty(leakedMeshes, $"10-cycle run leaked {leakedMeshes.Count} Mesh(es): {string.Join(", ", leakedMeshes.Select(m => m.name))}");
            Assert.IsEmpty(leakedMats, $"10-cycle run leaked {leakedMats.Count} Material(s): {string.Join(", ", leakedMats.Select(m => m.name))}");
        }

        [Test]
        public void RoadSceneBuilder_BuildRebuildAndDispose_TenCycles_ZeroMeshAndMaterialLeaks()
        {
            RoadNetworkData data = BuildTaperAndFootwayNetworkData();
            var roadBuilder = new RoadSceneBuilder(_materialProvider)
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true
            };

            void RunCycle()
            {
                using (IRoadGeometryInstance inst = roadBuilder.Build(data))
                {
                    Assert.IsNotNull(inst);
                    Assert.IsNotNull(inst.Root);
                    Assert.IsNotNull(inst.References);
                    Assert.IsNotNull(inst.References.RoadsRoot);
                    Assert.IsNotNull(inst.References.IntersectionsRoot);
                    Assert.IsNotNull(inst.References.MarkingsRoot);
                    Assert.Greater(inst.References.Segments.Count, 0);

                    int footways = roadBuilder.RebuildClippedFootways(data, inst);
                    Assert.GreaterOrEqual(footways, 1, "Expected footway segment to be rebuilt via RoadSceneReferences.");

                    int tapered = roadBuilder.RebuildTaperedRoadsAndMarkings(data, inst);
                    Assert.GreaterOrEqual(tapered, 0);
                    Assert.IsNotNull(inst.References.MarkingsRoot, "MarkingsRoot must remain updated after rebuild.");
                }
            }

            // Warmup 1 cycle for Unity shader/internal resources
            RunCycle();

            HashSet<int> meshBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>());
            HashSet<int> matBaseline = SnapshotIds(UnityEngine.Resources.FindObjectsOfTypeAll<Material>());

            for (int cycle = 0; cycle < 10; cycle++)
            {
                RunCycle();
            }

            List<Mesh> leakedMeshes = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Mesh>(), meshBaseline);
            List<Material> leakedMats = FindNewObjects(UnityEngine.Resources.FindObjectsOfTypeAll<Material>(), matBaseline);

            Assert.IsEmpty(leakedMeshes, $"RoadSceneBuilder 10-cycle build+rebuild leaked {leakedMeshes.Count} Mesh(es): {string.Join(", ", leakedMeshes.Select(m => m.name))}");
            Assert.IsEmpty(leakedMats, $"RoadSceneBuilder 10-cycle build+rebuild leaked {leakedMats.Count} Material(s): {string.Join(", ", leakedMats.Select(m => m.name))}");
        }

        private static RoadNetworkData BuildTaperAndFootwayNetworkData()
        {
            var data = new RoadNetworkData();
            data.Metadata.OriginLatitude = 21.0285;
            data.Metadata.OriginLongitude = 105.8542;
            data.Metadata.RadiusMeters = 120f;

            // Two connected collinear segments with different widths so RoadWidthTaperSolver triggers a taper + junction
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 10,
                OsmWayId = 1001,
                SubSegmentIndex = 0,
                RoadName = "Wide Approach",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 14f,
                ForwardWidth = 7f,
                BackwardWidth = 7f,
                ForwardLaneCount = 2,
                BackwardLaneCount = 2,
                TotalLaneCount = 4,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 50) },
                OsmNodeIds = new ulong[] { 10, 20 }
            });

            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 11,
                OsmWayId = 1002,
                SubSegmentIndex = 0,
                RoadName = "Narrow Continuation",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 7f,
                ForwardWidth = 3.5f,
                BackwardWidth = 3.5f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 50), new Vector3(0, 0, 100) },
                OsmNodeIds = new ulong[] { 20, 30 }
            });

            // A ground-level footway well outside the vehicular road so it generates a clipped ribbon
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 12,
                OsmWayId = 1003,
                SubSegmentIndex = 0,
                RoadName = "Park Path",
                RoadClass = RoadClass.Footway,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 2.0f,
                ForwardWidth = 1.0f,
                BackwardWidth = 1.0f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(25, 0, 10), new Vector3(25, 0, 60) },
                OsmNodeIds = new ulong[] { 40, 41 }
            });

            data.Junctions.Add(new CanonicalJunction
            {
                JunctionId = 20,
                Position = new Vector3(0, 0, 50),
                Layer = 0,
                ConnectedSegmentIds = new List<long> { 10, 11 }
            });

            return data;
        }

        private static HashSet<int> SnapshotIds<T>(T[] objects) where T : UnityEngine.Object
        {
            var ids = new HashSet<int>();
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] != null) ids.Add(objects[i].GetInstanceID());
            }
            return ids;
        }

        private static List<T> FindNewObjects<T>(T[] objects, HashSet<int> baseline) where T : UnityEngine.Object
        {
            var result = new List<T>();
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] != null && !baseline.Contains(objects[i].GetInstanceID()))
                {
                    result.Add(objects[i]);
                }
            }
            return result;
        }

        private static Mesh CreateTestTriangleMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.forward });
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateTwoSubmeshBoxMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(new[]
            {
                new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 9, 0), new Vector3(0, 9, 0),
                new Vector3(0, 9, 0), new Vector3(4, 9, 0), new Vector3(4, 9, 8), new Vector3(0, 9, 8)
            });
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            mesh.SetTriangles(new[] { 4, 6, 5, 4, 7, 6 }, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static RoadNetworkData BuildSyntheticNetworkData()
        {
            var data = new RoadNetworkData();
            data.Metadata.OriginLatitude = 21.0285;
            data.Metadata.OriginLongitude = 105.8542;
            data.Metadata.RadiusMeters = 120f;

            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 1,
                OsmWayId = 100,
                RoadName = "Test Blvd",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10f,
                ForwardWidth = 5f,
                BackwardWidth = 5f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 40), new Vector3(0, 0, 80) },
                OsmNodeIds = new ulong[] { 1, 2, 3 }
            });

            data.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 5001,
                Name = "BuildingA",
                BuildingType = "residential",
                BuildingLevels = 3,
                Height = 10.5f,
                FootprintLocal = new[]
                {
                    new Vector3(15, 0, 10),
                    new Vector3(25, 0, 10),
                    new Vector3(25, 0, 22),
                    new Vector3(15, 0, 22)
                }
            });

            data.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 5002,
                Name = "BuildingB",
                BuildingType = "commercial",
                BuildingLevels = 5,
                Height = 17.5f,
                FootprintLocal = new[]
                {
                    new Vector3(30, 0, 10),
                    new Vector3(44, 0, 10),
                    new Vector3(44, 0, 26),
                    new Vector3(30, 0, 26)
                }
            });

            data.WaterBodies.Add(new CanonicalWaterBody
            {
                OsmId = 6001,
                Name = "TestPond",
                Kind = WaterBodyKind.Lake,
                IsArea = true,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-40, 0, 10),
                    new Vector3(-20, 0, 10),
                    new Vector3(-20, 0, 30),
                    new Vector3(-40, 0, 30)
                }
            });

            data.LandAreas.Add(new CanonicalLandArea
            {
                OsmId = 7001,
                Name = "TestPark",
                Kind = LandAreaKind.Park,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-40, 0, 40),
                    new Vector3(-20, 0, 40),
                    new Vector3(-20, 0, 60),
                    new Vector3(-40, 0, 60)
                }
            });

            data.Trees.Add(new CanonicalTree
            {
                OsmNodeId = 8001,
                Position = new Vector3(-25, 0, 45),
                HeightMeters = 7f,
                CanopyRadius = 2.8f,
                Seed = 42
            });

            return data;
        }
    }
}
