using System.Linq;
using Project.Bootstrap;
using UnityEditor;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    // Apply to the running scene only. Neither the saved fleet nor the next Play session changes.
    internal static class NguyenTraiFleet
    {
        internal const string ScenePath = "Assets/Project/Scenes/NguyenTrai.unity";
        private const string Menu = "TrafficFramework/Nguyen Trai/Fleet/";

        [MenuItem(Menu + "200", false, 1)] private static void Fleet200() => Apply(200);
        [MenuItem(Menu + "500", false, 2)] private static void Fleet500() => Apply(500);
        [MenuItem(Menu + "1000", false, 3)] private static void Fleet1000() => Apply(1000);
        [MenuItem(Menu + "2000", false, 4)] private static void Fleet2000() => Apply(2000);

        [MenuItem(Menu + "200", true)]
        [MenuItem(Menu + "500", true)]
        [MenuItem(Menu + "1000", true)]
        [MenuItem(Menu + "2000", true)]
        private static bool CanApply() =>
            EditorApplication.isPlaying && SceneManager.GetActiveScene().path == ScenePath;

        private static void Apply(int count)
        {
            if (!CanApply()) return;
            var manager = SceneManager.GetActiveScene().GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<TrafficSimulationManager>()).Single();
            manager.SetTargetVehicleCount(count);
            if (manager.IsInitialized) manager.RespawnVehicles();
        }
    }
}
