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
        public const float SampleSpacing = 1.0f;
        public const float MinSidewalkWidth = 0.25f;

        public bool GenerateColliders = true;

        // Profile cross-section points (offset from road edge outward, y height)
        private static readonly Vector2[] KerbProfile =
        {
            new Vector2(0.00f, 0.00f),
            new Vector2(KerbSlopeRun, KerbHeight),
            new Vector2(KerbWidth, KerbHeight),
        };

        public struct ObstacleFootprint
        {
            public Vector2 Min;
            public Vector2 Max;
            public Vector2[] PolyXZ; // Optional exact polygon; falls back to AABB when null
        }

        public GameObject Generate(RoadNetworkData data, Transform parent, List<ObstacleFootprint> extraObstacles = null)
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

            var apronVerts = new List<Vector3>();
            var apronNorms = new List<Vector3>();
            var apronUvs = new List<Vector2>();
            var apronTris = new List<int>();

            // Build building obstacle list (OSM footprints + optional existing scene infill buildings)
            var obstacles = BuildBuildingObstacles(data, extraObstacles);

            // Precompute road width taper solver so sidewalks & road clearance match tapered carriageways exactly
            var taperSolver = RoadWidthTaperSolver.Build(data);

            // Collect ground-level vehicular road segments once for exact intersection & width clamping
            var vehicularRoads = CollectVehicularRoads(data, taperSolver);

            // Collect sidewalk runs first so matched corners can pull back cleanly for real rounded kerb returns
            var runs = new List<SidewalkRun>();
            var endpoints = new List<RunEndpoint>();

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkWidth = GetSidewalkWidth(seg.RoadClass);
                if (walkWidth <= 0.1f) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);

                var cleaned = SimplifyMicroJogs(seg.Polyline);
                var pts = ResamplePolyline(cleaned, SampleSpacing);
                if (pts.Count < 2) continue;

                // Left side (+rightNormal where rightNormal = Cross(fwd, up) = -X)
                CollectSidewalkRuns(
                    pts, seg, leftOff, rightOff, walkWidth, +1f, data, taperSolver, vehicularRoads, obstacles,
                    runs, endpoints);

                // Right side (-rightNormal = +X true right)
                CollectSidewalkRuns(
                    pts, seg, leftOff, rightOff, walkWidth, -1f, data, taperSolver, vehicularRoads, obstacles,
                    runs, endpoints);
            }

            // Match sidewalk endpoints, pull back tight 90-degree corners for real kerb return radii, and build corner Beziers
            var cornerPairs = MatchAndRoundCornerEndpoints(runs, endpoints, data, vehicularRoads);

            // Sweep all (possibly corner-trimmed) straight sidewalk runs
            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run.End - run.Start >= 1)
                {
                    SweepRun(
                        run.EdgePts, run.OutDirs, run.Widths, run.Start, run.End, run.SideSign,
                        kerbVerts, kerbNorms, kerbUvs, kerbTris,
                        walkVerts, walkNorms, walkUvs, walkTris);
                }
            }

            // Sweep matched cubic Bezier corner connectors + vector-sharp asphalt corner aprons underneath
            for (int c = 0; c < cornerPairs.Count; c++)
            {
                var pair = cornerPairs[c];
                SweepCornerBezier(
                    pair, endpoints[pair.A], endpoints[pair.B], 10, obstacles, vehicularRoads,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    walkVerts, walkNorms, walkUvs, walkTris,
                    apronVerts, apronNorms, apronUvs, apronTris);
            }

            // Cap any remaining unconnected ends cleanly + add asphalt apron pads beneath open median ends
            CapOpenEndpoints(
                endpoints, vehicularRoads,
                kerbVerts, kerbNorms, kerbUvs, kerbTris,
                walkVerts, walkNorms, walkUvs, walkTris,
                apronVerts, apronNorms, apronUvs, apronTris);

            if (apronTris.Count > 0)
            {
                var apronObj = CreateMeshObject(
                    "Street_CornerAprons",
                    swParent.transform,
                    apronVerts, apronNorms, apronUvs, apronTris,
                    HanoiMaterialManager.GetAsphaltMaterial(),
                    addCollider: false);
                var mr = apronObj.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = true;
                }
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
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return 2.5f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 1.8f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return 1.5f;
                default:
                    return 0f; // Motorway, Pedestrian, Track, Footway, Cycleway have no raised road kerb
            }
        }

        private struct VehicularRoadRef
        {
            public long SegmentId;
            public float HalfWidth;
            public float TotalLength;
            public float[] CumDist;
            public RoadWidthTaperSolver TaperSolver;
            public Vector2 Min;
            public Vector2 Max;
            public Vector3[] Polyline;
        }

        private static List<VehicularRoadRef> CollectVehicularRoads(RoadNetworkData data, RoadWidthTaperSolver taperSolver)
        {
            var list = new List<VehicularRoadRef>();
            if (data.Segments == null) return list;

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (seg.RoadClass == RoadClass.Footway ||
                    seg.RoadClass == RoadClass.Cycleway ||
                    seg.RoadClass == RoadClass.Pedestrian ||
                    seg.RoadClass == RoadClass.Track ||
                    seg.RoadClass == RoadClass.Other)
                    continue;

                float hw = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                var cum = new float[seg.Polyline.Length];
                cum[0] = 0f;
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                for (int i = 0; i < seg.Polyline.Length; i++)
                {
                    Vector2 p = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                    if (i > 0)
                    {
                        Vector2 prev = new Vector2(seg.Polyline[i - 1].x, seg.Polyline[i - 1].z);
                        cum[i] = cum[i - 1] + Vector2.Distance(prev, p);
                    }
                }
                float pad = hw + 3.5f;
                list.Add(new VehicularRoadRef
                {
                    SegmentId = seg.SegmentId,
                    HalfWidth = hw,
                    TotalLength = cum[cum.Length - 1],
                    CumDist = cum,
                    TaperSolver = (taperSolver != null && taperSolver.HasTaper(seg.SegmentId)) ? taperSolver : null,
                    Min = min - new Vector2(pad, pad),
                    Max = max + new Vector2(pad, pad),
                    Polyline = seg.Polyline
                });
            }
            return list;
        }

        private static List<ObstacleFootprint> BuildBuildingObstacles(RoadNetworkData data, List<ObstacleFootprint> extraObstacles)
        {
            var list = new List<ObstacleFootprint>();
            if (data.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;
                    var poly = new Vector2[b.FootprintLocal.Length];
                    Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 max = new Vector2(float.MinValue, float.MinValue);
                    for (int i = 0; i < b.FootprintLocal.Length; i++)
                    {
                        Vector2 p = new Vector2(b.FootprintLocal[i].x, b.FootprintLocal[i].z);
                        poly[i] = p;
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                    list.Add(new ObstacleFootprint { Min = min, Max = max, PolyXZ = poly });
                }
            }
            if (extraObstacles != null && extraObstacles.Count > 0)
            {
                list.AddRange(extraObstacles);
            }
            return list;
        }

        private sealed class SidewalkRun
        {
            public int RunId;
            public long SegmentId;
            public float SideSign;
            public Vector3[] EdgePts;
            public Vector3[] OutDirs;
            public float[] Widths;
            public int Start;
            public int End;
        }

        private struct RunEndpoint
        {
            public int RunId;
            public bool IsStart;
            public long SegmentId;
            public Vector3 EdgePos;      // Kerb base at y = 0
            public Vector3 TangentOut;   // Unit XZ heading OUT of the run end toward the corner
            public Vector3 OutDir;       // Unit XZ heading from road edge toward sidewalk
            public float WalkWidth;
            public bool OutIsRightOfTangent; // Cross(Up, TangentOut) matches OutDir?
            public bool Used;
        }

        /// <summary>
        /// Collapses tiny OSM micro-jog spikes (e.g. 2m Z-bends on service alleys) so offset
        /// sidewalks do not fold into sharp arrowheads or bowties.
        /// </summary>
        private static Vector3[] SimplifyMicroJogs(Vector3[] polyline)
        {
            if (polyline == null || polyline.Length <= 2) return polyline;
            var pts = new List<Vector3>(polyline.Length);
            pts.Add(polyline[0]);

            for (int i = 1; i < polyline.Length - 1; i++)
            {
                Vector3 prev = pts[pts.Count - 1];
                Vector3 cur = polyline[i];
                Vector3 next = polyline[i + 1];

                Vector3 d0 = cur - prev; d0.y = 0f;
                Vector3 d1 = next - cur; d1.y = 0f;
                float l0 = d0.magnitude;
                float l1 = d1.magnitude;
                if (l0 < 0.15f) continue;

                // Skip short interior jog vertex when the preceding or following edge is tiny and swings sharply
                if (l1 > 0.15f)
                {
                    float dot = Vector3.Dot(d0 / l0, d1 / l1);
                    if ((l0 < 3.5f || l1 < 3.5f) && dot < 0.35f)
                    {
                        Vector3 span = next - prev; span.y = 0f;
                        if (span.magnitude >= 1.5f)
                            continue;
                    }
                }
                pts.Add(cur);
            }
            pts.Add(polyline[polyline.Length - 1]);
            return pts.ToArray();
        }

        private static void CollectSidewalkRuns(
            List<Vector3> pts,
            CanonicalRoadSegment selfSeg,
            float baseLeftOff,
            float baseRightOff,
            float targetWalkWidth,
            float sideSign,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles,
            List<SidewalkRun> runs,
            List<RunEndpoint> endpoints)
        {
            int n = pts.Count;
            var fwds = new Vector3[n];
            var edgePts = new Vector3[n];
            var outDirs = new Vector3[n];
            var widths = new float[n];
            var valid = new bool[n];
            var cumDist = new float[n];
            cumDist[0] = 0f;
            for (int i = 1; i < n; i++)
                cumDist[i] = cumDist[i - 1] + Vector3.Distance(pts[i - 1], pts[i]);
            float totalLen = cumDist[n - 1];
            bool hasTaper = taperSolver != null && taperSolver.HasTaper(selfSeg.SegmentId);

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = FlattenNormalize(pts[1] - pts[0]);
                else if (i == n - 1) fwd = FlattenNormalize(pts[i] - pts[i - 1]);
                else fwd = FlattenNormalize(FlattenNormalize(pts[i] - pts[i - 1]) + FlattenNormalize(pts[i + 1] - pts[i]));
                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                fwds[i] = fwd;
                outDirs[i] = FlattenNormalize(Vector3.Cross(fwd, Vector3.up)) * sideSign;
            }

            // Smooth outDirs slightly across adjacent samples to prevent abrupt 90-degree normal flips on sharp bends
            var smoothOut = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 sum = outDirs[i] * 2f;
                if (i > 0) sum += outDirs[i - 1];
                if (i < n - 1) sum += outDirs[i + 1];
                Vector3 d = FlattenNormalize(sum);
                smoothOut[i] = d.sqrMagnitude > 0.5f ? d : outDirs[i];
                outDirs[i] = smoothOut[i];

                float curLeft = baseLeftOff;
                float curRight = baseRightOff;
                if (hasTaper)
                {
                    taperSolver.EvaluateOffsets(selfSeg.SegmentId, cumDist[i], totalLen, baseLeftOff, baseRightOff, out curLeft, out curRight);
                }
                float roadEdgeOffset = sideSign > 0f ? curLeft : curRight;

                Vector3 kerbBase = pts[i] + outDirs[i] * roadEdgeOffset;
                kerbBase.y = 0f;
                edgePts[i] = kerbBase;
            }

            for (int i = 0; i < n; i++)
            {
                Vector2 out2 = new Vector2(outDirs[i].x, outDirs[i].z).normalized;
                Vector2 kerb2 = new Vector2(edgePts[i].x, edgePts[i].z);
                Vector2 probeEdge = kerb2 + out2 * (KerbWidth + 0.10f);

                // Reject tight inner-bend samples that fold backwards over the previous kerb edge
                if (i > 0 && Vector3.Dot(edgePts[i] - edgePts[i - 1], fwds[i]) <= 0.05f)
                {
                    valid[i] = false;
                    continue;
                }

                // Cut cleanly where any other ground-level vehicular carriageway crosses the kerb edge or inside water
                bool blocked = IsPointOnVehicularRef(probeEdge, selfSeg.SegmentId, vehicularRoads, 0.08f)
                            || IsPointInsideWater(probeEdge, data);
                if (blocked)
                {
                    valid[i] = false;
                    continue;
                }

                // Auto-scale sidewalk width back cleanly when approaching buildings or another vehicular road
                Vector2 rayOrigin = kerb2 + out2 * KerbWidth;
                float available = targetWalkWidth;

                float roadAvail = ComputeMaxClearanceToVehicularRoads(rayOrigin, out2, available, selfSeg.SegmentId, vehicularRoads, 0.12f);
                if (roadAvail < available) available = roadAvail;

                float bldAvail = ComputeMaxClearanceToObstacles(rayOrigin, out2, available, obstacles, 0.05f);
                if (bldAvail < available) available = bldAvail;

                if (available < MinSidewalkWidth)
                {
                    valid[i] = false;
                }
                else
                {
                    widths[i] = available;
                    valid[i] = true;
                }
            }

            // Two-pass width smoothing (never expanding beyond obstacle clearance) to eliminate jagged steps
            var smoothedWidths = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (!valid[i]) continue;
                float sum = widths[i] * 2f;
                float w = 2f;
                if (i > 0 && valid[i - 1]) { sum += widths[i - 1]; w += 1f; }
                if (i < n - 1 && valid[i + 1]) { sum += widths[i + 1]; w += 1f; }
                smoothedWidths[i] = Mathf.Min(widths[i], sum / w);
            }
            for (int i = 0; i < n; i++)
            {
                if (!valid[i]) continue;
                float sum = smoothedWidths[i] * 2f;
                float w = 2f;
                if (i > 0 && valid[i - 1]) { sum += smoothedWidths[i - 1]; w += 1f; }
                if (i < n - 1 && valid[i + 1]) { sum += smoothedWidths[i + 1]; w += 1f; }
                widths[i] = Mathf.Min(widths[i], sum / w);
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

                if (end - start >= 2)
                {
                    int runId = runs.Count;
                    runs.Add(new SidewalkRun
                    {
                        RunId = runId,
                        SegmentId = selfSeg.SegmentId,
                        SideSign = sideSign,
                        EdgePts = edgePts,
                        OutDirs = outDirs,
                        Widths = widths,
                        Start = start,
                        End = end
                    });

                    Vector3 startTanOut = FlattenNormalize(edgePts[start] - edgePts[start + 1]);
                    Vector3 endTanOut = FlattenNormalize(edgePts[end] - edgePts[end - 1]);
                    Vector3 startOut = FlattenNormalize(outDirs[start]);
                    Vector3 endOut = FlattenNormalize(outDirs[end]);

                    if (startTanOut.sqrMagnitude > 0.5f)
                    {
                        endpoints.Add(new RunEndpoint
                        {
                            RunId = runId,
                            IsStart = true,
                            SegmentId = selfSeg.SegmentId,
                            EdgePos = edgePts[start],
                            TangentOut = startTanOut,
                            OutDir = startOut,
                            WalkWidth = widths[start],
                            OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, startTanOut), startOut) > 0f,
                            Used = false
                        });
                    }

                    if (endTanOut.sqrMagnitude > 0.5f)
                    {
                        endpoints.Add(new RunEndpoint
                        {
                            RunId = runId,
                            IsStart = false,
                            SegmentId = selfSeg.SegmentId,
                            EdgePos = edgePts[end],
                            TangentOut = endTanOut,
                            OutDir = endOut,
                            WalkWidth = widths[end],
                            OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, endTanOut), endOut) > 0f,
                            Used = false
                        });
                    }
                }
            }
        }

        private static bool IsPointOnVehicularRef(Vector2 p, long selfSegId, List<VehicularRoadRef> roads, float margin, long excludeSegB = -1L)
        {
            const float endCapPad = 0.55f;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.SegmentId == selfSegId || road.SegmentId == excludeSegB) continue;
                if (p.x < road.Min.x || p.x > road.Max.x || p.y < road.Min.y || p.y > road.Max.y) continue;

                float clearance = road.HalfWidth + margin;
                if (clearance <= 0.05f) continue;
                float clearanceSq = clearance * clearance;
                var poly = road.Polyline;
                int lastSeg = poly.Length - 2;
                for (int k = 0; k <= lastSeg; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    Vector2 ab = b - a;
                    float lenSq = ab.sqrMagnitude;
                    if (lenSq < 1e-6f) continue;

                    float len = Mathf.Sqrt(lenSq);
                    float along = Vector2.Dot(p - a, ab) / len;
                    // Avoid oversized semicircular end-caps extending HalfWidth past segment endpoints
                    // (e.g. a 21m Primary segment meeting a 10.5m Primary segment at J#64).
                    if (k == 0 && along < -endCapPad) continue;
                    if (k == lastSeg && along > len + endCapPad) continue;

                    float t = Mathf.Clamp01(along / len);
                    Vector2 proj = a + ab * t;
                    float localHalfW = road.HalfWidth;
                    if (road.TaperSolver != null && road.CumDist != null && k < road.CumDist.Length)
                    {
                        float distAlong = road.CumDist[k] + t * len;
                        localHalfW = road.TaperSolver.EvaluateMaxHalfWidth(road.SegmentId, distAlong, road.TotalLength, road.HalfWidth);
                    }
                    float localClear = localHalfW + margin;
                    if (localClear > 0.05f && (p - proj).sqrMagnitude < localClear * localClear)
                        return true;
                }
            }
            return false;
        }

        private static float ComputeMaxClearanceToVehicularRoads(
            Vector2 origin, Vector2 dir, float maxDist, long selfSegId, List<VehicularRoadRef> roads, float margin)
        {
            // Fast coarse-to-fine march (4 steps) to clamp sidewalk outer edge before neighboring road asphalt
            Vector2 tip = origin + dir * maxDist;
            if (!IsPointOnVehicularRef(tip, selfSegId, roads, margin) &&
                !IsPointOnVehicularRef(origin + dir * (maxDist * 0.5f), selfSegId, roads, margin))
            {
                return maxDist;
            }

            float lo = 0f;
            float hi = maxDist;
            for (int it = 0; it < 6; it++)
            {
                float mid = (lo + hi) * 0.5f;
                if (IsPointOnVehicularRef(origin + dir * mid, selfSegId, roads, margin))
                    hi = mid;
                else
                    lo = mid;
            }
            return lo;
        }

        private static float ComputeMaxClearanceToObstacles(
            Vector2 origin, Vector2 dir, float maxDist, List<ObstacleFootprint> obstacles, float wallPad)
        {
            float best = maxDist;
            float rayMinX = Mathf.Min(origin.x, origin.x + dir.x * maxDist) - 0.5f;
            float rayMaxX = Mathf.Max(origin.x, origin.x + dir.x * maxDist) + 0.5f;
            float rayMinY = Mathf.Min(origin.y, origin.y + dir.y * maxDist) - 0.5f;
            float rayMaxY = Mathf.Max(origin.y, origin.y + dir.y * maxDist) + 0.5f;

            for (int o = 0; o < obstacles.Count; o++)
            {
                var ob = obstacles[o];
                if (ob.Max.x < rayMinX || ob.Min.x > rayMaxX || ob.Max.y < rayMinY || ob.Min.y > rayMaxY)
                    continue;

                if (ob.PolyXZ != null && ob.PolyXZ.Length >= 3)
                {
                    if (IsPointInPolygon2D(origin, ob.PolyXZ))
                        return 0f;

                    int m = ob.PolyXZ.Length;
                    for (int i = 0, j = m - 1; i < m; j = i++)
                    {
                        if (RaySegmentIntersect2D(origin, dir, ob.PolyXZ[j], ob.PolyXZ[i], out float t))
                        {
                            float clamped = t - wallPad;
                            if (clamped < best) best = clamped;
                        }
                    }
                }
                else
                {
                    if (origin.x >= ob.Min.x && origin.x <= ob.Max.x && origin.y >= ob.Min.y && origin.y <= ob.Max.y)
                        return 0f;

                    Vector2 c0 = ob.Min;
                    Vector2 c1 = new Vector2(ob.Max.x, ob.Min.y);
                    Vector2 c2 = ob.Max;
                    Vector2 c3 = new Vector2(ob.Min.x, ob.Max.y);
                    if (RaySegmentIntersect2D(origin, dir, c0, c1, out float t0)) best = Mathf.Min(best, t0 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c1, c2, out float t1)) best = Mathf.Min(best, t1 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c2, c3, out float t2)) best = Mathf.Min(best, t2 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c3, c0, out float t3)) best = Mathf.Min(best, t3 - wallPad);
                }

                if (best <= 0f) return 0f;
            }

            return Mathf.Max(0f, best);
        }

        private static bool RaySegmentIntersect2D(Vector2 origin, Vector2 dir, Vector2 a, Vector2 b, out float t)
        {
            t = float.MaxValue;
            Vector2 s = b - a;
            float denom = dir.x * s.y - dir.y * s.x;
            if (Mathf.Abs(denom) < 1e-6f) return false;
            Vector2 diff = a - origin;
            float rayT = (diff.x * s.y - diff.y * s.x) / denom;
            float segU = (diff.x * dir.y - diff.y * dir.x) / denom;
            if (rayT >= 0f && segU >= 0f && segU <= 1f)
            {
                t = rayT;
                return true;
            }
            return false;
        }

        private static bool IsPointInPolygon2D(Vector2 p, Vector2[] poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].y > p.y) != (poly[j].y > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / ((poly[j].y - poly[i].y) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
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

                float sideBand = GetSidewalkWidth(seg.RoadClass);
                float extraBand = sideBand > 0.1f ? (KerbWidth + sideBand) : 0f;
                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + extraBand + margin;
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

        private struct EndpointPair
        {
            public int A;
            public int B;
            public float Score;
            public Vector3 P0, P1, P2, P3;
            public Vector3 F0, F1;
            public float H0, H1;
        }

        private static List<EndpointPair> MatchAndRoundCornerEndpoints(
            List<SidewalkRun> runs,
            List<RunEndpoint> endpoints,
            RoadNetworkData data,
            List<VehicularRoadRef> vehicularRoads)
        {
            const float minDist = 0.15f;
            const float narrowMaxDist = 14.5f;
            const float wideMaxDist = 22.0f;
            const float maxHandle = 14.0f;
            const float cellSize = 24.0f;

            var candidates = new List<EndpointPair>();
            int count = endpoints.Count;

            var grid = new Dictionary<long, List<int>>();
            long PackKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

            for (int i = 0; i < count; i++)
            {
                Vector3 p = endpoints[i].EdgePos;
                long key = PackKey(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.z / cellSize));
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>(8);
                    grid[key] = list;
                }
                list.Add(i);
            }

            for (int i = 0; i < count; i++)
            {
                var eA = endpoints[i];
                if (!eA.OutIsRightOfTangent) continue;

                int cx0 = Mathf.FloorToInt(eA.EdgePos.x / cellSize);
                int cz0 = Mathf.FloorToInt(eA.EdgePos.z / cellSize);

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (!grid.TryGetValue(PackKey(cx0 + dx, cz0 + dz), out var bucket)) continue;
                        for (int bi = 0; bi < bucket.Count; bi++)
                        {
                            int j = bucket[bi];
                            if (i == j) continue;
                            var eB = endpoints[j];
                            if (eB.OutIsRightOfTangent) continue;
                            if (eA.RunId == eB.RunId) continue;

                            float pairMaxDist = (eA.WalkWidth >= 2.0f || eB.WalkWidth >= 2.0f) ? wideMaxDist : narrowMaxDist;
                            Vector3 delta = eB.EdgePos - eA.EdgePos;
                            delta.y = 0f;
                            float dist = delta.magnitude;
                            if (dist < minDist || dist > pairMaxDist) continue;

                            Vector3 f0 = eA.TangentOut;
                            Vector3 f1 = -eB.TangentOut;
                            float turnDot = Vector3.Dot(f0, f1);
                            if (turnDot < -0.45f) continue;

                            float fwdProj = Vector3.Dot(delta, f0);
                            float tgtProj = Vector3.Dot(delta, f1);
                            if (fwdProj < -0.6f || tgtProj < -0.6f) continue;

                            float crossY = f0.x * f1.z - f0.z * f1.x;
                            if (turnDot <= 0.78f && crossY > 0.22f) continue;

                            float sideProj = Vector3.Dot(delta.normalized, eA.OutDir);
                            if (turnDot <= 0.78f && sideProj < -0.35f) continue;

                            if (!BuildCornerBezier(eA, eB, f0, f1, delta, dist, turnDot, pairMaxDist, maxHandle,
                                    out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3, out float h0, out float h1))
                                continue;

                            // Validate interior points against vehicular carriageways and water (7 samples).
                            // For straight width-step transitions (e.g. 21m -> 10.5m Primary step at J#64), allow
                            // bridging past the two matched segments' shared end boundary without crossing any third road.
                            bool isWidthStep = turnDot > 0.82f && dist < 9.5f;
                            long exclA = isWidthStep ? eA.SegmentId : -1L;
                            long exclB = isWidthStep ? eB.SegmentId : -1L;
                            if (CornerBezierHitsRoadOrWater(p0, p1, p2, p3, dist, data, vehicularRoads, exclA, exclB))
                                continue;

                            float anglePenalty = (turnDot < 0.78f && crossY > 0.05f) ? 2.0f : 0f;
                            candidates.Add(new EndpointPair
                            {
                                A = i,
                                B = j,
                                Score = dist + anglePenalty,
                                P0 = p0, P1 = p1, P2 = p2, P3 = p3,
                                F0 = f0, F1 = f1,
                                H0 = h0, H1 = h1
                            });
                        }
                    }
                }
            }

            candidates.Sort((x, y) => x.Score.CompareTo(y.Score));

            var accepted = new List<EndpointPair>();
            for (int c = 0; c < candidates.Count; c++)
            {
                var pair = candidates[c];
                if (endpoints[pair.A].Used || endpoints[pair.B].Used) continue;

                var eA = endpoints[pair.A];
                var eB = endpoints[pair.B];
                float turnDot = Vector3.Dot(pair.F0, pair.F1);

                // Round sharp 90-degree corners by pulling matched run ends back proportionally
                if (turnDot < 0.65f)
                {
                    float minRadius = Mathf.Clamp(Mathf.Max(eA.WalkWidth, eB.WalkWidth) * 1.35f, 2.2f, 3.8f);
                    bool trimmed = false;
                    trimmed |= TryTrimRunEndForCorner(runs[eA.RunId], eA.IsStart, minRadius, pair.H0 / 0.55228f, ref eA);
                    trimmed |= TryTrimRunEndForCorner(runs[eB.RunId], eB.IsStart, minRadius, pair.H1 / 0.55228f, ref eB);

                    if (trimmed)
                    {
                        Vector3 newDelta = eB.EdgePos - eA.EdgePos; newDelta.y = 0f;
                        float newDist = newDelta.magnitude;
                        float pairMaxDist = (eA.WalkWidth >= 2.0f || eB.WalkWidth >= 2.0f) ? wideMaxDist : narrowMaxDist;
                        if (newDist >= minDist &&
                            BuildCornerBezier(eA, eB, eA.TangentOut, -eB.TangentOut, newDelta, newDist,
                                Vector3.Dot(eA.TangentOut, -eB.TangentOut), pairMaxDist, maxHandle,
                                out Vector3 np0, out Vector3 np1, out Vector3 np2, out Vector3 np3, out float nh0, out float nh1))
                        {
                            pair.P0 = np0; pair.P1 = np1; pair.P2 = np2; pair.P3 = np3;
                            pair.F0 = eA.TangentOut; pair.F1 = -eB.TangentOut;
                            pair.H0 = nh0; pair.H1 = nh1;
                        }
                    }
                }

                eA.Used = true;
                eB.Used = true;
                endpoints[pair.A] = eA;
                endpoints[pair.B] = eB;
                accepted.Add(pair);
            }

            return accepted;
        }

        private static bool TryTrimRunEndForCorner(SidewalkRun run, bool isStart, float targetBack, float currentArm, ref RunEndpoint ep)
        {
            float deficit = targetBack - currentArm;
            if (deficit <= 0.35f) return false;

            int availSegs = (run.End - run.Start) - 2; // keep at least 2 segments in the straight run
            if (availSegs <= 0) return false;

            int trimSteps = Mathf.Min(availSegs, Mathf.CeilToInt(deficit / SampleSpacing));
            if (trimSteps <= 0) return false;

            if (isStart)
            {
                run.Start += trimSteps;
                ep.EdgePos = run.EdgePts[run.Start];
                ep.TangentOut = FlattenNormalize(run.EdgePts[run.Start] - run.EdgePts[run.Start + 1]);
                ep.OutDir = FlattenNormalize(run.OutDirs[run.Start]);
                ep.WalkWidth = run.Widths[run.Start];
            }
            else
            {
                run.End -= trimSteps;
                ep.EdgePos = run.EdgePts[run.End];
                ep.TangentOut = FlattenNormalize(run.EdgePts[run.End] - run.EdgePts[run.End - 1]);
                ep.OutDir = FlattenNormalize(run.OutDirs[run.End]);
                ep.WalkWidth = run.Widths[run.End];
            }
            return true;
        }

        private static bool BuildCornerBezier(
            RunEndpoint eA, RunEndpoint eB, Vector3 f0, Vector3 f1, Vector3 delta,
            float dist, float turnDot, float pairMaxDist, float maxHandle,
            out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3, out float h0, out float h1)
        {
            p0 = eA.EdgePos;
            p3 = eB.EdgePos;
            float fwdProj = Vector3.Dot(delta, f0);
            float tgtProj = Vector3.Dot(delta, f1);
            float denom = f0.x * f1.z - f0.z * f1.x;

            if (turnDot < 0.86f && Mathf.Abs(denom) > 0.12f)
            {
                float t0 = (delta.x * f1.z - delta.z * f1.x) / denom;
                float t1 = (f0.x * delta.z - f0.z * delta.x) / denom;
                if (t0 <= 0.05f || t1 <= 0.05f || t0 > pairMaxDist * 1.45f || t1 > pairMaxDist * 1.45f)
                {
                    h0 = Mathf.Clamp(Mathf.Max(0.25f, fwdProj * 0.45f), 0.25f, Mathf.Min(maxHandle, dist * 0.65f));
                    h1 = Mathf.Clamp(Mathf.Max(0.25f, tgtProj * 0.45f), 0.25f, Mathf.Min(maxHandle, dist * 0.65f));
                }
                else
                {
                    const float arcKappa = 0.55228f;
                    h0 = Mathf.Clamp(t0 * arcKappa, 0.25f, Mathf.Min(maxHandle, t0 * 0.85f));
                    h1 = Mathf.Clamp(t1 * arcKappa, 0.25f, Mathf.Min(maxHandle, t1 * 0.85f));
                }
            }
            else
            {
                // Straight / width-step S-curve transition (e.g. 21m -> 10.5m Primary step at J#64)
                float h = Mathf.Clamp(dist * 0.42f, 0.25f, maxHandle);
                h0 = h;
                h1 = h;
            }

            p1 = p0 + f0 * h0;
            p2 = p3 - f1 * h1;
            return true;
        }

        private static bool CornerBezierHitsRoadOrWater(
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float chord,
            RoadNetworkData data, List<VehicularRoadRef> vehicularRoads,
            long excludeSegA = -1L, long excludeSegB = -1L)
        {
            float arcLen = 0f;
            Vector3 prev = p0;
            for (int s = 1; s <= 7; s++)
            {
                Vector3 sample = EvaluateCubicBezier(p0, p1, p2, p3, s * 0.125f);
                arcLen += Vector3.Distance(prev, sample);
                prev = sample;
                Vector2 s2 = new Vector2(sample.x, sample.z);
                if (IsPointOnVehicularRef(s2, excludeSegA, vehicularRoads, -0.35f, excludeSegB) || IsPointInsideWater(s2, data))
                    return true;
            }
            arcLen += Vector3.Distance(prev, p3);
            if (chord > 0.25f && arcLen > chord * 2.1f) return true;
            return false;
        }

        private static void SweepCornerBezier(
            EndpointPair pair,
            RunEndpoint eA,
            RunEndpoint eB,
            int segments,
            List<ObstacleFootprint> obstacles,
            List<VehicularRoadRef> vehicularRoads,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris,
            List<Vector3> apronVerts, List<Vector3> apronNorms, List<Vector2> apronUvs, List<int> apronTris)
        {
            int n = segments + 1;
            var innerPts = new Vector3[n];
            var outDirs = new Vector3[n];
            var kerbInnerOut = new Vector3[n];
            var walkOuterPts = new Vector3[n];

            Vector3 o0 = eA.EdgePos + eA.OutDir * (KerbWidth + eA.WalkWidth);
            Vector3 o3 = eB.EdgePos + eB.OutDir * (KerbWidth + eB.WalkWidth);
            float avgWalkW = (eA.WalkWidth + eB.WalkWidth) * 0.5f;

            float turnDot = Vector3.Dot(pair.F0, pair.F1);
            float outerH0 = Mathf.Max(0.05f, pair.H0 - (turnDot < 0.78f ? avgWalkW * 0.65f : 0f));
            float outerH1 = Mathf.Max(0.05f, pair.H1 - (turnDot < 0.78f ? avgWalkW * 0.65f : 0f));
            Vector3 o1 = o0 + pair.F0 * outerH0;
            Vector3 o2 = o3 - pair.F1 * outerH1;
            bool outerPinched = Vector3.Dot(o3 - o0, pair.F0) < -0.1f && Vector3.Dot(o3 - o0, pair.F1) < -0.1f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)segments;
                Vector3 p = EvaluateCubicBezier(pair.P0, pair.P1, pair.P2, pair.P3, t);
                p.y = 0f;
                innerPts[i] = p;

                Vector3 tan = EvaluateCubicBezierTangent(pair.P0, pair.P1, pair.P2, pair.P3, t);
                tan = FlattenNormalize(tan);
                if (tan.sqrMagnitude < 0.5f)
                {
                    tan = FlattenNormalize(Vector3.Lerp(pair.F0, pair.F1, t));
                }
                if (i == 0) tan = pair.F0;
                else if (i == n - 1) tan = pair.F1;

                // Because A has OutIsRightOfTangent == true, outward normal stays strictly to the RIGHT of tan
                Vector3 outDir = FlattenNormalize(Vector3.Cross(Vector3.up, tan));
                outDirs[i] = outDir;

                Vector3 kOut = p + outDir * KerbWidth + Vector3.up * KerbHeight;
                kerbInnerOut[i] = kOut;

                Vector3 rawOuter;
                if (i == 0)
                {
                    rawOuter = o0;
                }
                else if (i == n - 1)
                {
                    rawOuter = o3;
                }
                else if (outerPinched)
                {
                    // Smooth fan blend around a tight convex corner instead of a spiky single apex
                    float smoothW = Mathf.Lerp(eA.WalkWidth, eB.WalkWidth, t);
                    Vector3 radialOuter = p + outDir * (KerbWidth + smoothW);
                    Vector3 chordOuter = Vector3.Lerp(o0, o3, t);
                    rawOuter = Vector3.Lerp(chordOuter, radialOuter, 0.35f);
                }
                else
                {
                    rawOuter = EvaluateCubicBezier(o0, o1, o2, o3, t);
                }
                rawOuter.y = 0f;

                // Clamp outer edge against buildings & vehicular roads, and prevent folding past KerbWidth
                Vector3 offsetVec = rawOuter - (p + outDir * KerbWidth);
                offsetVec.y = 0f;
                float projOut = Vector3.Dot(offsetVec, outDir);
                if (projOut < 0.05f)
                {
                    rawOuter = p + outDir * (KerbWidth + 0.05f);
                }
                else if (i > 0 && i < n - 1)
                {
                    Vector2 rayOrig = new Vector2(p.x + outDir.x * KerbWidth, p.z + outDir.z * KerbWidth);
                    Vector2 rayDir = new Vector2(offsetVec.x, offsetVec.z).normalized;
                    float distOut = offsetVec.magnitude;
                    float safeDist = ComputeMaxClearanceToObstacles(rayOrig, rayDir, distOut, obstacles, 0.05f);
                    safeDist = Mathf.Min(safeDist, ComputeMaxClearanceToVehicularRoads(rayOrig, rayDir, safeDist, -1L, vehicularRoads, 0.12f));
                    rawOuter = new Vector3(rayOrig.x + rayDir.x * safeDist, 0f, rayOrig.y + rayDir.y * safeDist);
                }

                walkOuterPts[i] = rawOuter + Vector3.up * KerbHeight;
            }

            float kerbArc01 = Vector2.Distance(KerbProfile[0], KerbProfile[1]) / 0.5f;
            float kerbArc12 = Vector2.Distance(KerbProfile[1], KerbProfile[2]) / 0.5f;
            float dist = 0f;

            for (int i = 0; i < segments; i++)
            {
                Vector3 p0 = innerPts[i];
                Vector3 p1 = innerPts[i + 1];
                Vector3 d0 = outDirs[i];
                Vector3 d1 = outDirs[i + 1];
                float segLen = Vector3.Distance(p0, p1);
                if (segLen < 0.02f) continue;

                float u0 = dist / 2.0f;
                float u1 = (dist + segLen) / 2.0f;
                dist += segLen;

                // Kerb slope + top (flip = false because outDir is RIGHT of tan)
                AddProfileQuad(
                    p0 + d0 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    u0, u1, 0f, kerbArc01, flip: false,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                AddProfileQuad(
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p0 + d0 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    u0, u1, kerbArc01, kerbArc01 + kerbArc12, flip: false,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // Sidewalk top apron
                AddWorldUvQuad(kerbInnerOut[i], walkOuterPts[i], kerbInnerOut[i + 1], walkOuterPts[i + 1], flip: false, walkVerts, walkNorms, walkUvs, walkTris);

                // Outer skirt
                Vector3 s0Bot = new Vector3(walkOuterPts[i].x, 0f, walkOuterPts[i].z);
                Vector3 s1Bot = new Vector3(walkOuterPts[i + 1].x, 0f, walkOuterPts[i + 1].z);
                AddWorldUvQuad(walkOuterPts[i], s0Bot, walkOuterPts[i + 1], s1Bot, flip: false, walkVerts, walkNorms, walkUvs, walkTris);
            }

            // Emit vector-sharp asphalt corner apron at y = -0.002m covering the exposed triangle between
            // the rounded kerb return and the straight carriageway edges (eliminates ground bleed in Ảnh 1).
            if (turnDot < 0.80f && apronVerts != null)
            {
                const float apronY = -0.002f;
                Vector3 delta = pair.P3 - pair.P0; delta.y = 0f;
                float denom = pair.F0.x * pair.F1.z - pair.F0.z * pair.F1.x;
                Vector3 apex;
                bool hasApex = false;
                if (Mathf.Abs(denom) > 0.12f)
                {
                    float t0 = (delta.x * pair.F1.z - delta.z * pair.F1.x) / denom;
                    float t1 = (pair.F0.x * delta.z - pair.F0.z * delta.x) / denom;
                    if (t0 > 0.05f && t1 > 0.05f && t0 < 12.0f && t1 < 12.0f)
                    {
                        apex = pair.P0 + pair.F0 * t0;
                        // Extend slightly toward the road interior so zero hairline crack exists at the junction seam
                        Vector3 midOut = FlattenNormalize(outDirs[segments / 2]);
                        apex -= midOut * 0.45f;
                        apex.y = apronY;
                        hasApex = Vector3.Dot(apex - innerPts[segments / 2], midOut) < 0.05f;
                    }
                    else
                    {
                        apex = Vector3.zero;
                    }
                }
                else
                {
                    apex = Vector3.zero;
                }

                if (hasApex)
                {
                    for (int i = 0; i < segments; i++)
                    {
                        // Tuck apron edge 0.14m under the bevelled kerb base so no gap shows at oblique angles
                        Vector3 a = innerPts[i] + outDirs[i] * 0.14f; a.y = apronY;
                        Vector3 b = innerPts[i + 1] + outDirs[i + 1] * 0.14f; b.y = apronY;
                        AddUpwardApronTriangle(apex, a, b, apronVerts, apronNorms, apronUvs, apronTris);
                    }
                }
            }
        }

        private static void CapOpenEndpoints(
            List<RunEndpoint> endpoints,
            List<VehicularRoadRef> vehicularRoads,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris,
            List<Vector3> apronVerts, List<Vector3> apronNorms, List<Vector2> apronUvs, List<int> apronTris)
        {
            for (int i = 0; i < endpoints.Count; i++)
            {
                var e = endpoints[i];
                if (e.Used) continue;

                Vector3 n = e.TangentOut;
                Vector3 b0 = e.EdgePos;
                Vector3 b1 = e.EdgePos + e.OutDir * KerbWidth;
                Vector3 t0 = e.EdgePos + e.OutDir * KerbSlopeRun + Vector3.up * KerbHeight;
                Vector3 t1 = b1 + Vector3.up * KerbHeight;

                // End-cap triangle strip on kerb profile
                AddCapQuad(b0, b1, t0, t1, n, kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // End-cap on sidewalk cross-section
                Vector3 wInBot = b1;
                Vector3 wOutBot = e.EdgePos + e.OutDir * (KerbWidth + e.WalkWidth);
                Vector3 wInTop = t1;
                Vector3 wOutTop = wOutBot + Vector3.up * KerbHeight;
                AddCapQuad(wInBot, wOutBot, wInTop, wOutTop, n, walkVerts, walkNorms, walkUvs, walkTris);

                // For open ends facing a crossing carriageway or median island gap (Ảnh 1),
                // emit a flush asphalt apron pad at y = -0.002m extending slightly beyond the end cap
                // so raw ground texture never peeks out at median tips.
                if (apronVerts != null)
                {
                    Vector3 probe3 = e.EdgePos + e.OutDir * (KerbWidth + e.WalkWidth * 0.5f) + e.TangentOut * 1.4f;
                    Vector2 probe2 = new Vector2(probe3.x, probe3.z);
                    Vector3 sideProbe3 = e.EdgePos + e.OutDir * (KerbWidth + e.WalkWidth + 1.2f);
                    Vector2 sideProbe2 = new Vector2(sideProbe3.x, sideProbe3.z);
                    bool facesRoadOrMedian = IsPointOnVehicularRef(probe2, e.SegmentId, vehicularRoads, 1.2f)
                                          || IsPointOnVehicularRef(sideProbe2, e.SegmentId, vehicularRoads, 1.0f);
                    if (facesRoadOrMedian)
                    {
                        const float apronY = -0.002f;
                        Vector3 pIn0 = e.EdgePos - e.OutDir * 0.15f - e.TangentOut * 0.15f; pIn0.y = apronY;
                        Vector3 pOut0 = e.EdgePos + e.OutDir * (KerbWidth + e.WalkWidth + 0.15f) - e.TangentOut * 0.15f; pOut0.y = apronY;
                        Vector3 pIn1 = e.EdgePos - e.OutDir * 0.15f + e.TangentOut * 1.55f; pIn1.y = apronY;
                        Vector3 pOut1 = e.EdgePos + e.OutDir * (KerbWidth + e.WalkWidth + 0.15f) + e.TangentOut * 1.55f; pOut1.y = apronY;
                        AddUpwardApronTriangle(pIn0, pOut0, pIn1, apronVerts, apronNorms, apronUvs, apronTris);
                        AddUpwardApronTriangle(pOut0, pOut1, pIn1, apronVerts, apronNorms, apronUvs, apronTris);
                    }
                }
            }
        }

        private static void AddUpwardApronTriangle(
            Vector3 v0, Vector3 v1, Vector3 v2,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
            if (cross.sqrMagnitude < 1e-6f) return;
            if (cross.y < 0f)
            {
                Vector3 tmp = v1;
                v1 = v2;
                v2 = tmp;
            }
            int idx = verts.Count;
            verts.Add(v0); verts.Add(v1); verts.Add(v2);
            norms.Add(Vector3.up); norms.Add(Vector3.up); norms.Add(Vector3.up);
            uvs.Add(new Vector2(v0.x * 0.1f, v0.z * 0.1f));
            uvs.Add(new Vector2(v1.x * 0.1f, v1.z * 0.1f));
            uvs.Add(new Vector2(v2.x * 0.1f, v2.z * 0.1f));
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
        }

        private static void AddCapQuad(
            Vector3 bl, Vector3 br, Vector3 tl, Vector3 tr, Vector3 normal,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            int idx = verts.Count;
            verts.Add(bl); verts.Add(br); verts.Add(tl); verts.Add(tr);
            norms.Add(normal); norms.Add(normal); norms.Add(normal); norms.Add(normal);
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(0f, 0.22f)); uvs.Add(new Vector2(1f, 0.22f));

            bool flip = Vector3.Dot(Vector3.Cross(tl - bl, br - bl), normal) < 0f;
            if (flip)
            {
                tris.Add(idx + 0); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx + 1); tris.Add(idx + 3); tris.Add(idx + 2);
            }
            else
            {
                tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
                tris.Add(idx + 1); tris.Add(idx + 2); tris.Add(idx + 3);
            }
        }

        private static Vector3 EvaluateCubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return (u * u * u) * p0
                 + (3f * u * u * t) * p1
                 + (3f * u * t * t) * p2
                 + (t * t * t) * p3;
        }

        private static Vector3 EvaluateCubicBezierTangent(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return 3f * u * u * (p1 - p0)
                 + 6f * u * t * (p2 - p1)
                 + 3f * t * t * (p3 - p2);
        }

        private static Vector3 FlattenNormalize(Vector3 v)
        {
            v.y = 0f;
            float sq = v.sqrMagnitude;
            return sq > 1e-6f ? v / Mathf.Sqrt(sq) : Vector3.zero;
        }

        private static void SweepRun(
            Vector3[] edgePts,
            Vector3[] outDirs,
            float[] walkWidths,
            int start,
            int end,
            float sideSign,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris)
        {
            // Flip winding if running along the left side (sideSign > 0) so outward normals always face up/outward
            bool flip = sideSign > 0f;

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
                float w0 = walkWidths[i];
                float w1 = walkWidths[i + 1];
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

                // 2. Sidewalk Top (KerbWidth .. KerbWidth + effective per-sample width at KerbHeight)
                Vector3 w0In = p0 + d0 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w0Out = p0 + d0 * (KerbWidth + w0) + Vector3.up * KerbHeight;
                Vector3 w1In = p1 + d1 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w1Out = p1 + d1 * (KerbWidth + w1) + Vector3.up * KerbHeight;

                AddWorldUvQuad(w0In, w0Out, w1In, w1Out, flip, walkVerts, walkNorms, walkUvs, walkTris);

                // 3. Outer Skirt (down from KerbHeight to y = 0)
                Vector3 s0Bot = p0 + d0 * (KerbWidth + w0);
                Vector3 s1Bot = p1 + d1 * (KerbWidth + w1);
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

        private static GameObject CreateMeshObject(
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
            return go;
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
