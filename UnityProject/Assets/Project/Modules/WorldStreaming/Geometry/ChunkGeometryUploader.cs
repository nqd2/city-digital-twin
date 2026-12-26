using System;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.WorldStreaming.Scheduling;
using UnityEngine;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Time-sliced main-thread uploader converting a worker-built <see cref="ChunkBuildArtifact"/>
    /// into a live <see cref="ChunkGeometryInstance"/> across multiple small steps so main-thread
    /// frame budgets (&lt;= 2.0 ms/frame) are respected.
    /// </summary>
    public sealed class ChunkUploadJob : IDisposable
    {
        private const int RoadRibbonsPerSlice = 16;

        private readonly ChunkBuildArtifact _artifact;
        private readonly Transform _parent;
        private readonly ChunkMaterialProviders _providers;
        private readonly BuildingSceneBuilder _buildingBuilder;
        private readonly bool _generateColliders;

        private GeometryResourceOwner _owner;
        private ChunkGeometryInstance _instance;
        private Transform _roadsParent;
        private Transform _junctionsParent;
        private Transform _envParent;

        private int _stage;
        private int _subIndex;
        private bool _completed;
        private bool _cancelledOrDisposed;

        // Cached per-job fallback materials (owned by _owner if created)
        private Material _asphaltMat;
        private Material _sidewalkMat;
        private Material _kerbMat;
        private Material _yellowMarkMat;
        private Material _whiteMarkMat;
        private Material _groundMat;
        private Material _waterMat;
        private Material _landMat;
        private Material _lod1BuildingMat;

        public ChunkBuildArtifact Artifact => _artifact;
        public bool IsCompleted => _completed;
        public ChunkGeometryInstance Result => _completed ? _instance : null;

        public ChunkUploadJob(
            ChunkBuildArtifact artifact,
            Transform parent,
            ChunkMaterialProviders providers = null,
            BuildingSceneBuilder sharedBuildingBuilder = null,
            bool generateColliders = false)
        {
            _artifact = artifact ?? throw new ArgumentNullException(nameof(artifact));
            _parent = parent;
            _providers = providers ?? new ChunkMaterialProviders();
            _buildingBuilder = sharedBuildingBuilder;
            _generateColliders = generateColliders;
        }

        /// <summary>
        /// Executes one incremental main-thread upload step. Returns true when the entire chunk is uploaded.
        /// </summary>
        public bool StepOnce()
        {
            if (_completed || _cancelledOrDisposed) return true;

            try
            {
                if (_artifact.TargetLod == ChunkLodLevel.Lod1)
                {
                    return StepLod1();
                }

                return StepLod0();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Runs all remaining slices synchronously (useful for EditMode tests and deterministic verification).
        /// </summary>
        public ChunkGeometryInstance CompleteAll()
        {
            while (!StepOnce()) { }
            return _instance;
        }

        public void Dispose()
        {
            if (_cancelledOrDisposed) return;
            _cancelledOrDisposed = true;
            if (!_completed)
            {
                _instance?.Dispose();
                if (_instance == null)
                {
                    _owner?.Dispose();
                }
                _instance = null;
            }
        }

        private bool StepLod1()
        {
            ChunkBlueprintSet bp = _artifact.Blueprints;

            switch (_stage)
            {
                case 0:
                    InitRoot($"Chunk_{_artifact.Payload.Coord.X}_{_artifact.Payload.Coord.Z}_LOD1", bp.EstimatedMemoryBytes);
                    if (bp.GroundPlane != null && !bp.GroundPlane.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "GroundPlane_LOD1", _instance.Root.transform, bp.GroundPlane,
                            GetGroundMaterial(), addCollider: false, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    UploadWater(bp, _instance.Root.transform);
                    _stage = 1;
                    return false;

                case 1:
                    if (bp.Lod1RoadProxy != null && !bp.Lod1RoadProxy.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Roads_LOD1", _instance.Root.transform, bp.Lod1RoadProxy,
                            GetAsphaltMaterial(), addCollider: false, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    if (bp.Lod1BuildingProxy != null && !bp.Lod1BuildingProxy.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Buildings_LOD1", _instance.Root.transform, bp.Lod1BuildingProxy,
                            GetLod1BuildingMaterial(), addCollider: false, castShadows: true, receiveShadows: true, owner: _owner);
                    }
                    _completed = true;
                    return true;

                default:
                    _completed = true;
                    return true;
            }
        }

        private bool StepLod0()
        {
            ChunkBlueprintSet bp = _artifact.Blueprints;

            switch (_stage)
            {
                case 0:
                    InitRoot($"Chunk_{_artifact.Payload.Coord.X}_{_artifact.Payload.Coord.Z}_LOD0", bp.EstimatedMemoryBytes);
                    _roadsParent = CreateSubFolder("Roads", _instance.Root.transform);
                    _junctionsParent = CreateSubFolder("Intersections", _instance.Root.transform);
                    _envParent = CreateSubFolder("Environment", _instance.Root.transform);
                    _subIndex = 0;
                    _stage = 1;
                    return false;

                case 1:
                    // Time-sliced road ribbons
                    int endRoad = Math.Min(_subIndex + RoadRibbonsPerSlice, bp.RoadRibbons.Count);
                    Material asphalt = GetAsphaltMaterial();
                    for (; _subIndex < endRoad; _subIndex++)
                    {
                        MeshBlueprint ribbon = bp.RoadRibbons[_subIndex];
                        UnityMeshFactory.CreateMeshObject(
                            ribbon.Name, _roadsParent, ribbon, asphalt,
                            addCollider: _generateColliders, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    if (_subIndex >= bp.RoadRibbons.Count)
                    {
                        _subIndex = 0;
                        _stage = 2;
                    }
                    return false;

                case 2:
                    // Junction surfaces & markings
                    Material juncMat = GetAsphaltMaterial();
                    for (int i = 0; i < bp.JunctionSurfaces.Count; i++)
                    {
                        var jbp = bp.JunctionSurfaces[i];
                        UnityMeshFactory.CreateMeshObject(
                            jbp.Name, _junctionsParent, jbp, juncMat,
                            addCollider: _generateColliders, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    if (bp.YellowMarkings != null && !bp.YellowMarkings.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Markings_Yellow", _roadsParent, bp.YellowMarkings,
                            GetYellowMarkingMaterial(), addCollider: false, castShadows: false, receiveShadows: false, owner: _owner);
                    }
                    if (bp.WhiteMarkings != null && !bp.WhiteMarkings.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Markings_White", _roadsParent, bp.WhiteMarkings,
                            GetWhiteMarkingMaterial(), addCollider: false, castShadows: false, receiveShadows: false, owner: _owner);
                    }
                    if (bp.EdgeMarkings != null && !bp.EdgeMarkings.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Markings_Edge", _roadsParent, bp.EdgeMarkings,
                            GetWhiteMarkingMaterial(), addCollider: false, castShadows: false, receiveShadows: false, owner: _owner);
                    }
                    _stage = 3;
                    return false;

                case 3:
                    // Sidewalks, kerbs, corner aprons, ground, water, land areas
                    if (bp.CornerApron != null && !bp.CornerApron.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "CornerAprons", _roadsParent, bp.CornerApron,
                            GetAsphaltMaterial(), addCollider: false, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    if (bp.Kerb != null && !bp.Kerb.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Kerbs", _roadsParent, bp.Kerb,
                            GetKerbMaterial(), addCollider: _generateColliders, owner: _owner);
                    }
                    if (bp.Sidewalk != null && !bp.Sidewalk.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "Sidewalks", _roadsParent, bp.Sidewalk,
                            GetSidewalkMaterial(), addCollider: _generateColliders, owner: _owner);
                    }
                    if (bp.GroundPlane != null && !bp.GroundPlane.IsEmpty)
                    {
                        UnityMeshFactory.CreateMeshObject(
                            "GroundPlane", _envParent, bp.GroundPlane,
                            GetGroundMaterial(), addCollider: false, castShadows: false, receiveShadows: true, owner: _owner);
                    }
                    UploadWater(bp, _envParent);
                    foreach (var kv in bp.LandAreas)
                    {
                        if (kv.Value != null && !kv.Value.IsEmpty)
                        {
                            UnityMeshFactory.CreateMeshObject(
                                $"Land_{kv.Key}", _envParent, kv.Value,
                                GetLandMaterial(kv.Key), addCollider: false, castShadows: false, receiveShadows: true, owner: _owner);
                        }
                    }
                    _stage = 4;
                    return false;

                case 4:
                    // Buildings (uses injected BuildingSceneBuilder when available, else fallback proxy)
                    var owned = _artifact.Payload.OwnedNetwork;
                    if (owned.Buildings != null && owned.Buildings.Count > 0)
                    {
                        BuildingSceneBuilder bBuilder = _buildingBuilder ?? CreateTransientBuildingBuilder();
                        bool ownsTempBuilder = _buildingBuilder == null;
                        try
                        {
                            bBuilder.GenerateColliders = _generateColliders;
                            bBuilder.RoadSegments = owned.Segments;
                            IBuildingGeometryInstance bInst = bBuilder.BuildInstance(
                                owned.Buildings, _instance.Root.transform, _providers.IsPersistentAsset);
                            if (bInst != null)
                            {
                                _instance.AddChildInstance(bInst);
                            }
                        }
                        finally
                        {
                            if (ownsTempBuilder) bBuilder.Dispose();
                        }
                    }
                    _completed = true;
                    return true;

                default:
                    _completed = true;
                    return true;
            }
        }

        private void InitRoot(string name, long estimatedBytes)
        {
            _owner = new GeometryResourceOwner(_providers.IsPersistentAsset);
            var root = new GameObject(name);
            if (_parent != null) root.transform.SetParent(_parent, false);
            _owner.SetRoot(root);
            _instance = new ChunkGeometryInstance(_artifact.Payload.Coord, _artifact.TargetLod, root, _owner, estimatedBytes);
        }

        private Transform CreateSubFolder(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            _owner.TrackOwnedGameObject(go);
            return go.transform;
        }

        private void UploadWater(ChunkBlueprintSet bp, Transform parent)
        {
            Material waterMat = GetWaterMaterial();
            if (bp.WaterLakes != null && !bp.WaterLakes.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject("Water_Lakes", parent, bp.WaterLakes, waterMat, false, false, true, _owner);
            }
            if (bp.WaterRivers != null && !bp.WaterRivers.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject("Water_Rivers", parent, bp.WaterRivers, waterMat, false, false, true, _owner);
            }
            if (bp.WaterEmbankments != null && !bp.WaterEmbankments.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject("Water_Embankments", parent, bp.WaterEmbankments, GetKerbMaterial(), false, false, true, _owner);
            }
        }

        private BuildingSceneBuilder CreateTransientBuildingBuilder()
        {
            return new BuildingSceneBuilder(
                _providers.Buildings,
                _providers.BuildingVariants,
                _providers.BuildingVariantMeshes);
        }

        private Material GetAsphaltMaterial() =>
            GetOrFallback(ref _asphaltMat, _providers.Roads?.GetAsphaltMaterial(), "Streaming_Asphalt", new Color(0.22f, 0.23f, 0.25f));

        private Material GetSidewalkMaterial() =>
            GetOrFallback(ref _sidewalkMat, _providers.Roads?.GetSidewalkMaterial(), "Streaming_Sidewalk", new Color(0.72f, 0.72f, 0.70f));

        private Material GetKerbMaterial() =>
            GetOrFallback(ref _kerbMat, _providers.Roads?.GetKerbMaterial(), "Streaming_Kerb", new Color(0.58f, 0.58f, 0.58f));

        private Material GetYellowMarkingMaterial() =>
            GetOrFallback(ref _yellowMarkMat, null, "Streaming_MarkingYellow", new Color(0.95f, 0.78f, 0.12f));

        private Material GetWhiteMarkingMaterial() =>
            GetOrFallback(ref _whiteMarkMat, null, "Streaming_MarkingWhite", new Color(0.95f, 0.95f, 0.95f));

        private Material GetGroundMaterial() =>
            GetOrFallback(ref _groundMat, _providers.Environment?.GetGroundPlaneMaterial(), "Streaming_Ground", new Color(0.32f, 0.36f, 0.30f));

        private Material GetWaterMaterial() =>
            GetOrFallback(ref _waterMat, _providers.Environment?.GetWaterLakeMaterial(), "Streaming_Water", new Color(0.18f, 0.36f, 0.52f));

        private Material GetLod1BuildingMaterial() =>
            GetOrFallback(ref _lod1BuildingMat, null, "Streaming_Lod1BuildingProxy", new Color(0.78f, 0.76f, 0.72f));

        private Material GetLandMaterial(LandAreaKind kind)
        {
            Material provided = null;
            if (_providers.Environment != null)
            {
                switch (kind)
                {
                    case LandAreaKind.Park:
                    case LandAreaKind.Garden:
                    case LandAreaKind.Forest:
                        provided = _providers.Environment.GetParkMaterial();
                        break;
                    case LandAreaKind.Grass:
                        provided = _providers.Environment.GetGrassMaterial();
                        break;
                    case LandAreaKind.Square:
                        provided = _providers.Environment.GetPlazaMaterial();
                        break;
                    case LandAreaKind.Parking:
                        provided = _providers.Environment.GetParkingMaterial();
                        break;
                    default:
                        provided = _providers.Environment.GetParkMaterial();
                        break;
                }
            }
            return GetOrFallback(ref _landMat, provided, "Streaming_Land", new Color(0.30f, 0.48f, 0.28f));
        }

        private Material GetOrFallback(ref Material cache, Material provided, string fallbackName, Color color)
        {
            if (provided != null)
            {
                _owner.RegisterSharedMaterialIfUntracked(provided);
                return provided;
            }
            if (cache == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                                ?? Shader.Find("Standard")
                                ?? Shader.Find("Diffuse");
                cache = new Material(shader) { name = fallbackName, color = color };
                _owner.RegisterOwnedMaterial(cache);
            }
            return cache;
        }
    }
}
