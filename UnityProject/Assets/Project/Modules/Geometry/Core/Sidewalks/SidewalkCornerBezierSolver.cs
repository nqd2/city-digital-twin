using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    /// <summary>
    /// Pure C# sidewalk corner matching, proportional run pullback, and cubic Bezier kerb-return solver.
    /// </summary>
    internal static class SidewalkCornerBezierSolver
    {
        public static List<EndpointPair> MatchAndRoundCornerEndpoints(
            List<SidewalkRun> runs,
            List<RunEndpoint> endpoints,
            RoadNetworkData data,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles = null)
        {
            const float minDist = 0.15f;
            const float narrowMaxDist = 14.5f;
            const float wideMaxDist = 22.0f;
            const float alleyMaxDist = 6.5f;
            const float maxHandle = 14.0f;
            const float cellSize = 24.0f;

            var candidates = new List<EndpointPair>();
            int count = endpoints.Count;

            var sharedJunctions = BuildSharedJunctionMap(data);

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
                            if (eA.IsVirtualAnchor && eB.IsVirtualAnchor) continue;
                            if (eA.RunId == eB.RunId) continue;

                            bool isAlleyReturn = eA.IsVirtualAnchor || eB.IsVirtualAnchor;
                            float pairMaxDist = isAlleyReturn
                                ? alleyMaxDist
                                : ((eA.WalkWidth >= 2.0f || eB.WalkWidth >= 2.0f) ? wideMaxDist : narrowMaxDist);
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

                            bool sameSegment = eA.SegmentId == eB.SegmentId;
                            bool sharesJunction = sameSegment || SegmentsShareJunction(sharedJunctions, eA.SegmentId, eB.SegmentId);
                            bool isWidthStep = turnDot > 0.82f && dist < 9.5f && sharesJunction;
                            long exclA = isWidthStep ? eA.SegmentId : -1L;
                            long exclB = isWidthStep ? eB.SegmentId : -1L;

                            // Never bridge sidewalks collinearly across an unlinked bare-ground gap
                            // between two disjoint OSM ways (e.g., dead-end gap between way endpoints).
                            if (!sharesJunction && turnDot > 0.75f && dist > 1.0f)
                            {
                                Vector2 mid2 = new Vector2((p0.x + p3.x) * 0.5f, (p0.z + p3.z) * 0.5f);
                                if (!SidewalkRoadClearanceIndex.IsPointOnVehicularRef(mid2, -1L, vehicularRoads, 1.5f))
                                    continue;
                            }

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

                if (turnDot < 0.65f)
                {
                    bool isAlleyReturn = eA.IsVirtualAnchor || eB.IsVirtualAnchor;
                    float minRadius;
                    if (isAlleyReturn)
                    {
                        float alleyHalfW = eA.IsVirtualAnchor ? eA.AlleyHalfWidth : eB.AlleyHalfWidth;
                        minRadius = Mathf.Clamp(alleyHalfW * 0.6f, 1.0f, 1.4f);
                        if (alleyHalfW > 0.25f)
                            minRadius = Mathf.Min(minRadius, alleyHalfW);
                        if (obstacles != null && obstacles.Count > 0)
                        {
                            RunEndpoint realEp = eA.IsVirtualAnchor ? eB : eA;
                            Vector2 orig2 = new Vector2(realEp.EdgePos.x, realEp.EdgePos.z);
                            Vector2 backDir = new Vector2(-realEp.TangentOut.x, -realEp.TangentOut.z);
                            float bldBack = SidewalkLayoutSolver.ComputeMaxClearanceToObstacles(orig2, backDir, minRadius + 0.5f, obstacles, 0.05f);
                            Vector2 out2 = new Vector2(realEp.OutDir.x, realEp.OutDir.z);
                            float bldOut = SidewalkLayoutSolver.ComputeMaxClearanceToObstacles(orig2 + out2 * SidewalkMetrics.KerbWidth, out2, minRadius, obstacles, 0.05f);
                            float maxByObstacle = Mathf.Max(0.35f, Mathf.Min(bldBack, bldOut + SidewalkMetrics.KerbWidth));
                            minRadius = Mathf.Min(minRadius, maxByObstacle);
                        }
                    }
                    else
                    {
                        minRadius = Mathf.Clamp(Mathf.Max(eA.WalkWidth, eB.WalkWidth) * 1.35f, 2.2f, 3.8f);
                    }

                    bool trimmed = false;
                    if (!eA.IsVirtualAnchor)
                        trimmed |= TryTrimRunEndForCorner(runs[eA.RunId], eA.IsStart, minRadius, pair.H0 / 0.55228f, ref eA);
                    if (!eB.IsVirtualAnchor)
                        trimmed |= TryTrimRunEndForCorner(runs[eB.RunId], eB.IsStart, minRadius, pair.H1 / 0.55228f, ref eB);

                    if (trimmed)
                    {
                        Vector3 newDelta = eB.EdgePos - eA.EdgePos; newDelta.y = 0f;
                        float newDist = newDelta.magnitude;
                        float pairMaxDist = isAlleyReturn
                            ? alleyMaxDist
                            : ((eA.WalkWidth >= 2.0f || eB.WalkWidth >= 2.0f) ? wideMaxDist : narrowMaxDist);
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

            int availSegs = (run.End - run.Start) - 2;
            if (availSegs <= 0) return false;

            int trimSteps = Mathf.Min(availSegs, Mathf.CeilToInt(deficit / SidewalkMetrics.SampleSpacing));
            if (trimSteps <= 0) return false;

            if (isStart)
            {
                run.Start += trimSteps;
                ep.EdgePos = run.EdgePts[run.Start];
                ep.TangentOut = PolylineMath2D.FlattenNormalize(run.EdgePts[run.Start] - run.EdgePts[run.Start + 1]);
                ep.OutDir = PolylineMath2D.FlattenNormalize(run.OutDirs[run.Start]);
                ep.WalkWidth = run.Widths[run.Start];
            }
            else
            {
                run.End -= trimSteps;
                ep.EdgePos = run.EdgePts[run.End];
                ep.TangentOut = PolylineMath2D.FlattenNormalize(run.EdgePts[run.End] - run.EdgePts[run.End - 1]);
                ep.OutDir = PolylineMath2D.FlattenNormalize(run.OutDirs[run.End]);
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
                Vector3 sample = PolylineMath2D.EvaluateCubicBezier(p0, p1, p2, p3, s * 0.125f);
                arcLen += Vector3.Distance(prev, sample);
                prev = sample;
                Vector2 s2 = new Vector2(sample.x, sample.z);
                if (SidewalkRoadClearanceIndex.IsPointOnVehicularRef(s2, excludeSegA, vehicularRoads, -0.35f, excludeSegB) ||
                    SidewalkRoadClearanceIndex.IsPointInsideWater(s2, data))
                    return true;
            }
            arcLen += Vector3.Distance(prev, p3);
            if (chord > 0.25f && arcLen > chord * 2.1f) return true;
            return false;
        }

        private static Dictionary<long, HashSet<long>> BuildSharedJunctionMap(RoadNetworkData data)
        {
            var map = new Dictionary<long, HashSet<long>>();
            if (data?.Junctions == null) return map;

            for (int j = 0; j < data.Junctions.Count; j++)
            {
                var junc = data.Junctions[j];
                if (junc?.ConnectedSegmentIds == null || junc.ConnectedSegmentIds.Count < 2) continue;
                var segs = junc.ConnectedSegmentIds;
                for (int a = 0; a < segs.Count; a++)
                {
                    long segA = segs[a];
                    if (!map.TryGetValue(segA, out var set))
                    {
                        set = new HashSet<long>();
                        map[segA] = set;
                    }
                    for (int b = 0; b < segs.Count; b++)
                    {
                        if (a != b) set.Add(segs[b]);
                    }
                }
            }
            return map;
        }

        private static bool SegmentsShareJunction(Dictionary<long, HashSet<long>> sharedMap, long segA, long segB)
        {
            return sharedMap != null && sharedMap.TryGetValue(segA, out var neighbors) && neighbors.Contains(segB);
        }
    }
}
