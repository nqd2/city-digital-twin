using Project.Configuration.Hanoi;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade for base ground / satellite imagery, water bodies, and land areas.
    /// Delegates to <see cref="EnvironmentSceneBuilder"/> with Editor satellite imagery persistence &amp; Poly2Tri.
    /// </summary>
    public class EnvironmentGeometryGenerator
    {
        public const float WaterElevationY = EnvironmentSceneBuilder.WaterElevationY;
        public const float SatelliteGroundElevationY = EnvironmentSceneBuilder.SatelliteGroundElevationY;
        public const float GroundElevationY = EnvironmentSceneBuilder.GroundElevationY;

        public bool GenerateGroundPlane = true;
        public bool GenerateWater = true;
        public bool GenerateLandAreas = true;
        public bool GenerateColliders = false;
        public GroundImageryProvider GroundImagery = GroundImageryProvider.ProceduralOnly;
        public bool PersistGroundImageryAsset = true;
        public HanoiLightingPreset LightingPreset = HanoiLightingPreset.HanoiSoftDaylight;

        public GameObject Generate(RoadNetworkData data, Transform parent, Transform existingEnvRoot = null)
        {
            var builder = new EnvironmentSceneBuilder(
                HanoiMaterialManager.EditorProvider,
                Poly2TriTriangulatorAdapter.Instance,
                EditorSatelliteGroundSceneBuilder.Instance)
            {
                GenerateGroundPlane = GenerateGroundPlane,
                GenerateWater = GenerateWater,
                GenerateLandAreas = GenerateLandAreas,
                GenerateColliders = GenerateColliders,
                GroundImagery = GroundImagery,
                PersistGroundImageryAsset = PersistGroundImageryAsset,
                HorizonBackdropColor = HanoiLightingConfig.GetHorizonBackdropColor(LightingPreset)
            };
            return builder.Build(data, parent, existingEnvRoot);
        }
    }
}
