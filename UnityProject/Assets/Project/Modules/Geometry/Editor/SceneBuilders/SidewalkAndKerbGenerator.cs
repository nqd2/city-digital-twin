using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade for 3D raised sidewalks, bevelled kerbs, and asphalt corner aprons.
    /// Delegates pure math &amp; scene building to <see cref="SidewalkSceneBuilder"/> and <see cref="SidewalkLayoutSolver"/>.
    /// </summary>
    public class SidewalkAndKerbGenerator
    {
        public const float KerbHeight = SidewalkMetrics.KerbHeight;
        public const float KerbWidth = SidewalkMetrics.KerbWidth;
        public const float KerbSlopeRun = SidewalkMetrics.KerbSlopeRun;
        public const float SampleSpacing = SidewalkMetrics.SampleSpacing;
        public const float MinSidewalkWidth = SidewalkMetrics.MinSidewalkWidth;

        public bool GenerateColliders = true;

        public struct ObstacleFootprint
        {
            public Vector2 Min;
            public Vector2 Max;
            public Vector2[] PolyXZ;

            public Core.Sidewalks.ObstacleFootprint ToCore() => new Core.Sidewalks.ObstacleFootprint
            {
                Min = Min,
                Max = Max,
                PolyXZ = PolyXZ
            };
        }

        public GameObject Generate(RoadNetworkData data, Transform parent, List<ObstacleFootprint> extraObstacles = null)
        {
            List<Core.Sidewalks.ObstacleFootprint> coreObstacles = null;
            if (extraObstacles != null && extraObstacles.Count > 0)
            {
                coreObstacles = new List<Core.Sidewalks.ObstacleFootprint>(extraObstacles.Count);
                for (int i = 0; i < extraObstacles.Count; i++)
                {
                    coreObstacles.Add(extraObstacles[i].ToCore());
                }
            }

            var builder = new SidewalkSceneBuilder(HanoiMaterialManager.EditorProvider)
            {
                GenerateColliders = GenerateColliders
            };
            return builder.Build(data, parent, coreObstacles);
        }

        public static float GetSidewalkWidth(RoadClass rc) => SidewalkMetrics.GetSidewalkWidth(rc);

        public static bool IsCoveredFootway(CanonicalRoadSegment path, RoadNetworkData data)
            => SidewalkLayoutSolver.IsCoveredFootway(path, data);

        public static List<List<Vector3>> ClipNonVehicularRuns(
            CanonicalRoadSegment path,
            RoadNetworkData data,
            float spacing = 1.0f,
            float margin = 0.2f)
            => SidewalkLayoutSolver.ClipNonVehicularRuns(path, data, spacing, margin);
    }
}
