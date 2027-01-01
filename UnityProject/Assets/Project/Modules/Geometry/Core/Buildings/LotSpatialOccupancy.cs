using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    internal enum OccupancyZoneKind : byte
    {
        OsmBuilding = 0,
        Lot = 1,
        PocketGreen = 2
    }

    internal struct RectZone
    {
        public Vector2 Center;
        public Vector2 U;
        public Vector2 V;
        public float HalfU;
        public float HalfV;
        public OccupancyZoneKind Kind;
        public int RowId;
        public int LotId;
    }

    /// <summary>Dynamic occupancy for mapped buildings and already allocated lots.</summary>
    internal sealed class LotSpatialOccupancy
    {
        private const float CellSize = 12.0f;

        /// <summary>Concrete wall and roof-eaves clearance inflated around OSM building OBBs.</summary>
        internal const float OsmBuildingClearanceMargin = 0.40f;

        /// <summary>Additional rear overhang margin reserved behind tube-house lots against OSM buildings.</summary>
        internal const float OsmBuildingExtraRearMargin = 0.15f;

        /// <summary>Per-lot side eaves half-margin against non-same-row lots (0.15m + 0.15m = 0.30m gap).</summary>
        internal const float NonSameRowSideHalfMargin = 0.15f;

        /// <summary>Per-lot rear overhang half-margin against non-same-row lots (0.35m + 0.35m = 0.70m back-to-back gap).</summary>
        internal const float NonSameRowRearHalfMargin = 0.35f;

        /// <summary>Minimum facade-direction dot product (~10 deg) for same-row party-wall sharing.</summary>
        internal const float SameRowParallelDotThreshold = 0.985f;

        private readonly Dictionary<(int, int), List<RectZone>> _grid = new Dictionary<(int, int), List<RectZone>>();

        public void AddRect(
            Vector2 center,
            Vector2 axisU,
            float halfU,
            Vector2 axisV,
            float halfV,
            OccupancyZoneKind kind = OccupancyZoneKind.PocketGreen,
            int rowId = 0,
            int lotId = 0)
        {
            var r = new RectZone
            {
                Center = center,
                U = axisU.normalized,
                V = axisV.normalized,
                HalfU = halfU,
                HalfV = halfV,
                Kind = kind,
                RowId = rowId,
                LotId = lotId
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

        public bool IsLotOccupied(
            Vector2 facadeCenter,
            Vector2 tangent,
            Vector2 facadeDir,
            float width,
            float depth,
            int rowId = 0,
            int lotId = 0,
            bool enforceClearance = true)
        {
            Vector2 u = tangent.normalized;
            Vector2 v = facadeDir.normalized;
            var exactLot = new RectZone
            {
                Center = facadeCenter - v * (depth * 0.5f),
                U = u,
                V = v,
                HalfU = width * 0.5f,
                HalfV = depth * 0.5f,
                Kind = OccupancyZoneKind.Lot,
                RowId = rowId,
                LotId = lotId
            };

            RectZone paddedLot = enforceClearance
                ? PadLotZone(exactLot, NonSameRowSideHalfMargin, NonSameRowRearHalfMargin)
                : exactLot;
            RectZone osmQueryLot = enforceClearance
                ? PadLotZone(exactLot, 0f, OsmBuildingExtraRearMargin)
                : exactLot;

            // Expand grid lookup bounds by both query padding and max neighbor lot padding so
            // zones across cell borders are never missed.
            float otherPad = enforceClearance ? NonSameRowRearHalfMargin : 0f;
            float extX = Mathf.Abs(u.x) * paddedLot.HalfU + Mathf.Abs(v.x) * paddedLot.HalfV + otherPad;
            float extZ = Mathf.Abs(u.y) * paddedLot.HalfU + Mathf.Abs(v.y) * paddedLot.HalfV + otherPad;

            int x0 = Mathf.FloorToInt((paddedLot.Center.x - extX) / CellSize);
            int x1 = Mathf.FloorToInt((paddedLot.Center.x + extX) / CellSize);
            int z0 = Mathf.FloorToInt((paddedLot.Center.y - extZ) / CellSize);
            int z1 = Mathf.FloorToInt((paddedLot.Center.y + extZ) / CellSize);

            for (int gx = x0; gx <= x1; gx++)
            for (int gz = z0; gz <= z1; gz++)
            {
                if (!_grid.TryGetValue((gx, gz), out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    RectZone r = list[i];

                    if (r.Kind == OccupancyZoneKind.Lot)
                    {
                        if (lotId > 0 && r.LotId == lotId) continue;

                        bool sameRowParallel = rowId > 0 && r.RowId == rowId &&
                                               Vector2.Dot(v, r.V) >= SameRowParallelDotThreshold;
                        if (sameRowParallel || !enforceClearance)
                        {
                            // Touching party walls between parallel same-row neighbors are allowed.
                            if (Overlaps(exactLot, r)) return true;
                        }
                        else
                        {
                            RectZone otherPadded = PadLotZone(r, NonSameRowSideHalfMargin, NonSameRowRearHalfMargin);
                            if (Overlaps(paddedLot, otherPadded)) return true;
                        }
                    }
                    else if (r.Kind == OccupancyZoneKind.OsmBuilding)
                    {
                        if (Overlaps(osmQueryLot, r)) return true;
                    }
                    else
                    {
                        if (Overlaps(exactLot, r)) return true;
                    }
                }
            }
            return false;
        }

        private static RectZone PadLotZone(RectZone z, float sidePad, float rearPad)
        {
            return new RectZone
            {
                Center = z.Center - z.V * (rearPad * 0.5f),
                U = z.U,
                V = z.V,
                HalfU = z.HalfU + sidePad,
                HalfV = z.HalfV + rearPad * 0.5f,
                Kind = z.Kind,
                RowId = z.RowId,
                LotId = z.LotId
            };
        }

        private static bool Overlaps(RectZone a, RectZone b)
        {
            return !Separated(a, b, a.U) && !Separated(a, b, a.V) &&
                   !Separated(a, b, b.U) && !Separated(a, b, b.V);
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
                occ.AddRect(
                    box.Center,
                    box.AxisU, box.SizeU * 0.5f + OsmBuildingClearanceMargin,
                    box.AxisV, box.SizeV * 0.5f + OsmBuildingClearanceMargin,
                    OccupancyZoneKind.OsmBuilding);
            }
            return occ;
        }
    }
}
