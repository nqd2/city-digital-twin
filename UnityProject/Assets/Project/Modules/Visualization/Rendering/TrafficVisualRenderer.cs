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
    /// Uses 1 unit-box mesh rendered in per-color URP-instanced material buckets so every vehicle class
    /// and every Green/Yellow/Red signal displays true distinct colors on standard URP shaders
    /// (avoids URP Simple Lit ignoring MaterialPropertyBlock.SetVectorArray("_BaseColor")).
    /// </summary>
    public sealed class TrafficVisualRenderer : IDisposable
    {
        private const int MaxBatchSize = 1023;
        private const int VehicleBucketCount = 5; // 0: Motorbike, 1: Car-Light, 2: Car-Dark, 3: Truck, 4: Bus
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int LegacyColorId = Shader.PropertyToID("_Color");

        private static readonly Color[] InstancePaletteColors =
        {
            new Color(0.12f, 0.82f, 1.00f, 1f), // 0: Cyan (Aggressive)
            new Color(0.20f, 0.88f, 0.36f, 1f), // 1: Emerald Green (Normal)
            new Color(1.00f, 0.36f, 0.12f, 1f), // 2: Amber/Orange-Red (Cautious)
            new Color(1.00f, 0.88f, 0.20f, 1f), // 3: Bright Gold (Overtake)
            new Color(0.84f, 0.88f, 0.94f, 1f)  // 4: Neutral Fallback
        };

        /// <summary>
        /// When true, buckets vehicles by nearest palette match to State.InstanceColors
        /// (Cyan/Green/Orange-Red/Gold Brain visualization) instead of VehicleType.
        /// </summary>
        public bool UseInstanceColors { get; set; }

        private Mesh _unitBoxMesh;

        // Distinct URP instanced materials (100% compatible with URP Simple Lit / Unlit)
        private readonly Material[] _vehicleMaterials = new Material[VehicleBucketCount];
        private readonly Material[] _instanceColorMaterials = new Material[VehicleBucketCount];
        private Material _poleMaterial;
        private Material _signalGreenMat;
        private Material _signalYellowMat;
        private Material _signalRedMat;

        // Preallocated per-bucket matrix buffers (0 B GC per frame)
        private readonly Matrix4x4[][] _vehicleBatches = new Matrix4x4[VehicleBucketCount][];
        private readonly int[] _vehicleBatchCounts = new int[VehicleBucketCount];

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

            // Distinct high-readability urban fleet palette
            _vehicleMaterials[0] = CreateInstancedMaterial(new Color(0.95f, 0.45f, 0.14f, 1f), unlit: false, "TrafficMat_Motorbike");
            _vehicleMaterials[1] = CreateInstancedMaterial(new Color(0.90f, 0.92f, 0.96f, 1f), unlit: false, "TrafficMat_CarSilver");
            _vehicleMaterials[2] = CreateInstancedMaterial(new Color(0.24f, 0.32f, 0.44f, 1f), unlit: false, "TrafficMat_CarSlate");
            _vehicleMaterials[3] = CreateInstancedMaterial(new Color(0.20f, 0.54f, 0.88f, 1f), unlit: false, "TrafficMat_Truck");
            _vehicleMaterials[4] = CreateInstancedMaterial(new Color(0.96f, 0.78f, 0.12f, 1f), unlit: false, "TrafficMat_Bus");

            _instanceColorMaterials[0] = CreateInstancedMaterial(InstancePaletteColors[0], unlit: false, "TrafficMat_BrainCyan");
            _instanceColorMaterials[1] = CreateInstancedMaterial(InstancePaletteColors[1], unlit: false, "TrafficMat_BrainGreen");
            _instanceColorMaterials[2] = CreateInstancedMaterial(InstancePaletteColors[2], unlit: false, "TrafficMat_BrainOrange");
            _instanceColorMaterials[3] = CreateInstancedMaterial(InstancePaletteColors[3], unlit: false, "TrafficMat_BrainGold");
            _instanceColorMaterials[4] = CreateInstancedMaterial(InstancePaletteColors[4], unlit: false, "TrafficMat_BrainNeutral");

            _poleMaterial = CreateInstancedMaterial(new Color(0.14f, 0.17f, 0.22f, 1f), unlit: false, "TrafficMat_SignalPole");
            _signalGreenMat = CreateInstancedMaterial(new Color(0.12f, 0.96f, 0.32f, 1f), unlit: true, "TrafficMat_SignalGreen");
            _signalYellowMat = CreateInstancedMaterial(new Color(1.00f, 0.85f, 0.08f, 1f), unlit: true, "TrafficMat_SignalYellow");
            _signalRedMat = CreateInstancedMaterial(new Color(0.96f, 0.14f, 0.14f, 1f), unlit: true, "TrafficMat_SignalRed");

            for (int b = 0; b < VehicleBucketCount; b++)
            {
                _vehicleBatches[b] = new Matrix4x4[MaxBatchSize];
            }
        }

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
            for (int b = 0; b < VehicleBucketCount; b++) _vehicleBatchCounts[b] = 0;

            bool useInstanceColors = UseInstanceColors;
            Material[] activeMaterials = useInstanceColors ? _instanceColorMaterials : _vehicleMaterials;

            int cap = state.Capacity;
            for (int i = 0; i < cap; i++)
            {
                if (state.InstanceVisible[i] == 0) continue;

                int bucket = useInstanceColors
                    ? ResolveInstanceColorBucket(state.InstanceColors[i])
                    : ResolveVehicleBucket(state.Types[i], i);
                int count = _vehicleBatchCounts[bucket];
                _vehicleBatches[bucket][count] = ConvertMatrix(state.InstanceMatrices[i]);
                count++;
                _vehicleBatchCounts[bucket] = count;

                if (count == MaxBatchSize)
                {
                    DrawBatch(activeMaterials[bucket], _vehicleBatches[bucket], count, ShadowCastingMode.On, true, targetCamera);
                    _vehicleBatchCounts[bucket] = 0;
                }
            }

            for (int b = 0; b < VehicleBucketCount; b++)
            {
                int count = _vehicleBatchCounts[b];
                if (count > 0)
                {
                    DrawBatch(activeMaterials[b], _vehicleBatches[b], count, ShadowCastingMode.On, true, targetCamera);
                }
            }
        }

        private static int ResolveInstanceColorBucket(in float4 color)
        {
            int bestBucket = 4;
            float bestDistSq = float.MaxValue;
            for (int b = 0; b < InstancePaletteColors.Length; b++)
            {
                Color p = InstancePaletteColors[b];
                float dr = color.x - p.r;
                float dg = color.y - p.g;
                float db = color.z - p.b;
                float distSq = dr * dr + dg * dg + db * db;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestBucket = b;
                }
            }
            return bestBucket;
        }

        private static int ResolveVehicleBucket(VehicleType type, int slotIndex)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return 0;
                case VehicleType.Car: return (slotIndex & 1) == 0 ? 1 : 2; // Alternate silver & slate cars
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
            if (mat == null || count <= 0) return;

            Graphics.DrawMeshInstanced(
                _unitBoxMesh,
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

            for (int i = 0; i < _vehicleMaterials.Length; i++)
            {
                SafeDestroy(_vehicleMaterials[i]);
                _vehicleMaterials[i] = null;
            }
            for (int i = 0; i < _instanceColorMaterials.Length; i++)
            {
                SafeDestroy(_instanceColorMaterials[i]);
                _instanceColorMaterials[i] = null;
            }
            SafeDestroy(_poleMaterial); _poleMaterial = null;
            SafeDestroy(_signalGreenMat); _signalGreenMat = null;
            SafeDestroy(_signalYellowMat); _signalYellowMat = null;
            SafeDestroy(_signalRedMat); _signalRedMat = null;
            _cachedSignalHeads = null;
            _cachedGraphRef = null;
        }
    }
}
