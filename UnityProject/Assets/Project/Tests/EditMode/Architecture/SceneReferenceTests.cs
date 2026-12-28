using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Project.Diagnostics.Editor;
using Project.TrafficAI.BrainAdapter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class SceneReferenceTests
    {
        [Test]
        public void CriticalScripts_KeepAssetGuids()
        {
            foreach (var script in ArchitectureProject.Policy.scripts)
            {
                string path = "Assets/Project/" + script.path;
                Assert.AreEqual(script.guid, AssetDatabase.AssetPathToGUID(path), path);
            }
        }

        [Test]
        public void SerializedTypes_RetainMigrationSources()
        {
            const string traffic = "Project.Runtime.Traffic";
            const string brain = traffic + ".BrainAdapter";
            const string map = "Project.Runtime.MapData";
            AssertMigration(typeof(Visualization.UI.TrafficSimulationHud), traffic);
            AssertMigration(typeof(Visualization.Camera.MinecraftViewerController), traffic);
            AssertMigration(typeof(Bootstrap.TrafficSimulationManager), traffic);
            AssertMigration(typeof(TrafficAI.BrainAdapter.TrafficBrainHost), brain);
            AssertMigration(typeof(TrafficAI.Meso.TrafficMesoHost), brain, brain + ".Meso");
            AssertMigration(typeof(Geometry.Editor.RoadNetworkEditorWindow), "Project.Editor");
            AssertMigration(typeof(Configuration.Hanoi.BuildingVariant), map);
            AssertMigration(typeof(RoadNetwork.RoadNetworkAsset), map);
            AssertMigration(typeof(RoadNetwork.Unity.RoadSegmentMetadata), map);
        }

        private static void AssertMigration(Type type, string assembly, string oldNamespace = null)
        {
            var expected = new object[] { true, oldNamespace ?? assembly, assembly, type.Name };
            bool matches = type.GetCustomAttributesData().Any(attribute =>
                attribute.AttributeType == typeof(MovedFromAttribute) &&
                attribute.ConstructorArguments.Select(arg => arg.Value).SequenceEqual(expected));
            Assert.IsTrue(matches, $"{type}: missing [MovedFrom] for {assembly} / {oldNamespace ?? assembly}");
        }

        private static readonly string[] AuditedScenes =
        {
            "Assets/Project/Scenes/TrafficSimulationDemo.unity",
            "Assets/NgaTuSo500.unity",
            "Assets/Project/Scenes/NguyenTrai.unity",
            TrafficBrainDemoSetup.BrainDemoScenePath,
            TrafficBrainDemoSetup.BoulevardBrainDemoScenePath
        };

        internal static void AuditedScenes_HaveZeroMissingScripts()
        {
            var missingScriptErrors = new List<string>();
            var generated = new List<string>();
            var buildScenes = EditorBuildSettings.scenes.Select(s => s.path).ToArray();

            try
            {
                foreach (string scenePath in AuditedScenes)
                {
                    string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenePath));
                    bool boulevard = scenePath == TrafficBrainDemoSetup.BoulevardBrainDemoScenePath;
                    bool demo = boulevard || scenePath == TrafficBrainDemoSetup.BrainDemoScenePath;
                    if (demo && !File.Exists(fullPath))
                    {
                        Assert.IsFalse(File.Exists(fullPath + ".meta"), $"Orphan demo metadata: {scenePath}");
                        generated.Add(scenePath);
                        if (boulevard) TrafficBrainDemoSetup.BuildBoulevardBrainDemoSceneBatchmode();
                        else TrafficBrainDemoSetup.BuildBrainDemoSceneBatchmode();
                        CollectionAssert.AreEqual(buildScenes, EditorBuildSettings.scenes.Select(s => s.path));
                    }
                    Assert.IsTrue(File.Exists(fullPath), $"Required scene does not exist: {scenePath}");

                    Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                    Assert.IsTrue(scene.IsValid() && scene.isLoaded, $"Failed to open scene: {scenePath}");

                    GameObject[] roots = scene.GetRootGameObjects();
                    if (demo)
                    {
                        var brain = roots.SelectMany(root => root.GetComponentsInChildren<TrafficBrainHost>()).Single();
                        var manager = brain.SimulationManager;
                        Assert.IsNotNull(manager, scenePath);
                        Assert.AreEqual(boulevard ? 3000 : 120, manager.VehicleCount, scenePath);
                        Assert.AreEqual(1f / 30f, manager.FixedStepSec, 1e-7f, scenePath);
                        Assert.AreEqual(boulevard, manager.Config.StrictBoundaryToBoundaryFlow, scenePath);
                        Assert.AreEqual(boulevard, manager.Config.RandomizeInitialFleet, scenePath);
                    }
                    foreach (GameObject root in roots)
                    {
                        Transform[] transforms = root.GetComponentsInChildren<Transform>(includeInactive: true);
                        foreach (Transform t in transforms)
                        {
                            Component[] components = t.gameObject.GetComponents<Component>();
                            for (int i = 0; i < components.Length; i++)
                            {
                                if (components[i] == null)
                                {
                                    missingScriptErrors.Add($"{scenePath} :: {GetHierarchyPath(t)} (component index {i})");
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                foreach (string path in generated)
                    if (File.Exists(path)) Assert.IsTrue(AssetDatabase.DeleteAsset(path), path);
            }

            Assert.IsEmpty(
                missingScriptErrors,
                $"Found {missingScriptErrors.Count} Missing Script component(s) in audited scenes:\n" +
                string.Join("\n", missingScriptErrors.Take(50)));
        }

        internal static void HanoiBuildingPrefabs_HaveZeroMissingScripts()
        {
            const string prefabsAssetDir = "Assets/Project/Hanoi/Library/Prefabs";
            string prefabsDiskDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", prefabsAssetDir));
            Assert.IsTrue(Directory.Exists(prefabsDiskDir), $"Required Hanoi prefabs directory not found: {prefabsAssetDir}");

            string[] prefabFiles = Directory.GetFiles(prefabsDiskDir, "*.prefab", SearchOption.AllDirectories);
            Assert.GreaterOrEqual(prefabFiles.Length, 30, $"Expected all 30 Hanoi building prefabs under {prefabsAssetDir}.");

            var missing = new List<string>();
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

            foreach (string fullFile in prefabFiles)
            {
                string relAssetPath = fullFile.Substring(projectRoot.Length + 1).Replace('\\', '/');
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(relAssetPath);
                if (prefab == null)
                {
                    missing.Add($"{relAssetPath} :: failed to load prefab");
                    continue;
                }

                Transform[] transforms = prefab.GetComponentsInChildren<Transform>(includeInactive: true);
                foreach (Transform t in transforms)
                {
                    Component[] comps = t.gameObject.GetComponents<Component>();
                    for (int i = 0; i < comps.Length; i++)
                    {
                        if (comps[i] == null)
                        {
                            missing.Add($"{relAssetPath} :: {GetHierarchyPath(t)} (component index {i})");
                        }
                    }
                }
            }

            Assert.IsEmpty(
                missing,
                $"Found {missing.Count} Missing Script component(s) in Hanoi building prefabs:\n" +
                string.Join("\n", missing.Take(50)));
        }

        private static string GetHierarchyPath(Transform t)
        {
            var parts = new Stack<string>();
            Transform cur = t;
            while (cur != null)
            {
                parts.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts);
        }
    }
}
