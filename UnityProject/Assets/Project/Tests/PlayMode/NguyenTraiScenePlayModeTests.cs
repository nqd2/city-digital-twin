#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Visualization.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    public class NguyenTraiScenePlayModeTests
    {
        private Scene _loaded;

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (_loaded.IsValid() && _loaded.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_loaded);
        }

        [UnityTest] public IEnumerator Fleet200() => CheckScene(200, 500);
        [UnityTest] public IEnumerator Fleet500() => CheckScene(500, 1000);
        [UnityTest] public IEnumerator Fleet1000() => CheckScene(1000, 2000);
        [UnityTest] public IEnumerator Fleet2000() => CheckScene(2000, 200);

        private IEnumerator CheckScene(int count, int next)
        {
            const string path = "Assets/Project/Scenes/NguyenTrai.unity";
            TrafficSimulationManager sim = null;
            WorldStreamingManager streaming = null;
            ThirdPersonModeSwitcher switcher = null;

            void OnLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path != path) return;
                _loaded = scene;
                sim = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<TrafficSimulationManager>()).Single();
                streaming = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<WorldStreamingManager>()).Single();
                switcher = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<ThirdPersonModeSwitcher>()).Single();
                streaming.OfflineTargetVehicles = count;
                sim.SetTargetVehicleCount(count);
            }

            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
            }
            finally { SceneManager.sceneLoaded -= OnLoaded; }

            Assert.IsNotNull(sim);
            Assert.IsNotNull(streaming);
            Assert.IsNotNull(switcher);
            Assert.IsTrue(streaming.IsRunning, "WorldStreamingManager must open StreamingAssets/HanoiMap.");
            Assert.IsTrue(streaming.GenerateColliders, "WorldStreamingManager must generate colliders for third-person walking.");
            Assert.IsNotNull(streaming.MaterialCatalog);
            Assert.GreaterOrEqual(streaming.MaterialCatalog.BuildingLibrary.Count, 30, "NguyenTrai must load the canonical Hanoi building library.");
            Assert.IsTrue(switcher.IsThirdPersonActive, "NguyenTrai must start in third-person HUST mode.");
            Assert.IsNotNull(switcher.ActiveWalker);

            float deadline = Time.realtimeSinceStartup + 30f;
            while ((!sim.IsInitialized || streaming.IsWaitingForSimulationData) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.IsTrue(sim.IsInitialized, "TrafficSimulationManager must bootstrap from streamed offline chunks.");
            Assert.IsFalse(streaming.IsWaitingForSimulationData, "Initial simulation chunks must finish loading.");
            Assert.AreEqual(count, sim.VehicleCount);
            Assert.Greater(sim.ActiveVehicleCount, 0);
            Assert.AreEqual(1f / 60f, sim.FixedStepSec, 1e-7f);
            Assert.Greater(sim.Engine.Graph.Lanes.Length, 100);
            var hud = sim.GetComponent<TrafficSimulationHud>();
            Assert.AreSame(sim, hud.Manager);
            Assert.IsTrue(hud.Viewer.GetComponent<Camera>().isActiveAndEnabled);

            yield return new WaitForSecondsRealtime(0.5f);
            Assert.Greater(sim.Metrics.AverageSpeedKmh, 0f);
            Debug.Log($"[DensityPlay] {path}: target={count}, active={sim.ActiveVehicleCount}, speed={sim.Metrics.AverageSpeedKmh:F2} km/h, lanes={sim.Engine.Graph.Lanes.Length}");

            var previous = SceneManager.GetActiveScene();
            try
            {
                Assert.IsTrue(SceneManager.SetActiveScene(_loaded));
                Assert.IsTrue(EditorApplication.ExecuteMenuItem($"TrafficFramework/Nguyen Trai/Fleet/{next}"));
                Assert.AreEqual(next, sim.VehicleCount);
                Assert.Greater(sim.Metrics.ActiveVehicles, 0);
            }
            finally { SceneManager.SetActiveScene(previous); }
        }
    }
}
#endif
