using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using Project.Runtime.MapData;
using Poly2Tri;

namespace Project.Editor
{
    public enum BuildingStyleMode
    {
        HanoiHybrid = 0,
        HanoiProceduralOnly = 1,
        LegacySolidColors = 2
    }

    /// <summary>
    /// Procedural & Hybrid 3D building generator for OSM2Unity.
    /// Supports:
    ///  1. HanoiHybrid (default): matches rectangular urban footprints to the 72-variant Hanoi tube-house
    ///     3D prefab library oriented toward the nearest street, and builds detailed trim-sheet / facade-grid
    ///     procedural meshes (Hanoi/Building shader) for irregular polygons and multi-story buildings.
    ///  2. HanoiProceduralOnly: builds trim-sheet / facade-grid procedural meshes for every footprint.
    ///  3. LegacySolidColors: original OSM2Unity solid-color extrusion fallback.
    /// </summary>
    public class BuildingGeometryGenerator
    {
        public bool GenerateColliders = true;
        public bool TwoSidedWalls = true;
        public BuildingStyleMode StyleMode = BuildingStyleMode.HanoiHybrid;
        public float BaseElevationY = 0.0f;
        public IReadOnlyList<CanonicalRoadSegment> RoadSegments { get; set; }

        private Material[] _wallMaterials;
        private int[] _colorWeights;
        private int _totalWeight;
        private Material _greyMat;
        private Material _roofMat;
        private Material _hanoiKitMat;

        private struct Obb2D
        {
            public Vector2 Center;
            public Vector2 AxisU;
            public Vector2 AxisV;
            public float SizeU;
            public float SizeV;
            public float Area => SizeU * SizeV;
        }

        public BuildingGeometryGenerator()
        {
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            _colorWeights = new int[] { 7, 5, 1, 7, 1, 1, 3, 10 };
            _totalWeight = 35;

            var beigeMat = LoadLegacyMaterial("Beige", new Color(0.85f, 0.82f, 0.75f));
            var brownMat = LoadLegacyMaterial("Brown", new Color(0.55f, 0.42f, 0.32f));
            var creamMat = LoadLegacyMaterial("Cream", new Color(0.95f, 0.92f, 0.85f));
            _greyMat = LoadLegacyMaterial("Grey", new Color(0.60f, 0.60f, 0.65f));
            var peachMat = LoadLegacyMaterial("Peach", new Color(0.93f, 0.78f, 0.70f));
            var pinkMat = LoadLegacyMaterial("Pink", new Color(0.90f, 0.75f, 0.75f));
            var redMat = LoadLegacyMaterial("Red", new Color(0.75f, 0.35f, 0.30f));
            var whiteMat = LoadLegacyMaterial("White Wall", new Color(0.92f, 0.92f, 0.92f));

            _wallMaterials = new Material[]
            {
                beigeMat, brownMat, creamMat, _greyMat, peachMat, pinkMat, redMat, whiteMat
            };

            _roofMat = LoadLegacyMaterial("Roof", new Color(0.40f, 0.25f, 0.20f));
        }

        private Material GetKitMaterial()
        {
            if (_hanoiKitMat == null)
            {
                _hanoiKitMat = HanoiMaterialManager.GetKitMaterial();
            }
            return _hanoiKitMat;
        }

