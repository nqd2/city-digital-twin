using System;
using System.Collections.Generic;
using System.Linq;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Materials;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for hybrid tube-house prefabs, procedural tower/trim-sheet buildings,
    /// and legacy solid-color buildings (zero UnityEditor dependencies).
    /// </summary>
    public sealed class BuildingSceneBuilder
    {
        private readonly IBuildingMaterialProvider _materials;
        private readonly IBuildingVariantCatalog _variantCatalog;
        private readonly IBuildingVariantMeshProvider _variantMeshProvider;
        private readonly IPolygonTriangulator2D _triangulator;
        private readonly Func<string, Material> _legacyMaterialResolver;

        public bool GenerateColliders = true;
        public bool TwoSidedWalls = true;
        public BuildingStyleMode StyleMode = BuildingStyleMode.HanoiHybrid;
        public float BaseElevationY = 0.0f;
        public IReadOnlyList<CanonicalRoadSegment> RoadSegments { get; set; }

        private Material[] _wallMaterials;
        private int[] _colorWeights;
        private int _totalWeight;
        private Material _greyMat;
        private Material _roofMat;
        private Material _facadeKitMat;

        public BuildingSceneBuilder(
            IBuildingMaterialProvider materials,
            IBuildingVariantCatalog variantCatalog = null,
            IBuildingVariantMeshProvider variantMeshProvider = null,
            IPolygonTriangulator2D triangulator = null,
            Func<string, Material> legacyMaterialResolver = null)
        {
            _materials = materials;
            _variantCatalog = variantCatalog;
            _variantMeshProvider = variantMeshProvider;
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
            _legacyMaterialResolver = legacyMaterialResolver;
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            _colorWeights = new[] { 7, 5, 1, 7, 1, 1, 3, 10 };
            _totalWeight = 35;

            var beigeMat = LoadLegacyMaterial("Beige", new Color(0.85f, 0.82f, 0.75f));
            var brownMat = LoadLegacyMaterial("Brown", new Color(0.55f, 0.42f, 0.32f));
            var creamMat = LoadLegacyMaterial("Cream", new Color(0.95f, 0.92f, 0.85f));
            _greyMat = LoadLegacyMaterial("Grey", new Color(0.60f, 0.60f, 0.65f));
            var peachMat = LoadLegacyMaterial("Peach", new Color(0.93f, 0.78f, 0.70f));
            var pinkMat = LoadLegacyMaterial("Pink", new Color(0.90f, 0.75f, 0.75f));
            var redMat = LoadLegacyMaterial("Red", new Color(0.75f, 0.35f, 0.30f));
            var whiteMat = LoadLegacyMaterial("White Wall", new Color(0.92f, 0.92f, 0.92f));

            _wallMaterials = new[] { beigeMat, brownMat, creamMat, _greyMat, peachMat, pinkMat, redMat, whiteMat };
            _roofMat = LoadLegacyMaterial("Roof", new Color(0.40f, 0.25f, 0.20f));
        }

        private Material GetKitMaterial()
        {
            if (_facadeKitMat == null && _materials != null)
            {
                _facadeKitMat = _materials.GetFacadeKitMaterial();
            }
            return _facadeKitMat;
        }

        private Material LoadLegacyMaterial(string name, Color fallbackColor)
        {
            Material mat = Resources.Load<Material>(name);
            if (mat == null && _legacyMaterialResolver != null)
                mat = _legacyMaterialResolver(name);

            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;
            if (mat != null && isUrp && mat.shader != null && mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase))
            {
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
                mat = null;
            }
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Diffuse");
                mat = new Material(shader) { name = name, color = fallbackColor };
            }
            return mat;
        }

        public void GenerateBuildings(IList<CanonicalBuilding> buildings, Transform parent)
        {
            if (buildings == null || buildings.Count == 0 || parent == null) return;

            for (int i = 0; i < buildings.Count; i++)
            {
                var building = buildings[i];
                if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;

                try
                {
                    GenerateSingleBuilding(building, parent);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[BuildingSceneBuilder] Failed to generate building {building.OsmWayId}: {ex.Message}");
                }
            }
        }

        public GameObject GenerateSingleBuilding(CanonicalBuilding building, Transform parent)
        {
            if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) return null;

            if (StyleMode == BuildingStyleMode.LegacySolidColors)
            {
                return GenerateLegacySolidBuilding(building, parent);
            }

            Vector3 center = building.Center;
            center.y = BaseElevationY;

            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            var cleanPts = FootprintObbSolver.CleanFootprint(building.FootprintLocal);
            if (cleanPts.Length < 3) return null;

            float polyArea = Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(cleanPts));
            Obb2D obb = FootprintObbSolver.ComputeMinimumAreaObb(cleanPts);
            float rectangularity = obb.Area > 0.1f ? Mathf.Clamp01(polyArea / obb.Area) : 0f;
            Vector2 nearestRoadDir = FootprintObbSolver.FindNearestRoadDirection(new Vector2(center.x, center.z), obb, RoadSegments);

            if (StyleMode == BuildingStyleMode.HanoiHybrid)
            {
                var prefabGo = TryGenerateTubeHouseFromFootprint(building, objName, obb, rectangularity, nearestRoadDir, parent);
                if (prefabGo != null) return prefabGo;
            }

            var bp = BuildingExtrusionBuilder.BuildHanoiProceduralBlueprint(
                building, $"{objName}_Mesh", cleanPts, center, polyArea, nearestRoadDir,
                _materials?.TrimAtlas, _triangulator);
            if (bp == null || bp.IsEmpty) return null;

            Material kitMat = GetKitMaterial();
            var go = UnityMeshFactory.CreateMultiMaterialMeshObject(
                objName, null, bp, new[] { kitMat, kitMat }, addCollider: GenerateColliders);
            if (go != null)
            {
                go.transform.position = center;
                if (parent != null) go.transform.SetParent(parent, true);
            }
            return go;
        }

        private GameObject TryGenerateTubeHouseFromFootprint(
            CanonicalBuilding building,
            string objName,
            Obb2D obb,
            float rectangularity,
            Vector2 nearestRoadDir,
            Transform parent)
        {
            if (_variantCatalog == null || _variantMeshProvider == null || rectangularity < 0.80f || building.BuildingLevels > 7.5f)
                return null;

            float dotU = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisU));
            float dotV = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisV));

            Vector2 facadeDir2D;
            float frontage;
            float lotDepth;

            if (dotU >= dotV)
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisU) >= 0f ? obb.AxisU : -obb.AxisU;
                frontage = obb.SizeV;
                lotDepth = obb.SizeU;
            }
            else
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisV) >= 0f ? obb.AxisV : -obb.AxisV;
                frontage = obb.SizeU;
                lotDepth = obb.SizeV;
            }

            if (frontage < 2.8f || frontage > 7.5f || lotDepth < 5.5f || lotDepth > 22.0f)
                return null;

            var library = _variantCatalog.GetBuildingVariants();
            if (library == null || library.Count == 0) return null;

            var tubes = library.Where(v => v.IsValid && v.Type == "tube").ToList();
            if (tubes.Count == 0) return null;

            int targetFloors = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(2f, building.BuildingLevels)), 2, 5);
            var buckets = tubes.Select(v => v.Depth).ToArray();
            var range = tubes[0].DepthScale;
            var fit = TubeHousePicker.FitDepth(buckets, lotDepth, range);

            int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
            var candidates = tubes.Where(v => Mathf.Approximately(v.Depth, fit.bucket)).ToList();
            if (candidates.Count == 0) candidates = tubes;

            int bestFloorDiff = candidates.Min(v => Mathf.Abs(v.Floors - targetFloors));
            var floorMatches = candidates.Where(v => Mathf.Abs(v.Floors - targetFloors) <= bestFloorDiff).ToList();
            var chosen = floorMatches[hash % floorMatches.Count];

            float scaleX = frontage / Mathf.Max(chosen.Frontage, 0.1f);
            float scaleZ = fit.scale;

            Mesh mesh = _variantMeshProvider.AcquireTwoSubmeshVariantMesh(chosen.LibraryIndex, scaleX, scaleZ, out bool callerOwnsMesh);
            if (mesh == null) return null;

            if (!callerOwnsMesh)
            {
                mesh = UnityEngine.Object.Instantiate(mesh);
            }

            Vector2 facadeOrigin2D = obb.Center + facadeDir2D * (lotDepth * 0.5f);
            Vector3 worldPos = new Vector3(facadeOrigin2D.x, BaseElevationY, facadeOrigin2D.y);
            Quaternion worldRot = Quaternion.LookRotation(new Vector3(facadeDir2D.x, 0f, facadeDir2D.y), Vector3.up);

            int vCount = mesh.vertexCount;
            var uv2 = new Vector4[vCount];
            Vector4 seedVal = new Vector4(worldPos.x, worldPos.y, worldPos.z, 2.0f);
            for (int i = 0; i < vCount; i++) uv2[i] = seedVal;
            mesh.SetUVs(2, uv2);

            var go = new GameObject(objName);
            go.transform.SetPositionAndRotation(worldPos, worldRot);
            go.transform.SetParent(parent, true);

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            Material kitMat = GetKitMaterial();
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { kitMat, kitMat };

            if (GenerateColliders)
            {
                go.AddComponent<MeshCollider>().sharedMesh = mesh;
            }

            return go;
        }

        private GameObject GenerateLegacySolidBuilding(CanonicalBuilding building, Transform parent)
        {
            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            var bp = BuildingExtrusionBuilder.BuildLegacySolidBlueprint(building, $"{objName}_Mesh", TwoSidedWalls, _triangulator);
            if (bp == null || bp.IsEmpty) return null;

            Material wallMat;
            if (string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase))
            {
                wallMat = _greyMat;
            }
            else
            {
                int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
                int randomWeight = hash % _totalWeight;
                int cumulativeWeight = 0;
                wallMat = _wallMaterials[0];
                for (int w = 0; w < _wallMaterials.Length; w++)
                {
                    cumulativeWeight += _colorWeights[w];
                    if (randomWeight < cumulativeWeight) { wallMat = _wallMaterials[w]; break; }
                }
            }

            var go = UnityMeshFactory.CreateMultiMaterialMeshObject(
                objName, null, bp, new[] { wallMat, _roofMat }, addCollider: GenerateColliders);
            if (go != null)
            {
                go.transform.position = building.Center;
                if (parent != null) go.transform.SetParent(parent, true);
            }
            return go;
        }
    }
}
