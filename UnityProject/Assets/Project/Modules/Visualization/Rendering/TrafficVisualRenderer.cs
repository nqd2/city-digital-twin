using System;
using System.Collections.Generic;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Zero-GC single-mesh GPU instanced renderer for all vehicle types (Motorbike, Car, Truck, Bus)
    /// and grouped traffic signal poles/beacons.
    /// Group by mesh and paint separately so changing the brain-role color cannot change vehicle type.
    /// </summary>
    public sealed class TrafficVisualRenderer : IDisposable
    {
        private const int MaxBatchSize = 1023;
        private const int MeshTypeCount = 4; // 0: Motorbike, 1: Sedan, 2: Truck, 3: Bus
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int RiderColorId = Shader.PropertyToID("_RiderColor");
        private static readonly int HelmetColorId = Shader.PropertyToID("_HelmetColor");
        private static readonly int LegacyColorId = Shader.PropertyToID("_Color");
        private static readonly Color DefaultRiderJacket = new Color(0.16f, 0.42f, 0.46f, 1f);
        private static readonly Color DefaultRiderHelmet = new Color(0.12f, 0.14f, 0.18f, 1f);

        /// <summary>
        /// Render active brain roles when available. Offscreen and other callers can still supply
        /// pre-colored instances without registering a role provider.
        /// </summary>
        public bool UseInstanceColors { get; set; }
        public IVehicleBrainRoleProvider BrainRoleProvider { get; set; }

        private Mesh _unitBoxMesh;
        private readonly Mesh[] _vehicleMeshes = new Mesh[MeshTypeCount];

        // Shared URP GPU-instanced material; per-vehicle paint, rider jacket, and helmet colors
        // are supplied via MaterialPropertyBlock arrays (0 B GC/frame, 1 draw call per 1023 vehicles).
        private Material _vehicleMaterial;
        private Material _poleMaterial;
        private Material _signalGreenMat;
        private Material _signalYellowMat;
        private Material _signalRedMat;

        // Preallocated per-mesh-type instance buffers (0 B GC per frame)
        private readonly Matrix4x4[][] _vehicleBatches = new Matrix4x4[MeshTypeCount][];
        private readonly Vector4[][] _baseColorBatches = new Vector4[MeshTypeCount][];
        private readonly Vector4[][] _riderColorBatches = new Vector4[MeshTypeCount][];
        private readonly Vector4[][] _helmetColorBatches = new Vector4[MeshTypeCount][];
        private readonly int[] _vehicleBatchCounts = new int[MeshTypeCount];
        private readonly MaterialPropertyBlock _vehiclePropBlock = new MaterialPropertyBlock();

        private readonly Matrix4x4[] _poleBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _greenBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _yellowBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _redBatch = new Matrix4x4[MaxBatchSize];

        // Cached grouped signal approach descriptors (1 pole + 1 beacon per approaching road segment)
        private struct GroupedSignalHead
        {
            public int SignalIndex;
            public byte ApproachGroup;
            public Matrix4x4 PoleMatrix;
            public Matrix4x4 BeaconMatrix;
        }

        private GroupedSignalHead[] _cachedSignalHeads;
        private TrafficGraphData _cachedGraphRef;
        private bool _isDisposed;

        public TrafficVisualRenderer()
        {
            _unitBoxMesh = CreateUnitBoxMesh();
            _vehicleMaterial = CreateVehicleMaterial(Color.white, "TrafficMat_VehicleInstanced");

            _poleMaterial = CreateInstancedMaterial(new Color(0.14f, 0.17f, 0.22f, 1f), unlit: false, "TrafficMat_SignalPole");
            _signalGreenMat = CreateInstancedMaterial(new Color(0.12f, 0.96f, 0.32f, 1f), unlit: true, "TrafficMat_SignalGreen");
            _signalYellowMat = CreateInstancedMaterial(new Color(1.00f, 0.85f, 0.08f, 1f), unlit: true, "TrafficMat_SignalYellow");
            _signalRedMat = CreateInstancedMaterial(new Color(0.96f, 0.14f, 0.14f, 1f), unlit: true, "TrafficMat_SignalRed");

            for (int m = 0; m < MeshTypeCount; m++)
            {
                _vehicleBatches[m] = new Matrix4x4[MaxBatchSize];
                _baseColorBatches[m] = new Vector4[MaxBatchSize];
                _riderColorBatches[m] = new Vector4[MaxBatchSize];
                _helmetColorBatches[m] = new Vector4[MaxBatchSize];
            }
        }

        /// <summary>
        /// Assigns optional normalized 3D meshes (bounds [-0.5..0.5, 0..1, -0.5..0.5], +Z forward)
        /// for GPU-instanced rendering. Caller retains mesh ownership; null slots fall back to unit box.
        /// </summary>
        public void SetVehicleMeshes(Mesh motorbike, Mesh sedan, Mesh truck, Mesh bus)
        {
            _vehicleMeshes[0] = motorbike;
            _vehicleMeshes[1] = sedan;
            _vehicleMeshes[2] = truck;
            _vehicleMeshes[3] = bus;
        }

        public bool HasCustomVehicleMeshes =>
            _vehicleMeshes[0] != null || _vehicleMeshes[1] != null || _vehicleMeshes[2] != null || _vehicleMeshes[3] != null;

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
                EnsureSignalHeadsCached(engine.Graph);
                RenderTrafficLights(engine.State, targetCamera);
            }
        }

        private void RenderVehicles(TrafficSimulationState state, UnityEngine.Camera targetCamera)
        {
            Array.Clear(_vehicleBatchCounts, 0, MeshTypeCount);

            bool useInstanceColors = UseInstanceColors;
            IVehicleBrainRoleProvider roles = BrainRoleProvider;
            bool linearSpace = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Vector4 neutralRider = VehicleColorPalette.ToShaderColorVector(DefaultRiderJacket, linearSpace);
            Vector4 neutralHelmet = VehicleColorPalette.ToShaderColorVector(DefaultRiderHelmet, linearSpace);

            int cap = state.Capacity;
            for (int i = 0; i < cap; i++)
            {
                if (state.InstanceVisible[i] == 0) continue;

                VehicleType type = state.Types[i];
                uint tripId = state.Behavior[i].TripId;
                int meshIndex = type == VehicleType.Motorbike ? 0 : type == VehicleType.Truck ? 2 : type == VehicleType.Bus ? 3 : 1;
                int count = _vehicleBatchCounts[meshIndex];

                Matrix4x4 mat = ConvertMatrix(state.InstanceMatrices[i]);
                if (_vehicleMeshes[meshIndex] != null)
                {
                    float yScale = ResolveCustomMeshHeightScale(type);
                    if (yScale != 1f)
                    {
                        mat.m01 *= yScale;
                        mat.m11 *= yScale;
                        mat.m21 *= yScale;
                    }
                }

                Color bodyColor;
                Vector4 riderVec;
                Vector4 helmetVec;
                if (!useInstanceColors)
                {
                    bodyColor = VehicleColorPalette.ResolveBodyColor(type, tripId);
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
                    int roleBucket = (roles != null && roles.TryGetVehicleBrainId(i, out string brainId))
                        ? BrainRoleColorPalette.ResolveBucket(brainId)
                        : BrainRoleColorPalette.ResolveInstanceColorBucket(state.InstanceColors[i]);
                    bodyColor = BrainRoleColorPalette.GetBucketColor(roleBucket);
                    riderVec = neutralRider;
                    helmetVec = neutralHelmet;
                }

                _vehicleBatches[meshIndex][count] = mat;
                _baseColorBatches[meshIndex][count] = VehicleColorPalette.ToShaderColorVector(bodyColor, linearSpace);
                _riderColorBatches[meshIndex][count] = riderVec;
                _helmetColorBatches[meshIndex][count] = helmetVec;

                if (++_vehicleBatchCounts[meshIndex] == MaxBatchSize)
                    FlushVehicleBatch(meshIndex, targetCamera);
            }

            for (int m = 0; m < MeshTypeCount; m++)
                if (_vehicleBatchCounts[m] > 0) FlushVehicleBatch(m, targetCamera);
        }

        private void FlushVehicleBatch(int meshIndex, UnityEngine.Camera camera)
        {
            int count = _vehicleBatchCounts[meshIndex];
            Mesh mesh = _vehicleMeshes[meshIndex] ?? _unitBoxMesh;
            if (mesh != null && _vehicleMaterial != null && count > 0)
            {
                _vehiclePropBlock.Clear();
                _vehiclePropBlock.SetVectorArray(BaseColorId, _baseColorBatches[meshIndex]);
                _vehiclePropBlock.SetVectorArray(RiderColorId, _riderColorBatches[meshIndex]);
                _vehiclePropBlock.SetVectorArray(HelmetColorId, _helmetColorBatches[meshIndex]);

                Graphics.DrawMeshInstanced(
                    mesh,
                    0,
                    _vehicleMaterial,
                    _vehicleBatches[meshIndex],
                    count,
                    _vehiclePropBlock,
                    ShadowCastingMode.On,
                    true,
                    layer: 0,
                    camera: camera);
            }
            _vehicleBatchCounts[meshIndex] = 0;
        }

        // Simulation VehicleSpec.Height stores chassis clearance (e.g. Motorbike 1.00m without rider).
        // Compensate local +Y scale cleanly on custom 3D meshes so seated riders, inox cargo boxes,
        // and city buses preserve authentic real-world proportions without altering simulation specs.
        private static float ResolveCustomMeshHeightScale(VehicleType type)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return 1.48f; // Motorbike + seated helmeted rider (~1.48m total height)
                case VehicleType.Truck: return 1.12f; // Urban box truck thùng kín inox (~2.52m total height)
                case VehicleType.Bus: return 1.08f; // City transit bus + roof AC pod (~3.02m total height)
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

        /// <summary>
        /// Builds 1 pole + 1 beacon per unique (Junction, ParentSegmentId, ApproachGroup) so multi-lane roads
        /// display a single clean signal head at the rightmost curb instead of floating cubes on every lane.
        /// </summary>
        private void EnsureSignalHeadsCached(TrafficGraphData graph)
        {
            if (_cachedGraphRef == graph && _cachedSignalHeads != null) return;
            _cachedGraphRef = graph;

            var heads = new List<GroupedSignalHead>(graph.SignaledJunctionCount * 4);
            var bestLanePerApproach = new Dictionary<(int junc, long segId, byte group), int>();

            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0) continue;

                int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
                for (int k = jd.IncomingLaneStart; k < incEnd; k++)
                {
                    int laneIdx = graph.JunctionIncomingLanes[k];
                    LaneData lane = graph.Lanes[laneIdx];
                    var key = (j, lane.ParentSegmentId, lane.ApproachGroup);

                    // Pick the outermost (rightmost / highest RelativeLaneIndex) incoming lane for pole placement
                    if (!bestLanePerApproach.TryGetValue(key, out int existingIdx) ||
                        lane.RelativeLaneIndex > graph.Lanes[existingIdx].RelativeLaneIndex)
                    {
                        bestLanePerApproach[key] = laneIdx;
                    }
                }
            }

            foreach (var kv in bestLanePerApproach)
            {
                int jIdx = kv.Key.junc;
                int laneIdx = kv.Value;
                JunctionData jd = graph.Junctions[jIdx];
                LaneData lane = graph.Lanes[laneIdx];

                float3 fwd = lane.ExitForward;
                if (math.lengthsq(fwd) < 1e-5f) fwd = new float3(0f, 0f, 1f);
                fwd = math.normalize(fwd);
                float3 right = new float3(fwd.z, 0f, -fwd.x);

                // Curb-side pole right behind stop line
                float3 curbBase = lane.ExitPosition - fwd * 1.4f + right * (lane.Width * 0.55f + 0.35f);
                quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));

                Matrix4x4 poleMat = ConvertMatrix(float4x4.TRS(curbBase, rot, new float3(0.20f, 4.1f, 0.20f)));
                Matrix4x4 beaconMat = ConvertMatrix(float4x4.TRS(curbBase + new float3(0f, 4.1f, 0f), rot, new float3(0.75f, 0.75f, 0.75f)));

                heads.Add(new GroupedSignalHead
                {
                    SignalIndex = jd.SignalIndex,
                    ApproachGroup = lane.ApproachGroup,
                    PoleMatrix = poleMat,
                    BeaconMatrix = beaconMat
                });
            }

            _cachedSignalHeads = heads.ToArray();
        }

        private void RenderTrafficLights(TrafficSimulationState state, UnityEngine.Camera targetCamera)
        {
            if (_cachedSignalHeads == null || _cachedSignalHeads.Length == 0) return;

            int poleCount = 0;
            int greenCount = 0;
            int yellowCount = 0;
            int redCount = 0;

            for (int i = 0; i < _cachedSignalHeads.Length; i++)
            {
                var head = _cachedSignalHeads[i];
                if (head.SignalIndex < 0 || head.SignalIndex >= state.JunctionLights.Length)
                    continue;

                _poleBatch[poleCount++] = head.PoleMatrix;
                if (poleCount == MaxBatchSize)
                {
                    DrawBatch(_poleMaterial, _poleBatch, poleCount, ShadowCastingMode.Off, false, targetCamera);
                    poleCount = 0;
                }

                SignalColor sig = TrafficGraphQueries.GetSignalColorForApproach(state.JunctionLights[head.SignalIndex], head.ApproachGroup);
                if (sig == SignalColor.Green)
                {
                    _greenBatch[greenCount++] = head.BeaconMatrix;
                    if (greenCount == MaxBatchSize)
                    {
                        DrawBatch(_signalGreenMat, _greenBatch, greenCount, ShadowCastingMode.Off, false, targetCamera);
                        greenCount = 0;
                    }
                }
                else if (sig == SignalColor.Yellow)
                {
                    _yellowBatch[yellowCount++] = head.BeaconMatrix;
                    if (yellowCount == MaxBatchSize)
                    {
                        DrawBatch(_signalYellowMat, _yellowBatch, yellowCount, ShadowCastingMode.Off, false, targetCamera);
                        yellowCount = 0;
                    }
                }
                else
                {
                    _redBatch[redCount++] = head.BeaconMatrix;
                    if (redCount == MaxBatchSize)
                    {
                        DrawBatch(_signalRedMat, _redBatch, redCount, ShadowCastingMode.Off, false, targetCamera);
                        redCount = 0;
                    }
                }
            }

            if (poleCount > 0) DrawBatch(_poleMaterial, _poleBatch, poleCount, ShadowCastingMode.Off, false, targetCamera);
            if (greenCount > 0) DrawBatch(_signalGreenMat, _greenBatch, greenCount, ShadowCastingMode.Off, false, targetCamera);
            if (yellowCount > 0) DrawBatch(_signalYellowMat, _yellowBatch, yellowCount, ShadowCastingMode.Off, false, targetCamera);
            if (redCount > 0) DrawBatch(_signalRedMat, _redBatch, redCount, ShadowCastingMode.Off, false, targetCamera);
        }

        private void DrawBatch(Material mat, Matrix4x4[] matrices, int count, ShadowCastingMode shadows, bool receiveShadows, UnityEngine.Camera targetCamera)
        {
            DrawBatch(_unitBoxMesh, mat, matrices, count, shadows, receiveShadows, targetCamera);
        }

        private void DrawBatch(Mesh mesh, Material mat, Matrix4x4[] matrices, int count, ShadowCastingMode shadows, bool receiveShadows, UnityEngine.Camera targetCamera)
        {
            if (mesh == null || mat == null || count <= 0) return;

            Graphics.DrawMeshInstanced(
                mesh,
                0,
                mat,
                matrices,
                count,
                null,
                shadows,
                receiveShadows,
                layer: 0,
                camera: targetCamera);
        }

        private static Matrix4x4 ConvertMatrix(in float4x4 m)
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

        private static Material CreateInstancedMaterial(Color color, bool unlit, string matName)
        {
            Shader shader = unlit
                ? (Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard"))
                : (Shader.Find("Universal Render Pipeline/Simple Lit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));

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

            SafeDestroy(_unitBoxMesh);
            _unitBoxMesh = null;

            SafeDestroy(_vehicleMaterial);
            _vehicleMaterial = null;
            SafeDestroy(_poleMaterial); _poleMaterial = null;
            SafeDestroy(_signalGreenMat); _signalGreenMat = null;
            SafeDestroy(_signalYellowMat); _signalYellowMat = null;
            SafeDestroy(_signalRedMat); _signalRedMat = null;
            _cachedSignalHeads = null;
            _cachedGraphRef = null;
        }
    }
}