        private Material LoadLegacyMaterial(string name, Color fallbackColor)
        {
            Material mat = Resources.Load<Material>(name);
            if (mat == null)
                mat = AssetDatabase.LoadAssetAtPath<Material>($"Packages/com.irt.osm2unity/Editor/Resources/{name}.mat");
            if (mat == null)
                mat = AssetDatabase.LoadAssetAtPath<Material>($"Assets/Project/Materials/{name}.mat");
            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;
            if (mat != null && isUrp && mat.shader != null && mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase))
            {
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
                mat = null;
            }
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Diffuse");
                mat = new Material(shader) { name = name, color = fallbackColor };
            }
            return mat;
        }

        public void GenerateBuildings(IList<CanonicalBuilding> buildings, Transform parent)
        {
            if (buildings == null || buildings.Count == 0 || parent == null) return;

            for (int i = 0; i < buildings.Count; i++)
            {
                var building = buildings[i];
                if (building == null || building.FootprintLocal == null || building.FootprintLocal.Length < 3)
                    continue;

                try
                {
                    GenerateSingleBuilding(building, parent);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[BuildingGeometryGenerator] Failed to generate building {building.OsmWayId}: {ex.Message}");
                }
            }
        }

        public GameObject GenerateSingleBuilding(CanonicalBuilding building, Transform parent)
        {
            if (building == null || building.FootprintLocal == null || building.FootprintLocal.Length < 3)
                return null;

            if (StyleMode == BuildingStyleMode.LegacySolidColors)
            {
                return GenerateLegacySolidBuilding(building, parent);
            }

            Vector3 center = building.Center;
            center.y = BaseElevationY;

            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            // Deduplicate closing vertex if footprint repeats the start point
            var cleanPts = CleanFootprint(building.FootprintLocal);
            if (cleanPts.Length < 3) return null;

            float polyArea = Mathf.Abs(ComputeSignedAreaXZ(cleanPts));
            Obb2D obb = ComputeMinimumAreaObb(cleanPts);
            float rectangularity = obb.Area > 0.1f ? Mathf.Clamp01(polyArea / obb.Area) : 0f;
            Vector2 nearestRoadDir = FindNearestRoadDirection(new Vector2(center.x, center.z), obb);

            if (StyleMode == BuildingStyleMode.HanoiHybrid)
            {
                var prefabGo = TryGenerateTubeHouseFromFootprint(building, objName, obb, rectangularity, nearestRoadDir, parent);
                if (prefabGo != null)
                {
                    return prefabGo;
                }
            }

            return GenerateHanoiProceduralBuilding(building, objName, cleanPts, center, polyArea, nearestRoadDir, parent);
        }

        // ------------------------------------------------------------------ Hybrid Tube-House Matching
        private GameObject TryGenerateTubeHouseFromFootprint(
            CanonicalBuilding building,
            string objName,
            Obb2D obb,
            float rectangularity,
            Vector2 nearestRoadDir,
            Transform parent)
        {
            if (rectangularity < 0.80f || building.BuildingLevels > 7.5f)
                return null;

            // Determine which OBB axis faces the road
            float dotU = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisU));
            float dotV = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisV));

            Vector2 facadeDir2D;
            float frontage;
            float lotDepth;

            if (dotU >= dotV)
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisU) >= 0f ? obb.AxisU : -obb.AxisU;
                frontage = obb.SizeV;
                lotDepth = obb.SizeU;
            }
            else
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisV) >= 0f ? obb.AxisV : -obb.AxisV;
                frontage = obb.SizeU;
                lotDepth = obb.SizeV;
            }

            // Tube house dimensions check
            if (frontage < 2.8f || frontage > 7.5f || lotDepth < 5.5f || lotDepth > 22.0f)
                return null;

            var library = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
            var tubes = library.Where(v => v != null && v.type == "tube").ToList();
            if (tubes.Count == 0) return null;

            int targetFloors = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(2f, building.BuildingLevels)), 2, 5);
            var buckets = tubes.Select(v => v.depth).ToArray();
            var range = tubes[0].depthScale;
            var fit = TubeHousePicker.FitDepth(buckets, lotDepth, range);

            int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
            var candidates = tubes.Where(v => Mathf.Approximately(v.depth, fit.bucket)).ToList();
            if (candidates.Count == 0) candidates = tubes;

            // Prefer matching floor count
            int bestFloorDiff = candidates.Min(v => Mathf.Abs(v.floors - targetFloors));
            var floorMatches = candidates.Where(v => Mathf.Abs(v.floors - targetFloors) <= bestFloorDiff).ToList();
            var chosen = floorMatches[hash % floorMatches.Count];

            float scaleX = frontage / Mathf.Max(chosen.frontage, 0.1f);
            float scaleZ = fit.scale;

            Mesh mesh = HanoiMaterialManager.BuildTwoSubmeshVariantMesh(chosen, scaleX, scaleZ);
            if (mesh == null) return null;

            // Pivot of tube-house prefabs is at the center of the front facade on the ground
            Vector2 facadeOrigin2D = obb.Center + facadeDir2D * (lotDepth * 0.5f);
            Vector3 worldPos = new Vector3(facadeOrigin2D.x, BaseElevationY, facadeOrigin2D.y);
            Quaternion worldRot = Quaternion.LookRotation(new Vector3(facadeDir2D.x, 0f, facadeDir2D.y), Vector3.up);

            // Encode house world position into UV2 for consistent Hanoi/Building shader seeding
            int vCount = mesh.vertexCount;
            var uv2 = new Vector4[vCount];
            Vector4 seedVal = new Vector4(worldPos.x, worldPos.y, worldPos.z, 2.0f);
            for (int i = 0; i < vCount; i++) uv2[i] = seedVal;
            mesh.SetUVs(2, uv2);

            var go = new GameObject(objName);
            go.transform.SetPositionAndRotation(worldPos, worldRot);
            go.transform.SetParent(parent, true);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            Material kitMat = GetKitMaterial();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[] { kitMat, kitMat };

            if (GenerateColliders)
            {
                var col = go.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }

            return go;
        }

        // ------------------------------------------------------------------ Hanoi Procedural Trim/Facade Building
        private GameObject GenerateHanoiProceduralBuilding(
            CanonicalBuilding building,
            string objName,
            Vector3[] cleanPts,
            Vector3 center,
            float polyArea,
            Vector2 nearestRoadDir,
            Transform parent)
        {
            int n = cleanPts.Length;
            Vector3[] localBase = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                localBase[i] = new Vector3(cleanPts[i].x - center.x, 0f, cleanPts[i].z - center.z);
            }
            EnsureCounterClockwiseXZ(localBase);

            float height = Mathf.Max(3.6f, building.Height);
            int levels = Mathf.Max(1, Mathf.RoundToInt(building.BuildingLevels));
            if (levels == 1 && height >= 6.0f) levels = Mathf.Max(2, Mathf.RoundToInt(height / 3.3f));

            bool isTower = levels > 4 || polyArea > 180.0f
                           || string.Equals(building.BuildingType, "apartments", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "commercial", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "office", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "hospital", StringComparison.OrdinalIgnoreCase);

            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv0 = new List<Vector2>();
            var uv1 = new List<Vector2>(); // FacadeUV for towers
            var uv2 = new List<Vector4>(); // Per-house world position seed
            var colors = new List<Color>();
            var wallIndices = new List<int>();
            var roofIndices = new List<int>();

            Vector4 seedPos = new Vector4(center.x, center.y, center.z, 2.0f);
            uint hash = (uint)(building.OsmWayId ^ (building.OsmWayId >> 17));

            if (isTower)
            {
                BuildTowerWalls(
                    localBase, height, building.BuildingType, hash, seedPos,
                    vertices, normals, uv0, uv1, uv2, colors, wallIndices);
            }
            else
            {
                BuildTubeStyleProceduralWalls(
                    localBase, height, levels, nearestRoadDir, hash, seedPos,
                    vertices, normals, uv0, uv1, uv2, colors, wallIndices);
            }

            // Build Roof (Submesh 1)
            bool isGabled = string.Equals(building.RoofShape, "gabled", StringComparison.OrdinalIgnoreCase) && n == 4;
            if (isGabled)
            {
                Color roofTint = (hash & 1) == 0
                    ? new Color(0.62f, 0.17f, 0.11f, 0f)   // Hanoi red tiles
                    : new Color(0.18f, 0.34f, 0.54f, 0f);  // Hanoi blue corrugated iron
                BuildHanoiGabledRoof(
                    localBase, height, roofTint, seedPos,
                    vertices, normals, uv0, uv1, uv2, colors, roofIndices);
            }
            else
            {
                BuildHanoiFlatRoof(
                    localBase, height, isTower, seedPos,
                    vertices, normals, uv0, uv1, uv2, colors, wallIndices, roofIndices);
            }

            Mesh mesh = new Mesh
            {
                name = $"{objName}_Mesh",
                indexFormat = vertices.Count > 65000
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.subMeshCount = 2;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetUVs(2, uv2);
            mesh.SetColors(colors);
            mesh.SetTriangles(wallIndices, 0);
            mesh.SetTriangles(roofIndices, 1);
            mesh.RecalculateBounds();

            var go = new GameObject(objName);
            go.transform.position = center;
            go.transform.SetParent(parent, true);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            Material kitMat = GetKitMaterial();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[] { kitMat, kitMat };

            if (GenerateColliders)
            {
                var col = go.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }

            return go;
        }

        private static void BuildTowerWalls(
            Vector3[] localBase,
            float height,
            string buildingType,
            uint hash,
            Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> indices)
        {
            HanoiTrimRegions.Region style = PickTowerStyle(buildingType, hash);
            Rect gridRect = HanoiTrimRegions.GetUvRect(style);
            Color gridCol = HanoiTrimRegions.GetVertexColor(style);

            Rect plinthRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Concrete);
            Color plinthCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Concrete);

            int n = localBase.Length;
            float plinthY = -0.35f;

            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.1f) continue;

                Vector3 edge = (p2 - p1) / wallLen;
                // CCW polygon in XZ -> outward normal is Cross(up, edge)
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;

                // Plinth strip (-0.35..0)
                AddOutwardQuad(
                    p1 + Vector3.up * plinthY, p2 + Vector3.up * plinthY,
                    p1, p2,
                    outNorm, plinthRect, Vector2.zero, Vector2.zero, seedPos, plinthCol,
                    vertices, normals, uv0, uv1, uv2, colors, indices);

                // Facade Grid body (0..height): UV1 = object metres from wall quad centre
                float halfW = wallLen * 0.5f;
                float halfH = height * 0.5f;
                AddOutwardQuad(
                    p1, p2,
                    p1 + Vector3.up * height, p2 + Vector3.up * height,
                    outNorm, gridRect,
                    new Vector2(-halfW, -halfH), new Vector2(halfW, halfH),
                    seedPos, gridCol,
                    vertices, normals, uv0, uv1, uv2, colors, indices);
            }
        }

        private static HanoiTrimRegions.Region PickTowerStyle(string buildingType, uint hash)
        {
            if (string.Equals(buildingType, "office", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "commercial", StringComparison.OrdinalIgnoreCase))
            {
                return (hash & 1) == 0 ? HanoiTrimRegions.Region.GridCurtain : HanoiTrimRegions.Region.GridStripe;
            }
            if (string.Equals(buildingType, "university", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "civic", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "hospital", StringComparison.OrdinalIgnoreCase))
            {
                return HanoiTrimRegions.Region.GridPunched;
            }
            if (string.Equals(buildingType, "apartments", StringComparison.OrdinalIgnoreCase))
            {
                return (hash % 3 == 0) ? HanoiTrimRegions.Region.GridPunched : HanoiTrimRegions.Region.GridResLoggia;
            }

            switch (hash % 4)
            {
                case 0: return HanoiTrimRegions.Region.GridResLoggia;
                case 1: return HanoiTrimRegions.Region.GridPunched;
                case 2: return HanoiTrimRegions.Region.GridStripe;
                default: return HanoiTrimRegions.Region.GridCurtain;
            }
        }

        private static void BuildTubeStyleProceduralWalls(
            Vector3[] localBase,
            float height,
            int levels,
            Vector2 nearestRoadDir,
            uint hash,
            Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> indices)
        {
            Rect plasterRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Plaster);
            Color plasterCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Plaster);

            Rect corniceRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Cornice);
            Color corniceCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Cornice);

            Rect concreteRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Concrete);
            Color concreteCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Concrete);

            Rect glassWinRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.GlassWin);
            Color glassWinCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.GlassWin);

            Rect shutterRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Shutter);
            Color shutterCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Shutter);

            HanoiTrimRegions.Region[] groundDoorPool =
            {
                HanoiTrimRegions.Region.FoldGate,
                HanoiTrimRegions.Region.Roller,
                HanoiTrimRegions.Region.WoodDoor,
                HanoiTrimRegions.Region.Interior
            };

            int n = localBase.Length;
            float floorH = height / levels;
            float plinthY = -0.35f;

            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.1f) continue;

                Vector3 edge = (p2 - p1) / wallLen;
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;
                Vector2 out2D = new Vector2(outNorm.x, outNorm.z);

                bool isFacade = Vector2.Dot(out2D, nearestRoadDir) > 0.4f;

                // Plinth
                AddOutwardQuad(
                    p1 + Vector3.up * plinthY, p2 + Vector3.up * plinthY,
                    p1, p2,
                    outNorm, concreteRect, Vector2.zero, Vector2.zero, seedPos, concreteCol,
                    vertices, normals, uv0, uv1, uv2, colors, indices);

                int bays = Mathf.Max(1, Mathf.RoundToInt(wallLen / 4.0f));
                float bayLen = wallLen / bays;

                for (int lvl = 0; lvl < levels; lvl++)
                {
                    float y0 = lvl * floorH;
                    float y1 = (lvl + 1) * floorH;
                    float corniceH = Mathf.Min(0.18f, floorH * 0.06f);
                    float yBodyTop = y1 - corniceH;

                    for (int b = 0; b < bays; b++)
                    {
                        Vector3 b0 = Vector3.Lerp(p1, p2, (float)b / bays);
                        Vector3 b1 = Vector3.Lerp(p1, p2, (float)(b + 1) / bays);
                        uint cellHash = hash ^ (uint)(i * 73856093 ^ lvl * 19349663 ^ b * 83492791);

                        if (isFacade && bayLen >= 2.2f)
                        {
                            if (lvl == 0)
                            {
                                // Ground floor facade: door/shopfront + plaster frame + optional shop sign
                                var gfType = groundDoorPool[(cellHash) % (uint)groundDoorPool.Length];
                                Rect doorRect = HanoiTrimRegions.GetUvRect(gfType);
                                Color doorCol = HanoiTrimRegions.GetVertexColor(gfType);

                                float doorTopY = Mathf.Min(y0 + 2.75f, yBodyTop - 0.15f);
                                EmitFramedPanel(
                                    b0, b1, y0, yBodyTop, outNorm,
                                    0.15f, 0.85f, y0, doorTopY,
                                    plasterRect, plasterCol, doorRect, doorCol,
                                    seedPos, vertices, normals, uv0, uv1, uv2, colors, indices);

                                // Optional Vietnamese storefront sign above door
                                if (gfType == HanoiTrimRegions.Region.Interior && yBodyTop - doorTopY >= 0.45f)
                                {
                                    var signReg = (cellHash & 1) == 0 ? HanoiTrimRegions.Region.SignA : HanoiTrimRegions.Region.SignB;
                                    Rect signRect = HanoiTrimRegions.GetUvRect(signReg);
                                    Color signCol = HanoiTrimRegions.GetVertexColor(signReg);
                                    Vector3 s0 = Vector3.Lerp(b0, b1, 0.12f) + Vector3.up * (doorTopY + 0.05f) + outNorm * 0.03f;
                                    Vector3 s1 = Vector3.Lerp(b0, b1, 0.88f) + Vector3.up * (doorTopY + 0.05f) + outNorm * 0.03f;
                                    AddOutwardQuad(
                                        s0, s1,
                                        s0 + Vector3.up * (yBodyTop - doorTopY - 0.10f),
                                        s1 + Vector3.up * (yBodyTop - doorTopY - 0.10f),
                                        outNorm, signRect, Vector2.zero, Vector2.zero, seedPos, signCol,
                                        vertices, normals, uv0, uv1, uv2, colors, indices);
                                }
                            }
                            else
                            {
                                // Upper floor facade: plaster wall + window (glass or green shutter)
                                bool useShutter = (cellHash % 3) == 0;
                                Rect winRect = useShutter ? shutterRect : glassWinRect;
                                Color winCol = useShutter ? shutterCol : glassWinCol;

                                float sillY = y0 + floorH * 0.27f;
                                float headY = y0 + floorH * 0.78f;
                                EmitFramedPanel(
                                    b0, b1, y0, yBodyTop, outNorm,
                                    0.24f, 0.76f, sillY, headY,
                                    plasterRect, plasterCol, winRect, winCol,
                                    seedPos, vertices, normals, uv0, uv1, uv2, colors, indices);
                            }
                        }
                        else if (!isFacade && bayLen >= 3.0f && lvl > 0 && (cellHash % 3) == 0)
                        {
                            // Occasional side window
                            float sillY = y0 + floorH * 0.30f;
                            float headY = y0 + floorH * 0.72f;
                            EmitFramedPanel(
                                b0, b1, y0, yBodyTop, outNorm,
                                0.35f, 0.65f, sillY, headY,
                                plasterRect, plasterCol, glassWinRect, glassWinCol,
                                seedPos, vertices, normals, uv0, uv1, uv2, colors, indices);
                        }
                        else
                        {
                            // Blank plaster wall
                            AddOutwardQuad(
                                b0 + Vector3.up * y0, b1 + Vector3.up * y0,
                                b0 + Vector3.up * yBodyTop, b1 + Vector3.up * yBodyTop,
                                outNorm, plasterRect, Vector2.zero, Vector2.zero, seedPos, plasterCol,
                                vertices, normals, uv0, uv1, uv2, colors, indices);
                        }
                    }

                    // Floor cornice band
                    AddOutwardQuad(
                        p1 + Vector3.up * yBodyTop, p2 + Vector3.up * yBodyTop,
                        p1 + Vector3.up * y1, p2 + Vector3.up * y1,
                        outNorm, corniceRect, Vector2.zero, Vector2.zero, seedPos, corniceCol,
                        vertices, normals, uv0, uv1, uv2, colors, indices);
                }
            }
        }

        private static void EmitFramedPanel(
            Vector3 b0, Vector3 b1, float yBot, float yTop, Vector3 outNorm,
            float uMin, float uMax, float panelBot, float panelTop,
            Rect wallRect, Color wallCol, Rect panelRect, Color panelCol,
            Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> indices)
        {
            Vector3 pL = Vector3.Lerp(b0, b1, uMin);
            Vector3 pR = Vector3.Lerp(b0, b1, uMax);

            // Left jamb
            AddOutwardQuad(b0 + Vector3.up * yBot, pL + Vector3.up * yBot, b0 + Vector3.up * yTop, pL + Vector3.up * yTop,
                outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, vertices, normals, uv0, uv1, uv2, colors, indices);
            // Right jamb
            AddOutwardQuad(pR + Vector3.up * yBot, b1 + Vector3.up * yBot, pR + Vector3.up * yTop, b1 + Vector3.up * yTop,
                outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, vertices, normals, uv0, uv1, uv2, colors, indices);
            // Sill below panel
            if (panelBot > yBot + 0.02f)
            {
                AddOutwardQuad(pL + Vector3.up * yBot, pR + Vector3.up * yBot, pL + Vector3.up * panelBot, pR + Vector3.up * panelBot,
                    outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, vertices, normals, uv0, uv1, uv2, colors, indices);
            }
            // Header above panel
            if (yTop > panelTop + 0.02f)
            {
                AddOutwardQuad(pL + Vector3.up * panelTop, pR + Vector3.up * panelTop, pL + Vector3.up * yTop, pR + Vector3.up * yTop,
                    outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, vertices, normals, uv0, uv1, uv2, colors, indices);
            }
            // Center door/window panel
            AddOutwardQuad(pL + Vector3.up * panelBot, pR + Vector3.up * panelBot, pL + Vector3.up * panelTop, pR + Vector3.up * panelTop,
                outNorm, panelRect, Vector2.zero, Vector2.zero, seedPos, panelCol, vertices, normals, uv0, uv1, uv2, colors, indices);
        }

        private static void BuildHanoiFlatRoof(
            Vector3[] localBase,
            float height,
            bool isTower,
            Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> wallIndices,
            List<int> roofIndices)
        {
            int n = localBase.Length;
            if (n < 3) return;

            var roofReg = isTower ? HanoiTrimRegions.Region.Concrete : HanoiTrimRegions.Region.Rooftop;
            Rect roofRect = HanoiTrimRegions.GetUvRect(roofReg);
            Color roofCol = HanoiTrimRegions.GetVertexColor(roofReg);

            // Add subtle parapet rim on the roof perimeter (submesh 0)
            Rect parapetRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Plaster);
            Color parapetCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Plaster);
            float parapetH = 0.42f;
            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float len = Vector3.Distance(p1, p2);
                if (len < 0.1f) continue;
                Vector3 edge = (p2 - p1) / len;
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;

                AddOutwardQuad(
                    p1 + Vector3.up * height, p2 + Vector3.up * height,
                    p1 + Vector3.up * (height + parapetH), p2 + Vector3.up * (height + parapetH),
                    outNorm, parapetRect, Vector2.zero, Vector2.zero, seedPos, parapetCol,
                    vertices, normals, uv0, uv1, uv2, colors, wallIndices);
            }

            // Triangulate roof cap (submesh 1) using Poly2Tri
            var polyPoints = new List<PolygonPoint>(n);
            var filteredPoints = new List<Vector3>(n);
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;

            for (int i = 0; i < n; i++)
            {
                Vector3 p = localBase[i];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;

                if (filteredPoints.Count > 0 && Vector2.Distance(new Vector2(p.x, p.z), new Vector2(filteredPoints[filteredPoints.Count - 1].x, filteredPoints[filteredPoints.Count - 1].z)) < 0.1f)
                    continue;
                filteredPoints.Add(p);
                polyPoints.Add(new PolygonPoint(p.x, p.z));
            }
            float spanX = Mathf.Max(maxX - minX, 0.1f);
            float spanZ = Mathf.Max(maxZ - minZ, 0.1f);
            float roofY = height + parapetH * 0.25f;

            bool triangulated = false;
            if (polyPoints.Count >= 3)
            {
                try
                {
                    var polygon = new Polygon(polyPoints);
                    var tcx = new DTSweepContext();
                    tcx.PrepareTriangulation(polygon);
                    DTSweep.Triangulate(tcx);

                    if (polygon.Triangles != null && polygon.Triangles.Count > 0)
                    {
                        var vertexMap = new Dictionary<uint, int>();
                        foreach (var tri in polygon.Triangles)
                        {
                            int i0 = GetOrAddHanoiRoofVertex(tri.Points[0], roofY, minX, spanX, minZ, spanZ, roofRect, roofCol, seedPos, vertices, normals, uv0, uv1, uv2, colors, vertexMap);
                            int i1 = GetOrAddHanoiRoofVertex(tri.Points[1], roofY, minX, spanX, minZ, spanZ, roofRect, roofCol, seedPos, vertices, normals, uv0, uv1, uv2, colors, vertexMap);
                            int i2 = GetOrAddHanoiRoofVertex(tri.Points[2], roofY, minX, spanX, minZ, spanZ, roofRect, roofCol, seedPos, vertices, normals, uv0, uv1, uv2, colors, vertexMap);

                            roofIndices.Add(i0);
                            roofIndices.Add(i2);
                            roofIndices.Add(i1);
                        }
                        triangulated = true;
                    }
                }
                catch
                {
                    // Fallback to fan
                }
            }

            if (!triangulated)
            {
                int centerIdx = vertices.Count;
                vertices.Add(new Vector3(0f, roofY, 0f));
                normals.Add(Vector3.up);
                uv0.Add(roofRect.center);
                uv1.Add(Vector2.zero);
                uv2.Add(seedPos);
                colors.Add(roofCol);

                int[] topIdx = new int[n];
                for (int i = 0; i < n; i++)
                {
                    topIdx[i] = vertices.Count;
                    vertices.Add(new Vector3(localBase[i].x, roofY, localBase[i].z));
                    normals.Add(Vector3.up);
                    float u = Mathf.Lerp(roofRect.xMin, roofRect.xMax, (localBase[i].x - minX) / spanX);
                    float v = Mathf.Lerp(roofRect.yMin, roofRect.yMax, (localBase[i].z - minZ) / spanZ);
                    uv0.Add(new Vector2(u, v));
                    uv1.Add(Vector2.zero);
                    uv2.Add(seedPos);
                    colors.Add(roofCol);
                }

                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    roofIndices.Add(centerIdx);
                    roofIndices.Add(topIdx[next]);
                    roofIndices.Add(topIdx[i]);
                }
            }
        }

        private static int GetOrAddHanoiRoofVertex(
            TriangulationPoint tp, float y,
            float minX, float spanX, float minZ, float spanZ,
            Rect roofRect, Color roofCol, Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            Dictionary<uint, int> vertexMap)
        {
            uint key = tp.VertexCode;
            if (!vertexMap.TryGetValue(key, out int index))
            {
                index = vertices.Count;
                float x = (float)tp.X;
                float z = (float)tp.Y;
                vertices.Add(new Vector3(x, y, z));
                normals.Add(Vector3.up);
                float u = Mathf.Lerp(roofRect.xMin, roofRect.xMax, Mathf.Clamp01((x - minX) / spanX));
                float v = Mathf.Lerp(roofRect.yMin, roofRect.yMax, Mathf.Clamp01((z - minZ) / spanZ));
                uv0.Add(new Vector2(u, v));
                uv1.Add(Vector2.zero);
                uv2.Add(seedPos);
                colors.Add(roofCol);
                vertexMap[key] = index;
            }
            return index;
        }

        private static void BuildHanoiGabledRoof(
            Vector3[] localBase, float height, Color roofTint, Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> roofIndices)
        {
            Rect roofRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Roof);
            Rect gableWallRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Plaster);
            Color gableWallCol = HanoiTrimRegions.GetVertexColor(HanoiTrimRegions.Region.Plaster);

            Vector3 p0 = localBase[0], p1 = localBase[1], p2 = localBase[2], p3 = localBase[3];
            float d01 = Vector3.Distance(p0, p1);
            float d12 = Vector3.Distance(p1, p2);

            Vector3 b0, b1, b2, b3, midA, midB;
            float ridgeH = Mathf.Clamp(Mathf.Min(d01, d12) * 0.25f, 1.4f, 3.2f);
            float ridgeY = height + ridgeH;

            if (d01 < d12)
            {
                midA = (p0 + p1) * 0.5f; midA.y = ridgeY;
                midB = (p2 + p3) * 0.5f; midB.y = ridgeY;
                b0 = p0; b1 = p1; b2 = p2; b3 = p3;
            }
            else
            {
                midA = (p1 + p2) * 0.5f; midA.y = ridgeY;
                midB = (p3 + p0) * 0.5f; midB.y = ridgeY;
                b0 = p1; b1 = p2; b2 = p3; b3 = p0;
            }
            b0.y = b1.y = b2.y = b3.y = height;

            // Gable end triangles (facing outward for CCW base)
            AddOutwardTriangle(b0, b1, midA, gableWallRect, gableWallCol, seedPos, vertices, normals, uv0, uv1, uv2, colors, roofIndices);
            AddOutwardTriangle(b2, b3, midB, gableWallRect, gableWallCol, seedPos, vertices, normals, uv0, uv1, uv2, colors, roofIndices);

            // Roof slopes
            Vector3 nSlope1 = Vector3.Cross(midA - b1, b2 - b1).normalized;
            if (nSlope1.y < 0) nSlope1 = -nSlope1;
            AddOutwardQuad(b1, b2, midA, midB, nSlope1, roofRect, Vector2.zero, Vector2.zero, seedPos, roofTint,
                vertices, normals, uv0, uv1, uv2, colors, roofIndices);

            Vector3 nSlope2 = Vector3.Cross(midB - b3, b0 - b3).normalized;
            if (nSlope2.y < 0) nSlope2 = -nSlope2;
            AddOutwardQuad(b3, b0, midB, midA, nSlope2, roofRect, Vector2.zero, Vector2.zero, seedPos, roofTint,
                vertices, normals, uv0, uv1, uv2, colors, roofIndices);
        }

        private static void AddOutwardQuad(
            Vector3 bl, Vector3 br, Vector3 tl, Vector3 tr,
            Vector3 normal, Rect uvRect,
            Vector2 facMin, Vector2 facMax, Vector4 seedPos, Color color,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> indices)
        {
            int baseIdx = vertices.Count;
            vertices.Add(bl); vertices.Add(br); vertices.Add(tl); vertices.Add(tr);
            normals.Add(normal); normals.Add(normal); normals.Add(normal); normals.Add(normal);

            uv0.Add(new Vector2(uvRect.xMin, uvRect.yMin));
            uv0.Add(new Vector2(uvRect.xMax, uvRect.yMin));
            uv0.Add(new Vector2(uvRect.xMin, uvRect.yMax));
            uv0.Add(new Vector2(uvRect.xMax, uvRect.yMax));

            uv1.Add(new Vector2(facMin.x, facMin.y));
            uv1.Add(new Vector2(facMax.x, facMin.y));
            uv1.Add(new Vector2(facMin.x, facMax.y));
            uv1.Add(new Vector2(facMax.x, facMax.y));

            uv2.Add(seedPos); uv2.Add(seedPos); uv2.Add(seedPos); uv2.Add(seedPos);
            colors.Add(color); colors.Add(color); colors.Add(color); colors.Add(color);

            // CW winding when viewed from the direction of `normal`
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 2); indices.Add(baseIdx + 3); indices.Add(baseIdx + 1);
        }

        private static void AddOutwardTriangle(
            Vector3 a, Vector3 b, Vector3 c,
            Rect uvRect, Color color, Vector4 seedPos,
            List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv0, List<Vector2> uv1, List<Vector4> uv2, List<Color> colors,
            List<int> indices)
        {
            Vector3 normal = Vector3.Cross(c - a, b - a).normalized;
            int baseIdx = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c);
            normals.Add(normal); normals.Add(normal); normals.Add(normal);
            uv0.Add(new Vector2(uvRect.xMin, uvRect.yMin));
            uv0.Add(new Vector2(uvRect.xMax, uvRect.yMin));
            uv0.Add(new Vector2((uvRect.xMin + uvRect.xMax) * 0.5f, uvRect.yMax));
            uv1.Add(Vector2.zero); uv1.Add(Vector2.zero); uv1.Add(Vector2.zero);
            uv2.Add(seedPos); uv2.Add(seedPos); uv2.Add(seedPos);
            colors.Add(color); colors.Add(color); colors.Add(color);

            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
        }

        // ------------------------------------------------------------------ Geometry Helpers
        private static Vector3[] CleanFootprint(Vector3[] pts)
        {
            var list = new List<Vector3>(pts.Length);
            for (int i = 0; i < pts.Length; i++)
            {
                if (list.Count == 0 || Vector2.Distance(new Vector2(pts[i].x, pts[i].z), new Vector2(list[list.Count - 1].x, list[list.Count - 1].z)) > 0.05f)
                {
                    list.Add(pts[i]);
                }
            }
            if (list.Count > 2 && Vector2.Distance(new Vector2(list[0].x, list[0].z), new Vector2(list[list.Count - 1].x, list[list.Count - 1].z)) < 0.05f)
            {
                list.RemoveAt(list.Count - 1);
            }
            return list.ToArray();
        }

        private static float ComputeSignedAreaXZ(Vector3[] pts)
        {
            float sum = 0f;
            int n = pts.Length;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[(i + 1) % n];
                sum += a.x * b.z - b.x * a.z;
            }
            return sum * 0.5f;
        }

        private static void EnsureCounterClockwiseXZ(Vector3[] pts)
        {
            if (ComputeSignedAreaXZ(pts) < 0f)
            {
                Array.Reverse(pts);
            }
        }

        private static Obb2D ComputeMinimumAreaObb(Vector3[] pts)
        {
            Obb2D best = new Obb2D { SizeU = 1e6f, SizeV = 1e6f };
            int n = pts.Length;

            for (int i = 0; i < n; i++)
            {
                Vector2 p0 = new Vector2(pts[i].x, pts[i].z);
                Vector2 p1 = new Vector2(pts[(i + 1) % n].x, pts[(i + 1) % n].z);
                Vector2 edge = p1 - p0;
                float len = edge.magnitude;
                if (len < 0.01f) continue;

                Vector2 u = edge / len;
                Vector2 v = new Vector2(-u.y, u.x);

                float minU = float.MaxValue, maxU = float.MinValue;
                float minV = float.MaxValue, maxV = float.MinValue;

                for (int k = 0; k < n; k++)
                {
                    Vector2 pk = new Vector2(pts[k].x, pts[k].z);
                    float pu = Vector2.Dot(pk, u);
                    float pv = Vector2.Dot(pk, v);
                    if (pu < minU) minU = pu;
                    if (pu > maxU) maxU = pu;
                    if (pv < minV) minV = pv;
                    if (pv > maxV) maxV = pv;
                }

                float su = maxU - minU;
                float sv = maxV - minV;
                if (su * sv < best.Area)
                {
                    float cu = (minU + maxU) * 0.5f;
                    float cv = (minV + maxV) * 0.5f;
                    best = new Obb2D
                    {
                        Center = u * cu + v * cv,
                        AxisU = u,
                        AxisV = v,
                        SizeU = su,
                        SizeV = sv
                    };
                }
            }

            return best;
        }

        private Vector2 FindNearestRoadDirection(Vector2 buildingCenter, Obb2D obb)
        {
            if (RoadSegments != null && RoadSegments.Count > 0)
            {
                float bestDistSq = float.MaxValue;
                Vector2 bestProj = buildingCenter;

                for (int s = 0; s < RoadSegments.Count; s++)
                {
                    var seg = RoadSegments[s];
                    if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) continue;

                    for (int k = 0; k < seg.Polyline.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                        Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                        Vector2 ab = b - a;
                        float lenSq = ab.sqrMagnitude;
                        if (lenSq < 1e-5f) continue;

                        float t = Mathf.Clamp01(Vector2.Dot(buildingCenter - a, ab) / lenSq);
                        Vector2 proj = a + t * ab;
                        float dSq = (proj - buildingCenter).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestProj = proj;
                        }
                    }
                }

                Vector2 dir = bestProj - buildingCenter;
                if (dir.sqrMagnitude > 0.01f && bestDistSq < 100f * 100f)
                {
                    return dir.normalized;
                }
            }

            // Fallback: narrow side faces out (typical tube house orientation)
            return obb.SizeU <= obb.SizeV ? obb.AxisV : obb.AxisU;
        }

        // ------------------------------------------------------------------ Legacy Fallback (Solid Colors)
        private GameObject GenerateLegacySolidBuilding(CanonicalBuilding building, Transform parent)
        {
            var pts = building.FootprintLocal;
            int n = pts.Length;
            Vector3 center = building.Center;
            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            GameObject go = new GameObject(objName);
            go.transform.position = center;
            go.transform.SetParent(parent, true);

            Material wallMat;
            if (string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase))
            {
                wallMat = _greyMat;
            }
            else
            {
                int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
                int randomWeight = hash % _totalWeight;
                int cumulativeWeight = 0;
                wallMat = _wallMaterials[0];
                for (int w = 0; w < _wallMaterials.Length; w++)
                {
                    cumulativeWeight += _colorWeights[w];
                    if (randomWeight < cumulativeWeight) { wallMat = _wallMaterials[w]; break; }
                }
            }

            Vector3[] localBase = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                localBase[i] = pts[i] - center;
                localBase[i].y = 0f;
            }

            float height = Mathf.Max(2.5f, building.Height);
            float levels = Mathf.Max(1.0f, building.BuildingLevels);

            List<Vector3> vertices = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<Vector3> normals = new List<Vector3>();
            List<int> wallIndices = new List<int>();
            List<int> roofIndices = new List<int>();

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[next];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.05f) continue;

                Vector3 v1 = p1, v2 = p2, v3 = p1 + new Vector3(0, height, 0), v4 = p2 + new Vector3(0, height, 0);
                Vector3 edge = (v2 - v1).normalized;
                Vector3 wallNormal = Vector3.Cross(edge, Vector3.up).normalized;

                int baseIdx = vertices.Count;
                vertices.Add(v1); vertices.Add(v2); vertices.Add(v3); vertices.Add(v4);
                normals.Add(wallNormal); normals.Add(wallNormal); normals.Add(wallNormal); normals.Add(wallNormal);

                float uScale = wallLen / 4.0f;
                float vScale = levels;
                uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(uScale, 0f));
                uvs.Add(new Vector2(0f, vScale)); uvs.Add(new Vector2(uScale, vScale));

                wallIndices.Add(baseIdx + 0); wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 1);
                wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 3); wallIndices.Add(baseIdx + 1);

                if (TwoSidedWalls)
                {
                    wallIndices.Add(baseIdx + 1); wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 0);
                    wallIndices.Add(baseIdx + 1); wallIndices.Add(baseIdx + 3); wallIndices.Add(baseIdx + 2);
                }
            }

            if (string.Equals(building.RoofShape, "gabled", StringComparison.OrdinalIgnoreCase) && n == 4)
            {
                BuildLegacyGabledRoof(localBase, height, vertices, normals, uvs, roofIndices);
            }
            else
            {
                BuildLegacyFlatRoof(localBase, height, vertices, normals, uvs, roofIndices);
            }

            Mesh mesh = new Mesh { name = $"{objName}_Mesh" };
            mesh.subMeshCount = 2;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(wallIndices, 0);
            mesh.SetTriangles(roofIndices, 1);
            mesh.RecalculateBounds();

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = new Material[] { wallMat, _roofMat };
            if (GenerateColliders) go.AddComponent<MeshCollider>().sharedMesh = mesh;

            return go;
        }

        private void BuildLegacyFlatRoof(Vector3[] localBase, float height, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> roofIndices)
        {
            int n = localBase.Length;
            var polyPoints = new List<PolygonPoint>(n);
            var filteredPoints = new List<Vector3>(n);

            for (int i = 0; i < n; i++)
            {
                Vector3 p = localBase[i];
                if (filteredPoints.Count > 0 && Vector2.Distance(new Vector2(p.x, p.z), new Vector2(filteredPoints[filteredPoints.Count - 1].x, filteredPoints[filteredPoints.Count - 1].z)) < 0.1f)
                    continue;
                filteredPoints.Add(p);
                polyPoints.Add(new PolygonPoint(p.x, p.z));
            }

            bool triangulated = false;
            if (polyPoints.Count >= 3)
            {
                try
                {
                    var polygon = new Polygon(polyPoints);
                    var tcx = new DTSweepContext();
                    tcx.PrepareTriangulation(polygon);
                    DTSweep.Triangulate(tcx);

                    if (polygon.Triangles != null && polygon.Triangles.Count > 0)
                    {
                        var vertexMap = new Dictionary<uint, int>();
                        foreach (var tri in polygon.Triangles)
                        {
                            int i0 = GetOrAddLegacyRoofVertex(tri.Points[0], height, vertices, uvs, normals, vertexMap);
                            int i1 = GetOrAddLegacyRoofVertex(tri.Points[1], height, vertices, uvs, normals, vertexMap);
                            int i2 = GetOrAddLegacyRoofVertex(tri.Points[2], height, vertices, uvs, normals, vertexMap);
                            roofIndices.Add(i0); roofIndices.Add(i2); roofIndices.Add(i1);
                            roofIndices.Add(i0); roofIndices.Add(i1); roofIndices.Add(i2);
                        }
                        triangulated = true;
                    }
                }
                catch { }
            }

            if (!triangulated)
            {
                int centerIdx = vertices.Count;
                vertices.Add(new Vector3(0, height, 0)); normals.Add(Vector3.up); uvs.Add(new Vector2(0.5f, 0.5f));
                int[] topIdx = new int[n];
                for (int i = 0; i < n; i++)
                {
                    topIdx[i] = vertices.Count;
                    vertices.Add(new Vector3(localBase[i].x, height, localBase[i].z));
                    normals.Add(Vector3.up);
                    uvs.Add(new Vector2(localBase[i].x * 0.1f, localBase[i].z * 0.1f));
                }
                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    roofIndices.Add(centerIdx); roofIndices.Add(topIdx[i]); roofIndices.Add(topIdx[next]);
                    roofIndices.Add(centerIdx); roofIndices.Add(topIdx[next]); roofIndices.Add(topIdx[i]);
                }
            }
        }

        private void BuildLegacyGabledRoof(Vector3[] localBase, float height, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> roofIndices)
        {
            Vector3 p0 = localBase[0], p1 = localBase[1], p2 = localBase[2], p3 = localBase[3];
            float d01 = Vector3.Distance(p0, p1), d12 = Vector3.Distance(p1, p2);
            Vector3 midA, midB, b0, b1, b2, b3;
            float totalRidgeY = height + Mathf.Clamp(height * 0.25f, 2.0f, 6.0f);

            if (d01 < d12) { midA = (p0 + p1) * 0.5f; midB = (p2 + p3) * 0.5f; b0 = p0; b1 = p1; b2 = p2; b3 = p3; }
            else { midA = (p1 + p2) * 0.5f; midB = (p3 + p0) * 0.5f; b0 = p1; b1 = p2; b2 = p3; b3 = p0; }
            midA.y = midB.y = totalRidgeY;
            b0.y = b1.y = b2.y = b3.y = height;

            AddLegacyTriTwoSided(b0, midA, b1, vertices, normals, uvs, roofIndices);
            AddLegacyTriTwoSided(b2, midB, b3, vertices, normals, uvs, roofIndices);
            AddLegacyQuadTwoSided(b1, b2, midB, midA, vertices, normals, uvs, roofIndices);
            AddLegacyQuadTwoSided(b3, b0, midA, midB, vertices, normals, uvs, roofIndices);
        }

        private static void AddLegacyTriTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = vertices.Count;
            vertices.Add(v0); vertices.Add(v1); vertices.Add(v2);
            normals.Add(norm); normals.Add(norm); normals.Add(norm);
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0.5f, 1f)); uvs.Add(new Vector2(1f, 0f));
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
        }

        private static void AddLegacyQuadTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = vertices.Count;
            vertices.Add(v0); vertices.Add(v1); vertices.Add(v2); vertices.Add(v3);
            normals.Add(norm); normals.Add(norm); normals.Add(norm); normals.Add(norm);
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(1f, 0f)); uvs.Add(new Vector2(1f, 1f)); uvs.Add(new Vector2(0f, 1f));
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 3); indices.Add(baseIdx + 2);
        }

        private static int GetOrAddLegacyRoofVertex(TriangulationPoint tp, float height, List<Vector3> vertices, List<Vector2> uvs, List<Vector3> normals, Dictionary<uint, int> vertexMap)
        {
            uint key = (uint)(tp.X.GetHashCode() ^ (tp.Y.GetHashCode() << 2));
            if (!vertexMap.TryGetValue(key, out int index))
            {
                index = vertices.Count;
                vertices.Add(new Vector3((float)tp.X, height, (float)tp.Y));
                uvs.Add(new Vector2((float)tp.X * 0.1f, (float)tp.Y * 0.1f));
                normals.Add(Vector3.up);
                vertexMap[key] = index;
            }
            return index;
        }
    }
}
