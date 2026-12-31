using System.IO;
using Project.Configuration.Hanoi;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Resources;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using UnityEditor;
using UnityEngine;

namespace Project.Diagnostics.Editor.Video
{
    internal enum DemoCameraPathMode
    {
        Flythrough,
        SlowOrbit200m,
        StreetLevelNguyenTrai,
        RushHourNguyenTrai
    }

    /// <summary>
    /// Camera path rigs, material loading, horizon backdrop, and lighting setup
    /// for <see cref="WorldStreamingDemoRecorder"/> captures.
    /// </summary>
    internal static class DemoRecorderStaging
    {
        internal static ChunkMaterialProviders CreateProviders(HanoiMaterialCatalog catalog) => new ChunkMaterialProviders
        {
            Roads = catalog,
            Buildings = catalog,
            BuildingVariants = catalog,
            BuildingVariantMeshes = catalog,
            BuildingPrefabs = catalog,
            Environment = catalog,
            StreetDressing = catalog,
            IsPersistentAsset = EditorUtility.IsPersistent
        };

        internal static void Settle(WorldStreamingController controller, StreamingAnchorState anchor, ChunkResidencyPolicy policy)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                controller.Tick(anchor);
                bool ready = controller.AreSimulationChunksReady(anchor, in policy);
                bool building = controller.Telemetry.InFlightWorkerCount > 0;
                if (ready && !building && controller.Telemetry.PendingUploadCount == 0) return;
                if (elapsed.Elapsed.TotalSeconds > 60)
                    throw new System.TimeoutException("Initial streaming window did not settle within 60s.");
                if (building || !ready) System.Threading.Thread.Sleep(2);
            }
        }

        // Surveyed local coordinates for NguyenTrai400m: preserved 100% identical to v4 for direct comparison.
        public static void EvaluateRig(DemoCameraPathMode mode, float t, out Vector3 anchorPos, out Vector3 camPos, out Vector3 lookTarget)
        {
            if (mode == DemoCameraPathMode.RushHourNguyenTrai)
            {
                // Elevated curb-edge glide (y = 3.8 m) clear of sidewalk tree trunks/canopies along
                // NE-bound Duong Nguyen Trai from SW (-215, -190) to (-25, -54) (~234 m over 30 s => ~7.8 m/s),
                // framing all 5 near lanes plus opposite carriageway packed bumper-to-bumper.
                Vector3 start = new Vector3(-215.0f, 0f, -190.0f);
                Vector3 end = new Vector3(-25.0f, 0f, -54.0f);
                Vector3 center = Vector3.Lerp(start, end, t);
                Vector3 fwd = (end - start).normalized;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                float distFromStart = Vector3.Distance(start, center);
                float taperStartDist = Vector3.Distance(start, new Vector3(-193.33f, 0f, -174.48f));
                float uTaper = Mathf.Clamp01((distFromStart - taperStartDist) / 20.16f);
                float sTaper = uTaper * uTaper * (3f - 2f * uTaper);
                float halfW = Mathf.Lerp(5.25f, 8.75f, sTaper);

                anchorPos = center + fwd * 22f;
                camPos = center + right * (halfW - 1.8f) + Vector3.up * 3.8f;
                lookTarget = center + fwd * 55f + right * (halfW - 5.4f) + Vector3.up * 1.4f;
                return;
            }
            if (mode == DemoCameraPathMode.StreetLevelNguyenTrai)
            {
                // Pedestrian/scooter eye-level glide (y = 1.85 m) along the right-hand sidewalk of
                // NE-bound Duong Nguyen Trai from SW (-232, -202.3) through the 10.5m->17.5m taper
                // ramp and Ngo 235 up to (+92, +30.2) (~400 m over 30 s => ~13.3 m/s).
                Vector3 start = new Vector3(-232.0f, 0f, -202.3f);
                Vector3 end = new Vector3(92.0f, 0f, 30.2f);
                Vector3 center = Vector3.Lerp(start, end, t);
                Vector3 fwd = (end - start).normalized;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                // Match the 10.5 m -> 17.5 m SmoothStep width transition at (-193.3, -174.5) over 20.16 m
                float distFromStart = Vector3.Distance(start, center);
                float taperStartDist = Vector3.Distance(start, new Vector3(-193.33f, 0f, -174.48f));
                float uTaper = Mathf.Clamp01((distFromStart - taperStartDist) / 20.16f);
                float sTaper = uTaper * uTaper * (3f - 2f * uTaper);
                float halfW = Mathf.Lerp(5.25f, 8.75f, sTaper);

                // Walk cleanly down the center-right of the right-hand sidewalk (~1.12 m outside asphalt edge),
                // clear of curb-side tree trunks/utility poles (+0.51 m) and shopfront awnings/steps (+1.77 m),
                // framing traffic, V2 Vietnamese shophouses, trees, powerlines, and distant LOD1->LOD0 switches.
                anchorPos = center + fwd * 22f;
                camPos = center + right * (halfW + 1.12f) + Vector3.up * 1.85f;
                lookTarget = center + fwd * 58f + right * (halfW - 4.2f) + Vector3.up * 3.2f;
                return;
            }
            if (mode == DemoCameraPathMode.SlowOrbit200m)
            {
                // Straight, unhurried glide directly down Duong Nguyen Trai (SW -> NE) over 30 s (~15.5 m/s).
                // Trails behind and above the boulevard looking straight ahead so both rows of tube houses,
                // continuous sidewalks, traffic, and LOD1->LOD0 streaming switches stay clearly in frame.
                Vector3 start = new Vector3(-265f, 0f, -210f);
                Vector3 end = new Vector3(115f, 0f, 72f);
                anchorPos = Vector3.Lerp(start, end, t);
                Vector3 fwd = (end - start).normalized;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                camPos = anchorPos - fwd * 82f + right * 8f + Vector3.up * 58f;
                lookTarget = anchorPos + fwd * 48f + Vector3.up * 5f;
                return;
            }
            EvaluateCameraRig(t, out anchorPos, out camPos, out lookTarget);
        }

        public static void LoadMaterials(HanoiMaterialCatalog catalog)
        {
            Material Load(string name)
            {
                string path = $"{HanoiAssetPaths.MaterialsDir}/M_{name}.mat";
                return AssetDatabase.LoadAssetAtPath<Material>(path) ?? throw new FileNotFoundException(path);
            }
            catalog.KitMaterial = Load("HanoiKit");
            catalog.GlassMaterial = Load("HanoiGlass");
            catalog.AsphaltMaterial = Load("Asphalt");
            catalog.SidewalkMaterial = Load("Sidewalk");
            catalog.KerbMaterial = Load("Kerb");
            catalog.GroundPlaneMaterial = Load("GroundPlane");
            catalog.ParkMaterial = Load("Park");
            catalog.GrassMaterial = Load("Grass");
            catalog.PlazaMaterial = Load("Plaza");
            catalog.ParkingMaterial = Load("Parking");
            HanoiAssetImporter.PopulateCatalog(catalog);
        }

        public static void CreateHorizonBackdrop(Transform root, Material ground, GeometryResourceOwner owner)
        {
            var plane = EnvironmentSceneBuilder.BuildGridPlaneBlueprint(
                "Backdrop", -1300f, 1300f, -1300f, 1300f, -0.58f, grid: 1, worldSpaceUvs: true);
            UnityMeshFactory.CreateMeshObject("StreamingHorizonBackdrop", root, plane, ground,
                castShadows: false, owner: owner);
        }

        public static void SetupLighting(Transform root)
        {
            var sunGo = new GameObject("DemoSunLight");
            sunGo.transform.SetParent(root, false);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.96f, 0.89f, 1f);
            sun.intensity = 1.3f;
            sun.shadows = LightShadows.Soft;
            sunGo.transform.rotation = Quaternion.Euler(46f, -38f, 0f);

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.58f, 0.67f, 0.78f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.46f, 0.49f, 0.51f, 1f);
            RenderSettings.ambientGroundColor = new Color(0.28f, 0.27f, 0.25f, 1f);
        }

        private static void EvaluateCameraRig(float t, out Vector3 anchorPos, out Vector3 camPos, out Vector3 lookTarget)
        {
            float u = Mathf.SmoothStep(0f, 1f, t);
            float lift = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.65f, 1f, t));
            anchorPos = Vector3.Lerp(new Vector3(-303f, 0f, -104f), new Vector3(-38f, 0f, 195f), u);
            anchorPos += new Vector3(-31f, 0f, 18f) * Mathf.Sin(u * Mathf.PI);
            camPos = anchorPos + Vector3.Lerp(new Vector3(26f, 76f, -56f), new Vector3(62f, 182f, -81f), lift);
            lookTarget = anchorPos + Vector3.up * 4f;
        }
    }
}
