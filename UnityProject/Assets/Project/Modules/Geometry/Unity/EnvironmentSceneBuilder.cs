using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Environment;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Optional hook injected by Editor tooling to fetch/persist satellite ground chunks &amp; horizon backdrop.
    /// Returns true if satellite ground was built into <paramref name="envRoot"/>.
    /// </summary>
    public interface IGroundImagerySceneBuilder
    {
        bool TryBuildSatelliteGround(
            RoadNetworkData data,
            Transform envRoot,
            GroundImageryProvider provider,
            Color horizonBackdropColor,
            bool persistAssets,
            bool generateColliders);
    }

    /// <summary>
    /// Runtime Unity scene builder for BaseGroundPlane, WaterBodies, and LandAreas (zero UnityEditor dependencies).
    /// </summary>
    public sealed class EnvironmentSceneBuilder
    {
        public const float WaterElevationY = WaterMeshBuilder.WaterElevationY;
        public const float SatelliteGroundElevationY = -0.22f;
        public const float GroundElevationY = -0.45f;

        private readonly IEnvironmentMaterialProvider _materials;
        private readonly IPolygonTriangulator2D _triangulator;
        private readonly IGroundImagerySceneBuilder _satelliteBuilder;

        public bool GenerateGroundPlane = true;
        public bool GenerateWater = true;
        public bool GenerateLandAreas = true;
        public bool GenerateColliders = false;
        public GroundImageryProvider GroundImagery = GroundImageryProvider.ProceduralOnly;
        public bool PersistGroundImageryAsset = true;
        public Color HorizonBackdropColor = new Color(0.48f, 0.52f, 0.55f, 1f);

        private bool _usingSatelliteGround;

        public EnvironmentSceneBuilder(
            IEnvironmentMaterialProvider materials,
            IPolygonTriangulator2D triangulator = null,
            IGroundImagerySceneBuilder satelliteBuilder = null)
        {
            _materials = materials;
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
            _satelliteBuilder = satelliteBuilder;
        }

        public GameObject Build(
            RoadNetworkData data,
            Transform parent,
            Transform existingEnvRoot = null,
            GeometryResourceOwner owner = null)
        {
            if (data == null || parent == null) return null;

            var refs = new EnvironmentSceneReferences();
            return BuildCore(data, parent, existingEnvRoot, owner, refs);
        }

        public IEnvironmentGeometryInstance BuildInstance(
            RoadNetworkData data,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data == null) return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var refs = new EnvironmentSceneReferences();
                GameObject envRoot = BuildCore(data, parent, existingEnvRoot: null, owner, refs);
                if (envRoot == null)
                {
                    owner.Dispose();
                    return null;
                }
                owner.SetRoot(envRoot);
                return new EnvironmentGeometryInstance(envRoot, refs, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        private GameObject BuildCore(
            RoadNetworkData data,
            Transform parent,
            Transform existingEnvRoot,
            GeometryResourceOwner owner,
            EnvironmentSceneReferences refs)
        {
            Transform envRoot = existingEnvRoot;
            if (envRoot == null)
            {
                var go = new GameObject("Environment");
                if (parent != null) go.transform.SetParent(parent, false);
                envRoot = go.transform;
                owner?.TrackOwnedGameObject(go);
            }

            refs.Root = envRoot.gameObject;
            _usingSatelliteGround = false;

            if (GenerateGroundPlane)
            {
                refs.GroundPlane = BuildBaseGroundPlane(data, envRoot, owner);
                refs.UsingSatelliteGround = _usingSatelliteGround;
            }

            if (GenerateWater && data.WaterBodies != null && data.WaterBodies.Count > 0)
            {
                refs.WaterRoot = BuildWaterMeshes(data.WaterBodies, envRoot, owner);
            }

            if (GenerateLandAreas && data.LandAreas != null && data.LandAreas.Count > 0)
            {
                refs.LandAreasRoot = BuildLandAreaMeshes(data.LandAreas, envRoot, owner);
            }

            return envRoot.gameObject;
        }

        public static MeshBlueprint BuildGridPlaneBlueprint(
            string meshName,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            float elevationY,
            int grid,
            bool worldSpaceUvs,
            float uvScale = 1.0f)
        {
            var bp = new MeshBlueprint(meshName, (grid + 1) * (grid + 1));
            for (int iz = 0; iz <= grid; iz++)
            {
                float tz = iz / (float)grid;
                float z = Mathf.Lerp(minZ, maxZ, tz);
                for (int ix = 0; ix <= grid; ix++)
                {
                    float tx = ix / (float)grid;
                    float x = Mathf.Lerp(minX, maxX, tx);
                    bp.Vertices.Add(new Vector3(x, elevationY, z));
                    bp.Normals.Add(Vector3.up);
                    bp.Uvs.Add(worldSpaceUvs ? new Vector2(x * uvScale, z * uvScale) : new Vector2(tx, tz));
                }
            }

            int stride = grid + 1;
            for (int iz = 0; iz < grid; iz++)
            {
                for (int ix = 0; ix < grid; ix++)
                {
                    int i0 = iz * stride + ix;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    bp.AddUpwardTriangle(i0, i2, i1);
                    bp.AddUpwardTriangle(i1, i2, i3);
                }
            }
            return bp;
        }

        private GameObject BuildBaseGroundPlane(RoadNetworkData data, Transform envRoot, GeometryResourceOwner owner)
        {
            if (GroundImagery != GroundImageryProvider.ProceduralOnly && _satelliteBuilder != null && data.Metadata != null)
            {
                if (_satelliteBuilder.TryBuildSatelliteGround(
                    data, envRoot, GroundImagery, HorizonBackdropColor, PersistGroundImageryAsset, GenerateColliders))
                {
                    _usingSatelliteGround = true;
                    if (owner != null)
                    {
                        var filters = envRoot.GetComponentsInChildren<MeshFilter>(true);
                        for (int i = 0; i < filters.Length; i++)
                        {
                            var mf = filters[i];
                            if (mf == null || mf.sharedMesh == null) continue;
                            var mc = mf.GetComponent<MeshCollider>();
                            owner.AttachMesh(mf, mc, mf.sharedMesh, ownsMesh: true);
                        }
                    }
                    return envRoot.gameObject;
                }
            }

            float radius = data.Metadata != null && data.Metadata.RadiusMeters > 20f ? data.Metadata.RadiusMeters : 350f;
            float maxExtent = Mathf.Max(radius * 1.45f, 380f);
            float minX = -maxExtent, maxX = maxExtent;
            float minZ = -maxExtent, maxZ = maxExtent;

            if (data.Segments != null && data.Segments.Count > 0)
            {
                float sx0 = float.MaxValue, sx1 = float.MinValue;
                float sz0 = float.MaxValue, sz1 = float.MinValue;
                float outlierLimit = maxExtent * 2.2f;
                int kept = 0;

                foreach (var seg in data.Segments)
                {
                    if (seg?.Polyline == null) continue;
                    foreach (var p in seg.Polyline)
                    {
                        if (Mathf.Abs(p.x) > outlierLimit || Mathf.Abs(p.z) > outlierLimit) continue;
                        if (p.x < sx0) sx0 = p.x;
                        if (p.x > sx1) sx1 = p.x;
                        if (p.z < sz0) sz0 = p.z;
                        if (p.z > sz1) sz1 = p.z;
                        kept++;
                    }
                }

                if (kept > 0)
                {
                    minX = Mathf.Min(minX, sx0 - 120f);
                    maxX = Mathf.Max(maxX, sx1 + 120f);
                    minZ = Mathf.Min(minZ, sz0 - 120f);
                    maxZ = Mathf.Max(maxZ, sz1 + 120f);
                }
            }

            var bp = BuildGridPlaneBlueprint("BaseGroundPlane_Mesh", minX, maxX, minZ, maxZ, GroundElevationY, grid: 8, worldSpaceUvs: true);
            return UnityMeshFactory.CreateMeshObject(
                "BaseGroundPlane",
                envRoot,
                bp,
                _materials?.GetGroundPlaneMaterial(),
                addCollider: GenerateColliders,
                castShadows: false,
                receiveShadows: true,
                owner: owner);
        }

        private Transform BuildWaterMeshes(List<CanonicalWaterBody> waterBodies, Transform envRoot, GeometryResourceOwner owner)
        {
            var waterRoot = new GameObject("Water");
            waterRoot.transform.SetParent(envRoot, false);

            var waterSet = WaterMeshBuilder.Build(waterBodies, _triangulator);

            UnityMeshFactory.CreateMeshObject("Water_Lakes", waterRoot.transform, waterSet.Lakes, _materials?.GetWaterLakeMaterial(), addCollider: GenerateColliders, castShadows: false, receiveShadows: true, owner: owner);
            UnityMeshFactory.CreateMeshObject("Water_RiversAndCanals", waterRoot.transform, waterSet.RiversAndCanals, _materials?.GetWaterRiverMaterial(), addCollider: GenerateColliders, castShadows: false, receiveShadows: true, owner: owner);
            UnityMeshFactory.CreateMeshObject("Water_ShorelineEmbankments", waterRoot.transform, waterSet.ShorelineEmbankments, _materials?.GetShoreKerbMaterial(), addCollider: false, castShadows: false, receiveShadows: true, owner: owner);
            return waterRoot.transform;
        }

        private Transform BuildLandAreaMeshes(List<CanonicalLandArea> landAreas, Transform envRoot, GeometryResourceOwner owner)
        {
            if (_usingSatelliteGround) return null;

            var landRoot = new GameObject("LandAreas");
            landRoot.transform.SetParent(envRoot, false);

            var blueprints = LandAreaMeshBuilder.Build(landAreas, _triangulator);
            foreach (var kv in blueprints)
            {
                UnityMeshFactory.CreateMeshObject(
                    $"Land_{kv.Key}",
                    landRoot.transform,
                    kv.Value,
                    GetLandAreaMaterial(kv.Key),
                    addCollider: false,
                    castShadows: false,
                    receiveShadows: true,
                    owner: owner);
            }
            return landRoot.transform;
        }

        private Material GetLandAreaMaterial(LandAreaKind kind)
        {
            if (_materials == null) return null;
            switch (kind)
            {
                case LandAreaKind.Park:
                case LandAreaKind.Garden:
                case LandAreaKind.Playground:
                case LandAreaKind.Sports:
                    return _materials.GetParkMaterial();
                case LandAreaKind.Grass:
                case LandAreaKind.Forest:
                    return _materials.GetGrassMaterial();
                case LandAreaKind.Flowerbed:
                    return _materials.GetFlowerbedMaterial();
                case LandAreaKind.Square:
                case LandAreaKind.Campus:
                    return _materials.GetPlazaMaterial();
                case LandAreaKind.Parking:
                case LandAreaKind.Commercial:
                case LandAreaKind.Industrial:
                    return _materials.GetParkingMaterial();
                case LandAreaKind.RoadArea:
                    return _materials.GetRoadAreaMaterial();
                default:
                    return _materials.GetGrassMaterial();
            }
        }
    }
}
