using System;
using System.Collections.Generic;
using Project.Runtime.MapData;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Builds realistic multi-species 3D urban trees (bark trunk/branches + Alpha-Clipped CC0 leaf clusters)
    /// and places them cleanly at:
    ///   1. Real OSM IRL tree nodes / tree_rows (data.Trees)
    ///   2. Infill trees inside OSM Parks / Forests / Gardens lacking tree tags
    ///   3. Boulevard street trees along wide Primary / Secondary sidewalks (>= 3.0 m)
    /// Chunked into 150 m spatial grid meshes under Environment/Trees for 60+ FPS performance & clean Clear().
    /// </summary>
    public class TreeScatterGenerator
    {
        private const float ChunkSize = 150.0f;

        private struct TreeInstance
        {
            public Vector3 Position;
            public float Height;
            public float Radius;
            public float YawRad;
            public int VariantIndex; // 0: Street broad, 1: Park canopy, 2: Lakeside willow, 3: Shrub/ornamental
            public Color FoliageTint;
        }

        private class ChunkMeshBuilder
        {
            public readonly List<Vector3> Vertices = new List<Vector3>(2048);
            public readonly List<Vector3> Normals = new List<Vector3>(2048);
            public readonly List<Vector2> Uvs = new List<Vector2>(2048);
            public readonly List<Color> Colors = new List<Color>(2048);
            public readonly List<int> BarkTris = new List<int>(1024);
            public readonly List<int> FoliageTris = new List<int>(2048);
        }

        private struct SpatialGrid
        {
            private readonly float _cell;
            private readonly Dictionary<(int, int), List<Vector2>> _map;

            public SpatialGrid(float cell)
            {
                _cell = cell;
                _map = new Dictionary<(int, int), List<Vector2>>();
            }

            public void Add(Vector2 p)
            {
                var key = (Mathf.FloorToInt(p.x / _cell), Mathf.FloorToInt(p.y / _cell));
                if (!_map.TryGetValue(key, out var list))
                {
                    list = new List<Vector2>();
                    _map[key] = list;
                }
                list.Add(p);
            }

            public bool HasNearby(Vector2 p, float minDist)
            {
                int rad = Mathf.CeilToInt(minDist / _cell);
                int cx = Mathf.FloorToInt(p.x / _cell);
                int cy = Mathf.FloorToInt(p.y / _cell);
                float minSq = minDist * minDist;

                for (int dx = -rad; dx <= rad; dx++)
                {
                    for (int dy = -rad; dy <= rad; dy++)
                    {
                        if (!_map.TryGetValue((cx + dx, cy + dy), out var list)) continue;
                        for (int i = 0; i < list.Count; i++)
                        {
                            if ((list[i] - p).sqrMagnitude < minSq) return true;
                        }
                    }
                }
                return false;
            }
        }

        public GameObject Generate(RoadNetworkData data, Transform envRoot)
        {
            if (data == null || envRoot == null) return null;

            var instances = CollectTreePlacements(data);
            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("Trees", "TreeChunk", instances, envRoot);
        }

        /// <summary>
        /// Places compact urban pocket trees at shallow roadside green spots (e.g. from StreetLotInfillGenerator.PocketGreenSpots),
        /// deduplicating within 3.5m into a PocketTrees child under envRoot.
        /// </summary>
        public GameObject GeneratePocketTrees(List<Vector3> spots, Transform envRoot)
        {
            if (spots == null || spots.Count == 0 || envRoot == null) return null;

            const float minSpacing = 3.5f;
            var grid = new SpatialGrid(minSpacing);
            var instances = new List<TreeInstance>(spots.Count);

            for (int i = 0; i < spots.Count; i++)
            {
                Vector3 spot = spots[i];
                Vector2 p2 = new Vector2(spot.x, spot.z);
                if (grid.HasNearby(p2, minSpacing)) continue;

                grid.Add(p2);
                int seed = unchecked(Mathf.RoundToInt(spot.x * 10f) * 73856093 ^ Mathf.RoundToInt(spot.z * 10f) * 19349663);
                var rng = new System.Random(seed);
                float height = 3.6f + (float)rng.NextDouble() * 1.8f;
                float radius = height * 0.38f;
                int variant = (Mathf.Abs(seed) % 2 == 0) ? 0 : 3;
                Vector3 pos = new Vector3(spot.x, spot.y, spot.z);
                instances.Add(MakeTreeInstance(pos, height, radius, seed, variant));
            }

            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("PocketTrees", "PocketTreeChunk", instances, envRoot);
        }

        private static GameObject BuildChunkedTreeObject(
            string rootName,
            string chunkPrefix,
            List<TreeInstance> instances,
            Transform envRoot)
        {
            var treesRoot = new GameObject(rootName);
            treesRoot.transform.SetParent(envRoot, false);

            Material barkMat = HanoiMaterialManager.GetTreeBarkMaterial();
            Material foliageMat = HanoiMaterialManager.GetTreeFoliageMaterial();

            var chunks = new Dictionary<(int, int), ChunkMeshBuilder>();
            foreach (var inst in instances)
            {
                var key = (Mathf.FloorToInt(inst.Position.x / ChunkSize), Mathf.FloorToInt(inst.Position.z / ChunkSize));
                if (!chunks.TryGetValue(key, out var chunk))
                {
                    chunk = new ChunkMeshBuilder();
                    chunks[key] = chunk;
                }
                AppendTreeGeometry(chunk, inst);
            }

            foreach (var kv in chunks)
            {
                var b = kv.Value;
                if (b.Vertices.Count == 0 || (b.BarkTris.Count == 0 && b.FoliageTris.Count == 0))
                    continue;

                var go = new GameObject($"{chunkPrefix}_{kv.Key.Item1}_{kv.Key.Item2}");
                go.transform.SetParent(treesRoot.transform, false);

                var mesh = new Mesh { name = $"{go.name}_Mesh" };
                if (b.Vertices.Count > 65000)
                {
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                }
                mesh.SetVertices(b.Vertices);
                mesh.SetNormals(b.Normals);
                mesh.SetUVs(0, b.Uvs);
                mesh.SetColors(b.Colors);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(b.BarkTris, 0);
                mesh.SetTriangles(b.FoliageTris, 1);
                mesh.RecalculateBounds();

                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;

                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = new[] { barkMat, foliageMat };
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mr.receiveShadows = true;
            }

            return treesRoot;
        }

        private static List<TreeInstance> CollectTreePlacements(RoadNetworkData data)
        {
            var result = new List<TreeInstance>(512);
            var treeGrid = new SpatialGrid(10.0f);

            // 1. Place explicit OSM trees (natural=tree & tree_row)
            if (data.Trees != null)
            {
                foreach (var t in data.Trees)
                {
                    if (t == null) continue;
                    Vector2 p2 = new Vector2(t.Position.x, t.Position.z);
                    if (IsOnRoadOrBuildingOrWater(p2, data, clearanceMargin: 0.35f)) continue;
                    if (treeGrid.HasNearby(p2, 2.4f)) continue;

                    treeGrid.Add(p2);
                    int vIdx = t.LeafType == TreeLeafType.Palm ? 3 : (t.Seed & 3) % 3;
                    result.Add(MakeTreeInstance(t.Position, t.HeightMeters, t.CanopyRadius, t.Seed, vIdx));
                }
            }

            // 2. Scatter park & forest canopy trees cleanly in green polygons without OSM tree density
            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                        continue;

                    if (area.Kind != LandAreaKind.Park &&
                        area.Kind != LandAreaKind.Forest &&
                        area.Kind != LandAreaKind.Garden &&
                        area.Kind != LandAreaKind.Campus)
                        continue;

                    ComputeBoundsXZ(area.OuterPolygonLocal, out float minX, out float maxX, out float minZ, out float maxZ);
                    float step = area.Kind == LandAreaKind.Forest ? 12.0f
                        : area.Kind == LandAreaKind.Campus ? 22.0f
                        : 16.0f;
                    float clearance = area.Kind == LandAreaKind.Campus ? 2.8f : 1.5f;
                    int idx = 0;

                    for (float z = minZ + step * 0.5f; z < maxZ - 2.0f; z += step)
                    {
                        for (float x = minX + step * 0.5f; x < maxX - 2.0f; x += step)
                        {
                            int seed = unchecked((int)(area.OsmId * 73856093UL ^ (ulong)(idx * 19349663)));
                            var rng = new System.Random(seed);
                            float jx = x + ((float)rng.NextDouble() - 0.5f) * step * 0.65f;
                            float jz = z + ((float)rng.NextDouble() - 0.5f) * step * 0.65f;
                            idx++;

                            Vector2 cand = new Vector2(jx, jz);
                            if (!IsPointInsideLandAreaXZ(cand, area)) continue;
                            if (IsOnRoadOrBuildingOrWater(cand, data, clearanceMargin: clearance)) continue;
                            if (treeGrid.HasNearby(cand, area.Kind == LandAreaKind.Campus ? 13.5f : 10.5f)) continue;

                            treeGrid.Add(cand);
                            float h = 6.5f + (float)rng.NextDouble() * 4.5f;
                            float r = h * 0.42f;
                            result.Add(MakeTreeInstance(new Vector3(jx, 0.02f, jz), h, r, seed, seed % 3));
                        }
                    }
                }
            }

            // 3. Boulevard trees on wide urban sidewalks (Primary / Secondary with 3.2m sidewalk)
            if (data.Segments != null)
            {
                var junctionCircles = BuildJunctionExclusionList(data);
                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                        continue;
                    if (seg.RoadClass != RoadClass.Primary &&
                        seg.RoadClass != RoadClass.Secondary &&
                        seg.RoadClass != RoadClass.Tertiary &&
                        seg.RoadClass != RoadClass.Trunk)
                        continue;

                    float walkOffset = seg.RoadClass == RoadClass.Tertiary ? 1.05f : 1.35f;
                    float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                    float rightOff = ((seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW) + walkOffset;
                    float leftOff = ((seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW) + walkOffset;

                    ScatterSidewalkTreesAlongSide(seg, +1f, rightOff, 18.0f, data, junctionCircles, treeGrid, result);
                    ScatterSidewalkTreesAlongSide(seg, -1f, leftOff, 18.0f, data, junctionCircles, treeGrid, result);
                }
            }

            return result;
        }

        private static void ScatterSidewalkTreesAlongSide(
            CanonicalRoadSegment seg,
            float sideSign,
            float lateralDist,
            float spacing,
            RoadNetworkData data,
            List<(Vector2 c, float rSq)> junctions,
            SpatialGrid treeGrid,
            List<TreeInstance> result)
        {
            float accum = spacing * 0.5f;
            int idx = 0;

            for (int i = 0; i < seg.Polyline.Length - 1; i++)
            {
                Vector3 a = seg.Polyline[i];
                Vector3 b = seg.Polyline[i + 1];
                Vector3 delta = b - a;
                delta.y = 0f;
                float len = delta.magnitude;
                if (len < 1f) continue;

                Vector3 fwd = delta / len;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                float d = spacing - accum;
                while (d <= len)
                {
                    Vector3 pos = Vector3.Lerp(a, b, d / len) + right * (sideSign * lateralDist);
                    pos.y = SidewalkAndKerbGenerator.KerbHeight;
                    Vector2 p2 = new Vector2(pos.x, pos.z);

                    bool nearJunc = false;
                    foreach (var jc in junctions)
                    {
                        if ((p2 - jc.c).sqrMagnitude < jc.rSq) { nearJunc = true; break; }
                    }

                    if (!nearJunc &&
                        !IsOnRoadOrBuildingOrWater(p2, data, clearanceMargin: 0.8f) &&
                        !treeGrid.HasNearby(p2, 11.0f))
                    {
                        treeGrid.Add(p2);
                        int seed = unchecked((int)(seg.SegmentId * 919L + idx * 313L + (sideSign > 0f ? 17 : 53)));
                        var rng = new System.Random(seed);
                        float h = 6.0f + (float)rng.NextDouble() * 3.0f;
                        result.Add(MakeTreeInstance(pos, h, h * 0.40f, seed, 0));
                    }

                    idx++;
                    d += spacing;
                }
                accum = len - (d - spacing);
            }
        }

        private static TreeInstance MakeTreeInstance(Vector3 pos, float height, float radius, int seed, int variant)
        {
            var rng = new System.Random(seed);
            Color cA = new Color(0.76f, 0.92f, 0.72f, 1f);
            Color cB = new Color(0.95f, 1.00f, 0.80f, 1f);
            return new TreeInstance
            {
                Position = pos,
                Height = Mathf.Clamp(height, 2.5f, 20f),
                Radius = Mathf.Clamp(radius, 1.2f, 6.0f),
                YawRad = (float)(rng.NextDouble() * Mathf.PI * 2.0),
                VariantIndex = variant,
                FoliageTint = Color.Lerp(cA, cB, (float)rng.NextDouble())
            };
        }

        private static void AppendTreeGeometry(ChunkMeshBuilder b, TreeInstance inst)
        {
            float h = inst.Height;
            float rCanopy = inst.Radius;
            float trunkH = h * 0.48f;
            float baseR = Mathf.Clamp(h * 0.032f, 0.12f, 0.36f);
            float topR = baseR * 0.55f;

            // 1. Trunk cylinder (6-sided, upright, smooth normals)
            AddTaperedBranch(b, inst.Position, inst.Position + Vector3.up * trunkH, baseR, topR, 6);

            // 2. 3 angled upper structural limbs
            float limbBaseY = trunkH * 0.72f;
            for (int k = 0; k < 3; k++)
            {
                float a = inst.YawRad + k * (Mathf.PI * 2f / 3f);
                Vector3 p0 = inst.Position + new Vector3(0f, limbBaseY, 0f);
                Vector3 dir = new Vector3(Mathf.Cos(a) * 0.55f, 0.83f, Mathf.Sin(a) * 0.55f).normalized;
                Vector3 p1 = p0 + dir * (h * 0.32f);
                AddTaperedBranch(b, p0, p1, topR * 0.85f, topR * 0.35f, 4);
            }

            // 3. Crossed & tilted leaf clusters around canopy crown (16 cards per tree = rich 3D silhouette)
            Vector3 crownCenter = inst.Position + Vector3.up * (h * 0.68f);
            int cards = inst.VariantIndex == 2 ? 18 : 14;
            for (int c = 0; c < cards; c++)
            {
                float frac = (c + 0.5f) / cards;
                float phi = Mathf.Acos(1f - 2f * Mathf.Min(0.88f, frac * 0.85f));
                float theta = inst.YawRad + c * 2.3999632f; // golden angle spiral

                Vector3 offset = new Vector3(
                    Mathf.Sin(phi) * Mathf.Cos(theta) * rCanopy * 0.52f,
                    Mathf.Cos(phi) * (h * 0.24f),
                    Mathf.Sin(phi) * Mathf.Sin(theta) * rCanopy * 0.52f);

                if (inst.VariantIndex == 2) offset.y -= 0.18f * h * 0.25f; // weeping willow droop

                Vector3 cardCenter = crownCenter + offset;
                float cardSize = rCanopy * (0.95f + 0.25f * Mathf.Sin(c * 1.7f));
                float shade = Mathf.Lerp(0.76f, 1.08f, Mathf.Clamp01((cardCenter.y - (inst.Position.y + trunkH * 0.6f)) / (h * 0.55f)));
                Color cardCol = inst.FoliageTint * shade;
                cardCol.a = 1f;

                Vector3 upTilt = (offset.normalized + Vector3.up * 0.6f).normalized;
                AddCrossedLeafCard(b, cardCenter, cardSize, theta + c * 0.7f, upTilt, cardCol);
            }
        }

        private static void AddTaperedBranch(ChunkMeshBuilder b, Vector3 p0, Vector3 p1, float r0, float r1, int sides)
        {
            Vector3 axis = (p1 - p0);
            float len = axis.magnitude;
            if (len < 0.05f) return;
            axis /= len;

            Vector3 refV = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 u = Vector3.Cross(axis, refV).normalized;
            Vector3 v = Vector3.Cross(axis, u).normalized;

            int baseIdx = b.Vertices.Count;
            for (int i = 0; i <= sides; i++)
            {
                float ang = (i % sides) * (Mathf.PI * 2f / sides);
                Vector3 rad = Mathf.Cos(ang) * u + Mathf.Sin(ang) * v;
                float uTex = i / (float)sides;

                b.Vertices.Add(p0 + rad * r0);
                b.Normals.Add(rad);
                b.Uvs.Add(new Vector2(uTex, 0f));
                b.Colors.Add(Color.white);

                b.Vertices.Add(p1 + rad * r1);
                b.Normals.Add(rad);
                b.Uvs.Add(new Vector2(uTex, len * 0.4f));
                b.Colors.Add(Color.white);
            }

            for (int i = 0; i < sides; i++)
            {
                int a = baseIdx + i * 2;
                int c = a + 2;
                b.BarkTris.Add(a); b.BarkTris.Add(a + 1); b.BarkTris.Add(c);
                b.BarkTris.Add(a + 1); b.BarkTris.Add(c + 1); b.BarkTris.Add(c);
            }
        }

        private static void AddCrossedLeafCard(ChunkMeshBuilder b, Vector3 center, float size, float yaw, Vector3 normalHint, Color col)
        {
            float hs = size * 0.5f;
            Vector3 right = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw)) * hs;
            Vector3 up = Vector3.Cross(right, normalHint).normalized * hs;
            if (up.sqrMagnitude < 0.01f) up = Vector3.up * hs;
            Vector3 n = normalHint;

            int idx = b.Vertices.Count;
            b.Vertices.Add(center - right - up);
            b.Vertices.Add(center + right - up);
            b.Vertices.Add(center + right + up);
            b.Vertices.Add(center - right + up);

            for (int k = 0; k < 4; k++)
            {
                b.Normals.Add(n);
                b.Colors.Add(col);
            }
            b.Uvs.Add(new Vector2(0f, 0f));
            b.Uvs.Add(new Vector2(1f, 0f));
            b.Uvs.Add(new Vector2(1f, 1f));
            b.Uvs.Add(new Vector2(0f, 1f));

            b.FoliageTris.Add(idx); b.FoliageTris.Add(idx + 2); b.FoliageTris.Add(idx + 1);
            b.FoliageTris.Add(idx); b.FoliageTris.Add(idx + 3); b.FoliageTris.Add(idx + 2);
        }

        private static bool IsOnRoadOrBuildingOrWater(Vector2 p, RoadNetworkData data, float clearanceMargin)
        {
            if (data.Segments != null)
            {
                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                    float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                    float rightExt = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                    float leftExt = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                    // For drivable roads, add full clearance so trees never clip into lanes/curbs
                    float margin = seg.RoadClass.IsDriveable() ? Mathf.Max(0.75f, clearanceMargin) : clearanceMargin;

                    for (int i = 0; i < seg.Polyline.Length - 1; i++)
                    {
                        Vector2 a = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                        Vector2 b = new Vector2(seg.Polyline[i + 1].x, seg.Polyline[i + 1].z);
                        Vector2 ab = b - a;
                        float lSq = ab.sqrMagnitude;
                        if (lSq < 1e-6f) continue;

                        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lSq);
                        Vector2 proj = a + ab * t;
                        Vector2 diff = p - proj;
                        float len = Mathf.Sqrt(lSq);
                        Vector2 fwd = ab / len;
                        Vector2 trueRight = new Vector2(fwd.y, -fwd.x);
                        float lat = Vector2.Dot(diff, trueRight);
                        float alongErr = (p - proj - trueRight * lat).magnitude;

                        if (alongErr <= margin && lat >= -(leftExt + margin) && lat <= (rightExt + margin))
                            return true;
                    }
                }
            }

            // Exclude intersection hubs scaled to the widest incoming road so large junctions stay clear of trees
            if (data.Junctions != null)
            {
                foreach (var j in data.Junctions)
                {
                    if (j == null || j.Layer != 0 || j.ConnectedSegmentIds == null || j.ConnectedSegmentIds.Count < 2)
                        continue;
                    float maxHalf = 4.5f;
                    foreach (var sid in j.ConnectedSegmentIds)
                    {
                        if (data.TryGetSegment(sid, out var s))
                        {
                            maxHalf = Mathf.Max(maxHalf, (s.TotalWidth > 0f ? s.TotalWidth : 7.0f) * 0.65f);
                        }
                    }
                    float r = maxHalf + 3.5f + clearanceMargin;
                    Vector2 jc = new Vector2(j.Position.x, j.Position.z);
                    if ((p - jc).sqrMagnitude <= r * r) return true;
                }
            }

            // Exclude wide paved road aprons (area:highway) and parking lots
            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || (area.Kind != LandAreaKind.RoadArea && area.Kind != LandAreaKind.Parking))
                        continue;
                    if (area.OuterPolygonLocal != null && IsPointInPolygonXZ(p, area.OuterPolygonLocal))
                        return true;
                }
            }

            if (data.WaterBodies != null)
            {
                foreach (var wb in data.WaterBodies)
                {
                    if (wb == null) continue;
                    if (wb.IsArea && wb.OuterPolygonLocal != null && IsPointInPolygonXZ(p, wb.OuterPolygonLocal))
                    {
                        bool onIsland = false;
                        if (wb.InnerHoles != null)
                        {
                            foreach (var hole in wb.InnerHoles)
                            {
                                if (hole?.Points != null && IsPointInPolygonXZ(p, hole.Points))
                                {
                                    onIsland = true;
                                    break;
                                }
                            }
                        }
                        if (!onIsland) return true;
                    }
                    else if (!wb.IsArea && wb.CenterlineLocal != null)
                    {
                        float hwSq = (wb.Width * 0.5f + clearanceMargin) * (wb.Width * 0.5f + clearanceMargin);
                        for (int i = 0; i < wb.CenterlineLocal.Length - 1; i++)
                        {
                            Vector2 a = new Vector2(wb.CenterlineLocal[i].x, wb.CenterlineLocal[i].z);
                            Vector2 b = new Vector2(wb.CenterlineLocal[i + 1].x, wb.CenterlineLocal[i + 1].z);
                            if (DistPointSegmentSq(p, a, b) <= hwSq) return true;
                        }
                    }
                }
            }

            if (data.Buildings != null)
            {
                foreach (var bld in data.Buildings)
                {
                    if (bld?.FootprintLocal == null || bld.FootprintLocal.Length < 3) continue;
                    if (IsPointInPolygonXZ(p, bld.FootprintLocal)) return true;
                }
            }

            return false;
        }

        private static bool IsPointInsideLandAreaXZ(Vector2 p, CanonicalLandArea area)
        {
            if (!IsPointInPolygonXZ(p, area.OuterPolygonLocal)) return false;
            if (area.InnerHoles != null)
            {
                foreach (var hole in area.InnerHoles)
                {
                    if (hole?.Points != null && IsPointInPolygonXZ(p, hole.Points)) return false;
                }
            }
            return true;
        }

        private static List<(Vector2 c, float rSq)> BuildJunctionExclusionList(RoadNetworkData data)
        {
            var list = new List<(Vector2, float)>();
            if (data.Junctions == null) return list;
            foreach (var j in data.Junctions)
            {
                if (j == null || j.Layer != 0) continue;
                list.Add((new Vector2(j.Position.x, j.Position.z), 10f * 10f));
            }
            return list;
        }

        private static void ComputeBoundsXZ(Vector3[] ring, out float minX, out float maxX, out float minZ, out float maxZ)
        {
            minX = float.MaxValue; maxX = float.MinValue;
            minZ = float.MaxValue; maxZ = float.MinValue;
            foreach (var p in ring)
            {
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
        }

        private static bool IsPointInPolygonXZ(Vector2 p, Vector3[] poly)
        {
            if (poly == null || poly.Length < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].z > p.y) != (poly[j].z > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].z) / ((poly[j].z - poly[i].z) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static float DistPointSegmentSq(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lSq = ab.sqrMagnitude;
            if (lSq < 1e-6f) return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lSq);
            Vector2 proj = a + ab * t;
            return (p - proj).sqrMagnitude;
        }
    }
}
