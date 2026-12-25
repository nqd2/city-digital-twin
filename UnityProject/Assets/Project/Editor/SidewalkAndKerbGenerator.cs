using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Generates 3D raised sidewalks (y = 0.22m) and bevelled granite kerbs along ground-level
    /// road segments (Layer == 0), trimmed clear of intersections and crossing roadways.
    /// </summary>
    public class SidewalkAndKerbGenerator
    {
        public const float KerbHeight = 0.22f;
        public const float KerbWidth = 0.27f;
        public const float KerbSlopeRun = 0.08f; // bevelled ~70 deg curb face
        public const float SampleSpacing = 4.0f;

        public bool GenerateColliders = true;

        // Profile cross-section points (offset from road edge outward, y height)
        private static readonly Vector2[] KerbProfile =
        {
            new Vector2(0.00f, 0.00f),
            new Vector2(KerbSlopeRun, KerbHeight),
            new Vector2(KerbWidth, KerbHeight),
        };

        public GameObject Generate(RoadNetworkData data, Transform parent)
        {
            if (data == null || data.Segments == null || data.Segments.Count == 0 || parent == null)
                return null;

            var swParent = new GameObject("Sidewalks");
            swParent.transform.SetParent(parent, false);

            var kerbVerts = new List<Vector3>();
            var kerbNorms = new List<Vector3>();
            var kerbUvs = new List<Vector2>();
            var kerbTris = new List<int>();

            var walkVerts = new List<Vector3>();
            var walkNorms = new List<Vector3>();
            var walkUvs = new List<Vector2>();
            var walkTris = new List<int>();

            // Build fast 2D spatial lookup of road segments & junctions to prevent sidewalk overlap at crossings
            var junctionCenters = BuildJunctionTrimCircles(data);

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkWidth = GetSidewalkWidth(seg.RoadClass);
                if (walkWidth <= 0.1f) continue;

                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;

                var pts = ResamplePolyline(seg.Polyline, SampleSpacing);
                if (pts.Count < 2) continue;

                // Left side (+rightNormal where rightNormal = Cross(fwd, up) = -X)
                EmitSidewalkRuns(
                    pts, seg, leftOff, walkWidth, +1f, data, junctionCenters,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    walkVerts, walkNorms, walkUvs, walkTris);

                // Right side (-rightNormal = +X true right)
                EmitSidewalkRuns(
                    pts, seg, rightOff, walkWidth, -1f, data, junctionCenters,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    walkVerts, walkNorms, walkUvs, walkTris);
            }

            if (kerbTris.Count > 0)
            {
                CreateMeshObject(
                    "Street_Kerbs",
                    swParent.transform,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    HanoiMaterialManager.GetKerbMaterial(),
                    GenerateColliders);
            }

            if (walkTris.Count > 0)
            {
                CreateMeshObject(
                    "Street_Sidewalks",
                    swParent.transform,
                    walkVerts, walkNorms, walkUvs, walkTris,
                    HanoiMaterialManager.GetSidewalkMaterial(),
                    GenerateColliders);
            }

            return swParent;
        }

        public static float GetSidewalkWidth(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Trunk:
                case RoadClass.Primary:
                case RoadClass.Secondary:
                    return 2.4f;
                case RoadClass.Tertiary:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 1.8f;
                default:
                    return 0f; // Motorway, LivingStreet, Service, Pedestrian, Track have no raised kerb
            }
        }

        private struct TrimCircle
        {
            public Vector2 Center;
            public float RadiusSq;
        }

        private static List<TrimCircle> BuildJunctionTrimCircles(RoadNetworkData data)
        {
            var list = new List<TrimCircle>();
            if (data.Junctions == null) return list;

            foreach (var j in data.Junctions)
            {
                if (j == null || j.Layer != 0 || j.ConnectedSegmentIds == null || j.ConnectedSegmentIds.Count < 2)
                    continue;

                float maxHalfW = 4.0f;
                foreach (var sid in j.ConnectedSegmentIds)
                {
                    if (data.TryGetSegment(sid, out var s))
                    {
                        maxHalfW = Mathf.Max(maxHalfW, s.TotalWidth * 0.55f);
                    }
                }
                float r = maxHalfW + 1.8f;
                list.Add(new TrimCircle
                {
                    Center = new Vector2(j.Position.x, j.Position.z),
                    RadiusSq = r * r
                });
            }
            return list;
        }

        private static void EmitSidewalkRuns(
            List<Vector3> pts,
            CanonicalRoadSegment selfSeg,
            float roadEdgeOffset,
            float walkWidth,
            float sideSign,
            RoadNetworkData data,
            List<TrimCircle> junctions,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris)
        {
            int n = pts.Count;
            var edgePts = new Vector3[n];
            var outDirs = new Vector3[n];
            var valid = new bool[n];

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = (pts[1] - pts[0]).normalized;
                else if (i == n - 1) fwd = (pts[i] - pts[i - 1]).normalized;
                else fwd = ((pts[i] - pts[i - 1]).normalized + (pts[i + 1] - pts[i]).normalized).normalized;

                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;

                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized;
                Vector3 outDir = right * sideSign;
                Vector3 kerbBase = pts[i] + outDir * roadEdgeOffset;
                kerbBase.y = 0f;

                edgePts[i] = kerbBase;
                outDirs[i] = outDir;

                // Validate sample is outside junctions and not inside another ground road
                Vector2 probeMid = new Vector2(kerbBase.x + outDir.x * (walkWidth * 0.45f), kerbBase.z + outDir.z * (walkWidth * 0.45f));
                Vector2 probeEdge = new Vector2(kerbBase.x + outDir.x * 0.3f, kerbBase.z + outDir.z * 0.3f);

                bool blocked = false;
                for (int j = 0; j < junctions.Count; j++)
                {
                    if ((probeEdge - junctions[j].Center).sqrMagnitude < junctions[j].RadiusSq)
                    {
                        blocked = true;
                        break;
                    }
                }
                if (!blocked)
                {
                    blocked = IsPointOnOtherRoad(probeEdge, selfSeg.SegmentId, data)
                           || IsPointOnOtherRoad(probeMid, selfSeg.SegmentId, data)
                           || IsPointInsideWater(probeMid, data);
                }

                valid[i] = !blocked;
            }

            // Split valid contiguous runs
            int idx = 0;
            while (idx < n)
            {
                while (idx < n && !valid[idx]) idx++;
                if (idx >= n) break;
                int start = idx;
                while (idx < n && valid[idx]) idx++;
                int end = idx - 1;

                if (end - start >= 1)
                {
                    SweepRun(
                        edgePts, outDirs, start, end, sideSign, walkWidth,
                        kerbVerts, kerbNorms, kerbUvs, kerbTris,
                        walkVerts, walkNorms, walkUvs, walkTris);
                }
            }
        }

        // Raw OSM footways may sit entirely within a widened, generated carriageway.
        // Leave crossings and partly exposed paths alone; only reject fully covered runs.
        internal static bool IsCoveredFootway(CanonicalRoadSegment path, RoadNetworkData data)
        {
            if (path.RoadClass != RoadClass.Footway || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2)
                return false;

            foreach (Vector3 point in ResamplePolyline(path.Polyline, 2f))
            {
                if (!IsPointOnOtherRoad(new Vector2(point.x, point.z), path.SegmentId, data, wideRoadsOnly: true))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Splits a ground-level non-vehicular path (Footway / Cycleway) into contiguous runs
        /// that stay strictly clear of every vehicular road carriageway (including narrow Service
        /// alleys and Residential streets) so pavement ribbons never bridge across T-junction mouths.
        /// </summary>
        public static List<List<Vector3>> ClipNonVehicularRuns(
            CanonicalRoadSegment path,
            RoadNetworkData data,
            float spacing = 1.0f,
            float margin = 0.2f)
        {
            var runs = new List<List<Vector3>>();
            if (path == null || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2 || data?.Segments == null)
                return runs;

            var pts = ResamplePolyline(path.Polyline, Mathf.Max(0.5f, spacing));
            int n = pts.Count;
            if (n < 2) return runs;

            float halfW = (path.TotalWidth > 0f ? path.TotalWidth : 2.0f) * 0.5f;
            var insideVehicular = new bool[n];

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = (pts[1] - pts[0]).normalized;
                else if (i == n - 1) fwd = (pts[i] - pts[i - 1]).normalized;
                else fwd = ((pts[i] - pts[i - 1]).normalized + (pts[i + 1] - pts[i]).normalized).normalized;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;

                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                Vector2 pCenter = new Vector2(pts[i].x, pts[i].z);
                Vector2 pLeft = new Vector2(pts[i].x - right.x * halfW, pts[i].z - right.z * halfW);
                Vector2 pRight = new Vector2(pts[i].x + right.x * halfW, pts[i].z + right.z * halfW);

                insideVehicular[i] =
                    IsPointOnVehicularRoad(pCenter, path.SegmentId, data, margin) ||
                    IsPointOnVehicularRoad(pLeft, path.SegmentId, data, margin) ||
                    IsPointOnVehicularRoad(pRight, path.SegmentId, data, margin);
            }

            int idx = 0;
            while (idx < n)
            {
                while (idx < n && insideVehicular[idx]) idx++;
                if (idx >= n) break;
                int start = idx;
                while (idx < n && !insideVehicular[idx]) idx++;
                int end = idx - 1;

                if (end - start >= 1)
                {
                    var run = new List<Vector3>(end - start + 1);
                    for (int k = start; k <= end; k++) run.Add(pts[k]);
                    runs.Add(run);
                }
            }

            return runs;
        }

        private static bool IsPointOnVehicularRoad(Vector2 p, long selfSegId, RoadNetworkData data, float margin)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.SegmentId == selfSegId || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                if (seg.RoadClass == RoadClass.Footway ||
                    seg.RoadClass == RoadClass.Cycleway ||
                    seg.RoadClass == RoadClass.Pedestrian ||
                    seg.RoadClass == RoadClass.Track ||
                    seg.RoadClass == RoadClass.Other)
                    continue;

                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + margin;
                float clearanceSq = clearance * clearance;

                for (int k = 0; k < seg.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                    if (DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        private static bool IsPointOnOtherRoad(Vector2 p, long selfSegId, RoadNetworkData data, bool wideRoadsOnly = false)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.SegmentId == selfSegId || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                if (wideRoadsOnly && (seg.TotalWidth < 10f || seg.RoadClass > RoadClass.Tertiary)) continue;
                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + (wideRoadsOnly ? 0f : 0.3f);
                float clearanceSq = clearance * clearance;

                for (int k = 0; k < seg.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                    if (DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        private static float DistSqPointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + t * ab;
            return (p - proj).sqrMagnitude;
        }

        private static bool IsPointInsideWater(Vector2 p, RoadNetworkData data)
        {
            if (data.WaterBodies == null || data.WaterBodies.Count == 0) return false;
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
                    float hwSq = (wb.Width * 0.5f + 0.5f) * (wb.Width * 0.5f + 0.5f);
                    for (int i = 0; i < wb.CenterlineLocal.Length - 1; i++)
                    {
                        Vector2 a = new Vector2(wb.CenterlineLocal[i].x, wb.CenterlineLocal[i].z);
                        Vector2 b = new Vector2(wb.CenterlineLocal[i + 1].x, wb.CenterlineLocal[i + 1].z);
                        if (DistSqPointToSegment(p, a, b) < hwSq) return true;
                    }
                }
            }
            return false;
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

        private static void SweepRun(
            Vector3[] edgePts,
            Vector3[] outDirs,
            int start,
            int end,
            float sideSign,
            float walkWidth,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris)
        {
            // Flip winding if running along the left side so outward normals always face up/outward
            bool flip = sideSign < 0f;

            // 1. Sweep Kerb (2 segments of KerbProfile)
            float kerbArc01 = Vector2.Distance(KerbProfile[0], KerbProfile[1]) / 0.5f;
            float kerbArc12 = Vector2.Distance(KerbProfile[1], KerbProfile[2]) / 0.5f;
            float dist = 0f;

            for (int i = start; i < end; i++)
            {
                Vector3 p0 = edgePts[i];
                Vector3 p1 = edgePts[i + 1];
                Vector3 d0 = outDirs[i];
                Vector3 d1 = outDirs[i + 1];
                float segLen = Vector3.Distance(p0, p1);
                if (segLen < 0.05f) continue;

                float u0 = dist / 2.0f;
                float u1 = (dist + segLen) / 2.0f;
                dist += segLen;

                // Slope face (0 -> 1)
                AddProfileQuad(
                    p0 + d0 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    u0, u1, 0f, kerbArc01, flip,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // Top face (1 -> 2)
                AddProfileQuad(
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p0 + d0 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    u0, u1, kerbArc01, kerbArc01 + kerbArc12, flip,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // 2. Sidewalk Top (KerbWidth .. KerbWidth + walkWidth at KerbHeight)
                Vector3 w0In = p0 + d0 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w0Out = p0 + d0 * (KerbWidth + walkWidth) + Vector3.up * KerbHeight;
                Vector3 w1In = p1 + d1 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w1Out = p1 + d1 * (KerbWidth + walkWidth) + Vector3.up * KerbHeight;

                AddWorldUvQuad(w0In, w0Out, w1In, w1Out, flip, walkVerts, walkNorms, walkUvs, walkTris);

                // 3. Outer Skirt (down from KerbHeight to y = 0)
                Vector3 s0Bot = p0 + d0 * (KerbWidth + walkWidth);
                Vector3 s1Bot = p1 + d1 * (KerbWidth + walkWidth);
                AddWorldUvQuad(w0Out, s0Bot, w1Out, s1Bot, flip, walkVerts, walkNorms, walkUvs, walkTris);
            }
        }

        private static void AddProfileQuad(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1,
            float u0, float u1, float v0, float v1, bool flip,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = verts.Count;
            verts.Add(a0); verts.Add(a1); verts.Add(b0); verts.Add(b1);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            uvs.Add(new Vector2(u0, v0));
            uvs.Add(new Vector2(u0, v1));
            uvs.Add(new Vector2(u1, v0));
            uvs.Add(new Vector2(u1, v1));

            if (flip)
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
            }
            else
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        private static void AddWorldUvQuad(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, bool flip,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = verts.Count;
            verts.Add(a0); verts.Add(a1); verts.Add(b0); verts.Add(b1);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);

            // Use world-space planar meters for clean non-distorted sidewalk tile UV
            uvs.Add(new Vector2(a0.x + a0.y, a0.z));
            uvs.Add(new Vector2(a1.x + a1.y, a1.z));
            uvs.Add(new Vector2(b0.x + b0.y, b0.z));
            uvs.Add(new Vector2(b1.x + b1.y, b1.z));

            if (flip)
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
            }
            else
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        private static void CreateMeshObject(
            string name,
            Transform parent,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
            Material mat,
            bool addCollider)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var mesh = new Mesh
            {
                name = $"{name}_Mesh",
                indexFormat = verts.Count > 65000
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;

            if (addCollider)
            {
                var col = go.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }
        }

        private static List<Vector3> ResamplePolyline(Vector3[] polyline, float spacing)
        {
            var result = new List<Vector3>();
            if (polyline == null || polyline.Length == 0) return result;

            result.Add(polyline[0]);
            float acc = 0f;
            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 p0 = polyline[i - 1];
                Vector3 p1 = polyline[i];
                float len = Vector3.Distance(p0, p1);
                if (len < 0.01f) continue;

                while (acc + len >= spacing)
                {
                    float remain = spacing - acc;
                    Vector3 pt = Vector3.Lerp(p0, p1, remain / len);
                    result.Add(pt);
                    p0 = pt;
                    len = Vector3.Distance(p0, p1);
                    acc = 0f;
                }
                acc += len;
            }
            if (Vector3.Distance(result[result.Count - 1], polyline[polyline.Length - 1]) > 0.25f)
            {
                result.Add(polyline[polyline.Length - 1]);
            }
            return result;
        }
    }
}
