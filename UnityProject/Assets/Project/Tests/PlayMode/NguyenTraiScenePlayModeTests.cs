#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using NUnit.Framework;
using Project.Bootstrap;
using Project.TrafficAI.BrainAdapter;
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

        [UnityTest] public IEnumerator Fleet200() => CheckScene(200);
        [UnityTest] public IEnumerator Fleet500() => CheckScene(500);
        [UnityTest] public IEnumerator Fleet1000() => CheckScene(1000);
        [UnityTest] public IEnumerator Fleet2000() => CheckScene(2000);

        private IEnumerator CheckScene(int count)
        {
            string path = $"Assets/Project/Scenes/NguyenTrai_{count}.unity";
            TrafficSimulationManager sim = null;
            int initial = -1, stopped = -1;
            float speed = -1;

            // sceneLoaded runs before Start; observe the real fleet before Update moves it.
            void OnLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path != path) return;
                _loaded = scene;
                sim = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<TrafficSimulationManager>()).Single();
                sim.OnSimulationInitialized += engine =>
                {
                    initial = engine.Metrics.ActiveVehicles;
                    stopped = engine.Metrics.StoppedVehicles;
                    speed = engine.Metrics.AverageSpeedKmh;
                };
            }

            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
            }
            finally { SceneManager.sceneLoaded -= OnLoaded; }

            Assert.IsNotNull(sim);
            Assert.IsTrue(sim.IsInitialized && sim.AutoStart && !sim.IsPaused && sim.RenderVehicles);
            Assert.AreEqual(count, sim.VehicleCount);
            Assert.AreEqual(count, initial);
            Assert.AreEqual(count, stopped);
            Assert.AreEqual(0f, speed);
            Assert.AreEqual(1f / 60f, sim.FixedStepSec, 1e-7f);
            Assert.IsTrue(sim.Config.RandomizeInitialFleet && sim.Config.StrictBoundaryToBoundaryFlow);
            Assert.AreEqual(20261119u, sim.Config.RandomSeed);
            Assert.AreEqual("Assets/Project/Scenes/NguyenTrai200mRoadNetwork.asset", AssetDatabase.GetAssetPath(sim.NetworkAsset));
            Assert.AreEqual(200f, sim.NetworkAsset.Data.Metadata.RadiusMeters);
            Assert.AreEqual(214, sim.Engine.Graph.Lanes.Length);
            Assert.AreEqual(11, sim.Engine.Graph.BoundaryEntryLanes.Length);
            Assert.AreEqual(12, sim.Engine.Graph.BoundaryExitLanes.Length);
            var brain = _loaded.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<TrafficBrainHost>()).Single();
            Assert.IsTrue(brain.IsBound && brain.TintVehiclesByBrain && sim.ColorVehiclesByBrain);
            Assert.AreSame(sim, brain.SimulationManager);
            Assert.AreSame(brain.Provider, sim.AttachedDecisionProvider);
            var hud = sim.GetComponent<TrafficSimulationHud>();
            Assert.AreSame(sim, hud.Manager);
            Assert.IsTrue(hud.Viewer.GetComponent<Camera>().isActiveAndEnabled);

            yield return new WaitForSecondsRealtime(0.5f);
            Assert.Greater(sim.Metrics.AverageSpeedKmh, 0f);
            Assert.Greater(brain.Telemetry.TotalSteps, 0);
            Assert.AreEqual(0, brain.Telemetry.TotalErrors);
            Assert.AreEqual(0, brain.Telemetry.TotalFallbacks);
            Debug.Log($"[DensityPlay] {path}: {initial} at rest, speed now {sim.Metrics.AverageSpeedKmh:F2} km/h, {brain.Telemetry.TotalSteps} decisions, errors=0");
        }
    }
}
#endif
