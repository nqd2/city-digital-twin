using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity.Materials;
using Project.RoadNetwork;
using Project.RoadNetwork.Unity;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for procedural road ribbons, grade-separated junctions,
    /// and QCVN 41:2019 batched boundary markings (zero UnityEditor dependencies).
    /// </summary>
    public sealed class RoadSceneBuilder
    {
        public const string DefaultRootName = "[GeneratedRoadNetwork]";
        public const float DefaultMeshSpacing = 5.0f;
        public const float LayerElevationStep = 5.0f;

        private readonly IRoadMaterialProvider _materials;
        private readonly IPolygonTriangulator2D _triangulator;

        private Material _asphaltMat;
        private Material _dirtMat;
        private Material _pavementMat;
        private Material _cobblestoneMat;
        private Material _yellowMarkingMat;
        private Material _whiteMarkingMat;
        private Material _edgeMarkingMat;

        public bool GenerateColliders = true;
        public bool GenerateMarkings = true;
        public bool GenerateJunctions = true;
        public float MeshSpacing = DefaultMeshSpacing;

        public RoadSceneBuilder(IRoadMaterialProvider materials = null, IPolygonTriangulator2D triangulator = null)
        {
            _materials = materials;
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;

            _asphaltMat = _materials?.GetAsphaltMaterial() ?? LoadCompatibleResourceMat("Asphalt", isUrp, new Color(0.2f, 0.2f, 0.22f));
            _dirtMat = LoadCompatibleResourceMat("Dirt", isUrp, new Color(0.45f, 0.35f, 0.25f));
            _pavementMat = _materials?.GetSidewalkMaterial() ?? LoadCompatibleResourceMat("Pavement", isUrp, new Color(0.6f, 0.6f, 0.6f));
            _cobblestoneMat = LoadCompatibleResourceMat("Cobblestone", isUrp, new Color(0.5f, 0.5f, 0.52f));

            _yellowMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_Yellow", new Color(0.95f, 0.76f, 0.10f, 1.0f));
            _whiteMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_White", new Color(0.95f, 0.96f, 0.97f, 1.0f));
            _edgeMarkingMat = CreateUnlitMarkingMaterial("RoadMarking_Edge", new Color(0.85f, 0.87f, 0.91f, 1.0f));
        }

        private static Material CreateUnlitMarkingMaterial(string name, Color color)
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

        private static Material LoadCompatibleResourceMat(string resourceName, bool isUrp, Color fallbackColor)
        {
            var mat = Resources.Load<Material>(resourceName);
            if (mat != null)
            {
                if (!isUrp || (mat.shader != null && !mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase)))
                    return mat;
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
            }
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Diffuse");
            var fallback = new Material(shader) { name = $"Road_{resourceName}" };
            fallback.color = fallbackColor;
            return fallback;
        }

        public static void Clear(GameObject root = null, Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (root == null) root = GameObject.Find(DefaultRootName);
            if (root == null) return;

            var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in meshFilters)
            {
                if (mf != null && mf.sharedMesh != null && (isPersistentAsset == null || !isPersistentAsset(mf.sharedMesh)))
                {
                    DestroySafe(mf.sharedMesh);
                }
            }

            var colliders = root.GetComponentsInChildren<MeshCollider>(true);
            foreach (var col in colliders)
            {
                if (col != null && col.sharedMesh != null && (isPersistentAsset == null || !isPersistentAsset(col.sharedMesh)))
                {
                    DestroySafe(col.sharedMesh);
                }
            }

            DestroySafe(root);
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        public void BuildRoadNetworkHierarchy(
            RoadNetworkData data,
            Transform roadsParent,
            Transform junctionsParent,
            Transform markingsParent)
        {
            var lanesBySegment = new Dictionary<long, List<CanonicalLane>>();
            if (data.Lanes != null)
            {
                foreach (var lane in data.Lanes)
                {
                    if (!lanesBySegment.TryGetValue(lane.ParentSegmentId, out var list))
                    {
                        list = new List<CanonicalLane>();
                        lanesBySegment[lane.ParentSegmentId] = list;
                    }
                    list.Add(lane);
                }
            }

            var taperSolver = RoadWidthTaperSolver.Build(data);
            var yellowMarkings = new MeshBlueprint("YellowCenterlines_Mesh", 1024);
            var whiteMarkings = new MeshBlueprint("WhiteLaneDividers_Mesh", 1024);
            var edgeMarkings = new MeshBlueprint("WhiteEdgeLines_Mesh", 1024);

            foreach (var segment in data.Segments)
            {
                lanesBySegment.TryGetValue(segment.SegmentId, out var segmentLanes);
                GenerateRoadSegment(segment, segmentLanes, data, taperSolver, roadsParent, yellowMarkings, whiteMarkings, edgeMarkings);
            }

            if (GenerateMarkings && markingsParent != null)
            {
                UnityMeshFactory.CreateMeshObject("YellowCenterlines", markingsParent, yellowMarkings, _yellowMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
                UnityMeshFactory.CreateMeshObject("WhiteLaneDividers", markingsParent, whiteMarkings, _whiteMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
                UnityMeshFactory.CreateMeshObject("WhiteEdgeLines", markingsParent, edgeMarkings, _edgeMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
            }

            if (GenerateJunctions && junctionsParent != null && data.Junctions != null)
            {
                foreach (var junction in data.Junctions)
                {
                    GenerateJunctionSurface(junction, data, junctionsParent, taperSolver);
                }
            }
        }

        public int RebuildClippedFootways(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data?.Segments == null) return 0;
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

                var runs = SidewalkLayoutSolver.ClipNonVehicularRuns(seg, data, spacing: 1.0f, margin: 0.85f);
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
                    var bp = RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{meta.gameObject.name}_Mesh", runs, halfWidth, halfWidth, layerElevation);
                    Mesh mesh = UnityMeshFactory.BuildMesh(bp);
                    if (mf != null) mf.sharedMesh = mesh;
                    if (mc != null) mc.sharedMesh = mesh;
                    if (mr != null) mr.enabled = true;
                }
                updated++;
            }

            return updated;
        }

        public int RebuildTaperedRoadsAndMarkings(RoadNetworkData data, GameObject existingRoot = null)
        {
            if (data?.Segments == null) return 0;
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

                var sampled = PolylineMath2D.SamplePolyline(seg.Polyline, 2.0f);
                if (sampled.Count < 2) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float layerElevation = seg.Layer * LayerElevationStep;
                var bp = RoadRibbonBuilder.BuildMultiRunRibbonBlueprint(
                    $"{meta.gameObject.name}_Mesh",
                    new List<List<Vector3>> { sampled },
                    leftOff, rightOff, layerElevation, taperSolver, seg.SegmentId);
                Mesh mesh = UnityMeshFactory.BuildMesh(bp);

                var mf = meta.GetComponent<MeshFilter>();
                var mc = meta.GetComponent<MeshCollider>();
                if (mf != null) mf.sharedMesh = mesh;
                if (mc != null) mc.sharedMesh = mesh;
                updatedRoads++;
            }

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
                    if (existingJ != null) DestroySafe(existingJ.gameObject);
                    GenerateJunctionSurface(junc, data, junctionsRoot, taperSolver);
                }
            }

            if (GenerateMarkings)
            {
                var oldMarkings = root.transform.Find("Markings");
                if (oldMarkings != null) DestroySafe(oldMarkings.gameObject);
                var markingsParent = new GameObject("Markings");
                markingsParent.transform.SetParent(root.transform, false);

                var yellowMarkings = new MeshBlueprint("YellowCenterlines_Mesh", 1024);
                var whiteMarkings = new MeshBlueprint("WhiteLaneDividers_Mesh", 1024);
                var edgeMarkings = new MeshBlueprint("WhiteEdgeLines_Mesh", 1024);

                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                    float spacing = taperSolver.HasTaper(seg.SegmentId) ? 2.0f : MeshSpacing;
                    var sampled = PolylineMath2D.SamplePolyline(seg.Polyline, spacing);
                    if (sampled.Count < 2) continue;
                    float elev = seg.Layer * LayerElevationStep;
                    RoadMarkingBuilder.EmitSegmentBoundaryMarkings(seg, sampled, elev, yellowMarkings, whiteMarkings, edgeMarkings, taperSolver);
                }

                UnityMeshFactory.CreateMeshObject("YellowCenterlines", markingsParent.transform, yellowMarkings, _yellowMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
                UnityMeshFactory.CreateMeshObject("WhiteLaneDividers", markingsParent.transform, whiteMarkings, _whiteMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
                UnityMeshFactory.CreateMeshObject("WhiteEdgeLines", markingsParent.transform, edgeMarkings, _edgeMarkingMat, addCollider: false, castShadows: false, receiveShadows: true);
            }

            return updatedRoads;
        }

        private void GenerateRoadSegment(
            CanonicalRoadSegment segment,
            List<CanonicalLane> lanes,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            Transform roadsParent,
            MeshBlueprint yellowMarkings,
            MeshBlueprint whiteMarkings,
            MeshBlueprint edgeMarkings)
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
                clippedRuns = SidewalkLayoutSolver.ClipNonVehicularRuns(segment, data, spacing: 1.0f, margin: 0.85f);
                if (clippedRuns.Count == 0) return;
                sampledPoints = clippedRuns[0];
            }
            else
            {
                float spacing = (taperSolver != null && taperSolver.HasTaper(segment.SegmentId)) ? 2.0f : MeshSpacing;
                sampledPoints = PolylineMath2D.SamplePolyline(segment.Polyline, spacing);
                if (sampledPoints.Count < 2) return;
            }

            RoadWidthTaperSolver.GetBaseOffsets(segment, out float leftOffset, out float rightOffset);
            float footpathLift = (segment.RoadClass == RoadClass.Footway || segment.RoadClass == RoadClass.Cycleway) ? 0.045f : 0f;
            float layerElevation = segment.Layer * LayerElevationStep + footpathLift;

            var bp = isFootpath
                ? RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{objName}_Mesh", clippedRuns, leftOffset, rightOffset, layerElevation)
                : RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{objName}_Mesh", new List<List<Vector3>> { sampledPoints }, leftOffset, rightOffset, layerElevation, taperSolver, segment.SegmentId);

            var roadObj = UnityMeshFactory.CreateMeshObject(
                objName,
                roadsParent,
                bp,
                GetMaterialForRoadClass(segment.RoadClass),
                addCollider: GenerateColliders);
            if (roadObj == null) return;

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

            if (lanes != null && meta != null)
            {
                foreach (var lane in lanes)
                {
                    if (lane.Centerline == null || lane.Centerline.Length < 2) continue;
                    var elevatedCenterline = new Vector3[lane.Centerline.Length];
                    for (int k = 0; k < lane.Centerline.Length; k++)
                    {
                        elevatedCenterline[k] = lane.Centerline[k] + Vector3.up * (layerElevation + 0.03f);
                    }
                    if (lane.TravelDirection > 0) meta.CachedForwardCenterlines.Add(elevatedCenterline);
                    else meta.CachedBackwardCenterlines.Add(elevatedCenterline);
                }
            }

            if (GenerateMarkings)
            {
                RoadMarkingBuilder.EmitSegmentBoundaryMarkings(segment, sampledPoints, layerElevation, yellowMarkings, whiteMarkings, edgeMarkings, taperSolver);
            }
        }

        private void GenerateJunctionSurface(
            CanonicalJunction junction,
            RoadNetworkData data,
            Transform junctionsParent,
            RoadWidthTaperSolver taperSolver)
        {
            var surfaces = JunctionSurfaceBuilder.BuildJunctionSurfaces(junction, data, LayerElevationStep, taperSolver, _triangulator);
            for (int i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                UnityMeshFactory.CreateMeshObject(
                    s.ObjectName,
                    junctionsParent,
                    s.Blueprint,
                    _asphaltMat,
                    addCollider: GenerateColliders);
            }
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
    }
}
