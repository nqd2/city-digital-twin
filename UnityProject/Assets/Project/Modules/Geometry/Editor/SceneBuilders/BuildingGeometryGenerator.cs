using System.Collections.Generic;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade for hybrid Hanoi tube-house and procedural tower/facade 3D buildings.
    /// Delegates to <see cref="BuildingSceneBuilder"/> with Editor material loading and Poly2Tri triangulation.
    /// </summary>
    public class BuildingGeometryGenerator
    {
        public bool GenerateColliders = true;
        public bool TwoSidedWalls = true;
        public BuildingStyleMode StyleMode = BuildingStyleMode.HanoiHybrid;
        public float BaseElevationY = 0.0f;
        public IReadOnlyList<CanonicalRoadSegment> RoadSegments { get; set; }

        private readonly BuildingSceneBuilder _builder;

        public BuildingGeometryGenerator()
        {
            _builder = new BuildingSceneBuilder(
                HanoiMaterialManager.EditorProvider,
                HanoiMaterialManager.EditorProvider,
                HanoiMaterialManager.EditorProvider,
                Poly2TriTriangulatorAdapter.Instance,
                ResolveLegacyEditorMaterial);
        }

        private static Material ResolveLegacyEditorMaterial(string name)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>($"Packages/com.irt.osm2unity/Editor/Resources/{name}.mat");
            if (mat == null)
                mat = AssetDatabase.LoadAssetAtPath<Material>($"Assets/Project/Materials/{name}.mat");
            return mat;
        }

        public void GenerateBuildings(IList<CanonicalBuilding> buildings, Transform parent)
        {
            SyncOptions();
            _builder.GenerateBuildings(buildings, parent);
        }

        public GameObject GenerateSingleBuilding(CanonicalBuilding building, Transform parent)
        {
            SyncOptions();
            return _builder.GenerateSingleBuilding(building, parent);
        }

        private void SyncOptions()
        {
            _builder.GenerateColliders = GenerateColliders;
            _builder.TwoSidedWalls = TwoSidedWalls;
            _builder.StyleMode = StyleMode;
            _builder.BaseElevationY = BaseElevationY;
            _builder.RoadSegments = RoadSegments;
        }
    }
}
