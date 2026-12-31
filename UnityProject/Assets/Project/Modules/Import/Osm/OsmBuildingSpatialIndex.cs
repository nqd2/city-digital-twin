using System;
using System.Collections.Generic;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Import.Osm
{
    /// <summary>
    /// 2D spatial hash grid over in-scope building footprints for fast POI-to-building
    /// containment lookup during projected OSM import.
    /// </summary>
    internal sealed class OsmBuildingSpatialIndex
    {
        private struct BuildingBox
        {
            public ulong OsmId;
            public OsmElementKind Kind;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
            public Vector3[] Footprint;
        }

        private readonly float _invCellSize;
        private readonly BuildingBox[] _boxes;
        private readonly Dictionary<long, List<int>> _cells;

        private OsmBuildingSpatialIndex(float cellSize, BuildingBox[] boxes, Dictionary<long, List<int>> cells)
        {
            _invCellSize = 1.0f / cellSize;
            _boxes = boxes;
            _cells = cells;
        }

        internal static OsmBuildingSpatialIndex Build(
            List<CanonicalBuilding> buildings,
            List<OsmElementKind> parentKinds,
            float cellSize)
        {
            int count = buildings != null ? buildings.Count : 0;
            if (count == 0)
            {
                return new OsmBuildingSpatialIndex(cellSize, Array.Empty<BuildingBox>(), new Dictionary<long, List<int>>());
            }

            var boxes = new BuildingBox[count];
            var cells = new Dictionary<long, List<int>>(count);
            float inv = 1.0f / cellSize;

            for (int i = 0; i < count; i++)
            {
                CanonicalBuilding b = buildings[i];
                if (b == null || b.OsmWayId == 0 || b.FootprintLocal == null || b.FootprintLocal.Length < 3)
                    continue;

                Vector3[] fp = b.FootprintLocal;
                float minX = fp[0].x, maxX = fp[0].x;
                float minZ = fp[0].z, maxZ = fp[0].z;
                for (int k = 1; k < fp.Length; k++)
                {
                    Vector3 p = fp[k];
                    if (p.x < minX) minX = p.x;
                    if (p.x > maxX) maxX = p.x;
                    if (p.z < minZ) minZ = p.z;
                    if (p.z > maxZ) maxZ = p.z;
                }

                boxes[i] = new BuildingBox
                {
                    OsmId = b.OsmWayId,
                    Kind = i < parentKinds.Count ? parentKinds[i] : OsmElementKind.Way,
                    MinX = minX,
                    MaxX = maxX,
                    MinZ = minZ,
                    MaxZ = maxZ,
                    Footprint = fp
                };

                int cMinX = Mathf.FloorToInt(minX * inv);
                int cMaxX = Mathf.FloorToInt(maxX * inv);
                int cMinZ = Mathf.FloorToInt(minZ * inv);
                int cMaxZ = Mathf.FloorToInt(maxZ * inv);

                // Guard very large anomalies from flooding cell buckets
                if ((long)(cMaxX - cMinX + 1) * (cMaxZ - cMinZ + 1) > 4096L) continue;

                for (int cx = cMinX; cx <= cMaxX; cx++)
                {
                    for (int cz = cMinZ; cz <= cMaxZ; cz++)
                    {
                        long key = PackCell(cx, cz);
                        if (!cells.TryGetValue(key, out List<int> list))
                        {
                            list = new List<int>(4);
                            cells[key] = list;
                        }
                        list.Add(i);
                    }
                }
            }

            return new OsmBuildingSpatialIndex(cellSize, boxes, cells);
        }

        internal bool TryFindContainingBuilding(Vector3 pos, out OsmElementKind parentKind, out ulong parentOsmId)
        {
            parentKind = OsmElementKind.None;
            parentOsmId = 0UL;
            if (_boxes.Length == 0) return false;

            int cx = Mathf.FloorToInt(pos.x * _invCellSize);
            int cz = Mathf.FloorToInt(pos.z * _invCellSize);
            if (!_cells.TryGetValue(PackCell(cx, cz), out List<int> candidates))
            {
                return false;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                ref readonly BuildingBox box = ref _boxes[candidates[i]];
                if (pos.x < box.MinX || pos.x > box.MaxX || pos.z < box.MinZ || pos.z > box.MaxZ)
                    continue;

                if (OsmMultipolygonHelper.IsPointInPolygonXZ(pos, box.Footprint))
                {
                    parentKind = box.Kind;
                    parentOsmId = box.OsmId;
                    return true;
                }
            }

            return false;
        }

        private static long PackCell(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }
    }
}
