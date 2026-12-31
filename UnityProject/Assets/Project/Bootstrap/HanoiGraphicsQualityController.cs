using System;
using Project.Foundation.Rendering;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Rendering;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Bootstrap
{
    public enum HanoiGraphicsPreset
    {
        Balanced = 0,
        Ultra = 1
    }

    /// <summary>
    /// Runtime graphics preset and extreme culling orchestrator:
    /// - Balanced (default) vs Ultra via F6 or <c>-ultra</c> CLI flag (half-res vs full-res SSAO,
    ///   per-layer spherical cull distances, soft shadow distance, volumetric sun shafts, damp asphalt).
    /// - F7 Freeze Culling Frustum + Hi-Z Pyramid debug toggle to inspect culled regions visually.
    /// - Drives O(32) chunk frustum/shadow gating, 64m building-cluster GPU Hi-Z culling, GPU indirect
    ///   street props rendering, and pedestrian FOV animation culling every frame.
    /// Explicitly keeps Motion Blur disabled in both presets.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(150)]
    public sealed class HanoiGraphicsQualityController : MonoBehaviour
    {
        private static readonly int VolumetricStepsId = Shader.PropertyToID("_HanoiVolumetricSteps");
        private static readonly int VolumetricIntensityId = Shader.PropertyToID("_HanoiVolumetricIntensity");
        private static readonly int WetnessId = Shader.PropertyToID("_Wetness");

        public HanoiGraphicsPreset ActivePreset { get; private set; } = HanoiGraphicsPreset.Balanced;

        private WorldStreamingManager _streaming;
        private Camera _camera;
        private Light _mainSunLight;
        private HiZPipelineHook _hizHook;
        private GameObject _volumetricQuad;
        private Mesh _ownedQuadMesh;
        private Material _ownedVolumetricMat;
        private float _savedAsphaltWetness = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AttachToActiveStreamingScene()
        {
            if (Application.isBatchMode) return;
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid()) return;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                var mgr = root.GetComponentInChildren<WorldStreamingManager>(true);
                if (mgr == null) continue;
                if (mgr.GetComponent<HanoiGraphicsQualityController>() != null) return;

                var ctrl = mgr.gameObject.AddComponent<HanoiGraphicsQualityController>();
                ctrl.Initialize(mgr);
                return;
            }
        }

        private void Initialize(WorldStreamingManager mgr)
        {
            _streaming = mgr;
            _camera = mgr.PrimaryCamera != null ? mgr.PrimaryCamera : Camera.main;
            _mainSunLight = FindDirectionalSunLight();
            _hizHook = new HiZPipelineHook(_camera);

            bool startUltra = Array.IndexOf(Environment.GetCommandLineArgs(), "-ultra") >= 0;
            SetupVolumetricSunQuad();
            ApplyPreset(startUltra ? HanoiGraphicsPreset.Ultra : HanoiGraphicsPreset.Balanced);
            RefreshCameraCulling();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F6))
            {
                ApplyPreset(ActivePreset == HanoiGraphicsPreset.Balanced
                    ? HanoiGraphicsPreset.Ultra
                    : HanoiGraphicsPreset.Balanced);
                Debug.Log($"[HanoiGraphics] Switched preset -> {ActivePreset}");
            }

            if (Input.GetKeyDown(KeyCode.F7))
            {
                bool frozen = CameraCullingContext.Current.ToggleFrozen();
                Debug.Log($"[HanoiCulling] F7 Freeze Culling Frustum -> {(frozen ? "FROZEN" : "LIVE")}");
            }
        }

        private void LateUpdate()
        {
            if (_camera == null)
            {
                _camera = _streaming != null && _streaming.PrimaryCamera != null
                    ? _streaming.PrimaryCamera
                    : Camera.main;
                if (_camera == null) return;
            }

            RefreshCameraCulling();

            var ctx = CameraCullingContext.Current;
            bool isUltra = ActivePreset == HanoiGraphicsPreset.Ultra;

            // 1. O(32) Chunk 6-plane Frustum + Sun-Extruded Shadow-Caster Frustum Gate
            if (_streaming != null && _streaming.Controller != null)
            {
                _streaming.Controller.ApplyCameraCulling(ctx);
            }

            // 2. 64m x 64m Sub-Chunk Building-Cluster GPU Hi-Z Occlusion Culling
            SubChunkBuildingHiZCuller.Current.UpdateVisibility(ctx);

            // 3. Rigged Pedestrian FOV + Spherical Distance Animation Culling
            Ps2PedestrianActor.UpdateAllCulling(ctx, isUltra ? 150f : 105f);

            // 4. GPU Compute Frustum + Conservative Hi-Z + DrawMeshInstancedIndirect Street Props & Trees
            GpuIndirectPropRegistry.Current.RenderAll(ctx, isUltra);
        }

        private void RefreshCameraCulling()
        {
            if (_camera == null) return;
            if (_mainSunLight == null) _mainSunLight = FindDirectionalSunLight();
            Vector3 sunFwd = _mainSunLight != null
                ? _mainSunLight.transform.forward
                : new Vector3(0.45f, -0.78f, 0.43f).normalized;

            CameraCullingContext.Current.UpdateFromCamera(_camera, sunFwd, QualitySettings.shadowDistance);
        }

        public void ApplyPreset(HanoiGraphicsPreset preset)
        {
            ActivePreset = preset;
            bool isUltra = preset == HanoiGraphicsPreset.Ultra;

            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowDistance = isUltra ? 240f : 150f;

            // Per-layer spherical cull distances (small clutter / pedestrians / props / LOD0 buildings)
            if (_camera != null)
            {
                float minBuildingCullDist = 0f;
                if (_streaming != null)
                {
                    var policy = _streaming.Controller != null ? _streaming.Controller.Policy : _streaming.Policy;
                    float chunkSize = _streaming.Controller != null
                        ? _streaming.Controller.Grid.ChunkSizeMeters
                        : _streaming.ChunkSizeMeters;
                    minBuildingCullDist = policy.Lod0RadiusMeters + policy.HysteresisMarginMeters + chunkSize * 1.5f;
                }
                _camera.layerCullDistances = RenderCullingLayers.BuildLayerCullDistances(
                    isUltra,
                    _camera.farClipPlane,
                    minBuildingCullDist);
                _camera.layerCullSpherical = true;
            }

            // Half-res SSAO on Balanced (1440p throughput), Full-res on Ultra (F6)
            HiZPipelineHook.SetSsaoDownsample(!isUltra);

            Shader.SetGlobalFloat(VolumetricStepsId, isUltra ? 24f : 12f);
            Shader.SetGlobalFloat(VolumetricIntensityId, isUltra ? 0.30f : 0.21f);

            if (_streaming != null && _streaming.MaterialCatalog != null && _streaming.MaterialCatalog.AsphaltMaterial != null)
            {
                Material asphalt = _streaming.MaterialCatalog.AsphaltMaterial;
                if (asphalt.HasProperty(WetnessId))
                {
                    if (_savedAsphaltWetness < 0f)
                    {
                        _savedAsphaltWetness = asphalt.GetFloat(WetnessId);
                    }
                    asphalt.SetFloat(WetnessId, isUltra ? 0.54f : 0.46f);
                }
            }
        }

        private static Light FindDirectionalSunLight()
        {
            if (RenderSettings.sun != null) return RenderSettings.sun;
            var lights = FindObjectsOfType<Light>();
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null && lights[i].type == LightType.Directional && lights[i].isActiveAndEnabled)
                    return lights[i];
            }
            return null;
        }

        private void SetupVolumetricSunQuad()
        {
            if (_camera == null) return;

            Material template = Resources.Load<Material>("HanoiVolumetricSun");
            if (template == null) return;

            _ownedVolumetricMat = new Material(template) { name = "HanoiVolumetricSun_Runtime" };
            _ownedQuadMesh = new Mesh { name = "HanoiVolumetricSun_Quad" };
            _ownedQuadMesh.vertices = new[]
            {
                new Vector3(-2f, -2f, 0f),
                new Vector3( 2f, -2f, 0f),
                new Vector3( 2f,  2f, 0f),
                new Vector3(-2f,  2f, 0f)
            };
            _ownedQuadMesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            _ownedQuadMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            _ownedQuadMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);

            _volumetricQuad = new GameObject("HanoiVolumetricSunOverlay");
            _volumetricQuad.transform.SetParent(_camera.transform, false);
            _volumetricQuad.transform.localPosition = new Vector3(0f, 0f, Mathf.Max(0.35f, _camera.nearClipPlane + 0.15f));
            _volumetricQuad.transform.localRotation = Quaternion.identity;

            var mf = _volumetricQuad.AddComponent<MeshFilter>();
            mf.sharedMesh = _ownedQuadMesh;

            var mr = _volumetricQuad.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _ownedVolumetricMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        private void OnDestroy()
        {
            _hizHook?.Dispose();
            _hizHook = null;
            CameraCullingContext.Current.SetFrozen(false);
            GpuIndirectPropRegistry.Current.ClearAll();
            SubChunkBuildingHiZCuller.Current.ClearAll();

            if (_savedAsphaltWetness >= 0f && _streaming != null && _streaming.MaterialCatalog != null && _streaming.MaterialCatalog.AsphaltMaterial != null)
            {
                _streaming.MaterialCatalog.AsphaltMaterial.SetFloat(WetnessId, _savedAsphaltWetness);
            }

            if (_volumetricQuad != null) Destroy(_volumetricQuad);
            if (_ownedVolumetricMat != null) Destroy(_ownedVolumetricMat);
            if (_ownedQuadMesh != null) Destroy(_ownedQuadMesh);
        }
    }
}
