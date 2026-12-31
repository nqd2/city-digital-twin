using System;
using Project.Foundation.Rendering;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Zero-GC single-mesh GPU instanced renderer for all vehicle types (Motorbike, Car, Truck, Bus)
    /// and grouped traffic signal poles/beacons.
    /// Group by mesh and paint separately so changing the brain-role color cannot change vehicle type.
    /// </summary>
    public sealed class TrafficVisualRenderer : IDisposable
    {
        // 0..2: Motorbike riding (Underbone, Compact, HighWheel)
        // 3..5: Motorbike stopped foot-down (Underbone, Compact, HighWheel)
        // 6: Sedan, 7: Urban SUV, 8: Truck, 9: Bus
        private const int MeshTypeCount = 10;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int LegacyColorId = Shader.PropertyToID("_Color");
        private static readonly Color DefaultRiderJacket = new Color(0.16f, 0.42f, 0.46f, 1f);
        private static readonly Color DefaultRiderHelmet = new Color(0.12f, 0.14f, 0.18f, 1f);
        private static readonly Color TransitBusBodyColor = new Color(1.0f, 0.737f, 0.043f, 1f);

        /// <summary>
        /// Render active brain roles when available. Offscreen and other callers can still supply
        /// pre-colored instances without registering a role provider.
        /// </summary>
        public bool UseInstanceColors { get; set; }
        public IVehicleBrainRoleProvider BrainRoleProvider { get; set; }

        private Mesh _unitBoxMesh;
        private readonly Mesh[] _vehicleMeshes = new Mesh[MeshTypeCount];
        private Material _vehicleMaterial;

        private readonly VehicleGpuIndirectPipeline _gpuPipeline;
        private readonly VehicleMeshBatcher _meshBatcher;
        private readonly TrafficSignalBeaconRenderer _signalRenderer;
        private bool _isDisposed;

        public TrafficVisualRenderer()
        {
            _unitBoxMesh = CreateUnitBoxMesh();
            _vehicleMaterial = CreateVehicleMaterial(Color.white, "TrafficMat_VehicleInstanced");
            _gpuPipeline = new VehicleGpuIndirectPipeline(MeshTypeCount);
            _meshBatcher = new VehicleMeshBatcher(MeshTypeCount);
            _signalRenderer = new TrafficSignalBeaconRenderer();
        }

        /// <summary>
        /// Assigns optional normalized 3D meshes (bounds [-0.5..0.5, 0..1, -0.5..0.5], +Z forward)
        /// for GPU-instanced rendering. Caller retains mesh ownership; null slots fall back to unit box.
        /// </summary>
        public void SetVehicleMeshes(Mesh motorbike, Mesh sedan, Mesh truck, Mesh bus)
        {
            _vehicleMeshes[0] = motorbike;
            _vehicleMeshes[1] = motorbike;
            _vehicleMeshes[2] = motorbike;
            _vehicleMeshes[3] = motorbike;
            _vehicleMeshes[4] = motorbike;
            _vehicleMeshes[5] = motorbike;
            _vehicleMeshes[6] = sedan;
            _vehicleMeshes[7] = sedan;
            _vehicleMeshes[8] = truck;
            _vehicleMeshes[9] = bus;
        }

        /// <summary>
        /// Assigns the full 6-model urban fleet (3 motorbikes in riding + stopped foot-down poses,
        /// Sedan, Urban SUV, Truck, Bus). Null variant slots fall back gracefully to the primary mesh.
        /// </summary>
        public void SetExtendedVehicleMeshes(
            Mesh underboneRiding,
            Mesh compactRiding,
            Mesh highWheelRiding,
            Mesh underboneStopped,
            Mesh compactStopped,
            Mesh highWheelStopped,
            Mesh sedan,
            Mesh suv,
            Mesh truck,
            Mesh bus)
        {
            _vehicleMeshes[0] = underboneRiding;
            _vehicleMeshes[1] = compactRiding != null ? compactRiding : underboneRiding;
            _vehicleMeshes[2] = highWheelRiding != null ? highWheelRiding : underboneRiding;
            _vehicleMeshes[3] = underboneStopped != null ? underboneStopped : _vehicleMeshes[0];
            _vehicleMeshes[4] = compactStopped != null ? compactStopped : _vehicleMeshes[1];
            _vehicleMeshes[5] = highWheelStopped != null ? highWheelStopped : _vehicleMeshes[2];
            _vehicleMeshes[6] = sedan;
            _vehicleMeshes[7] = suv != null ? suv : sedan;
            _vehicleMeshes[8] = truck;
            _vehicleMeshes[9] = bus;
        }

        public bool HasCustomVehicleMeshes =>
            _vehicleMeshes[0] != null || _vehicleMeshes[6] != null || _vehicleMeshes[8] != null || _vehicleMeshes[9] != null;

        /// <summary>
        /// Renders all active vehicles and grouped traffic signal poles/heads for the current frame.
        /// Pass targetCamera when rendering into an explicit offscreen RenderTexture.
        /// </summary>
        public void Render(TrafficSimulationEngine engine, bool showSignals = true, UnityEngine.Camera targetCamera = null)
        {
            if (_isDisposed || engine == null || !engine.IsInitialized || _unitBoxMesh == null)
                return;

            RenderVehicles(engine.State, targetCamera);

            if (showSignals && engine.Graph.SignaledJunctionCount > 0)
            {
                _signalRenderer.Render(engine.Graph, engine.State, _unitBoxMesh, targetCamera);
            }
        }

        private void RenderVehicles(TrafficSimulationState state, UnityEngine.Camera targetCamera)
        {
            int cap = state.Capacity;
            _meshBatcher.BeginFrame(cap, Time.unscaledTime);

            bool useInstanceColors = UseInstanceColors;
            IVehicleBrainRoleProvider roles = BrainRoleProvider;
            bool linearSpace = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Vector4 neutralRider = VehicleColorPalette.ToShaderColorVector(DefaultRiderJacket, linearSpace);
            Vector4 neutralHelmet = VehicleColorPalette.ToShaderColorVector(DefaultRiderHelmet, linearSpace);

            CameraCullingContext cullCtx = CameraCullingContext.Current;
            bool useGpuIndirect = targetCamera == null && _gpuPipeline.CanUse(cullCtx, _vehicleMaterial);
            bool useCpuFrustum = !useGpuIndirect && targetCamera == null && cullCtx.IsValid;
            bool padForHiZ = useGpuIndirect && cullCtx.HiZValid && !cullCtx.DisocclusionGuardActive;
            int totalActiveVehicles = 0;
            int cpuVisibleVehicles = 0;

            if (useGpuIndirect)
            {
                _gpuPipeline.EnsureCapacity(cap);
            }

            for (int i = 0; i < cap; i++)
            {
                if (state.InstanceVisible[i] == 0) continue;
                totalActiveVehicles++;

                VehicleType type = state.Types[i];
                uint tripId = state.Behavior[i].TripId;
                float speed = state.Kinematics[i].Speed;
                int meshIndex = ResolveMeshIndex(type, tripId, speed);

                Matrix4x4 mat = ConvertMatrix(state.InstanceMatrices[i]);
                Vector3 worldPos = new Vector3(mat.m03, mat.m13, mat.m23);

                if (useCpuFrustum)
                {
                    float cullRadius = type == VehicleType.Bus ? 7.0f : (type == VehicleType.Truck ? 5.0f : 3.2f);
                    if (!cullCtx.TestSphereInCameraFrustum(worldPos + Vector3.up * 1.1f, cullRadius))
                        continue;
                }

                if (type == VehicleType.Motorbike)
                {
                    _meshBatcher.ApplyMotorbikeLean(i, tripId, speed, ref mat);
                }

                if (_vehicleMeshes[meshIndex] != null)
                {
                    float yScale = ResolveCustomMeshHeightScale(type, meshIndex);
                    if (yScale != 1f)
                    {
                        mat.m01 *= yScale;
                        mat.m11 *= yScale;
                        mat.m21 *= yScale;
                    }
                }

                ResolveVehicleColors(
                    state,
                    i,
                    type,
                    tripId,
                    useInstanceColors,
                    roles,
                    linearSpace,
                    neutralRider,
                    neutralHelmet,
                    out Vector4 baseVec,
                    out Vector4 riderVec,
                    out Vector4 helmetVec);

                if (useGpuIndirect)
                {
                    _gpuPipeline.WriteInstance(
                        totalActiveVehicles - 1,
                        type,
                        meshIndex,
                        worldPos,
                        mat,
                        baseVec,
                        riderVec,
                        helmetVec,
                        padForHiZ);
                    continue;
                }

                cpuVisibleVehicles++;
                _meshBatcher.AddInstance(
                    meshIndex,
                    mat,
                    baseVec,
                    riderVec,
                    helmetVec,
                    _vehicleMeshes,
                    _unitBoxMesh,
                    _vehicleMaterial,
                    targetCamera);
            }

            if (useGpuIndirect)
            {
                _gpuPipeline.DispatchAndDraw(
                    totalActiveVehicles,
                    cullCtx,
                    _vehicleMeshes,
                    _unitBoxMesh,
                    _vehicleMaterial,
                    targetCamera);
                cullCtx.Telemetry.VehiclesTotal = totalActiveVehicles;
                cullCtx.Telemetry.VehiclesVisible = _gpuPipeline.LastVisibleVehicles;
                return;
            }

            _meshBatcher.FlushAll(_vehicleMeshes, _unitBoxMesh, _vehicleMaterial, targetCamera);

            if (targetCamera == null)
            {
                cullCtx.Telemetry.VehiclesTotal = totalActiveVehicles;
                cullCtx.Telemetry.VehiclesVisible = cpuVisibleVehicles;
            }
        }

        private static int ResolveMeshIndex(VehicleType type, uint tripId, float speed)
        {
            if (type == VehicleType.Motorbike)
            {
                int variant = (int)(tripId % 3u);
                bool stopped = speed <= VehicleMeshBatcher.MotorbikeStopSpeedThreshold;
                return (stopped ? 3 : 0) + variant;
            }

            if (type == VehicleType.Car)
            {
                return 6 + (int)(tripId & 1u);
            }

            if (type == VehicleType.Truck)
            {
                return 8;
            }

            return 9;
        }

        private static void ResolveVehicleColors(
            TrafficSimulationState state,
            int slot,
            VehicleType type,
            uint tripId,
            bool useInstanceColors,
            IVehicleBrainRoleProvider roles,
            bool linearSpace,
            in Vector4 neutralRider,
            in Vector4 neutralHelmet,
            out Vector4 baseVec,
            out Vector4 riderVec,
            out Vector4 helmetVec)
        {
            Color bodyColor;
            if (!useInstanceColors)
            {
                // City transit bus keeps fixed yellow-red livery; motorbikes, cars, and trucks randomize per tripId.
                bodyColor = type == VehicleType.Bus
                    ? TransitBusBodyColor
                    : VehicleColorPalette.ResolveBodyColor(type, tripId);
                if (type == VehicleType.Motorbike)
                {
                    riderVec = VehicleColorPalette.ToShaderColorVector(VehicleColorPalette.ResolveRiderJacketColor(tripId), linearSpace);
                    helmetVec = VehicleColorPalette.ToShaderColorVector(VehicleColorPalette.ResolveRiderHelmetColor(tripId), linearSpace);
                }
                else
                {
                    riderVec = neutralRider;
                    helmetVec = neutralHelmet;
                }
            }
            else
            {
                int roleBucket = (roles != null && roles.TryGetVehicleBrainId(slot, out string brainId))
                    ? BrainRoleColorPalette.ResolveBucket(brainId)
                    : BrainRoleColorPalette.ResolveInstanceColorBucket(state.InstanceColors[slot]);
                bodyColor = BrainRoleColorPalette.GetBucketColor(roleBucket);
                riderVec = neutralRider;
                helmetVec = neutralHelmet;
            }

            baseVec = VehicleColorPalette.ToShaderColorVector(bodyColor, linearSpace);
        }

        // Simulation VehicleSpec.Height stores chassis clearance (e.g. Motorbike 1.00m without rider).
        // Compensate local +Y scale cleanly on custom 3D meshes so seated riders, cargo boxes,
        // and city buses preserve authentic real-world proportions without altering simulation specs.
        private static float ResolveCustomMeshHeightScale(VehicleType type, int meshIndex = -1)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return 1.56f; // Motorbike + seated helmeted rider (~1.56m total height)
                case VehicleType.Car: return meshIndex == 7 ? 1.15f : 1.00f; // Urban SUV slightly taller than Sedan
                case VehicleType.Truck: return 1.12f; // Urban box truck (~2.52m total height)
                case VehicleType.Bus: return 1.12f; // Low-floor city transit bus + roof HVAC (~3.15m total height)
                default: return 1.00f;
            }
        }

        public static int ResolveVehicleBucket(VehicleType type, uint tripId)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return 0;
                case VehicleType.Car: return (tripId & 1u) == 0u ? 1 : 2; // Stable TripId parity (immune to slot compaction!)
                case VehicleType.Truck: return 3;
                case VehicleType.Bus: return 4;
                default: return 1;
            }
        }

        internal static Matrix4x4 ConvertMatrix(in float4x4 m)
        {
            return new Matrix4x4(
                new Vector4(m.c0.x, m.c0.y, m.c0.z, m.c0.w),
                new Vector4(m.c1.x, m.c1.y, m.c1.z, m.c1.w),
                new Vector4(m.c2.x, m.c2.y, m.c2.z, m.c2.w),
                new Vector4(m.c3.x, m.c3.y, m.c3.z, m.c3.w));
        }

        private static Mesh CreateUnitBoxMesh()
        {
            var mesh = new Mesh { name = "TrafficUnitBox" };

            Vector3[] v =
            {
                new Vector3(-0.5f, 0f,  0.5f), new Vector3( 0.5f, 0f,  0.5f), new Vector3( 0.5f, 1f,  0.5f), new Vector3(-0.5f, 1f,  0.5f),
                new Vector3( 0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 1f, -0.5f), new Vector3( 0.5f, 1f, -0.5f),
                new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f,  0.5f), new Vector3(-0.5f, 1f,  0.5f), new Vector3(-0.5f, 1f, -0.5f),
                new Vector3( 0.5f, 0f,  0.5f), new Vector3( 0.5f, 0f, -0.5f), new Vector3( 0.5f, 1f, -0.5f), new Vector3( 0.5f, 1f,  0.5f),
                new Vector3(-0.5f, 1f,  0.5f), new Vector3( 0.5f, 1f,  0.5f), new Vector3( 0.5f, 1f, -0.5f), new Vector3(-0.5f, 1f, -0.5f),
                new Vector3(-0.5f, 0f, -0.5f), new Vector3( 0.5f, 0f, -0.5f), new Vector3( 0.5f, 0f,  0.5f), new Vector3(-0.5f, 0f,  0.5f)
            };

            int[] tris =
            {
                0, 1, 2,    0, 2, 3,    // Front (+Z)
                4, 5, 6,    4, 6, 7,    // Back (-Z)
                8, 9, 10,   8, 10, 11,  // Left (-X)
                12, 13, 14, 12, 14, 15, // Right (+X)
                16, 17, 18, 16, 18, 19, // Top (+Y)
                20, 21, 22, 20, 22, 23  // Bottom (-Y)
            };

            mesh.vertices = v;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Material CreateVehicleMaterial(Color color, string matName)
        {
            Material template = Resources.Load<Material>("TrafficVehicleInstanced");
            if (template != null)
            {
                var instanced = new Material(template)
                {
                    name = matName,
                    enableInstancing = true
                };
                instanced.SetColor(BaseColorId, color);
                return instanced;
            }

            Shader shader = Shader.Find("Traffic/VehicleInstanced")
                ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            if (shader == null) return null;

            var mat = new Material(shader)
            {
                name = matName,
                enableInstancing = true
            };
            mat.SetColor(BaseColorId, color);
            mat.SetColor(LegacyColorId, color);
            return mat;
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _gpuPipeline.Dispose();
            _signalRenderer.Dispose();

            SafeDestroy(_unitBoxMesh);
            _unitBoxMesh = null;

            SafeDestroy(_vehicleMaterial);
            _vehicleMaterial = null;
        }
    }
}
