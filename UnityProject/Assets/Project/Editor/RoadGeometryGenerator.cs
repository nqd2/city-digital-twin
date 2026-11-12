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
        private Material _markingMat;

        public bool GenerateColliders = true;
        public bool GenerateMarkings = true;
        public bool GenerateJunctions = true;
        public bool GenerateBuildings = true;
        public float MeshSpacing = DefaultMeshSpacing;

        public RoadGeometryGenerator()
        {
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            // Attempt to load upstream OSM2Unity materials from Resources
            _asphaltMat = Resources.Load<Material>("Asphalt");
            _dirtMat = Resources.Load<Material>("Dirt");
            _pavementMat = Resources.Load<Material>("Pavement");
            _cobblestoneMat = Resources.Load<Material>("Cobblestone");
            _markingMat = Resources.Load<Material>("White");

            // Fallback materials if Resources are not yet indexed
            if (_asphaltMat == null) _asphaltMat = CreateFallbackMaterial("Road_Asphalt", new Color(0.2f, 0.2f, 0.22f));
            if (_dirtMat == null) _dirtMat = CreateFallbackMaterial("Road_Dirt", new Color(0.45f, 0.35f, 0.25f));
            if (_pavementMat == null) _pavementMat = CreateFallbackMaterial("Road_Pavement", new Color(0.6f, 0.6f, 0.6f));
            if (_cobblestoneMat == null) _cobblestoneMat = CreateFallbackMaterial("Road_Cobblestone", new Color(0.5f, 0.5f, 0.52f));
            if (_markingMat == null) _markingMat = CreateFallbackMaterial("Road_Marking", Color.white);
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
                // Clean up mesh filters and colliders to avoid asset leaks
                var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
                foreach (var mf in meshFilters)
                {
                    if (mf != null && mf.sharedMesh != null)
                    {
                        UnityEngine.Object.DestroyImmediate(mf.sharedMesh);
                    }
                }

                var colliders = root.GetComponentsInChildren<MeshCollider>(true);
                foreach (var col in colliders)
                {
                    if (col != null && col.sharedMesh != null)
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

            // 1. Generate Road Segments
            foreach (var segment in data.Segments)
            {
                lanesBySegment.TryGetValue(segment.SegmentId, out var segmentLanes);
                GenerateRoadSegment(segment, segmentLanes, roadsParent.transform, markingsParent.transform);
            }

            // 2. Generate Junction Surfaces
            if (GenerateJunctions && data.Junctions != null)
            {
                foreach (var junction in data.Junctions)
                {
                    GenerateJunctionSurface(junction, data, junctionsParent.transform);
                }
            }

            // 3. Generate 3D Buildings (F-02)
            if (GenerateBuildings && data.Buildings != null && data.Buildings.Count > 0)
            {
                var buildingGen = new BuildingGeometryGenerator
                {
                    GenerateColliders = GenerateColliders
                };
                buildingGen.GenerateBuildings(data.Buildings, buildingsParent.transform);
            }

            return rootObj;
        }

        private void GenerateRoadSegment(CanonicalRoadSegment segment, List<CanonicalLane> lanes, Transform roadsParent, Transform markingsParent)
        {
            if (segment.Polyline == null || segment.Polyline.Length < 2) return;

            string objName = $"Road_{segment.OsmWayId}_{segment.SubSegmentIndex}";
            if (!string.IsNullOrEmpty(segment.RoadName))
            {
                objName = $"{segment.RoadName} ({segment.OsmWayId}_{segment.SubSegmentIndex})";
            }

            var roadObj = new GameObject(objName);
            roadObj.transform.SetParent(roadsParent, false);

            // Resample centerline points with uniform spacing
            var sampledPoints = SamplePolyline(segment.Polyline, MeshSpacing);
            if (sampledPoints.Count < 2) return;

            // Determine widths
            float halfWidth = segment.TotalWidth > 0 ? segment.TotalWidth * 0.5f : 3.5f;
            float rightOffset = segment.ForwardWidth > 0 ? segment.ForwardWidth : halfWidth;
            float leftOffset = segment.BackwardWidth > 0 ? segment.BackwardWidth : halfWidth;
            float layerElevation = segment.Layer * LayerElevationStep;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var normals = new List<Vector3>();
            var indices = new List<int>();

            Vector3 prevRight = Vector3.zero;
            Vector3 prevLeft = Vector3.zero;

            for (int i = 0; i < sampledPoints.Count; i++)
            {
                Vector3 current = sampledPoints[i];
                current.y += layerElevation;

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

                Vector3 rightNormal = Vector3.Cross(forward, Vector3.up).normalized;

                Vector3 rightPt = current + rightNormal * rightOffset;
                Vector3 leftPt = current - rightNormal * leftOffset;

                if (i > 0)
                {
                    int baseIdx = vertices.Count;

                    vertices.Add(prevLeft);
                    vertices.Add(prevRight);
                    vertices.Add(leftPt);
                    vertices.Add(rightPt);

                    float vCoord0 = (i - 1) * 0.2f;
                    float vCoord1 = i * 0.2f;

                    uvs.Add(new Vector2(0f, vCoord0));
                    uvs.Add(new Vector2(1f, vCoord0));
                    uvs.Add(new Vector2(0f, vCoord1));
                    uvs.Add(new Vector2(1f, vCoord1));

                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);

                    // Triangle 1: 0, 1, 2 (prevLeft, prevRight, leftPt)
                    indices.Add(baseIdx);
                    indices.Add(baseIdx + 1);
                    indices.Add(baseIdx + 2);

                    // Triangle 2: 1, 3, 2 (prevRight, rightPt, leftPt)
                    indices.Add(baseIdx + 1);
                    indices.Add(baseIdx + 3);
                    indices.Add(baseIdx + 2);
                }

                prevRight = rightPt;
                prevLeft = leftPt;
            }

            var mesh = new Mesh { name = $"{objName}_Mesh" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();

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

            // Populate cached lane centerlines for Gizmos & Markings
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

                    if (GenerateMarkings)
                    {
                        GenerateLaneMarking(lane, elevatedCenterline, markingsParent);
                    }
                }
            }
        }

        private void GenerateLaneMarking(CanonicalLane lane, Vector3[] elevatedCenterline, Transform markingsParent)
        {
            if (elevatedCenterline == null || elevatedCenterline.Length < 2) return;

            var markingObj = new GameObject($"Marking_{lane.LaneId}");
            markingObj.transform.SetParent(markingsParent, false);

            var lr = markingObj.AddComponent<LineRenderer>();
            lr.sharedMaterial = _markingMat;
            lr.startWidth = 0.15f;
            lr.endWidth = 0.15f;
            lr.useWorldSpace = true;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = elevatedCenterline.Length;
            lr.SetPositions(elevatedCenterline);
        }

        private void GenerateJunctionSurface(CanonicalJunction junction, RoadNetworkData data, Transform junctionsParent)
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

                    Vector3 endPt = distStart < distEnd ? segment.StartPosition : segment.EndPosition;
                    Vector3 dir = (distStart < distEnd ? (segment.Polyline[1] - segment.Polyline[0]) : (segment.Polyline[segment.Polyline.Length - 1] - segment.Polyline[segment.Polyline.Length - 2])).normalized;
                    Vector3 normal = Vector3.Cross(dir, Vector3.up).normalized;

                    float halfW = segment.TotalWidth * 0.5f;
                    group.Add(endPt + normal * halfW);
                    group.Add(endPt - normal * halfW);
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
