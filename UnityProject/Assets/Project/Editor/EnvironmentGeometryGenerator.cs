using System;
using System.Collections.Generic;
using Poly2Tri;
using Project.Runtime.MapData;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Generates 3D environment meshes from OSM IRL canonical data:
    /// - BaseGroundPlane (grounded earth surface below water & roads)
    /// - WaterBodies (Poly2Tri lake/river polygons with island InnerHoles, linear waterways, and stone shoreline kerbs)
    /// - LandAreas (parks, grass, forests, flowerbeds, plazas, parking, area:highway) batched per material.
    /// </summary>
    public class EnvironmentGeometryGenerator
    {
        public const float WaterElevationY = -0.18f;
        public const float SatelliteGroundElevationY = -0.22f;
        public const float GroundElevationY = -0.45f;

        public bool GenerateGroundPlane = true;
        public bool GenerateWater = true;
        public bool GenerateLandAreas = true;
        public bool GenerateColliders = false;
        public GroundImageryProvider GroundImagery = GroundImageryProvider.ProceduralOnly;
        public bool PersistGroundImageryAsset = true;
        public HanoiLightingPreset LightingPreset = HanoiLightingPreset.HanoiSoftDaylight;

        private bool _usingSatelliteGround;

        private sealed class MeshBuffer
        {
            public readonly List<Vector3> Vertices = new List<Vector3>(1024);
            public readonly List<Vector3> Normals = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Indices = new List<int>(2048);

            public bool HasGeometry => Indices.Count > 0;

            public GameObject BuildObject(string name, Transform parent, Material mat, bool receiveShadows = true, bool castShadows = false, bool addCollider = false)
            {
                if (!HasGeometry) return null;

                var go = new GameObject(name);
                go.transform.SetParent(parent, false);

                var mesh = new Mesh { name = $"{name}_Mesh" };
                if (Vertices.Count > 65000)
                {
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                }
                mesh.SetVertices(Vertices);
                mesh.SetNormals(Normals);
                mesh.SetUVs(0, Uvs);
                mesh.SetTriangles(Indices, 0);
                mesh.RecalculateBounds();

                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;

                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = castShadows
                    ? UnityEngine.Rendering.ShadowCastingMode.On
                    : UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = receiveShadows;

                if (addCollider)
                {
                    var col = go.AddComponent<MeshCollider>();
                    col.sharedMesh = mesh;
                }
                return go;
            }
        }

        public GameObject Generate(RoadNetworkData data, Transform parent, Transform existingEnvRoot = null)
        {
            if (data == null || parent == null) return null;

            Transform envRoot = existingEnvRoot;
            if (envRoot == null)
            {
                var go = new GameObject("Environment");
                go.transform.SetParent(parent, false);
                envRoot = go.transform;
            }

            if (GenerateGroundPlane)
            {
                BuildBaseGroundPlane(data, envRoot);
            }

            if (GenerateWater && data.WaterBodies != null && data.WaterBodies.Count > 0)
            {
                BuildWaterMeshes(data.WaterBodies, envRoot);
            }

            if (GenerateLandAreas && data.LandAreas != null && data.LandAreas.Count > 0)
            {
                BuildLandAreaMeshes(data.LandAreas, envRoot);
            }

            return envRoot.gameObject;
        }

        private void BuildBaseGroundPlane(RoadNetworkData data, Transform envRoot)
        {
            _usingSatelliteGround = false;

            // Compute tight urban core extents so z19 pixels focus cleanly on the OSM radius + radial fade band
            float radius = data.Metadata != null && data.Metadata.RadiusMeters > 20f
                ? data.Metadata.RadiusMeters
                : 350f;
            float fetchExtent = Mathf.Clamp(radius + 85f, 220f, 1200f);

            // Try free high-res z19 Multi-Chunk Esri World Imagery / Clarity / OSM Raster aligned to Web Mercator
            if (GroundImagery != GroundImageryProvider.ProceduralOnly && data.Metadata != null)
            {
                var imagery = MapTileGroundFetcher.FetchAndBuildGround(
                    data.Metadata.OriginLatitude,
                    data.Metadata.OriginLongitude,
                    fetchExtent,
                    GroundImagery,
                    PersistGroundImageryAsset);

                if (imagery != null && imagery.Success && imagery.Chunks != null && imagery.Chunks.Count > 0)
                {
                    _usingSatelliteGround = true;

                    // Bake linear RGBA OSM ground mask aligned exactly to the full satellite tile bounds
                    Texture2D osmMaskTex = OsmGroundMaskGenerator.Generate(
                        data,
                        imagery.SouthWestLocal,
                        imagery.NorthEastLocal,
                        PersistGroundImageryAsset);
                    Vector4 maskBounds = OsmGroundMaskGenerator.ComputeMaskBoundsVector(
                        imagery.SouthWestLocal,
                        imagery.NorthEastLocal);

                    // Circular outer fade mask strictly inside the satellite extent so no square border shows
                    float maxAvailableRadius = Mathf.Min(
                        Mathf.Min(Mathf.Abs(imagery.SouthWestLocal.x), Mathf.Abs(imagery.NorthEastLocal.x)),
                        Mathf.Min(Mathf.Abs(imagery.SouthWestLocal.z), Mathf.Abs(imagery.NorthEastLocal.z))) - 6f;
                    float outerR = Mathf.Clamp(radius * 1.08f, 120f, Mathf.Max(140f, maxAvailableRadius));
                    float innerR = Mathf.Clamp(radius * 0.92f, 80f, outerR - 25f);
                    Vector4 centerRadius = new Vector4(0f, 0f, innerR, outerR);

                    Texture2D backdropTex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(
                        "Assets/Project/Hanoi/Textures/Environment/ground_albedo.jpg");
                    Color backdropColor = HanoiLighting.GetHorizonBackdropColor(LightingPreset);
                    const float backdropTiling = 0.008f;

                    var satRoot = new GameObject("BaseGroundPlane_Satellite");
                    satRoot.transform.SetParent(envRoot, false);

                    foreach (var chunk in imagery.Chunks)
                    {
                        if (chunk == null || chunk.Material == null) continue;

                        Material mat = chunk.Material;
                        if (osmMaskTex != null && mat.HasProperty("_OsmMaskMap")) mat.SetTexture("_OsmMaskMap", osmMaskTex);
                        if (mat.HasProperty("_MaskBounds")) mat.SetVector("_MaskBounds", maskBounds);
                        if (mat.HasProperty("_MaskCenterRadius")) mat.SetVector("_MaskCenterRadius", centerRadius);
                        if (backdropTex != null && mat.HasProperty("_BackdropMap")) mat.SetTexture("_BackdropMap", backdropTex);
                        if (mat.HasProperty("_BackdropColor")) mat.SetColor("_BackdropColor", backdropColor);
                        if (mat.HasProperty("_BackdropTiling")) mat.SetFloat("_BackdropTiling", backdropTiling);
                        if (PersistGroundImageryAsset) UnityEditor.EditorUtility.SetDirty(mat);

                        var satBuf = new MeshBuffer();
                        const int sGrid = 4;
                        float sx0 = chunk.SouthWestLocal.x;
                        float sx1 = chunk.NorthEastLocal.x;
                        float sz0 = chunk.SouthWestLocal.z;
                        float sz1 = chunk.NorthEastLocal.z;
                        for (int iz = 0; iz <= sGrid; iz++)
                        {
                            float tz = iz / (float)sGrid;
                            float z = Mathf.Lerp(sz0, sz1, tz);
                            for (int ix = 0; ix <= sGrid; ix++)
                            {
                                float tx = ix / (float)sGrid;
                                float x = Mathf.Lerp(sx0, sx1, tx);
                                satBuf.Vertices.Add(new Vector3(x, SatelliteGroundElevationY, z));
                                satBuf.Normals.Add(Vector3.up);
                                satBuf.Uvs.Add(new Vector2(tx, tz));
                            }
                        }

                        int sStride = sGrid + 1;
                        for (int iz = 0; iz < sGrid; iz++)
                        {
                            for (int ix = 0; ix < sGrid; ix++)
                            {
                                int i0 = iz * sStride + ix;
                                int i1 = i0 + 1;
                                int i2 = i0 + sStride;
                                int i3 = i2 + 1;
                                AddUpwardTriangle(satBuf, i0, i2, i1);
                                AddUpwardTriangle(satBuf, i1, i2, i3);
                            }
                        }

                        satBuf.BuildObject(
                            $"SatelliteChunk_{chunk.Row}_{chunk.Col}",
                            satRoot.transform,
                            mat,
                            receiveShadows: true,
                            castShadows: false,
                            addCollider: GenerateColliders);
                    }

                    if (PersistGroundImageryAsset)
                    {
                        UnityEditor.AssetDatabase.SaveAssets();
                    }

                    BuildHorizonBackdropPlane(envRoot, backdropTex, backdropColor, backdropTiling);
                    return;
                }
            }

            float maxExtent = Mathf.Max(radius * 1.45f, 380f);

            float minX = -maxExtent, maxX = maxExtent;
            float minZ = -maxExtent, maxZ = maxExtent;

            if (data.Segments != null && data.Segments.Count > 0)
            {
                float sx0 = float.MaxValue, sx1 = float.MinValue;
                float sz0 = float.MaxValue, sz1 = float.MinValue;
                float outlierLimit = maxExtent * 2.2f;
                int kept = 0;

                foreach (var seg in data.Segments)
                {
                    if (seg?.Polyline == null) continue;
                    foreach (var p in seg.Polyline)
                    {
                        if (Mathf.Abs(p.x) > outlierLimit || Mathf.Abs(p.z) > outlierLimit) continue;
                        if (p.x < sx0) sx0 = p.x;
                        if (p.x > sx1) sx1 = p.x;
                        if (p.z < sz0) sz0 = p.z;
                        if (p.z > sz1) sz1 = p.z;
                        kept++;
                    }
                }

                if (kept > 0)
                {
                    minX = Mathf.Min(minX, sx0 - 120f);
                    maxX = Mathf.Max(maxX, sx1 + 120f);
                    minZ = Mathf.Min(minZ, sz0 - 120f);
                    maxZ = Mathf.Max(maxZ, sz1 + 120f);
                }
            }

            const int grid = 8;
            var buf = new MeshBuffer();
            for (int iz = 0; iz <= grid; iz++)
            {
                float tz = iz / (float)grid;
                float z = Mathf.Lerp(minZ, maxZ, tz);
                for (int ix = 0; ix <= grid; ix++)
                {
                    float tx = ix / (float)grid;
                    float x = Mathf.Lerp(minX, maxX, tx);
                    buf.Vertices.Add(new Vector3(x, GroundElevationY, z));
                    buf.Normals.Add(Vector3.up);
                    buf.Uvs.Add(new Vector2(x, z));
                }
            }

            int stride = grid + 1;
            for (int iz = 0; iz < grid; iz++)
            {
                for (int ix = 0; ix < grid; ix++)
                {
                    int i0 = iz * stride + ix;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    AddUpwardTriangle(buf, i0, i2, i1);
                    AddUpwardTriangle(buf, i1, i2, i3);
                }
            }

            buf.BuildObject("BaseGroundPlane", envRoot, HanoiMaterialManager.GetGroundPlaneMaterial(), receiveShadows: true, castShadows: false, addCollider: GenerateColliders);
        }

        private void BuildHorizonBackdropPlane(Transform envRoot, Texture2D backdropTex, Color backdropColor, float worldTiling)
        {
            const string backdropMatPath = "Assets/Project/Hanoi/Materials/M_SatelliteBackdrop.mat";
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Standard");

            Material mat = PersistGroundImageryAsset
                ? UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(backdropMatPath)
                : null;
            bool isNew = mat == null;
            if (isNew)
            {
                mat = new Material(shader) { name = "M_SatelliteBackdrop" };
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }

            if (backdropTex != null)
            {
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", backdropTex);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", backdropTex);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", backdropColor);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", backdropColor);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.04f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);

            if (PersistGroundImageryAsset)
            {
                if (isNew) UnityEditor.AssetDatabase.CreateAsset(mat, backdropMatPath);
                else UnityEditor.EditorUtility.SetDirty(mat);
                UnityEditor.AssetDatabase.SaveAssets();
            }

            const float extent = 4500f;
            const float backdropY = -0.34f;
            var buf = new MeshBuffer();
            const int grid = 8;
            for (int iz = 0; iz <= grid; iz++)
            {
                float z = Mathf.Lerp(-extent, extent, iz / (float)grid);
                for (int ix = 0; ix <= grid; ix++)
                {
                    float x = Mathf.Lerp(-extent, extent, ix / (float)grid);
                    buf.Vertices.Add(new Vector3(x, backdropY, z));
                    buf.Normals.Add(Vector3.up);
                    buf.Uvs.Add(new Vector2(x * worldTiling, z * worldTiling));
                }
            }

            int stride = grid + 1;
            for (int iz = 0; iz < grid; iz++)
            {
                for (int ix = 0; ix < grid; ix++)
                {
                    int i0 = iz * stride + ix;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    AddUpwardTriangle(buf, i0, i2, i1);
                    AddUpwardTriangle(buf, i1, i2, i3);
                }
            }

            buf.BuildObject("BaseGroundBackdrop", envRoot, mat, receiveShadows: false, castShadows: false, addCollider: false);
        }

        private void BuildWaterMeshes(List<CanonicalWaterBody> waterBodies, Transform envRoot)
        {
            var waterRoot = new GameObject("Water");
            waterRoot.transform.SetParent(envRoot, false);

            var lakeBuf = new MeshBuffer();
            var riverBuf = new MeshBuffer();
            var shoreBuf = new MeshBuffer();

            foreach (var wb in waterBodies)
            {
                if (wb == null) continue;
                bool isLakeStyle = wb.Kind == WaterBodyKind.Lake || wb.Kind == WaterBodyKind.Pond || wb.Kind == WaterBodyKind.Reservoir;
                MeshBuffer target = isLakeStyle ? lakeBuf : riverBuf;

                if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                {
                    List<Vector3[]> holes = null;
                    if (wb.InnerHoles != null && wb.InnerHoles.Count > 0)
                    {
                        holes = new List<Vector3[]>(wb.InnerHoles.Count);
                        foreach (var ring in wb.InnerHoles)
                        {
                            if (ring?.Points != null && ring.Points.Length >= 3)
                                holes.Add(ring.Points);
                        }
                    }

                    TriangulatePolygonXZ(wb.OuterPolygonLocal, holes, WaterElevationY, target, uvWorldScale: 0.04f);

                    // Shoreline stone embankment around water outer perimeter + island perimeters
                    EmitShoreEmbankment(wb.OuterPolygonLocal, WaterElevationY, outwardIsLeft: false, shoreBuf);
                    if (holes != null)
                    {
                        foreach (var hole in holes)
                            EmitShoreEmbankment(hole, WaterElevationY, outwardIsLeft: true, shoreBuf);
                    }
                }
                else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                {
                    EmitWaterwayRibbon(wb.CenterlineLocal, wb.Width, WaterElevationY, target, shoreBuf);
                }
            }

            lakeBuf.BuildObject("Water_Lakes", waterRoot.transform, HanoiMaterialManager.GetWaterLakeMaterial(), receiveShadows: true, castShadows: false, addCollider: GenerateColliders);
            riverBuf.BuildObject("Water_RiversAndCanals", waterRoot.transform, HanoiMaterialManager.GetWaterRiverMaterial(), receiveShadows: true, castShadows: false, addCollider: GenerateColliders);
            shoreBuf.BuildObject("Water_ShorelineEmbankments", waterRoot.transform, HanoiMaterialManager.GetShoreKerbMaterial(), receiveShadows: true, castShadows: false, addCollider: false);
        }

        private void BuildLandAreaMeshes(List<CanonicalLandArea> landAreas, Transform envRoot)
        {
            // When high-res Esri satellite + OSM RGBA Ground Mask is active, let the real z19 imagery
            // and GPU mask drive parks, grass, campus courtyards, plazas, and parking lots naturally
            // without flat solid-colored polygon overlays hiding real paths & grounds.
            if (_usingSatelliteGround)
            {
                return;
            }

            var landRoot = new GameObject("LandAreas");
            landRoot.transform.SetParent(envRoot, false);

            var builders = new Dictionary<LandAreaKind, MeshBuffer>();
            foreach (var area in landAreas)
            {
                if (area == null || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                    continue;

                // Even in procedural mode, skip broad ResidentialBlock base fill so roads/sidewalks stay crisp
                if (area.Kind == LandAreaKind.ResidentialBlock)
                    continue;

                if (!builders.TryGetValue(area.Kind, out var buf))
                {
                    buf = new MeshBuffer();
                    builders[area.Kind] = buf;
                }

                List<Vector3[]> holes = null;
                if (area.InnerHoles != null && area.InnerHoles.Count > 0)
                {
                    holes = new List<Vector3[]>(area.InnerHoles.Count);
                    foreach (var ring in area.InnerHoles)
                    {
                        if (ring?.Points != null && ring.Points.Length >= 3)
                            holes.Add(ring.Points);
                    }
                }

                float y = GetLandAreaElevation(area.Kind);
                TriangulatePolygonXZ(area.OuterPolygonLocal, holes, y, buf, uvWorldScale: 1.0f);
            }

            foreach (var kv in builders)
            {
                Material mat = GetLandAreaMaterial(kv.Key);
                kv.Value.BuildObject($"Land_{kv.Key}", landRoot.transform, mat, receiveShadows: true, castShadows: false, addCollider: false);
            }
        }

        private static float GetLandAreaElevation(LandAreaKind kind)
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

        private static Material GetLandAreaMaterial(LandAreaKind kind)
        {
            switch (kind)
            {
                case LandAreaKind.Park:
                case LandAreaKind.Garden:
                case LandAreaKind.Playground:
                case LandAreaKind.Sports:
                    return HanoiMaterialManager.GetParkMaterial();
                case LandAreaKind.Grass:
                case LandAreaKind.Forest:
                    return HanoiMaterialManager.GetGrassMaterial();
                case LandAreaKind.Flowerbed:
                    return HanoiMaterialManager.GetFlowerbedMaterial();
                case LandAreaKind.Square:
                case LandAreaKind.Campus:
                    return HanoiMaterialManager.GetPlazaMaterial();
                case LandAreaKind.Parking:
                case LandAreaKind.Commercial:
                case LandAreaKind.Industrial:
                    return HanoiMaterialManager.GetParkingMaterial();
                case LandAreaKind.RoadArea:
                    return HanoiMaterialManager.GetAsphaltMaterial();
                default:
                    return HanoiMaterialManager.GetGrassMaterial();
            }
        }

        private static void EmitWaterwayRibbon(Vector3[] line, float width, float y, MeshBuffer waterBuf, MeshBuffer shoreBuf)
        {
            float halfW = Mathf.Max(0.75f, width * 0.5f);
            int n = line.Length;
            int baseV = waterBuf.Vertices.Count;

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = line[1] - line[0];
                else if (i == n - 1) fwd = line[i] - line[i - 1];
                else fwd = (line[i] - line[i - 1]).normalized + (line[i + 1] - line[i]).normalized;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
                else fwd.Normalize();

                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                Vector3 c = new Vector3(line[i].x, y, line[i].z);
                Vector3 l = c - right * halfW;
                Vector3 r = c + right * halfW;

                waterBuf.Vertices.Add(l);
                waterBuf.Normals.Add(Vector3.up);
                waterBuf.Uvs.Add(new Vector2(0.5f, i));

                waterBuf.Vertices.Add(r);
                waterBuf.Normals.Add(Vector3.up);
                waterBuf.Uvs.Add(new Vector2(0.5f, i));

                if (i > 0)
                {
                    int prev = baseV + (i - 1) * 2;
                    int cur = baseV + i * 2;
                    AddUpwardTriangle(waterBuf, prev, cur, prev + 1);
                    AddUpwardTriangle(waterBuf, prev + 1, cur, cur + 1);

                    // Left & Right bank stone kerbs
                    Vector3 prevL = waterBuf.Vertices[prev];
                    Vector3 prevR = waterBuf.Vertices[prev + 1];
                    Vector3 bankOutL = (prevL - prevR).normalized;
                    EmitEmbankmentSegment(prevL, l, bankOutL, y, shoreBuf);
                    EmitEmbankmentSegment(r, prevR, -bankOutL, y, shoreBuf);
                }
            }
        }

        private static void EmitShoreEmbankment(Vector3[] ring, float waterY, bool outwardIsLeft, MeshBuffer shoreBuf)
        {
            if (ring == null || ring.Length < 3) return;

            // Signed area > 0 means CCW in XZ (right-hand interior = left? Wait: in Unity X right, Z forward:
            // let's compute outward normal explicitly away from polygon winding!)
            float area = SignedAreaXZ(ring);
            float windingSign = area >= 0f ? 1f : -1f;
            float sideSign = outwardIsLeft ? -windingSign : windingSign;

            int n = ring.Length;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = ring[i];
                Vector3 b = ring[(i + 1) % n];
                Vector3 seg = b - a;
                seg.y = 0f;
                if (seg.sqrMagnitude < 0.04f) continue;

                Vector3 fwd = seg.normalized;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                Vector3 outward = right * sideSign;
                EmitEmbankmentSegment(a, b, outward, waterY, shoreBuf);
            }
        }

        private static void EmitEmbankmentSegment(Vector3 a, Vector3 b, Vector3 outward, float waterY, MeshBuffer shoreBuf)
        {
            float bottomY = waterY - 0.16f;
            float topY = 0.04f;
            const float slopeW = 0.45f;
            const float rimW = 0.55f;

            Vector3 aIn = new Vector3(a.x, bottomY, a.z);
            Vector3 bIn = new Vector3(b.x, bottomY, b.z);
            Vector3 aTop = new Vector3(a.x + outward.x * slopeW, topY, a.z + outward.z * slopeW);
            Vector3 bTop = new Vector3(b.x + outward.x * slopeW, topY, b.z + outward.z * slopeW);
            Vector3 aOut = new Vector3(a.x + outward.x * (slopeW + rimW), topY, a.z + outward.z * (slopeW + rimW));
            Vector3 bOut = new Vector3(b.x + outward.x * (slopeW + rimW), topY, b.z + outward.z * (slopeW + rimW));

            float len = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
            AddQuad(shoreBuf, aIn, bIn, aTop, bTop, len);
            AddQuad(shoreBuf, aTop, bTop, aOut, bOut, len);
        }

        private static void AddQuad(MeshBuffer buf, Vector3 a0, Vector3 b0, Vector3 a1, Vector3 b1, float len)
        {
            int idx = buf.Vertices.Count;
            Vector3 n = Vector3.Cross(a1 - a0, b0 - a0);
            if (n.y < 0f) n = -n;
            if (n.sqrMagnitude < 1e-6f) n = Vector3.up;
            else n.Normalize();

            buf.Vertices.Add(a0); buf.Vertices.Add(b0); buf.Vertices.Add(a1); buf.Vertices.Add(b1);
            buf.Normals.Add(n); buf.Normals.Add(n); buf.Normals.Add(n); buf.Normals.Add(n);
            buf.Uvs.Add(new Vector2(0f, 0f));
            buf.Uvs.Add(new Vector2(len * 0.5f, 0f));
            buf.Uvs.Add(new Vector2(0f, 0.5f));
            buf.Uvs.Add(new Vector2(len * 0.5f, 0.5f));

            AddUpwardTriangle(buf, idx, idx + 2, idx + 1);
            AddUpwardTriangle(buf, idx + 1, idx + 2, idx + 3);
        }

        private static void TriangulatePolygonXZ(
            Vector3[] outerRing,
            List<Vector3[]> holes,
            float elevationY,
            MeshBuffer buf,
            float uvWorldScale)
        {
            var cleanOuter = CleanRingForPoly2Tri(outerRing);
            if (cleanOuter.Count < 3) return;

            bool triangulated = false;
            try
            {
                var polygon = new Polygon(cleanOuter);
                if (holes != null)
                {
                    foreach (var hole in holes)
                    {
                        var cleanHole = CleanRingForPoly2Tri(hole);
                        if (cleanHole.Count >= 3 && IsRingMostlyInsideXZ(cleanHole, cleanOuter))
                        {
                            polygon.AddHole(new Polygon(cleanHole));
                        }
                    }
                }

                var tcx = new DTSweepContext();
                tcx.PrepareTriangulation(polygon);
                DTSweep.Triangulate(tcx);

                if (polygon.Triangles != null && polygon.Triangles.Count > 0)
                {
                    var vMap = new Dictionary<uint, int>();
                    foreach (var tri in polygon.Triangles)
                    {
                        int i0 = GetOrAddPolyVertex(tri.Points[0], elevationY, uvWorldScale, buf, vMap);
                        int i1 = GetOrAddPolyVertex(tri.Points[1], elevationY, uvWorldScale, buf, vMap);
                        int i2 = GetOrAddPolyVertex(tri.Points[2], elevationY, uvWorldScale, buf, vMap);
                        AddUpwardTriangle(buf, i0, i1, i2);
                    }
                    triangulated = true;
                }
            }
            catch
            {
                // Fallback below
            }

            if (!triangulated)
            {
                // Ear-clipping fallback (without Poly2Tri failure) for messy self-touching OSM rings
                TriangulateEarClippingXZ(cleanOuter, elevationY, uvWorldScale, buf);
            }
        }

        private static List<PolygonPoint> CleanRingForPoly2Tri(Vector3[] ring)
        {
            var result = new List<PolygonPoint>();
            if (ring == null || ring.Length < 3) return result;

            var pts2D = new List<Vector2>(ring.Length);
            foreach (var p in ring)
            {
                Vector2 v = new Vector2(p.x, p.z);
                if (pts2D.Count == 0 || Vector2.Distance(pts2D[pts2D.Count - 1], v) >= 0.25f)
                {
                    pts2D.Add(v);
                }
            }

            if (pts2D.Count > 3 && Vector2.Distance(pts2D[0], pts2D[pts2D.Count - 1]) < 0.25f)
            {
                pts2D.RemoveAt(pts2D.Count - 1);
            }

            if (pts2D.Count < 3) return result;

            // Remove nearly-collinear points & nudge microscopic overlaps that can upset Poly2Tri
            for (int i = 0; i < pts2D.Count; i++)
            {
                Vector2 prev = pts2D[(i - 1 + pts2D.Count) % pts2D.Count];
                Vector2 cur = pts2D[i];
                Vector2 next = pts2D[(i + 1) % pts2D.Count];

                Vector2 e1 = (cur - prev).normalized;
                Vector2 e2 = (next - cur).normalized;
                if (Vector2.Dot(e1, e2) > 0.9999f && pts2D.Count > 4)
                    continue;

                result.Add(new PolygonPoint(cur.x, cur.y));
            }

            return result;
        }

        private static bool IsRingMostlyInsideXZ(List<PolygonPoint> inner, List<PolygonPoint> outer)
        {
            if (inner.Count == 0 || outer.Count < 3) return false;
            float cx = 0f, cz = 0f;
            foreach (var p in inner) { cx += p.Xf; cz += p.Yf; }
            cx /= inner.Count;
            cz /= inner.Count;

            bool inside = false;
            for (int i = 0, j = outer.Count - 1; i < outer.Count; j = i++)
            {
                float xi = outer[i].Xf, zi = outer[i].Yf;
                float xj = outer[j].Xf, zj = outer[j].Yf;
                if (((zi > cz) != (zj > cz)) &&
                    (cx < (xj - xi) * (cz - zi) / ((zj - zi) + 1e-6f) + xi))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static int GetOrAddPolyVertex(TriangulationPoint p, float y, float uvScale, MeshBuffer buf, Dictionary<uint, int> map)
        {
            if (map.TryGetValue(p.VertexCode, out int idx))
                return idx;

            idx = buf.Vertices.Count;
            map[p.VertexCode] = idx;
            buf.Vertices.Add(new Vector3(p.Xf, y, p.Yf));
            buf.Normals.Add(Vector3.up);
            buf.Uvs.Add(new Vector2(p.Xf * uvScale, p.Yf * uvScale));
            return idx;
        }

        private static void TriangulateEarClippingXZ(List<PolygonPoint> pts, float y, float uvScale, MeshBuffer buf)
        {
            int n = pts.Count;
            if (n < 3) return;

            var verts2 = new Vector2[n];
            var indices = new List<int>(n);
            int baseV = buf.Vertices.Count;
            for (int i = 0; i < n; i++)
            {
                verts2[i] = new Vector2(pts[i].Xf, pts[i].Yf);
                buf.Vertices.Add(new Vector3(verts2[i].x, y, verts2[i].y));
                buf.Normals.Add(Vector3.up);
                buf.Uvs.Add(verts2[i] * uvScale);
            }

            float area = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = verts2[i];
                Vector2 b = verts2[(i + 1) % n];
                area += a.x * b.y - b.x * a.y;
            }
            if (area > 0f)
            {
                for (int i = 0; i < n; i++) indices.Add(i);
            }
            else
            {
                for (int i = n - 1; i >= 0; i--) indices.Add(i);
            }

            int guard = 0;
            while (indices.Count >= 3 && guard++ < n * 4)
            {
                bool clipped = false;
                for (int i = 0; i < indices.Count; i++)
                {
                    int i0 = indices[(i - 1 + indices.Count) % indices.Count];
                    int i1 = indices[i];
                    int i2 = indices[(i + 1) % indices.Count];

                    Vector2 a = verts2[i0], b = verts2[i1], c = verts2[i2];
                    if ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x) <= 1e-5f)
                        continue;

                    bool empty = true;
                    for (int k = 0; k < indices.Count; k++)
                    {
                        int ik = indices[k];
                        if (ik == i0 || ik == i1 || ik == i2) continue;
                        if (PointInTri2D(verts2[ik], a, b, c)) { empty = false; break; }
                    }
                    if (!empty) continue;

                    AddUpwardTriangle(buf, baseV + i0, baseV + i1, baseV + i2);
                    indices.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }
        }

        private static bool PointInTri2D(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float c1 = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            float c2 = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            float c3 = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            return c1 >= 0f && c2 >= 0f && c3 >= 0f;
        }

        private static void AddUpwardTriangle(MeshBuffer buf, int i0, int i1, int i2)
        {
            Vector3 p0 = buf.Vertices[i0];
            Vector3 p1 = buf.Vertices[i1];
            Vector3 p2 = buf.Vertices[i2];
            Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
            if (cross.y >= 0f)
            {
                buf.Indices.Add(i0);
                buf.Indices.Add(i1);
                buf.Indices.Add(i2);
            }
            else
            {
                buf.Indices.Add(i0);
                buf.Indices.Add(i2);
                buf.Indices.Add(i1);
            }
        }

        private static float SignedAreaXZ(Vector3[] ring)
        {
            double sum = 0.0;
            for (int i = 0; i < ring.Length; i++)
            {
                Vector3 a = ring[i];
                Vector3 b = ring[(i + 1) % ring.Length];
                sum += (double)a.x * b.z - (double)b.x * a.z;
            }
            return (float)(0.5 * sum);
        }
    }
}
