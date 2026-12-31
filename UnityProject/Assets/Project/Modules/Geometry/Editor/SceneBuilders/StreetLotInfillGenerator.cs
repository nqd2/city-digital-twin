using System;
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
    /// Editor facade for street and alley frontage Hanoi tube-house lot infill.
    /// Injects <see cref="PrefabUtility.InstantiatePrefab"/> so scene instances keep prefab links.
    /// </summary>
    public class StreetLotInfillGenerator
    {
        public const float DefaultLotWidth = StreetLotPlanner.DefaultLotWidth;
        public const float MaxLotDepth = StreetLotPlanner.MaxLotDepth;
        public const float MinLotDepth = StreetLotPlanner.MinLotDepth;
        public const float AlleyMinLotDepth = StreetLotPlanner.AlleyMinLotDepth;
        public const float AlleyMaxLotDepth = StreetLotPlanner.AlleyMaxLotDepth;
        public const float PocketGreenMinDepth = StreetLotPlanner.PocketGreenMinDepth;

        public bool EnableServiceAlleyInfill = true;
        [Obsolete("Interior block infill is no longer generated; street frontage is required.")]
        public bool EnableInteriorBlockInfill;
        public List<Vector3> PocketGreenSpots { get; private set; } = new List<Vector3>();

        public static bool IsProtectedZoningKind(LandAreaKind kind) => LotSpatialOccupancy.IsProtectedZoningKind(kind);

        public GameObject Generate(RoadNetworkData data, Transform parent, float baseElevationY, bool hasSidewalks)
        {
            var builder = new StreetLotSceneBuilder(
                HanoiMaterialManager.EditorProvider,
                HanoiMaterialManager.EditorProvider,
                (prefab, p) => (GameObject)PrefabUtility.InstantiatePrefab(prefab, p))
            {
                EnableServiceAlleyInfill = EnableServiceAlleyInfill
            };

            var root = builder.Build(data, parent, baseElevationY, hasSidewalks);
            PocketGreenSpots = builder.PocketGreenSpots;
            return root;
        }
    }
}
