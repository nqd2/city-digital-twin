#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Project.Bootstrap;
using Unity.Profiling;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    /// <summary>
    /// PlayMode frame timing profile separating Simulation CPU time from Main Thread frame time,
    /// Render Thread time, and Unity ProfilerRecorder managed GC allocations per frame.
    /// </summary>
    [TestFixture]
    [Category("Benchmark")]
    public class TrafficFrameTimingPlayModeTests
    {
        private const string ScenePath = "Assets/Project/Scenes/NguyenTrai.unity";
        private const int WarmupFrames = 15;
        private const int MeasuredFrames = 45;

        private Scene _loadedScene;

        [Serializable]
        private class PlayModeFrameProfile
        {
            public string Scene;
            public int ActiveVehicles;
            public int MeasuredFrames;
            public double SimCpuMedianMs;
            public double SimCpuP95Ms;
            public double MainThreadMedianMs;
            public double MainThreadP95Ms;
            public double RenderThreadMedianMs;
            public double RenderThreadP95Ms;
            public double GcAllocBytesMedianPerFrame;
            public double GcAllocBytesP95PerFrame;
            public bool IsBatchMode;
            public string TimestampUtc;
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (_loadedScene.IsValid() && _loadedScene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_loadedScene);
        }

        [UnityTest]
        public IEnumerator PlayMode_NguyenTrai500_SeparatesSimCpuMainThreadRenderAndGcMetrics()
        {
            TrafficSimulationManager manager = null;

            void OnLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path != ScenePath) return;
                _loadedScene = scene;
                manager = scene.GetRootGameObjects()
                    .SelectMany(o => o.GetComponentsInChildren<TrafficSimulationManager>())
                    .FirstOrDefault();
            }

            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                    ScenePath,
                    new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
            }
            finally
            {
                SceneManager.sceneLoaded -= OnLoaded;
            }

            Assert.IsNotNull(manager, "TrafficSimulationManager must exist in NguyenTrai.unity.");

            float deadline = Time.realtimeSinceStartup + 30f;
            while (!manager.IsInitialized && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(manager.IsInitialized, "TrafficSimulationManager must initialize from streamed chunks.");

            Assert.AreEqual(500, manager.VehicleCount, "The saved benchmark fleet must default to 500.");

            using var mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 64);
            using var renderThread = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Render Thread", 64);
            using var gcAllocBytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 64);

            for (int w = 0; w < WarmupFrames; w++)
                yield return null;

            var simCpuMs = new double[MeasuredFrames];
            var mainMs = new double[MeasuredFrames];
            var renderMs = new double[MeasuredFrames];
            var gcBytes = new double[MeasuredFrames];

            for (int f = 0; f < MeasuredFrames; f++)
            {
                yield return null;
                simCpuMs[f] = manager.Metrics.LastStepDurationMs;
                mainMs[f] = mainThread.Valid ? mainThread.LastValue * 1e-6 : Time.unscaledDeltaTime * 1000.0;
                renderMs[f] = renderThread.Valid ? renderThread.LastValue * 1e-6 : 0.0;
                gcBytes[f] = gcAllocBytes.Valid ? gcAllocBytes.LastValue : 0.0;
            }

            Array.Sort(simCpuMs);
            Array.Sort(mainMs);
            Array.Sort(renderMs);
            Array.Sort(gcBytes);

            var profile = new PlayModeFrameProfile
            {
                Scene = ScenePath,
                ActiveVehicles = manager.Metrics.ActiveVehicles,
                MeasuredFrames = MeasuredFrames,
                SimCpuMedianMs = Math.Round(Percentile(simCpuMs, 0.50), 3),
                SimCpuP95Ms = Math.Round(Percentile(simCpuMs, 0.95), 3),
                MainThreadMedianMs = Math.Round(Percentile(mainMs, 0.50), 3),
                MainThreadP95Ms = Math.Round(Percentile(mainMs, 0.95), 3),
                RenderThreadMedianMs = Math.Round(Percentile(renderMs, 0.50), 3),
                RenderThreadP95Ms = Math.Round(Percentile(renderMs, 0.95), 3),
                GcAllocBytesMedianPerFrame = Math.Round(Percentile(gcBytes, 0.50), 1),
                GcAllocBytesP95PerFrame = Math.Round(Percentile(gcBytes, 0.95), 1),
                IsBatchMode = Application.isBatchMode,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };

            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "TestResults");
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "benchmark_playmode_frame.json"), JsonUtility.ToJson(profile, true));

            Debug.Log(
                $"[PlayModeBenchmark] {ScenePath} | Vehicles={profile.ActiveVehicles} | " +
                $"SimCPU Med/P95={profile.SimCpuMedianMs:F3}/{profile.SimCpuP95Ms:F3}ms | " +
                $"MainThread Med/P95={profile.MainThreadMedianMs:F3}/{profile.MainThreadP95Ms:F3}ms | " +
                $"RenderThread Med/P95={profile.RenderThreadMedianMs:F3}/{profile.RenderThreadP95Ms:F3}ms | " +
                $"ProfGC Med/P95={profile.GcAllocBytesMedianPerFrame:F0}/{profile.GcAllocBytesP95PerFrame:F0}B/f");

            Assert.Greater(profile.ActiveVehicles, 100, "NguyenTrai must simulate active vehicles.");
            Assert.Less(profile.SimCpuMedianMs, 16.0, "Simulation CPU median time must stay within 16ms budget.");
        }

        private static double Percentile(double[] sorted, double p)
        {
            if (sorted == null || sorted.Length == 0) return 0.0;
            int idx = Mathf.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
            return sorted[idx];
        }
    }
}
#endif
