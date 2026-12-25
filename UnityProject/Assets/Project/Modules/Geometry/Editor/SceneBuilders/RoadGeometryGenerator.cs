using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade orchestrating procedural road ribbons, markings, junctions, sidewalks,
    /// buildings, street-lot infill, environment, and trees via Geometry.Core + Geometry.Unity.
    /// </summary>
    public class RoadGeometryGenerator
    {
        public const string DefaultRootName = RoadSceneBuilder.DefaultRootName;
        public const float DefaultMeshSpacing = RoadSceneBuilder.DefaultMeshSpacing;
        public const float LayerElevationStep = RoadSceneBuilder.LayerElevationStep;

        private readonly RoadSceneBuilder _roadSceneBuilder;

        public bool GenerateColliders = true;
        public bool GenerateMarkings = true;
        public bool GenerateJunctions = true;
        public bool GenerateBuildings = true;
        public bool GenerateSidewalks = true;
        public bool AutoFillStreetBuildings = true;
        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public bool GenerateWater = true;
        public bool GenerateLandAreas = true;
        public bool GenerateTrees = true;
        public bool GenerateGroundPlane = true;
        public GroundImageryProvider GroundImagery = GroundImageryProvider.ProceduralOnly;
        public bool PersistGroundImageryAsset = true;
        public HanoiLightingPreset LightingPreset = HanoiLightingPreset.HanoiSoftDaylight;
        public BuildingStyleMode BuildingStyle = BuildingStyleMode.HanoiHybrid;
        public float MeshSpacing = DefaultMeshSpacing;

        public RoadGeometryGenerator()
        {
            HanoiMaterialManager.EnsureUrpPipelineActive();
            _roadSceneBuilder = new RoadSceneBuilder(HanoiMaterialManager.EditorProvider, Poly2TriTriangulatorAdapter.Instance);
        }

        public static void Clear(GameObject root = null)
        {
            RoadSceneBuilder.Clear(root, AssetDatabase.Contains);
        }

        public GameObject Generate(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data == null)
            {
                Debug.LogError("[RoadGeometryGenerator] Cannot generate: RoadNetworkData is null.");
                return null;
            }

            if (existingRoot != null) Clear(existingRoot);
            else Clear();

            var rootObj = new GameObject(DefaultRootName);
            var roadsParent = new GameObject("Roads");
            roadsParent.transform.SetParent(rootObj.transform, false);

            var junctionsParent = new GameObject("Intersections");
            junctionsParent.transform.SetParent(rootObj.transform, false);

            var markingsParent = new GameObject("Markings");
            markingsParent.transform.SetParent(rootObj.transform, false);

            var buildingsParent = new GameObject("Buildings");
            buildingsParent.transform.SetParent(rootObj.transform, false);

            SyncRoadBuilderOptions();
            _roadSceneBuilder.BuildRoadNetworkHierarchy(data, roadsParent.transform, junctionsParent.transform, markingsParent.transform);

            if (GenerateSidewalks)
            {
                var swGen = new SidewalkAndKerbGenerator { GenerateColliders = GenerateColliders };
                swGen.Generate(data, rootObj.transform);
            }

            float buildingBaseY = GenerateSidewalks ? SidewalkAndKerbGenerator.KerbHeight : 0.0f;

            if (GenerateBuildings && data.Buildings != null && data.Buildings.Count > 0)
            {
                var buildingGen = new BuildingGeometryGenerator
                {
                    GenerateColliders = GenerateColliders,
                    StyleMode = BuildingStyle,
                    BaseElevationY = buildingBaseY,
                    RoadSegments = data.Segments
                };
                buildingGen.GenerateBuildings(data.Buildings, buildingsParent.transform);
            }

            if (GenerateBuildings && AutoFillStreetBuildings && BuildingStyle != BuildingStyleMode.LegacySolidColors)
            {
                var infillGen = new StreetLotInfillGenerator
                {
                    EnableServiceAlleyInfill = EnableServiceAlleyInfill,
                    EnableInteriorBlockInfill = EnableInteriorBlockInfill
                };
                infillGen.Generate(data, rootObj.transform, buildingBaseY, GenerateSidewalks);
            }

            if (GenerateGroundPlane || GenerateWater || GenerateLandAreas || GenerateTrees)
            {
                var envGen = new EnvironmentGeometryGenerator
                {
                    GenerateGroundPlane = GenerateGroundPlane,
                    GenerateWater = GenerateWater,
                    GenerateLandAreas = GenerateLandAreas,
                    GenerateColliders = GenerateColliders,
                    GroundImagery = GroundImagery,
                    PersistGroundImageryAsset = PersistGroundImageryAsset,
                    LightingPreset = LightingPreset
                };
                GameObject envObj = envGen.Generate(data, rootObj.transform);

                if (GenerateTrees && envObj != null)
                {
                    var treeGen = new TreeScatterGenerator();
                    treeGen.Generate(data, envObj.transform);
                }
            }

            return rootObj;
        }

        public int RebuildClippedFootways(RoadNetworkData data, GameObject existingRoot = null)
        {
            SyncRoadBuilderOptions();
            return _roadSceneBuilder.RebuildClippedFootways(data, existingRoot);
        }

        public int RebuildTaperedRoadsAndMarkings(RoadNetworkData data, GameObject existingRoot = null)
        {
            SyncRoadBuilderOptions();
            return _roadSceneBuilder.RebuildTaperedRoadsAndMarkings(data, existingRoot);
        }

        private void SyncRoadBuilderOptions()
        {
            _roadSceneBuilder.GenerateColliders = GenerateColliders;
            _roadSceneBuilder.GenerateMarkings = GenerateMarkings;
            _roadSceneBuilder.GenerateJunctions = GenerateJunctions;
            _roadSceneBuilder.MeshSpacing = MeshSpacing;
        }
    }
}
