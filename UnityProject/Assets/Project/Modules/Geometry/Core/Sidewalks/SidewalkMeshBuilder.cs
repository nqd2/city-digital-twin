using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    /// <summary>
    /// Pure C# sidewalk, bevelled kerb, and corner-apron blueprint builder.
    /// Produces 3 <see cref="MeshBlueprint"/>s with zero UnityEngine.GameObject/Mesh allocations.
    /// </summary>
    internal static class SidewalkMeshBuilder
    {
        public static SidewalkMeshSet Build(
            RoadNetworkData data,
            IList<ObstacleFootprint> extraObstacles = null,
            IReadOnlyList<CanonicalRoadSegment> ownedSegments = null,
            bool useStreamedProfile = false)
        {
            var meshSet = new SidewalkMeshSet();
            if (data?.Segments == null || data.Segments.Count == 0) return meshSet;

            float kerbHeight = useStreamedProfile ? SidewalkMetrics.StreamedKerbHeight : SidewalkMetrics.KerbHeight;
            float skirtBottomY = useStreamedProfile ? SidewalkMetrics.StreamedSkirtBottomY : 0f;
            Vector2[] kerbProfile = useStreamedProfile ? SidewalkMetrics.StreamedKerbProfile : SidewalkMetrics.KerbProfile;

            var obstacles = SidewalkLayoutSolver.BuildBuildingObstacles(data, extraObstacles);
            var taperSolver = RoadWidthTaperSolver.Build(data);
            // The streaming road mesh uses 5 m cross-sections. Keep the editor's smoothed
            // path for separately baked sidewalks, but join streamed kerbs to those exact edges.
            bool followRibbon = ownedSegments != null;
            var vehicularRoads = SidewalkRoadClearanceIndex.CollectVehicularRoads(data, taperSolver, followRibbon);

            var runs = new List<SidewalkRun>();
            var endpoints = new List<RunEndpoint>();

            // Halo roads constrain clearance, but only the owner emits a sidewalk.
            foreach (var seg in ownedSegments ?? data.Segments)
            {
                if (seg?.Polyline == null || seg.Polyline.Length < 2 ||
                    (followRibbon ? BridgeElevationResolver.ResolveEffectiveLayer(seg, data) : seg.Layer) != 0)
                    continue;

                float walkWidth = SidewalkMetrics.GetSidewalkWidth(seg);
                if (walkWidth <= 0.1f) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);

                var pts = followRibbon
                    ? PolylineMath2D.ResamplePolyline(seg.Polyline, ChunkMeshBlueprintGenerator.DefaultMeshSpacing)
                    : PolylineMath2D.ResamplePolyline(PolylineMath2D.SimplifyMicroJogs(seg.Polyline), SidewalkMetrics.SampleSpacing);
                if (pts.Count < 2) continue;

                SidewalkLayoutSolver.CollectSidewalkRuns(
                    pts, seg, leftOff, rightOff, walkWidth, +1f, data, taperSolver, vehicularRoads, obstacles,
                    runs, endpoints, followRibbon, kerbHeight);

                SidewalkLayoutSolver.CollectSidewalkRuns(
                    pts, seg, leftOff, rightOff, walkWidth, -1f, data, taperSolver, vehicularRoads, obstacles,
                    runs, endpoints, followRibbon, kerbHeight);
            }

            SidewalkLayoutSolver.EmitAlleyVirtualAnchors(
                data, ownedSegments, taperSolver, vehicularRoads, obstacles, endpoints, followRibbon);

            var cornerPairs = SidewalkCornerBezierSolver.MatchAndRoundCornerEndpoints(runs, endpoints, data, vehicularRoads, obstacles);

            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run.End - run.Start >= 1)
                {
                    SweepRun(
                        run.EdgePts, run.OutDirs, run.Widths, run.Start, run.End, run.SideSign,
                        meshSet.Kerb, meshSet.Sidewalk, kerbProfile, kerbHeight, skirtBottomY);
                }
            }

            for (int c = 0; c < cornerPairs.Count; c++)
            {
                var pair = cornerPairs[c];
                SweepCornerBezier(
                    pair, endpoints[pair.A], endpoints[pair.B], 10, obstacles, vehicularRoads,
                    meshSet.Kerb, meshSet.Sidewalk, meshSet.CornerApron,
                    kerbProfile, kerbHeight, skirtBottomY);
            }

            CornerApronAndCapBuilder.CapOpenEndpoints(
                endpoints, vehicularRoads, meshSet.Kerb, meshSet.Sidewalk, meshSet.CornerApron,
                kerbHeight, skirtBottomY);

            return meshSet;
        }

        private static void SweepRun(
            Vector3[] edgePts,
            Vector3[] outDirs,
            float[] walkWidths,
            int start,
            int end,
            float sideSign,
            MeshBlueprint kerb,
            MeshBlueprint walk,
            Vector2[] profile,
            float kerbHeight,
            float skirtBottomY)
        {
            bool flip = sideSign > 0f;
            float kerbArc01 = Vector2.Distance(profile[0], profile[1]) / 0.5f;
            float kerbArc12 = Vector2.Distance(profile[1], profile[2]) / 0.5f;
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

                AddProfileQuad(
                    p0 + d0 * profile[0].x + Vector3.up * profile[0].y,
                    p0 + d0 * profile[1].x + Vector3.up * profile[1].y,
                    p1 + d1 * profile[0].x + Vector3.up * profile[0].y,
                    p1 + d1 * profile[1].x + Vector3.up * profile[1].y,
                    u0, u1, 0f, kerbArc01, flip, kerb);

                AddProfileQuad(
                    p0 + d0 * profile[1].x + Vector3.up * profile[1].y,
                    p0 + d0 * profile[2].x + Vector3.up * profile[2].y,
                    p1 + d1 * profile[1].x + Vector3.up * profile[1].y,
                    p1 + d1 * profile[2].x + Vector3.up * profile[2].y,
                    u0, u1, kerbArc01, kerbArc01 + kerbArc12, flip, kerb);

                Vector3 w0In = p0 + d0 * SidewalkMetrics.KerbWidth + Vector3.up * kerbHeight;
                Vector3 w0Out = p0 + d0 * (SidewalkMetrics.KerbWidth + w0) + Vector3.up * kerbHeight;
                Vector3 w1In = p1 + d1 * SidewalkMetrics.KerbWidth + Vector3.up * kerbHeight;
                Vector3 w1Out = p1 + d1 * (SidewalkMetrics.KerbWidth + w1) + Vector3.up * kerbHeight;

                AddWorldUvQuad(w0In, w0Out, w1In, w1Out, flip, walk);

                Vector3 s0Bot = p0 + d0 * (SidewalkMetrics.KerbWidth + w0) + Vector3.up * skirtBottomY;
                Vector3 s1Bot = p1 + d1 * (SidewalkMetrics.KerbWidth + w1) + Vector3.up * skirtBottomY;
                AddWorldUvQuad(w0Out, s0Bot, w1Out, s1Bot, flip, walk);
            }
        }

        private static void SweepCornerBezier(
            EndpointPair pair,
            RunEndpoint eA,
            RunEndpoint eB,
            int segments,
            List<ObstacleFootprint> obstacles,
            List<VehicularRoadRef> vehicularRoads,
            MeshBlueprint kerb,
            MeshBlueprint walk,
            MeshBlueprint apron,
            Vector2[] profile,
            float kerbHeight,
            float skirtBottomY)
        {
            int n = segments + 1;
            var innerPts = new Vector3[n];
            var outDirs = new Vector3[n];
            var kerbInnerOut = new Vector3[n];
            var walkOuterPts = new Vector3[n];
            bool variesKerbHeight = !Mathf.Approximately(eA.KerbHeight, eB.KerbHeight)
                                 || !Mathf.Approximately(eA.KerbHeight, kerbHeight);
            var kerbHeights = variesKerbHeight ? new float[n] : null;

            Vector3 o0 = eA.EdgePos + eA.OutDir * (SidewalkMetrics.KerbWidth + eA.WalkWidth);
            Vector3 o3 = eB.EdgePos + eB.OutDir * (SidewalkMetrics.KerbWidth + eB.WalkWidth);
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
                Vector3 p = PolylineMath2D.EvaluateCubicBezier(pair.P0, pair.P1, pair.P2, pair.P3, t);
                p.y = 0f;
                innerPts[i] = p;

                Vector3 tan = PolylineMath2D.FlattenNormalize(
                    PolylineMath2D.EvaluateCubicBezierTangent(pair.P0, pair.P1, pair.P2, pair.P3, t));
                if (tan.sqrMagnitude < 0.5f) tan = PolylineMath2D.FlattenNormalize(Vector3.Lerp(pair.F0, pair.F1, t));
                if (i == 0) tan = pair.F0;
                else if (i == n - 1) tan = pair.F1;

                Vector3 outDir = PolylineMath2D.FlattenNormalize(Vector3.Cross(Vector3.up, tan));
                outDirs[i] = outDir;
                float sampleKerbH = variesKerbHeight ? Mathf.Lerp(eA.KerbHeight, eB.KerbHeight, t) : kerbHeight;
                if (variesKerbHeight) kerbHeights[i] = sampleKerbH;
                kerbInnerOut[i] = p + outDir * SidewalkMetrics.KerbWidth + Vector3.up * sampleKerbH;

                Vector3 rawOuter;
                if (i == 0) rawOuter = o0;
                else if (i == n - 1) rawOuter = o3;
                else if (outerPinched)
                {
                    float smoothW = Mathf.Lerp(eA.WalkWidth, eB.WalkWidth, t);
                    Vector3 radialOuter = p + outDir * (SidewalkMetrics.KerbWidth + smoothW);
                    Vector3 chordOuter = Vector3.Lerp(o0, o3, t);
                    rawOuter = Vector3.Lerp(chordOuter, radialOuter, 0.35f);
                }
                else
                {
                    rawOuter = PolylineMath2D.EvaluateCubicBezier(o0, o1, o2, o3, t);
                }
                rawOuter.y = 0f;

                Vector3 offsetVec = rawOuter - (p + outDir * SidewalkMetrics.KerbWidth);
                offsetVec.y = 0f;
                float projOut = Vector3.Dot(offsetVec, outDir);
                if (projOut < 0.05f)
                {
                    rawOuter = p + outDir * (SidewalkMetrics.KerbWidth + 0.05f);
                }
                else if (i > 0 && i < n - 1)
                {
                    Vector2 rayOrig = new Vector2(p.x + outDir.x * SidewalkMetrics.KerbWidth, p.z + outDir.z * SidewalkMetrics.KerbWidth);
                    Vector2 rayDir = new Vector2(offsetVec.x, offsetVec.z).normalized;
                    float distOut = offsetVec.magnitude;
                    float safeDist = SidewalkLayoutSolver.ComputeMaxClearanceToObstacles(rayOrig, rayDir, distOut, obstacles, 0.05f);
                    safeDist = Mathf.Min(safeDist, SidewalkRoadClearanceIndex.ComputeMaxClearanceToVehicularRoads(rayOrig, rayDir, safeDist, -1L, vehicularRoads, 0.12f));
                    rawOuter = new Vector3(rayOrig.x + rayDir.x * safeDist, 0f, rayOrig.y + rayDir.y * safeDist);
                }

                walkOuterPts[i] = rawOuter + Vector3.up * sampleKerbH;
            }

            float kerbArc01 = Vector2.Distance(profile[0], profile[1]) / 0.5f;
            float kerbArc12 = Vector2.Distance(profile[1], profile[2]) / 0.5f;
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

                float h0Slope = variesKerbHeight ? kerbHeights[i] : profile[1].y;
                float h1Slope = variesKerbHeight ? kerbHeights[i + 1] : profile[1].y;
                float h0Top = variesKerbHeight ? kerbHeights[i] : profile[2].y;
                float h1Top = variesKerbHeight ? kerbHeights[i + 1] : profile[2].y;

                AddProfileQuad(
                    p0 + d0 * profile[0].x + Vector3.up * profile[0].y,
                    p0 + d0 * profile[1].x + Vector3.up * h0Slope,
                    p1 + d1 * profile[0].x + Vector3.up * profile[0].y,
                    p1 + d1 * profile[1].x + Vector3.up * h1Slope,
                    u0, u1, 0f, kerbArc01, flip: false, kerb);

                AddProfileQuad(
                    p0 + d0 * profile[1].x + Vector3.up * h0Slope,
                    p0 + d0 * profile[2].x + Vector3.up * h0Top,
                    p1 + d1 * profile[1].x + Vector3.up * h1Slope,
                    p1 + d1 * profile[2].x + Vector3.up * h1Top,
                    u0, u1, kerbArc01, kerbArc01 + kerbArc12, flip: false, kerb);

                AddWorldUvQuad(kerbInnerOut[i], walkOuterPts[i], kerbInnerOut[i + 1], walkOuterPts[i + 1], flip: false, walk);

                Vector3 s0Bot = new Vector3(walkOuterPts[i].x, skirtBottomY, walkOuterPts[i].z);
                Vector3 s1Bot = new Vector3(walkOuterPts[i + 1].x, skirtBottomY, walkOuterPts[i + 1].z);
                AddWorldUvQuad(walkOuterPts[i], s0Bot, walkOuterPts[i + 1], s1Bot, flip: false, walk);
            }

            CornerApronAndCapBuilder.EmitCornerApexApron(pair, turnDot, segments, innerPts, outDirs, apron);
        }

        private static void AddProfileQuad(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1,
            float u0, float u1, float v0, float v1, bool flip,
            MeshBlueprint bp)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(a0); bp.Vertices.Add(a1); bp.Vertices.Add(b0); bp.Vertices.Add(b1);
            bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n);
            bp.Uvs.Add(new Vector2(u0, v0));
            bp.Uvs.Add(new Vector2(u0, v1));
            bp.Uvs.Add(new Vector2(u1, v0));
            bp.Uvs.Add(new Vector2(u1, v1));

            var tris = bp.GetSubmeshTriangles(0);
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
            MeshBlueprint bp)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(a0); bp.Vertices.Add(a1); bp.Vertices.Add(b0); bp.Vertices.Add(b1);
            bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n); bp.Normals.Add(n);

            bp.Uvs.Add(new Vector2(a0.x + a0.y, a0.z));
            bp.Uvs.Add(new Vector2(a1.x + a1.y, a1.z));
            bp.Uvs.Add(new Vector2(b0.x + b0.y, b0.z));
            bp.Uvs.Add(new Vector2(b1.x + b1.y, b1.z));

            var tris = bp.GetSubmeshTriangles(0);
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
    }
}
