using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# builder for batched land-area meshes (parks, grass, forests, plazas, parking, etc.).
    /// </summary>
    internal static class LandAreaMeshBuilder
    {
        public static Dictionary<LandAreaKind, MeshBlueprint> Build(
            IReadOnlyList<CanonicalLandArea> landAreas,
            IPolygonTriangulator2D triangulator = null,
            float baseElevation = 0f,
            float elevationScale = 1f)
        {
            var builders = new Dictionary<LandAreaKind, MeshBlueprint>();
            if (landAreas == null || landAreas.Count == 0) return builders;
            triangulator ??= EarClippingTriangulator2D.Instance;

            for (int i = 0; i < landAreas.Count; i++)
            {
                var area = landAreas[i];
                if (area == null || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                    continue;
                if (area.Kind == LandAreaKind.ResidentialBlock)
                    continue;

                if (!builders.TryGetValue(area.Kind, out var bp))
                {
                    bp = new MeshBlueprint($"Land_{area.Kind}_Mesh", 1024);
                    builders[area.Kind] = bp;
                }

                List<IReadOnlyList<Vector2>> holes2D = null;
                if (area.InnerHoles != null && area.InnerHoles.Count > 0)
                {
                    holes2D = new List<IReadOnlyList<Vector2>>(area.InnerHoles.Count);
                    foreach (var ring in area.InnerHoles)
                    {
                        if (ring?.Points != null && ring.Points.Length >= 3)
                            holes2D.Add(PolylineMath2D.ToXZ(ring.Points));
                    }
                }

                float y = baseElevation + GetLandAreaElevation(area.Kind) * elevationScale;
                WaterMeshBuilder.TriangulatePolygonIntoBlueprint(area.OuterPolygonLocal, holes2D, y, bp, 1.0f, triangulator);
            }

            return builders;
        }

        public static float GetLandAreaElevation(LandAreaKind kind)
        {
            switch (kind)
            {
                case LandAreaKind.RoadArea: return -0.005f;
                case LandAreaKind.Industrial:
                case LandAreaKind.Commercial: return 0.004f;
                case LandAreaKind.Parking: return 0.01f;
                case LandAreaKind.Campus: return 0.016f;
                case LandAreaKind.Grass:
                case LandAreaKind.Forest: return 0.022f;
                case LandAreaKind.Park:
                case LandAreaKind.Garden:
                case LandAreaKind.Playground:
                case LandAreaKind.Sports: return 0.028f;
                case LandAreaKind.Flowerbed: return 0.085f;
                case LandAreaKind.Square: return 0.14f;
                default: return 0.02f;
            }
        }
    }
}
