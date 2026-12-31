using System;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.RoadNetwork.Unity;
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
        [Obsolete("Interior block infill is no longer generated; street frontage is required.")]
        public bool EnableInteriorBlockInfill;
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
            GameObject target = root != null ? root : GameObject.Find(DefaultRootName);
            if (target != null)
            {
                RoadSceneBuilder.Clear(target, AssetDatabase.Contains);
            }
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
                    EnableServiceAlleyInfill = EnableServiceAlleyInfill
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
            GameObject target = existingRoot != null ? existingRoot : GameObject.Find(DefaultRootName);
            if (target == null) return 0;

            SyncRoadBuilderOptions();
            RoadSceneReferences refs = BuildReferencesFromLegacyRoot(target);
            return _roadSceneBuilder.RebuildClippedFootways(data, refs, owner: null, isPersistentAsset: AssetDatabase.Contains);
        }

        public int RebuildTaperedRoadsAndMarkings(RoadNetworkData data, GameObject existingRoot = null)
        {
            GameObject target = existingRoot != null ? existingRoot : GameObject.Find(DefaultRootName);
            if (target == null) return 0;

            SyncRoadBuilderOptions();
            RoadSceneReferences refs = BuildReferencesFromLegacyRoot(target);
            return _roadSceneBuilder.RebuildTaperedRoadsAndMarkings(data, refs, owner: null, isPersistentAsset: AssetDatabase.Contains);
        }

        private static RoadSceneReferences BuildReferencesFromLegacyRoot(GameObject root)
        {
            var refs = new RoadSceneReferences
            {
                Root = root,
                RoadsRoot = root.transform.Find("Roads"),
                IntersectionsRoot = root.transform.Find("Intersections"),
                MarkingsRoot = root.transform.Find("Markings")
            };

            var metas = root.GetComponentsInChildren<RoadSegmentMetadata>(true);
            for (int i = 0; i < metas.Length; i++)
            {
                refs.RegisterSegment(metas[i]);
            }

            if (refs.IntersectionsRoot != null)
            {
                for (int i = 0; i < refs.IntersectionsRoot.childCount; i++)
                {
                    Transform child = refs.IntersectionsRoot.GetChild(i);
                    if (child != null)
                    {
                        refs.RegisterJunction(child.name, child.gameObject);
                    }
                }
            }

            return refs;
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
