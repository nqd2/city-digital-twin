using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    internal struct RectZone
    {
        public Vector2 Center;
        public Vector2 U;
        public Vector2 V;
        public float HalfU;
        public float HalfV;
    }

    /// <summary>Dynamic occupancy for mapped buildings and already allocated lots.</summary>
    internal sealed class LotSpatialOccupancy
    {
        private const float CellSize = 12.0f;

        private readonly Dictionary<(int, int), List<RectZone>> _grid = new Dictionary<(int, int), List<RectZone>>();

        public void AddRect(Vector2 center, Vector2 axisU, float halfU, Vector2 axisV, float halfV)
        {
            var r = new RectZone
            {
                Center = center,
                U = axisU.normalized,
                V = axisV.normalized,
                HalfU = halfU,
                HalfV = halfV
            };
            float extX = Mathf.Abs(r.U.x) * halfU + Mathf.Abs(r.V.x) * halfV;
            float extY = Mathf.Abs(r.U.y) * halfU + Mathf.Abs(r.V.y) * halfV;

            int x0 = Mathf.FloorToInt((center.x - extX) / CellSize);
            int x1 = Mathf.FloorToInt((center.x + extX) / CellSize);
            int y0 = Mathf.FloorToInt((center.y - extY) / CellSize);
            int y1 = Mathf.FloorToInt((center.y + extY) / CellSize);

            for (int gx = x0; gx <= x1; gx++)
            {
                for (int gy = y0; gy <= y1; gy++)
                {
                    var key = (gx, gy);
                    if (!_grid.TryGetValue(key, out var list))
                    {
                        list = new List<RectZone>();
                        _grid[key] = list;
                    }
                    list.Add(r);
                }
            }
        }

        public bool IsLotOccupied(Vector2 facadeCenter, Vector2 tangent, Vector2 facadeDir, float width, float depth)
        {
            var lot = new RectZone { Center = facadeCenter - facadeDir * (depth * 0.5f), U = tangent,
                V = facadeDir, HalfU = width * 0.5f, HalfV = depth * 0.5f };
            float x = Mathf.Abs(tangent.x) * lot.HalfU + Mathf.Abs(facadeDir.x) * lot.HalfV;
            float z = Mathf.Abs(tangent.y) * lot.HalfU + Mathf.Abs(facadeDir.y) * lot.HalfV;
            for (int gx = Mathf.FloorToInt((lot.Center.x - x) / CellSize); gx <= Mathf.FloorToInt((lot.Center.x + x) / CellSize); gx++)
            for (int gz = Mathf.FloorToInt((lot.Center.y - z) / CellSize); gz <= Mathf.FloorToInt((lot.Center.y + z) / CellSize); gz++)
            {
                if (!_grid.TryGetValue((gx, gz), out var list)) continue;
                foreach (var r in list)
                {
                    // Separating axes of both oriented rectangles. Touching party walls are allowed.
                    if (!Separated(lot, r, lot.U) && !Separated(lot, r, lot.V) &&
                        !Separated(lot, r, r.U) && !Separated(lot, r, r.V)) return true;
                }
            }
            return false;
        }

        private static bool Separated(RectZone a, RectZone b, Vector2 axis)
        {
            float radiusA = Mathf.Abs(Vector2.Dot(axis, a.U)) * a.HalfU + Mathf.Abs(Vector2.Dot(axis, a.V)) * a.HalfV;
            float radiusB = Mathf.Abs(Vector2.Dot(axis, b.U)) * b.HalfU + Mathf.Abs(Vector2.Dot(axis, b.V)) * b.HalfV;
            return Mathf.Abs(Vector2.Dot(a.Center - b.Center, axis)) >= radiusA + radiusB - 0.001f;
        }

        public static bool IsProtectedZoningKind(LandAreaKind kind)
        {
            switch (kind)
            {
                case LandAreaKind.Park:
                case LandAreaKind.Garden:
                case LandAreaKind.Grass:
                case LandAreaKind.Forest:
                case LandAreaKind.Flowerbed:
                case LandAreaKind.Playground:
                case LandAreaKind.Square:
                case LandAreaKind.Parking:
                case LandAreaKind.Campus:
                case LandAreaKind.Sports:
                    return true;
                case LandAreaKind.RoadArea:
                case LandAreaKind.ResidentialBlock:
                case LandAreaKind.Commercial:
                case LandAreaKind.Industrial:
                default:
                    return false;
            }
        }

        public static LotSpatialOccupancy BuildInitialOccupancy(RoadNetworkData data, BuildingClearanceMap clearance)
        {
            var occ = new LotSpatialOccupancy();
            if (data.Buildings == null) return occ;
            foreach (var building in data.Buildings)
            {
                if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;
                var pts = clearance.Clip(building, building.FootprintLocal, out _);
                if (pts.Length < 3) continue;
                var box = FootprintObbSolver.ComputeMinimumAreaObb(pts);
                if (box.SizeU <= 0f || box.SizeV <= 0f || box.SizeU >= 1e6f) continue;
                occ.AddRect(box.Center, box.AxisU, box.SizeU * 0.5f, box.AxisV, box.SizeV * 0.5f);
            }
            return occ;
        }
    }
}
