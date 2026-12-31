using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Project.Configuration.Hanoi;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Environment;
using Project.Geometry.Unity;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Rendering;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public sealed class HanoiV2RealismTests
    {
        [Test]
        public void StreetDressingPlanner_PlacesTreesPolesPowerlinesAndClutter_WithoutEncroachingCarriageway()
        {
            var data = new RoadNetworkData();
            var seg = new CanonicalRoadSegment
            {
                SegmentId = 1001,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                TotalWidth = 10.5f,
                Layer = 0,
                Polyline = new[]
                {
                    new Vector3(0f, 0f, 0f),
                    new Vector3(0f, 0f, 120f)
                }
            };
            data.Segments.Add(seg);

            StreetDressingPlan plan = StreetDressingPlanner.PlanForChunk(
                data, data, -40f, 40f, 0f, 120f, hasSidewalks: true);

            Assert.Greater(plan.Items.Count, 10, "Expected trees, poles, and sidewalk clutter on 120m primary road.");
            Assert.IsNotNull(plan.Powerlines, "Expected overhead catenary powerline mesh.");
            Assert.Greater(plan.Powerlines.Vertices.Count, 20);

            float minAllowedX = seg.TotalWidth * 0.5f + 0.24f;
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                Assert.GreaterOrEqual(Mathf.Abs(item.Position.x), minAllowedX,
                    $"Street dressing {item.Kind} at x={item.Position.x:F2} encroached inside carriageway halfW={seg.TotalWidth * 0.5f:F2}.");
            }

            // Every overhead cable vertex must stay strictly above bus clearance height
            for (int i = 0; i < plan.Powerlines.Vertices.Count; i++)
            {
                Assert.GreaterOrEqual(plan.Powerlines.Vertices[i].y, StreetDressingPlanner.MinPowerlineClearanceHeight - 0.05f,
                    $"Powerline vertex y={plan.Powerlines.Vertices[i].y:F2} dips below vehicle clearance.");
            }

            // Every rigged PS2 pedestrian (walker, sitter, traffic police) must stay clear of asphalt
            Assert.Greater(plan.Pedestrians.Count, 2, "Expected PS2 pedestrians on 120m arterial sidewalk.");
            for (int i = 0; i < plan.Pedestrians.Count; i++)
            {
                var ped = plan.Pedestrians[i];
                Assert.GreaterOrEqual(Mathf.Abs(ped.Position.x), minAllowedX,
                    $"PS2 pedestrian {ped.Role} at x={ped.Position.x:F2} encroached inside carriageway.");
            }
        }

        [Test]
        public void StreetDressingPlanner_MultiChunkBoulevard_DressesNonOwnerCrossedChunksWithoutDuplicates()
        {
            // A 360m arterial segment spanning 3 x 128m chunks: [0,128), [128,256), [256,384).
            // Only the middle chunk owns the segment; outer chunks receive it via context (halo).
            var context = new RoadNetworkData();
            var seg = new CanonicalRoadSegment
            {
                SegmentId = 9001,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                TotalWidth = 10.5f,
                Layer = 0,
                Polyline = new[]
                {
                    new Vector3(0f, 0f, 10f),
                    new Vector3(0f, 0f, 370f)
                }
            };
            context.Segments.Add(seg);
            var emptyOwned = new RoadNetworkData();
            var middleOwned = new RoadNetworkData();
            middleOwned.Segments.Add(seg);

            StreetDressingPlan p0 = StreetDressingPlanner.PlanForChunk(emptyOwned, context, -64f, 64f, 0f, 128f, hasSidewalks: true);
            StreetDressingPlan p1 = StreetDressingPlanner.PlanForChunk(middleOwned, context, -64f, 64f, 128f, 256f, hasSidewalks: true);
            StreetDressingPlan p2 = StreetDressingPlanner.PlanForChunk(emptyOwned, context, -64f, 64f, 256f, 384f, hasSidewalks: true);

            StreetDressingPlan[] plans = { p0, p1, p2 };
            var uniqueKeys = new HashSet<string>();
            for (int c = 0; c < plans.Length; c++)
            {
                int trees = 0;
                int poles = 0;
                for (int i = 0; i < plans[c].Items.Count; i++)
                {
                    var item = plans[c].Items[i];
                    if (item.Kind == StreetDressingKind.Tree) trees++;
                    if (item.Kind == StreetDressingKind.ArterialPole) poles++;
                    string key = $"{item.Kind}:{item.Position.x:F2}:{item.Position.z:F2}";
                    Assert.IsTrue(uniqueKeys.Add(key), $"Duplicate placement across chunk seams: {key}");
                }

                Assert.Greater(trees, 2, $"Chunk {c} crossed by multi-chunk boulevard must receive trees.");
                Assert.Greater(poles, 2, $"Chunk {c} crossed by multi-chunk boulevard must receive streetlamp poles.");
                Assert.IsNotNull(plans[c].Powerlines, $"Chunk {c} crossed by multi-chunk boulevard must receive powerlines.");
                Assert.Greater(plans[c].Powerlines.Vertices.Count, 0);
            }
        }

        [Test]
        public void TrafficVisualRenderer_SupportsCustom3DMeshesAndFallbackUnitBox_CleanDispose()
        {
            var dummyMesh = new Mesh { name = "DummyVehicleMesh" };
            dummyMesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            dummyMesh.triangles = new[] { 0, 1, 2 };

            try
            {
                using (var renderer = new TrafficVisualRenderer())
                {
                    Assert.IsFalse(renderer.HasCustomVehicleMeshes);
                    renderer.SetVehicleMeshes(dummyMesh, dummyMesh, dummyMesh, dummyMesh);
                    Assert.IsTrue(renderer.HasCustomVehicleMeshes);
                    Assert.AreEqual(0, TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Motorbike, 1u));
                    Assert.AreEqual(1, TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Car, 2u));
                    Assert.AreEqual(2, TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Car, 3u));
                    Assert.AreEqual(3, TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Truck, 4u));
                    Assert.AreEqual(4, TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Bus, 5u));
                }

                // Caller-owned meshes must never be destroyed by TrafficVisualRenderer.Dispose()
                Assert.IsTrue(dummyMesh != null, "TrafficVisualRenderer.Dispose must not destroy caller-owned vehicle meshes.");
            }
            finally
            {
                Object.DestroyImmediate(dummyMesh);
            }
        }

        [Test]
        public void LibraryV2Assets_IfImported_Have30HeroPrefabsWith3LodsAndNormalizedVehicleMeshes()
        {
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.PrefabsDir))
            {
                Assert.Ignore("Hanoi building prefabs have not been imported yet.");
                return;
            }

            string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { HanoiAssetPaths.PrefabsDir });
            Assert.GreaterOrEqual(prefabGuids.Length, 30, "Expected 30 Hanoi shophouse prefabs.");

            for (int i = 0; i < prefabGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(prefabGuids[i]);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(go, $"Missing prefab at {path}");
                var variant = go.GetComponent<BuildingVariant>();
                Assert.IsNotNull(variant, $"Missing BuildingVariant on {path}");
                var lodGroup = go.GetComponent<LODGroup>();
                Assert.IsNotNull(lodGroup, $"Missing LODGroup on {path}");
                Assert.AreEqual(3, lodGroup.lodCount, $"Expected 3 LOD levels on {path}");
                var mf0 = go.GetComponentInChildren<MeshFilter>(true);
                Assert.IsNotNull(mf0?.sharedMesh, $"Missing mesh on {path}");
                Bounds sb = mf0.sharedMesh.bounds;
                Assert.GreaterOrEqual(sb.max.y, 6.5f, $"{path} must stand upright along +Y (max.y={sb.max.y:F2}).");
                Assert.LessOrEqual(sb.min.z, -8.5f, $"{path} lot depth must extend along -Z (min.z={sb.min.z:F2}).");
                Assert.LessOrEqual(sb.max.z, 1.25f, $"{path} facade projection +Z must not exceed 1.25m (max.z={sb.max.z:F2}).");
            }

            string[] vehNames = { "Veh_Motorbike", "Veh_Sedan", "Veh_Truck", "Veh_Bus" };
            foreach (string vn in vehNames)
            {
                string fbxPath = $"{HanoiAssetPaths.VehiclesDir}/{vn}.fbx";
                Assert.IsTrue(File.Exists(Path.Combine(Application.dataPath, fbxPath.Substring("Assets/".Length))),
                    $"Missing vehicle FBX: {fbxPath}");
                var assets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
                Mesh found = null;
                foreach (var a in assets)
                {
                    if (a is Mesh m) { found = m; break; }
                }
                Assert.IsNotNull(found, $"No Mesh imported from {fbxPath}");
                Bounds b = found.bounds;
                Assert.AreEqual(1.0f, b.size.x, 0.08f, $"{vn} width should be normalized to 1.0");
                Assert.AreEqual(1.0f, b.size.y, 0.08f, $"{vn} height should be normalized to 1.0");
                Assert.AreEqual(1.0f, b.size.z, 0.08f, $"{vn} length should be normalized to 1.0");
                Assert.AreEqual(1, found.subMeshCount, vn);
                Assert.AreEqual(0f, b.min.y, 0.01f, vn);
                Assert.AreEqual(found.vertexCount, found.uv.Length, $"{vn} missing surface parameters");
                Assert.AreEqual(found.vertexCount, found.uv2.Length, $"{vn} missing emission data");
                Assert.IsTrue(System.Array.Exists(found.uv2, uv => uv.x > 0.1f), $"{vn} missing lights");
                var colors = found.colors32;
                Assert.IsTrue(System.Array.Exists(colors, c => c.a == 255), $"{vn} missing paint");
                Assert.IsTrue(System.Array.Exists(colors, c => c.a == 0), $"{vn} missing fixed details");
                if (vn == "Veh_Motorbike")
                {
                    Assert.IsTrue(System.Array.Exists(found.uv2, uv => uv.y > 0.35f && uv.y < 0.65f),
                        "Veh_Motorbike missing rider jacket tint zone (uv2.y ~ 0.5)");
                    Assert.IsTrue(System.Array.Exists(found.uv2, uv => uv.y > 0.85f),
                        "Veh_Motorbike missing rider helmet tint zone (uv2.y ~ 1.0)");
                }
            }
        }

        [Test]
        public void GlobalColorPalettes_ProduceDeterministicMultiColorVarietyForVehiclesAndPedestrians()
        {
            var motoBodies = new HashSet<Color32>();
            var motoJackets = new HashSet<Color32>();
            var motoHelmets = new HashSet<Color32>();
            var sedanBodies = new HashSet<Color32>();
            var truckBodies = new HashSet<Color32>();
            var busBodies = new HashSet<Color32>();

            for (uint trip = 1; trip <= 80; trip++)
            {
                Color b = VehicleColorPalette.ResolveBodyColor(VehicleType.Motorbike, trip);
                Assert.AreEqual(b, VehicleColorPalette.ResolveBodyColor(VehicleType.Motorbike, trip), "Vehicle body color must be deterministic per TripId.");
                motoBodies.Add((Color32)b);
                motoJackets.Add((Color32)VehicleColorPalette.ResolveRiderJacketColor(trip));
                motoHelmets.Add((Color32)VehicleColorPalette.ResolveRiderHelmetColor(trip));
                sedanBodies.Add((Color32)VehicleColorPalette.ResolveBodyColor(VehicleType.Car, trip));
                truckBodies.Add((Color32)VehicleColorPalette.ResolveBodyColor(VehicleType.Truck, trip));
                busBodies.Add((Color32)VehicleColorPalette.ResolveBodyColor(VehicleType.Bus, trip));
            }

            Assert.GreaterOrEqual(motoBodies.Count, 10, "Expected rich motorbike body paint variety.");
            Assert.GreaterOrEqual(motoJackets.Count, 12, "Expected rich motorbike rider jacket variety.");
            Assert.GreaterOrEqual(motoHelmets.Count, 8, "Expected rich motorbike rider helmet variety.");
            Assert.GreaterOrEqual(sedanBodies.Count, 10, "Expected rich sedan body paint variety.");
            Assert.GreaterOrEqual(truckBodies.Count, 5, "Expected rich truck cab paint variety.");
            Assert.GreaterOrEqual(busBodies.Count, 4, "Expected multiple Hanoi bus livery colors.");

            var pedShirts = new HashSet<Color32>();
            var pedPants = new HashSet<Color32>();
            for (int i = 0; i < 60; i++)
            {
                uint seed = PedestrianOutfitPalette.ComputeSeed(new Vector3(i * 3.7f, 0f, i * 1.9f), 1, $"Ped_{i}");
                PedestrianOutfitPalette.ResolveOutfit(seed, out Color shirt, out Color pants);
                pedShirts.Add((Color32)shirt);
                pedPants.Add((Color32)pants);
            }
            Assert.GreaterOrEqual(pedShirts.Count, 12, "Expected rich sidewalk pedestrian shirt variety.");
            Assert.GreaterOrEqual(pedPants.Count, 6, "Expected rich sidewalk pedestrian pants variety.");
        }

        [Test]
        public void FeatureMeshBuilder_Layer0GroundAndConstructionPolygons_StayBelowAsphaltElevation()
        {
            var ring = new[]
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(120f, 0f, 0f),
                new Vector3(120f, 0f, 120f),
                new Vector3(0f, 0f, 120f),
                new Vector3(0f, 0f, 0f)
            };

            var types = new[]
            {
                FeatureModelType.ConstructionSite,
                FeatureModelType.ParkingSurface,
                FeatureModelType.GrassOrFarmlandArea,
                FeatureModelType.GolfFeature
            };

            foreach (var modelType in types)
            {
                var set = new ChunkBlueprintSet { IsLod0 = true };
                var req = new FeatureRenderRequest
                {
                    OsmKindName = modelType.ToString(),
                    OsmId = 9001UL,
                    ModelType = modelType,
                    Representation = FeatureRepresentationType.DedicatedMesh,
                    Layer = 0,
                    Rings = new[] { ring }
                };

                FeatureMeshBuilder.BuildChunkFeatures(new[] { req }, set, isLod0: true);
                Assert.Greater(set.FeatureMeshes.Count, 0, $"Expected feature mesh for {modelType}");
                foreach (var kv in set.FeatureMeshes)
                {
                    for (int i = 0; i < kv.Value.Vertices.Count; i++)
                    {
                        Assert.Less(kv.Value.Vertices[i].y, -0.05f,
                            $"Layer-0 {modelType} vertex y={kv.Value.Vertices[i].y:F3} must stay strictly below y=0 asphalt roads.");
                    }
                }
            }
        }

        [Test]
        public void F282_SubsumedAlleyStub_CollapsesAndPreventsLeftSwerveOnRightTurn()
        {
            // Reproduce the F282 crossing pattern on an axis-aligned OSM fixture:
            // 5-lane oneway primary arterial along +N met by a ~1.1m residential stub submerged
            // inside the arterial half-width before continuing eastward into a 1-lane/dir alley.
            string xml = @"<osm version='0.6'>
                <node id='1' lat='20.9995' lon='105.8080'/>
                <node id='2' lat='21.0000' lon='105.8080'/>
                <node id='3' lat='21.0005' lon='105.8080'/>
                <node id='4' lat='21.0000' lon='105.808011'/>
                <node id='5' lat='21.0000' lon='105.8084'/>
                <node id='6' lat='21.0002' lon='105.808011'/>
                <way id='100'>
                    <nd ref='1'/><nd ref='2'/><nd ref='3'/>
                    <tag k='highway' v='primary'/><tag k='oneway' v='yes'/><tag k='lanes' v='5'/>
                </way>
                <way id='200'>
                    <nd ref='2'/><nd ref='4'/><nd ref='5'/>
                    <tag k='highway' v='residential'/>
                </way>
                <way id='300'>
                    <nd ref='4'/><nd ref='6'/>
                    <tag k='highway' v='footway'/>
                </way>
            </osm>";

            var request = new GeoAreaRequest(21.0, 105.808, 400f, false, false, RoadWidthProfile.ProfileIdVietnamRealistic);
            RoadNetworkData data = new OsmToRoadNetworkParser().Parse(xml, request);

            TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(data, applyWidthTaper: true);
            // A genuine drivable branch at the same node must retain the short link.
            var fork = new OsmToRoadNetworkParser().Parse(xml.Replace("v='footway'", "v='residential'"), request);
            var branched = OsmRoadNetworkMapAdapter.ToMapDescriptor(fork, applyWidthTaper: true);
            Assert.IsTrue(branched.Lanes.Exists(l => l.OsmWayId == 200UL &&
                Vector3.Distance(l.EntryPosition, l.ExitPosition) < 2f));

            // Verify no <4.5m residential stub survived between node 2 and node 4
            for (int i = 0; i < descriptor.Lanes.Count; i++)
            {
                TrafficLaneDescriptor lane = descriptor.Lanes[i];
                if (lane.OsmWayId == 200UL)
                {
                    float len = Vector3.Distance(lane.EntryPosition, lane.ExitPosition);
                    Assert.Greater(len, 10f,
                        $"Subsumed ~1.1m alley stub on way 200 should have been collapsed into continuing alley (len={len:F2}m).");
                }
            }

            using (TrafficGraphData graph = TrafficGraphBuilder.Build(descriptor, Allocator.Temp))
            {
                int rightTurnIntoAlleyCount = 0;
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    LaneData from = graph.Lanes[tr.FromLaneIndex];
                    LaneData to = graph.Lanes[tr.ToLaneIndex];
                    if (from.OsmWayId == 100UL && to.OsmWayId == 200UL)
                    {
                        rightTurnIntoAlleyCount++;
                        Assert.AreEqual(4, from.RelativeLaneIndex,
                            $"Only outermost lane (rel=4) may turn right into 1-lane alley, got rel={from.RelativeLaneIndex}.");

                        // Verify every Bezier curve segment turns clockwise (+X >= -0.05) with zero leftward swerve
                        for (int p = 0; p < tr.CurvePointCount - 1; p++)
                        {
                            float3 a = graph.TransitionCurvePoints[tr.CurvePointStart + p];
                            float3 b = graph.TransitionCurvePoints[tr.CurvePointStart + p + 1];
                            float3 dir = math.normalizesafe(b - a);
                            Assert.GreaterOrEqual(dir.x, -0.05f,
                                $"Right turn into alley swerved left (dir.x={dir.x:F3}) at curve segment {p}.");
                        }
                    }
                }

                Assert.AreEqual(1, rightTurnIntoAlleyCount,
                    "Expected exactly 1 clean right-turn transition from outermost arterial lane into 1-lane alley.");
            }
        }

        [Test]
        public void F282_NguyenTrai_CarCanEnterNgo235WithoutSteeringLeft()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset");
            Assert.NotNull(asset);
            const long approach = 62136191877120L, stub = 17329999249408L, alley = 17329999249409L;
            var original = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data);
            Assert.IsTrue(original.Lanes.Exists(l => l.ParentSegmentId == stub));
            var map = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data, applyWidthTaper: true);
            Assert.IsFalse(map.Lanes.Exists(l => l.ParentSegmentId == stub));
            using var graph = TrafficGraphBuilder.Build(map, Allocator.Temp);
            int entries = 0;
            foreach (var turn in graph.Transitions)
            {
                var from = graph.Lanes[turn.FromLaneIndex];
                var to = graph.Lanes[turn.ToLaneIndex];
                if (from.ParentSegmentId != approach || to.ParentSegmentId != alley) continue;
                entries++;
                Assert.AreEqual(-1, from.AdjacentRightLaneIndex);
                Assert.AreNotEqual(0, from.AllowedVehicleMask & to.AllowedVehicleMask & (int)VehicleTypeMask.Car);
                Assert.Greater(turn.CurvePointCount, 2);
                var right = new float3(from.ExitForward.z, 0f, -from.ExitForward.x);
                for (int p = 1; p < turn.CurvePointCount; p++)
                {
                    int k = turn.CurvePointStart + p;
                    var tangent = math.normalizesafe(graph.TransitionCurvePoints[k] - graph.TransitionCurvePoints[k - 1]);
                    Assert.GreaterOrEqual(math.dot(tangent, right), -0.05f, $"Left swerve at sample {p}");
                    Assert.GreaterOrEqual(math.dot(tangent, from.ExitForward), -0.1f, $"Reversed at sample {p}");
                }
            }
            Assert.AreEqual(1, entries);
        }

        [Test]
        public void SidewalkWalker_BatchStepsReflectAtEndpointsAndRespectActivation()
        {
            var go = new GameObject("Test sidewalk walker");
            try
            {
                var actor = go.AddComponent<Ps2PedestrianActor>();
                Vector3 start = Vector3.up * 0.22f;
                actor.ConfigureRole(Ps2PedestrianRole.WalkSidewalk, start, start + Vector3.right * 4f, 1f, 3f);
                Ps2PedestrianActor.StepAllDeterministic(2f);
                Assert.AreEqual(start + Vector3.right * 3f, go.transform.position);
                Assert.Less(go.transform.forward.x, -0.99f);

                go.SetActive(false);
                Ps2PedestrianActor.StepAllDeterministic(1f);
                Assert.AreEqual(3f, go.transform.position.x);
                go.SetActive(true);
                Ps2PedestrianActor.StepAllDeterministic(12f);
                Assert.AreEqual(start + Vector3.right, go.transform.position);
                Assert.Greater(go.transform.forward.x, 0.99f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [TestCase("Hanoi/PedestrianLit")]
        [TestCase("Traffic/VehicleInstanced")]
        [TestCase("Hanoi/Foliage")]
        [TestCase("Hanoi/Water")]
        public void OpaqueShader_ParticipatesInDepthPrimingWithAndWithoutSsao(string shaderName)
        {
            var shader = Shader.Find(shaderName);
            Assert.IsNotNull(shader);
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader));

            // A fallback pass does not participate when the primary subshader is selected.
            var subshader = ShaderUtil.GetShaderData(shader).GetSerializedSubshader(0);
            var lightMode = new UnityEngine.Rendering.ShaderTagId("LightMode");
            var modes = new HashSet<string>();
            for (int i = 0; i < subshader.PassCount; i++)
                modes.Add(subshader.GetPass(i).FindTagValue(lightMode).name);

            CollectionAssert.Contains(modes, "DepthOnly");
            Assert.IsTrue(modes.Contains("DepthNormals") || modes.Contains("DepthNormalsOnly"),
                $"{shaderName} needs a normals pass when SSAO runs before opaque rendering.");
        }

        [TestCase("Hanoi/PedestrianLit", "")]
        [TestCase("Hanoi/PedestrianLit", "INSTANCING_ON")]
        [TestCase("Traffic/VehicleInstanced", "")]
        [TestCase("Traffic/VehicleInstanced", "INSTANCING_ON")]
        [TestCase("Traffic/VehicleInstanced", "UNITY_PROCEDURAL_INSTANCING_ENABLED")]
        [TestCase("Hanoi/VertexColorLit", "")]
        [TestCase("Hanoi/VertexColorLit", "INSTANCING_ON")]
        [TestCase("Hanoi/VertexColorLit", "UNITY_PROCEDURAL_INSTANCING_ENABLED")]
        [TestCase("Hanoi/Foliage", "")]
        [TestCase("Hanoi/Foliage", "INSTANCING_ON")]
        [TestCase("Hanoi/Water", "")]
        [TestCase("Hanoi/Water", "INSTANCING_ON")]
        public void CoreShaders_CompileExplicitInstancingVariantsWithoutErrors(string shaderName, string keyword)
        {
            var shader = Shader.Find(shaderName);
            Assert.IsNotNull(shader, $"Shader '{shaderName}' not found.");
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader), $"Shader '{shaderName}' has base import errors.");

            ShaderData shaderData = ShaderUtil.GetShaderData(shader);
            Assert.IsNotNull(shaderData, $"ShaderUtil.GetShaderData returned null for '{shaderName}'.");
            Assert.Greater(shaderData.SubshaderCount, 0, $"Shader '{shaderName}' has no subshaders.");

            ShaderData.Subshader subshader = shaderData.GetSerializedSubshader(0);
            Assert.Greater(subshader.PassCount, 0, $"Shader '{shaderName}' subshader 0 has no passes.");

            string[] keywords = string.IsNullOrEmpty(keyword)
                ? System.Array.Empty<string>()
                : new[] { keyword };

            ShaderType[] stages = { ShaderType.Vertex, ShaderType.Fragment };
            int compiledStages = 0;

            for (int p = 0; p < subshader.PassCount; p++)
            {
                ShaderData.Pass pass = subshader.GetPass(p);
                for (int s = 0; s < stages.Length; s++)
                {
                    ShaderType stage = stages[s];
                    if (!pass.HasShaderStage(stage)) continue;

                    ShaderData.VariantCompileInfo info = pass.CompileVariant(
                        stage,
                        keywords,
                        ShaderCompilerPlatform.D3D,
                        BuildTarget.StandaloneWindows64);

                    var errors = new List<string>();
                    if (info.Messages != null)
                    {
                        for (int m = 0; m < info.Messages.Length; m++)
                        {
                            ShaderMessage msg = info.Messages[m];
                            if (msg.severity == ShaderCompilerMessageSeverity.Error)
                            {
                                errors.Add($"L{msg.line}: {msg.message}");
                            }
                        }
                    }

                    Assert.IsTrue(info.Success && errors.Count == 0,
                        $"Shader '{shaderName}' pass '{pass.Name}' ({p}) stage {stage} failed to compile variant '{keyword}': {string.Join(" | ", errors)}");
                    compiledStages++;
                }
            }

            Assert.Greater(compiledStages, 0, $"Expected at least one compiled shader stage for '{shaderName}' variant '{keyword}'.");
        }

        [Test]
        public void CharactersPS2_IfImported_Have9RiggedPrefabsWithMixamoClips()
        {
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.CharactersPS2PrefabsDir))
            {
                Assert.Ignore("CharactersPS2 prefabs have not been imported yet.");
                return;
            }

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { HanoiAssetPaths.CharactersPS2PrefabsDir });
            Assert.GreaterOrEqual(guids.Length, 9, "Expected 9 rigged PS2 Vietnamese character prefabs.");

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(go, $"Missing prefab at {path}");
                var smr = go.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Assert.IsNotNull(smr, $"Missing SkinnedMeshRenderer on rigged PS2 character {path}");
                var actor = go.GetComponent<Ps2PedestrianActor>();
                Assert.IsNotNull(actor, $"Missing Ps2PedestrianActor on {path}");
                Assert.IsNotNull(actor.IdleClip, $"Missing IdleClip on {path}");
                Assert.IsNotNull(actor.WalkClip, $"Missing WalkClip on {path}");
                Assert.IsNotNull(actor.SitIdleClip, $"Missing SitIdleClip on {path}");
                Assert.IsNotNull(actor.TalkClip, $"Missing TalkClip on {path}");
            }
        }
    }
}
