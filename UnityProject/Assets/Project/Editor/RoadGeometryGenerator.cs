using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Runtime.MapData;
using Poly2Tri;

namespace Project.Editor
{
    /// <summary>
    /// Adapter and procedural mesh generator for canonical RoadNetworkData (M3-01 / M3-02 / M3-03).
    /// Constructs procedural road ribbons, colliders, lane markings, and grade-separated junction surfaces
    /// adhering strictly to canonical road profiles, widths, and vertical layers.
    /// </summary>
    public class RoadGeometryGenerator
    {
        public const string DefaultRootName = "[GeneratedRoadNetwork]";
        public const float DefaultMeshSpacing = 5.0f;
        public const float LayerElevationStep = 5.0f; // 5 meters per vertical grade layer (T-12)

        private Material _asphaltMat;
        private Material _dirtMat;
        private Material _pavementMat;
        private Material _cobblestoneMat;
        private Material _yellowMarkingMat;
        private Material _whiteMarkingMat;
        private Material _edgeMarkingMat;

        private sealed class RibbonMeshBuilder
        {
            public readonly List<Vector3> Vertices = new List<Vector3>(1024);
            public readonly List<Vector3> Normals = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Indices = new List<int>(1536);

            public bool HasGeometry => Indices.Count > 0;

            public void AddQuad(Vector3 bl, Vector3 br, Vector3 fl, Vector3 fr)
            {
                int baseIdx = Vertices.Count;
                Vertices.Add(bl);
                Vertices.Add(br);
                Vertices.Add(fl);
                Vertices.Add(fr);

                Normals.Add(Vector3.up);
                Normals.Add(Vector3.up);
                Normals.Add(Vector3.up);
                Normals.Add(Vector3.up);

                Uvs.Add(new Vector2(0f, 0f));
                Uvs.Add(new Vector2(1f, 0f));
                Uvs.Add(new Vector2(0f, 1f));
                Uvs.Add(new Vector2(1f, 1f));

                // Unity left-handed clockwise winding facing +Y: (bl, fl, br) and (fl, fr, br)
                Indices.Add(baseIdx);
                Indices.Add(baseIdx + 2);
                Indices.Add(baseIdx + 1);

                Indices.Add(baseIdx + 2);
                Indices.Add(baseIdx + 3);
                Indices.Add(baseIdx + 1);
            }

            public GameObject BuildObject(string name, Transform parent, Material mat)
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
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
                return go;
            }
        }

        public bool GenerateColliders = true;
        public bool GenerateMarkings = true;
        public bool GenerateJunctions = true;
        public bool GenerateBuildings = true;
        public bool GenerateSidewalks = true;
        public bool AutoFillStreetBuildings = true;
        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public bool GenerateWater = true;
        public bool GenerateLandAreas = true;
        public bool GenerateTrees = true;
        public bool GenerateGroundPlane = true;
        public GroundImageryProvider GroundImagery = GroundImageryProvider.ProceduralOnly;
        public bool PersistGroundImageryAsset = true;
        public HanoiLightingPreset LightingPreset = HanoiLightingPreset.HanoiSoftDaylight;
        public BuildingStyleMode BuildingStyle = BuildingStyleMode.HanoiHybrid;
        public float MeshSpacing = DefaultMeshSpacing;

        public RoadGeometryGenerator()
        {
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            HanoiMaterialManager.EnsureUrpPipelineActive();
            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;

            // Prefer Hanoi textured asphalt & sidewalk materials; fallback to Resources/procedural
            _asphaltMat = HanoiMaterialManager.GetAsphaltMaterial() ?? LoadCompatibleResourceMat("Asphalt", isUrp, new Color(0.2f, 0.2f, 0.22f));
            _dirtMat = LoadCompatibleResourceMat("Dirt", isUrp, new Color(0.45f, 0.35f, 0.25f));
            _pavementMat = HanoiMaterialManager.GetSidewalkMaterial() ?? LoadCompatibleResourceMat("Pavement", isUrp, new Color(0.6f, 0.6f, 0.6f));
            _cobblestoneMat = LoadCompatibleResourceMat("Cobblestone", isUrp, new Color(0.5f, 0.5f, 0.52f));

            // QCVN 41:2019 flat-ribbon URP Unlit road marking materials
            _yellowMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_Yellow", new Color(0.95f, 0.76f, 0.10f, 1.0f));
            _whiteMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_White", new Color(0.95f, 0.96f, 0.97f, 1.0f));
            _edgeMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_Edge", new Color(0.85f, 0.87f, 0.91f, 1.0f));
        }

        private Material CreateUnlitMarkingMaterial(string name, Color color)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = name };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            return mat;
        }

        private Material LoadCompatibleResourceMat(string resourceName, bool isUrp, Color fallbackColor)
        {
            var mat = Resources.Load<Material>(resourceName);
            if (mat != null)
            {
                if (!isUrp || (mat.shader != null && !mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase)))
                {
                    return mat;
                }
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
            }
            return CreateFallbackMaterial($"Road_{resourceName}", fallbackColor);
        }

        private Material CreateFallbackMaterial(string name, Color color)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Diffuse");
            var mat = new Material(shader) { name = name };
            mat.color = color;
            return mat;
        }

        /// <summary>
        /// Clears any previously generated road network hierarchy (M3-04 lifecycle).
        /// </summary>
        public static void Clear(GameObject root = null)
        {
            if (root == null)
            {
                root = GameObject.Find(DefaultRootName);
            }

            if (root != null)
            {
                // Clean up procedural mesh filters and colliders to avoid asset leaks (never destroy FBX/disk assets)
                var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
                foreach (var mf in meshFilters)
                {
                    if (mf != null && mf.sharedMesh != null && !UnityEditor.AssetDatabase.Contains(mf.sharedMesh))
                    {
                        UnityEngine.Object.DestroyImmediate(mf.sharedMesh);
                    }
                }

                var colliders = root.GetComponentsInChildren<MeshCollider>(true);
                foreach (var col in colliders)
                {
                    if (col != null && col.sharedMesh != null && !UnityEditor.AssetDatabase.Contains(col.sharedMesh))
                    {
                        UnityEngine.Object.DestroyImmediate(col.sharedMesh);
                    }
                }

                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        /// <summary>
        /// Generates complete procedural road network from canonical RoadNetworkData.
        /// </summary>
        public GameObject Generate(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data == null)
            {
                Debug.LogError("[RoadGeometryGenerator] Cannot generate: RoadNetworkData is null.");
                return null;
            }

            // Cleanup previous generation (M3-04)
            if (existingRoot != null)
            {
                Clear(existingRoot);
            }
            else
            {
                Clear();
            }

            var rootObj = new GameObject(DefaultRootName);
            var roadsParent = new GameObject("Roads");
            roadsParent.transform.SetParent(rootObj.transform, false);

            var junctionsParent = new GameObject("Intersections");
            junctionsParent.transform.SetParent(rootObj.transform, false);

            var markingsParent = new GameObject("Markings");
            markingsParent.transform.SetParent(rootObj.transform, false);

            var buildingsParent = new GameObject("Buildings");
            buildingsParent.transform.SetParent(rootObj.transform, false);

            // Index lanes by segment ID
            var lanesBySegment = new Dictionary<long, List<CanonicalLane>>();
            foreach (var lane in data.Lanes)
            {
                if (!lanesBySegment.TryGetValue(lane.ParentSegmentId, out var list))
                {
                    list = new List<CanonicalLane>();
                    lanesBySegment[lane.ParentSegmentId] = list;
                }
                list.Add(lane);
            }

            // 1. Precompute width taper profiles and generate Road Segments + batched QCVN 41:2019 boundary markings
            var taperSolver = RoadWidthTaperSolver.Build(data);
            var yellowMarkings = new RibbonMeshBuilder();
            var whiteMarkings = new RibbonMeshBuilder();
            var edgeMarkings = new RibbonMeshBuilder();

            foreach (var segment in data.Segments)
            {
                lanesBySegment.TryGetValue(segment.SegmentId, out var segmentLanes);
                GenerateRoadSegment(segment, segmentLanes, data, taperSolver, roadsParent.transform, yellowMarkings, whiteMarkings, edgeMarkings);
            }

            if (GenerateMarkings)
            {
                yellowMarkings.BuildObject("YellowCenterlines", markingsParent.transform, _yellowMarkingMat);
                whiteMarkings.BuildObject("WhiteLaneDividers", markingsParent.transform, _whiteMarkingMat);
                edgeMarkings.BuildObject("WhiteEdgeLines", markingsParent.transform, _edgeMarkingMat);
            }

            // 2. Generate Junction Surfaces
            if (GenerateJunctions && data.Junctions != null)
            {
                foreach (var junction in data.Junctions)
                {
                    GenerateJunctionSurface(junction, data, junctionsParent.transform, taperSolver);
                }
            }

            // 2b. Generate Raised Sidewalks & Bevelled Kerbs
            if (GenerateSidewalks)
            {
                var swGen = new SidewalkAndKerbGenerator
                {
                    GenerateColliders = GenerateColliders
                };
                swGen.Generate(data, rootObj.transform);
            }

            float buildingBaseY = GenerateSidewalks ? SidewalkAndKerbGenerator.KerbHeight : 0.0f;

            // 3. Generate 3D Buildings (F-02)
            if (GenerateBuildings && data.Buildings != null && data.Buildings.Count > 0)
            {
                var buildingGen = new BuildingGeometryGenerator
                {
                    GenerateColliders = GenerateColliders,
                    StyleMode = BuildingStyle,
                    BaseElevationY = buildingBaseY,
                    RoadSegments = data.Segments
                };
                buildingGen.GenerateBuildings(data.Buildings, buildingsParent.transform);
            }

            // 4. Auto-fill empty street blocks with Hanoi tube-house rows + alleys + interior blocks
            if (GenerateBuildings && AutoFillStreetBuildings && BuildingStyle != BuildingStyleMode.LegacySolidColors)
            {
                var infillGen = new StreetLotInfillGenerator
                {
                    EnableServiceAlleyInfill = EnableServiceAlleyInfill,
                    EnableInteriorBlockInfill = EnableInteriorBlockInfill
                };
                infillGen.Generate(data, rootObj.transform, buildingBaseY, GenerateSidewalks);
            }

            // 5. Generate IRL Environment (Base Ground Plane / Satellite Imagery, Water Bodies + Islands, Parks/Grass/Plazas, 3D Trees)
            if (GenerateGroundPlane || GenerateWater || GenerateLandAreas || GenerateTrees)
            {
                var envGen = new EnvironmentGeometryGenerator
                {
                    GenerateGroundPlane = GenerateGroundPlane,
                    GenerateWater = GenerateWater,
                    GenerateLandAreas = GenerateLandAreas,
                    GenerateColliders = GenerateColliders,
                    GroundImagery = GroundImagery,
                    PersistGroundImageryAsset = PersistGroundImageryAsset,
                    LightingPreset = LightingPreset
                };
                GameObject envObj = envGen.Generate(data, rootObj.transform);

                if (GenerateTrees && envObj != null)
                {
                    var treeGen = new TreeScatterGenerator();
                    treeGen.Generate(data, envObj.transform);
                }
            }

            return rootObj;
        }

        /// <summary>
        /// Replaces ground-level Footway/Cycleway pavement ribbon meshes inside an existing generated
        /// road root so crossing mouths over vehicular streets are cleanly cut without touching other assets.
        /// </summary>
        public int RebuildClippedFootways(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data == null || data.Segments == null) return 0;
            GameObject root = existingRoot != null ? existingRoot : GameObject.Find(DefaultRootName);
            if (root == null) return 0;

            var segMap = new Dictionary<long, CanonicalRoadSegment>(data.Segments.Count);
            foreach (var seg in data.Segments)
            {
                if (seg != null) segMap[seg.SegmentId] = seg;
            }

            int updated = 0;
            var metas = root.GetComponentsInChildren<RoadSegmentMetadata>(true);
            foreach (var meta in metas)
            {
                if (meta == null) continue;
                if (meta.RoadClass != RoadClass.Footway && meta.RoadClass != RoadClass.Cycleway) continue;
                if (!segMap.TryGetValue(meta.SegmentId, out var seg) || seg.Layer != 0) continue;

                var runs = SidewalkAndKerbGenerator.ClipNonVehicularRuns(seg, data, spacing: 1.0f, margin: 0.85f);
                float halfWidth = seg.TotalWidth > 0 ? seg.TotalWidth * 0.5f : 1.0f;
                float layerElevation = seg.Layer * LayerElevationStep + 0.045f;

                var mf = meta.GetComponent<MeshFilter>();
                var mc = meta.GetComponent<MeshCollider>();
                var mr = meta.GetComponent<MeshRenderer>();

                if (runs.Count == 0)
                {
                    if (mf != null) mf.sharedMesh = null;
                    if (mc != null) mc.sharedMesh = null;
                    if (mr != null) mr.enabled = false;
                }
                else
                {
                    Mesh mesh = BuildMultiRunRibbonMesh(meta.gameObject.name, runs, halfWidth, halfWidth, layerElevation);
                    if (mf != null) mf.sharedMesh = mesh;
                    if (mc != null) mc.sharedMesh = mesh;
                    if (mr != null) mr.enabled = true;
                }
                updated++;
            }

            return updated;
        }

        /// <summary>
        /// Rebuilds tapered vehicular road ribbons, junction surfaces at tapered junctions, and batched
        /// QCVN 41:2019 markings inside an existing generated road root so width-reduction merges
        /// (e.g. 21m -> 10.5m at J#64) taper cleanly without recreating unrelated scene objects.
        /// </summary>
        public int RebuildTaperedRoadsAndMarkings(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data == null || data.Segments == null) return 0;
            GameObject root = existingRoot != null ? existingRoot : GameObject.Find(DefaultRootName);
            if (root == null) return 0;

            var taperSolver = RoadWidthTaperSolver.Build(data);
            var segMap = new Dictionary<long, CanonicalRoadSegment>(data.Segments.Count);
            foreach (var seg in data.Segments)
            {
                if (seg != null) segMap[seg.SegmentId] = seg;
            }

            int updatedRoads = 0;
            var metas = root.GetComponentsInChildren<RoadSegmentMetadata>(true);
            foreach (var meta in metas)
            {
                if (meta == null || !taperSolver.HasTaper(meta.SegmentId)) continue;
                if (!segMap.TryGetValue(meta.SegmentId, out var seg) || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                var sampled = SamplePolyline(seg.Polyline, 2.0f);
                if (sampled.Count < 2) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float layerElevation = seg.Layer * LayerElevationStep;
                Mesh mesh = BuildMultiRunRibbonMesh(
                    meta.gameObject.name,
                    new List<List<Vector3>> { sampled },
                    leftOff, rightOff, layerElevation,
                    taperSolver, seg.SegmentId);

                var mf = meta.GetComponent<MeshFilter>();
                var mc = meta.GetComponent<MeshCollider>();
                if (mf != null) mf.sharedMesh = mesh;
                if (mc != null) mc.sharedMesh = mesh;
                updatedRoads++;
            }

            // Rebuild Intersections touching tapered segments so junction polygons use the tapered width
            var junctionsRoot = root.transform.Find("Intersections");
            if (junctionsRoot != null && data.Junctions != null)
            {
                foreach (var junc in data.Junctions)
                {
                    if (junc == null || junc.ConnectedSegmentIds == null) continue;
                    bool touchesTaper = false;
                    foreach (long sid in junc.ConnectedSegmentIds)
                    {
                        if (taperSolver.HasTaper(sid)) { touchesTaper = true; break; }
                    }
                    if (!touchesTaper) continue;

                    string jName = $"Junction_{junc.JunctionId}_Layer{junc.Layer}";
                    var existingJ = junctionsRoot.Find(jName);
                    if (existingJ != null) UnityEngine.Object.DestroyImmediate(existingJ.gameObject);
                    GenerateJunctionSurface(junc, data, junctionsRoot, taperSolver);
                }
            }

            // Rebuild batched markings so edge lines & lane dividers align with tapered widths
            if (GenerateMarkings)
            {
                var oldMarkings = root.transform.Find("Markings");
                if (oldMarkings != null) UnityEngine.Object.DestroyImmediate(oldMarkings.gameObject);
                var markingsParent = new GameObject("Markings");
                markingsParent.transform.SetParent(root.transform, false);

                var yellowMarkings = new RibbonMeshBuilder();
                var whiteMarkings = new RibbonMeshBuilder();
                var edgeMarkings = new RibbonMeshBuilder();

                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                    float spacing = taperSolver.HasTaper(seg.SegmentId) ? 2.0f : MeshSpacing;
                    var sampled = SamplePolyline(seg.Polyline, spacing);
                    if (sampled.Count < 2) continue;
                    float elev = seg.Layer * LayerElevationStep;
                    EmitSegmentBoundaryMarkings(seg, sampled, elev, yellowMarkings, whiteMarkings, edgeMarkings, taperSolver);
                }

                yellowMarkings.BuildObject("YellowCenterlines", markingsParent.transform, _yellowMarkingMat);
                whiteMarkings.BuildObject("WhiteLaneDividers", markingsParent.transform, _whiteMarkingMat);
                edgeMarkings.BuildObject("WhiteEdgeLines", markingsParent.transform, _edgeMarkingMat);
            }

            return updatedRoads;
        }

        private void GenerateRoadSegment(
            CanonicalRoadSegment segment,
            List<CanonicalLane> lanes,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            Transform roadsParent,
            RibbonMeshBuilder yellowMarkings,
            RibbonMeshBuilder whiteMarkings,
            RibbonMeshBuilder edgeMarkings)
        {
            if (segment.Polyline == null || segment.Polyline.Length < 2) return;

            string objName = $"Road_{segment.OsmWayId}_{segment.SubSegmentIndex}";
            if (!string.IsNullOrEmpty(segment.RoadName))
            {
                objName = $"{segment.RoadName} ({segment.OsmWayId}_{segment.SubSegmentIndex})";
            }

            bool isFootpath = (segment.RoadClass == RoadClass.Footway || segment.RoadClass == RoadClass.Cycleway) && segment.Layer == 0;
            List<List<Vector3>> clippedRuns = null;
            List<Vector3> sampledPoints;

            if (isFootpath)
            {
                clippedRuns = SidewalkAndKerbGenerator.ClipNonVehicularRuns(segment, data, spacing: 1.0f, margin: 0.85f);
                if (clippedRuns.Count == 0) return;
                sampledPoints = clippedRuns[0];
            }
            else
            {
                // Resample centerline points with finer spacing when a width taper is active
                float spacing = (taperSolver != null && taperSolver.HasTaper(segment.SegmentId)) ? 2.0f : MeshSpacing;
                sampledPoints = SamplePolyline(segment.Polyline, spacing);
                if (sampledPoints.Count < 2) return;
            }

            var roadObj = new GameObject(objName);
            roadObj.transform.SetParent(roadsParent, false);

            // Determine symmetric one-way vs per-direction two-way half-widths
            float halfWidth = segment.TotalWidth > 0 ? segment.TotalWidth * 0.5f : 3.5f;
            float rightOffset = (segment.Oneway == OnewayType.TwoWay && segment.ForwardWidth > 0) ? segment.ForwardWidth : halfWidth;
            float leftOffset = (segment.Oneway == OnewayType.TwoWay && segment.BackwardWidth > 0) ? segment.BackwardWidth : halfWidth;
            float footpathLift = (segment.RoadClass == RoadClass.Footway || segment.RoadClass == RoadClass.Cycleway) ? 0.045f : 0f;
            float layerElevation = segment.Layer * LayerElevationStep + footpathLift;

            Mesh mesh = isFootpath
                ? BuildMultiRunRibbonMesh(objName, clippedRuns, leftOffset, rightOffset, layerElevation)
                : BuildMultiRunRibbonMesh(objName, new List<List<Vector3>> { sampledPoints }, leftOffset, rightOffset, layerElevation, taperSolver, segment.SegmentId);

            var mf = roadObj.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = roadObj.AddComponent<MeshRenderer>();
            mr.sharedMaterial = GetMaterialForRoadClass(segment.RoadClass);

            if (GenerateColliders)
            {
                var col = roadObj.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }

            // Attach Metadata
            var meta = roadObj.AddComponent<RoadSegmentMetadata>();
            if (meta != null)
            {
                meta.SegmentId = segment.SegmentId;
                meta.OsmWayId = segment.OsmWayId;
                meta.SubSegmentIndex = segment.SubSegmentIndex;
                meta.RoadName = segment.RoadName;
                meta.RoadClass = segment.RoadClass;
                meta.Oneway = segment.Oneway;
                meta.TotalWidth = segment.TotalWidth;
                meta.ForwardWidth = segment.ForwardWidth;
                meta.BackwardWidth = segment.BackwardWidth;
                meta.ForwardLaneCount = segment.ForwardLaneCount;
                meta.BackwardLaneCount = segment.BackwardLaneCount;
                meta.TotalLaneCount = segment.TotalLaneCount;
                meta.SpeedLimitMps = segment.SpeedLimitMps;
                meta.Layer = segment.Layer;
                meta.IsBridge = segment.IsBridge;
                meta.IsTunnel = segment.IsTunnel;
                meta.IsRoundabout = segment.IsRoundabout;
                meta.ForwardLaneIds = segment.ForwardLaneIds != null ? new List<string>(segment.ForwardLaneIds) : new List<string>();
                meta.BackwardLaneIds = segment.BackwardLaneIds != null ? new List<string>(segment.BackwardLaneIds) : new List<string>();
            }

            // Populate cached lane centerlines for Scene Gizmos
            if (lanes != null)
            {
                foreach (var lane in lanes)
                {
                    if (lane.Centerline == null || lane.Centerline.Length < 2) continue;

                    // Elevate centerline according to layer
                    var elevatedCenterline = new Vector3[lane.Centerline.Length];
                    for (int k = 0; k < lane.Centerline.Length; k++)
                    {
                        elevatedCenterline[k] = lane.Centerline[k] + Vector3.up * (layerElevation + 0.03f);
                    }

                    if (meta != null)
                    {
                        if (lane.TravelDirection > 0)
                            meta.CachedForwardCenterlines.Add(elevatedCenterline);
                        else
                            meta.CachedBackwardCenterlines.Add(elevatedCenterline);
                    }
                }
            }

            // Emit QCVN 41:2019 boundary markings (yellow centerlines, white dashed lane dividers, edge lines)
            if (GenerateMarkings)
            {
                EmitSegmentBoundaryMarkings(segment, sampledPoints, layerElevation, yellowMarkings, whiteMarkings, edgeMarkings, taperSolver);
            }
        }

        private static Mesh BuildMultiRunRibbonMesh(
            string objName,
            List<List<Vector3>> runs,
            float leftOffset,
            float rightOffset,
            float layerElevation,
            RoadWidthTaperSolver taperSolver = null,
            long segmentId = 0L)
        {
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var normals = new List<Vector3>();
            var indices = new List<int>();

            bool useTaper = taperSolver != null && segmentId != 0L && taperSolver.HasTaper(segmentId);

            foreach (var sampledPoints in runs)
            {
                if (sampledPoints == null || sampledPoints.Count < 2) continue;

                float totalRunLen = 0f;
                for (int k = 1; k < sampledPoints.Count; k++)
                    totalRunLen += Vector3.Distance(sampledPoints[k - 1], sampledPoints[k]);

                Vector3 prevRight = Vector3.zero;
                Vector3 prevLeft = Vector3.zero;
                Vector3 prevCenter = Vector3.zero;
                float prevLeftOff = leftOffset;
                float prevRightOff = rightOffset;
                float distAlong = 0f;

                for (int i = 0; i < sampledPoints.Count; i++)
                {
                    Vector3 current = sampledPoints[i];
                    current.y += layerElevation;

                    if (i > 0)
                    {
                        distAlong += Vector3.Distance(prevCenter, current);
                    }

                    Vector3 forward;
                    if (i == 0)
                        forward = (sampledPoints[1] - sampledPoints[0]).normalized;
                    else if (i == sampledPoints.Count - 1)
                        forward = (sampledPoints[i] - sampledPoints[i - 1]).normalized;
                    else
                    {
                        Vector3 d1 = (sampledPoints[i] - sampledPoints[i - 1]).normalized;
                        Vector3 d2 = (sampledPoints[i + 1] - sampledPoints[i]).normalized;
                        forward = (d1 + d2).normalized;
                    }
                    if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;

                    float curLeftOff = leftOffset;
                    float curRightOff = rightOffset;
                    if (useTaper)
                    {
                        taperSolver.EvaluateOffsets(segmentId, distAlong, totalRunLen, leftOffset, rightOffset, out curLeftOff, out curRightOff);
                    }

                    Vector3 rightNormal = Vector3.Cross(Vector3.up, forward).normalized;
                    Vector3 rightPt = current + rightNormal * curRightOff;
                    Vector3 leftPt = current - rightNormal * curLeftOff;

                    if (i > 0)
                    {
                        int baseIdx = vertices.Count;
                        float segLen = Vector3.Distance(prevCenter, current);
                        float vCoord0 = (distAlong - segLen) * 0.1f;
                        float vCoord1 = distAlong * 0.1f;

                        vertices.Add(prevLeft);
                        vertices.Add(prevRight);
                        vertices.Add(leftPt);
                        vertices.Add(rightPt);

                        uvs.Add(new Vector2(-prevLeftOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(prevRightOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(-curLeftOff * 0.1f, vCoord1));
                        uvs.Add(new Vector2(curRightOff * 0.1f, vCoord1));

                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);

                        indices.Add(baseIdx);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 1);

                        indices.Add(baseIdx + 1);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 3);
                    }

                    prevCenter = current;
                    prevRight = rightPt;
                    prevLeft = leftPt;
                    prevLeftOff = curLeftOff;
                    prevRightOff = curRightOff;
                }
            }

            var mesh = new Mesh
            {
                name = $"{objName}_Mesh",
                indexFormat = vertices.Count > 65000
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private void EmitSegmentBoundaryMarkings(
            CanonicalRoadSegment segment,
            List<Vector3> sampledPoints,
            float layerElevation,
            RibbonMeshBuilder yellowBuilder,
            RibbonMeshBuilder whiteBuilder,
            RibbonMeshBuilder edgeBuilder,
            RoadWidthTaperSolver taperSolver = null)
        {
            if (sampledPoints == null || sampledPoints.Count < 2) return;
            if (segment.RoadClass == RoadClass.Pedestrian ||
                segment.RoadClass == RoadClass.Footway ||
                segment.RoadClass == RoadClass.Cycleway ||
                segment.RoadClass == RoadClass.Track ||
                segment.RoadClass == RoadClass.Other)
            {
                return;
            }

            float y = layerElevation + 0.025f;
            float totalWidth = segment.TotalWidth > 0f ? segment.TotalWidth : 7.0f;
            float halfWidth = totalWidth * 0.5f;
            RoadWidthTaperSolver.GetBaseOffsets(segment, out float baseLeftOff, out float baseRightOff);
            bool useTaper = taperSolver != null && taperSolver.HasTaper(segment.SegmentId);

            // Compute trimmed polyline (inset ends slightly so markings don't intrude into intersection boxes)
            float totalLen = 0f;
            for (int i = 1; i < sampledPoints.Count; i++)
                totalLen += Vector3.Distance(sampledPoints[i - 1], sampledPoints[i]);

            float endTrim = totalLen > 6.0f ? 1.2f : 0f;
            float minDist = endTrim;
            float maxDist = totalLen - endTrim;
            if (maxDist <= minDist + 0.5f) return;

            if (segment.Oneway == OnewayType.TwoWay)
            {
                if (segment.ForwardLaneCount > 0 && segment.BackwardLaneCount > 0)
                {
                    if (segment.TotalLaneCount >= 4)
                    {
                        EmitRibbonLine(yellowBuilder, sampledPoints, y, -0.11f, 0.10f, minDist, maxDist, dashed: false);
                        EmitRibbonLine(yellowBuilder, sampledPoints, y, +0.11f, 0.10f, minDist, maxDist, dashed: false);
                    }
                    else
                    {
                        EmitRibbonLine(yellowBuilder, sampledPoints, y, 0.0f, 0.14f, minDist, maxDist, dashed: false);
                    }

                    float fwdWidth = segment.ForwardWidth > 0f ? segment.ForwardWidth : halfWidth;
                    float fwdLaneW = fwdWidth / segment.ForwardLaneCount;
                    for (int k = 1; k < segment.ForwardLaneCount; k++)
                    {
                        float frac = k / (float)segment.ForwardLaneCount;
                        EmitRibbonLine(whiteBuilder, sampledPoints, y, +k * fwdLaneW, 0.12f, minDist, maxDist, dashed: true,
                            useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, +frac, edgeInset: 0f);
                    }

                    float bwdWidth = segment.BackwardWidth > 0f ? segment.BackwardWidth : halfWidth;
                    float bwdLaneW = bwdWidth / segment.BackwardLaneCount;
                    for (int k = 1; k < segment.BackwardLaneCount; k++)
                    {
                        float frac = k / (float)segment.BackwardLaneCount;
                        EmitRibbonLine(whiteBuilder, sampledPoints, y, -k * bwdLaneW, 0.12f, minDist, maxDist, dashed: true,
                            useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, -frac, edgeInset: 0f);
                    }
                }
            }
            else
            {
                int laneCount = segment.TotalLaneCount > 0
                    ? segment.TotalLaneCount
                    : Mathf.Max(segment.ForwardLaneCount, segment.BackwardLaneCount);
                if (laneCount >= 2)
                {
                    float laneW = totalWidth / laneCount;
                    for (int k = 1; k < laneCount; k++)
                    {
                        float offset = -halfWidth + k * laneW;
                        float normFrac = -1f + 2f * (k / (float)laneCount); // [-1..+1] across full width
                        EmitRibbonLine(whiteBuilder, sampledPoints, y, offset, 0.12f, minDist, maxDist, dashed: true,
                            useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, normFrac, edgeInset: 0f);
                    }
                }
            }

            // Solid white edge lines on major urban arterials (Primary/Secondary/Trunk/Motorway)
            if (IsMajorArterial(segment.RoadClass) && totalWidth >= 5.0f)
            {
                float posEdge = (segment.Oneway == OnewayType.TwoWay && segment.ForwardWidth > 0f) ? segment.ForwardWidth : halfWidth;
                float negEdge = (segment.Oneway == OnewayType.TwoWay && segment.BackwardWidth > 0f) ? segment.BackwardWidth : halfWidth;
                EmitRibbonLine(edgeBuilder, sampledPoints, y, +posEdge - 0.15f, 0.12f, minDist, maxDist, dashed: false,
                    useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, +1f, edgeInset: 0.15f);
                EmitRibbonLine(edgeBuilder, sampledPoints, y, -negEdge + 0.15f, 0.12f, minDist, maxDist, dashed: false,
                    useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, -1f, edgeInset: 0.15f);
            }
        }

        private static bool IsMajorArterial(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Motorway:
                case RoadClass.MotorwayLink:
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return true;
                default:
                    return false;
            }
        }

        private static void EmitRibbonLine(
            RibbonMeshBuilder builder,
            List<Vector3> sampledPoints,
            float y,
            float lateralOffset,
            float lineWidth,
            float minDist,
            float maxDist,
            bool dashed,
            RoadWidthTaperSolver taperSolver = null,
            long segmentId = 0L,
            float baseLeftOff = 0f,
            float baseRightOff = 0f,
            float totalLen = 0f,
            float normalizedSideFrac = 0f,
            float edgeInset = 0f)
        {
            const float dashLen = 3.0f;
            const float gapLen = 4.0f;
            const float cycleLen = dashLen + gapLen;

            float halfW = lineWidth * 0.5f;
            int count = sampledPoints.Count;

            // Precompute right vectors matching OsmToRoadNetworkParser.OffsetPolyline: Cross(up, forward) = Right
            var centers = new Vector3[count];
            var rights = new Vector3[count];
            var cumDist = new float[count];

            float accum = 0f;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) accum += Vector3.Distance(sampledPoints[i - 1], sampledPoints[i]);
                cumDist[i] = accum;

                Vector3 fwd;
                if (i == 0) fwd = sampledPoints[1] - sampledPoints[0];
                else if (i == count - 1) fwd = sampledPoints[i] - sampledPoints[i - 1];
                else fwd = (sampledPoints[i] - sampledPoints[i - 1]).normalized + (sampledPoints[i + 1] - sampledPoints[i]).normalized;

                fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
                else fwd.Normalize();

                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                rights[i] = right;

                float curLat = lateralOffset;
                if (taperSolver != null && totalLen > 1e-3f)
                {
                    taperSolver.EvaluateOffsets(segmentId, accum, totalLen, baseLeftOff, baseRightOff, out float curL, out float curR);
                    if (normalizedSideFrac > 0f)
                        curLat = Mathf.Max(0f, curR * normalizedSideFrac - edgeInset);
                    else if (normalizedSideFrac < 0f)
                        curLat = Mathf.Min(0f, curL * normalizedSideFrac + edgeInset);
                }

                Vector3 pt = sampledPoints[i];
                pt.y = y;
                centers[i] = pt + right * curLat;
            }

            for (int i = 0; i < count - 1; i++)
            {
                float d0 = cumDist[i];
                float d1 = cumDist[i + 1];
                float segLen = d1 - d0;
                if (segLen < 0.01f) continue;

                float clipStart = Mathf.Max(d0, minDist);
                float clipEnd = Mathf.Min(d1, maxDist);
                if (clipEnd <= clipStart + 0.01f) continue;

                if (!dashed)
                {
                    EmitRibbonSubSegment(builder, centers[i], centers[i + 1], rights[i], rights[i + 1],
                        (clipStart - d0) / segLen, (clipEnd - d0) / segLen, halfW);
                }
                else
                {
                    int firstCycle = Mathf.Max(0, Mathf.FloorToInt((clipStart - minDist) / cycleLen));
                    int lastCycle = Mathf.FloorToInt((clipEnd - minDist) / cycleLen) + 1;
                    for (int c = firstCycle; c <= lastCycle; c++)
                    {
                        float cycleStart = minDist + c * cycleLen;
                        float dashS = Mathf.Max(clipStart, cycleStart);
                        float dashE = Mathf.Min(clipEnd, cycleStart + dashLen);
                        if (dashE > dashS + 0.05f)
                        {
                            EmitRibbonSubSegment(builder, centers[i], centers[i + 1], rights[i], rights[i + 1],
                                (dashS - d0) / segLen, (dashE - d0) / segLen, halfW);
                        }
                    }
                }
            }
        }

        private static void EmitRibbonSubSegment(
            RibbonMeshBuilder builder,
            Vector3 c0,
            Vector3 c1,
            Vector3 r0,
            Vector3 r1,
            float t0,
            float t1,
            float halfW)
        {
            Vector3 p0 = Vector3.Lerp(c0, c1, t0);
            Vector3 p1 = Vector3.Lerp(c0, c1, t1);
            Vector3 n0 = Vector3.Lerp(r0, r1, t0);
            if (n0.sqrMagnitude > 1e-6f) n0.Normalize(); else n0 = r0;
            Vector3 n1 = Vector3.Lerp(r0, r1, t1);
            if (n1.sqrMagnitude > 1e-6f) n1.Normalize(); else n1 = r1;

            builder.AddQuad(
                p0 - n0 * halfW,
                p0 + n0 * halfW,
                p1 - n1 * halfW,
                p1 + n1 * halfW);
        }

        private void GenerateJunctionSurface(CanonicalJunction junction, RoadNetworkData data, Transform junctionsParent, RoadWidthTaperSolver taperSolver = null)
        {
            if (junction.ConnectedSegmentIds == null || junction.ConnectedSegmentIds.Count < 2) return;

            // Grade-separation check: collect segment endpoints meeting at this junction with identical Layer (T-12)
            var layerGroups = new Dictionary<sbyte, List<Vector3>>();
            foreach (var segId in junction.ConnectedSegmentIds)
            {
                if (data.TryGetSegment(segId, out var segment))
                {
                    if (!layerGroups.TryGetValue(segment.Layer, out var group))
                    {
                        group = new List<Vector3>();
                        layerGroups[segment.Layer] = group;
                    }

                    // Find which end connects to junction
                    float distStart = Vector3.Distance(segment.StartPosition, junction.Position);
                    float distEnd = Vector3.Distance(segment.EndPosition, junction.Position);

                    bool atStart = distStart < distEnd;
                    Vector3 endPt = atStart ? segment.StartPosition : segment.EndPosition;
                    Vector3 dir = (atStart ? (segment.Polyline[1] - segment.Polyline[0]) : (segment.Polyline[segment.Polyline.Length - 1] - segment.Polyline[segment.Polyline.Length - 2])).normalized;
                    Vector3 normal = Vector3.Cross(dir, Vector3.up).normalized;

                    RoadWidthTaperSolver.GetBaseOffsets(segment, out float leftOff, out float rightOff);
                    if (taperSolver != null && taperSolver.TryGetTaper(segment.SegmentId, out var tp))
                    {
                        if (atStart && tp.HasStartTaper) { leftOff = tp.StartLeftOff; rightOff = tp.StartRightOff; }
                        else if (!atStart && tp.HasEndTaper) { leftOff = tp.EndLeftOff; rightOff = tp.EndRightOff; }
                    }
                    group.Add(endPt + normal * leftOff);
                    group.Add(endPt - normal * rightOff);
                }
            }

            foreach (var kvp in layerGroups)
            {
                sbyte layer = kvp.Key;
                var perimeterPoints = kvp.Value;

                if (perimeterPoints.Count < 3) continue;

                float layerElevation = layer * LayerElevationStep;
                var junctionObj = new GameObject($"Junction_{junction.JunctionId}_Layer{layer}");
                junctionObj.transform.SetParent(junctionsParent, false);

                // Sort perimeter points in angular order around center to form clean 2D polygon
                Vector3 center = junction.Position;
                perimeterPoints.Sort((a, b) =>
                {
                    float angleA = Mathf.Atan2(a.z - center.z, a.x - center.x);
                    float angleB = Mathf.Atan2(b.z - center.z, b.x - center.x);
                    return angleA.CompareTo(angleB);
                });

                // Triangulate using Poly2Tri
                var polyPoints = new List<PolygonPoint>(perimeterPoints.Count);
                foreach (var pt in perimeterPoints)
                {
                    polyPoints.Add(new PolygonPoint(pt.x, pt.z));
                }

                try
                {
                    var polygon = new Polygon(polyPoints);
                    var tcx = new DTSweepContext();
                    tcx.PrepareTriangulation(polygon);
                    DTSweep.Triangulate(tcx);

                    var vertices = new List<Vector3>();
                    var uvs = new List<Vector2>();
                    var normals = new List<Vector3>();
                    var triangles = new List<int>();
                    var vertexMap = new Dictionary<uint, int>();

                    foreach (var tri in polygon.Triangles)
                    {
                        int i0 = GetOrAddVertex(tri.Points[0], layerElevation, vertices, uvs, normals, vertexMap);
                        int i1 = GetOrAddVertex(tri.Points[1], layerElevation, vertices, uvs, normals, vertexMap);
                        int i2 = GetOrAddVertex(tri.Points[2], layerElevation, vertices, uvs, normals, vertexMap);

                        // Unity clockwise winding
                        triangles.Add(i0);
                        triangles.Add(i2);
                        triangles.Add(i1);
                    }

                    if (triangles.Count > 0)
                    {
                        var mesh = new Mesh { name = $"Junction_{junction.JunctionId}_Mesh" };
                        mesh.SetVertices(vertices);
                        mesh.SetNormals(normals);
                        mesh.SetUVs(0, uvs);
                        mesh.SetTriangles(triangles, 0);
                        mesh.RecalculateBounds();

                        var mf = junctionObj.AddComponent<MeshFilter>();
                        mf.sharedMesh = mesh;

                        var mr = junctionObj.AddComponent<MeshRenderer>();
                        mr.sharedMaterial = _asphaltMat;

                        if (GenerateColliders)
                        {
                            var col = junctionObj.AddComponent<MeshCollider>();
                            col.sharedMesh = mesh;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RoadGeometryGenerator] Poly2Tri triangulation skipped for junction {junction.JunctionId}: {ex.Message}");
                }
            }
        }

        private int GetOrAddVertex(TriangulationPoint p, float elevation, List<Vector3> vertices, List<Vector2> uvs, List<Vector3> normals, Dictionary<uint, int> map)
        {
            if (map.TryGetValue(p.VertexCode, out int idx))
                return idx;

            idx = vertices.Count;
            map[p.VertexCode] = idx;

            vertices.Add(new Vector3(p.Xf, elevation, p.Yf));
            uvs.Add(new Vector2(p.Xf * 0.1f, p.Yf * 0.1f));
            normals.Add(Vector3.up);

            return idx;
        }

        private Material GetMaterialForRoadClass(RoadClass roadClass)
        {
            switch (roadClass)
            {
                case RoadClass.Footway:
                case RoadClass.Cycleway:
                    return _pavementMat;

                case RoadClass.LivingStreet:
                case RoadClass.Pedestrian:
                    return _cobblestoneMat;

                case RoadClass.Track:
                case RoadClass.Unclassified:
                    return _dirtMat;

                default:
                    return _asphaltMat;
            }
        }

        private List<Vector3> SamplePolyline(Vector3[] polyline, float spacing)
        {
            var result = new List<Vector3>();
            if (polyline == null || polyline.Length == 0) return result;

            result.Add(polyline[0]);
            float accumulatedDist = 0f;

            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 p0 = polyline[i - 1];
                Vector3 p1 = polyline[i];
                float segLen = Vector3.Distance(p0, p1);

                if (segLen <= 0.001f) continue;

                while (accumulatedDist + segLen >= spacing)
                {
                    float remain = spacing - accumulatedDist;
                    float t = remain / segLen;
                    Vector3 interp = Vector3.Lerp(p0, p1, t);
                    result.Add(interp);

                    p0 = interp;
                    segLen = Vector3.Distance(p0, p1);
                    accumulatedDist = 0f;
                }

                accumulatedDist += segLen;
            }

            // Always add final point
            if (Vector3.Distance(result[result.Count - 1], polyline[polyline.Length - 1]) > 0.1f)
            {
                result.Add(polyline[polyline.Length - 1]);
            }

            return result;
        }
    }
}
