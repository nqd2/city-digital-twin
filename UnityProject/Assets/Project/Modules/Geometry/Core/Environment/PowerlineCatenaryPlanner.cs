using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# worker-safe planner for streetlamp/utility pole placements and sagging overhead
    /// catenary powerline bundles along arterial roads and alleys.
    /// </summary>
    internal static class PowerlineCatenaryPlanner
    {
        public const float PowerlineBaseHeight = 5.45f;
        public const float MinPowerlineClearanceHeight = 4.70f;

        internal static void PlanPolesAndPowerlines(
            CanonicalRoadSegment seg,
            float totalLen,
            float halfW,
            float kerbW,
            float sidewalkY,
            bool isArterial,
            bool isMedianSide,
            int sideIdx,
            float sideSign,
            int segSeed,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            StreetDressingPlan plan,
            MeshBlueprint powerBp)
        {
            if (isMedianSide && sideIdx != 0)
                return;

            // Utility / Streetlamp Poles + Sagging Catenary Powerlines (every 28m on arterials, 24m on alleys)
            float poleStep = isArterial ? 28f : 24f;
            float poleOffset = halfW + kerbW + 0.22f;
            var poleAnchors = new List<Vector3>(8);

            for (float d = 7.0f; d <= totalLen - 6.0f; d += poleStep)
            {
                StreetDressingPlanner.SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                Vector3 pos = pt + outDir * poleOffset;
                pos.y = sidewalkY;

                if (!StreetDressingPlanner.IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: 0.45f, context))
                    continue;

                // Collect anchor for powerlines across chunk boundary so wires stay continuous
                poleAnchors.Add(pos);

                if (!StreetDressingPlanner.IsInBounds(pos, minX, maxX, minZ, maxZ))
                    continue;

                // Face pole luminaire arm toward the street (-outDir)
                plan.Items.Add(new StreetDressingPlacement
                {
                    Position = pos,
                    Forward = -outDir,
                    Scale = 1.0f,
                    Kind = isArterial ? StreetDressingKind.ArterialPole : StreetDressingKind.AlleyPole,
                    VariantIndex = 0
                });
            }

            // Emit sagging overhead cables between consecutive poles along this sidewalk
            if (!isMedianSide && poleAnchors.Count >= 2)
            {
                for (int p = 0; p < poleAnchors.Count - 1; p++)
                {
                    Vector3 a = poleAnchors[p];
                    Vector3 b = poleAnchors[p + 1];
                    Vector3 mid = (a + b) * 0.5f;
                    if (!StreetDressingPlanner.IsInBounds(mid, minX, maxX, minZ, maxZ)) continue;
                    float span = Vector3.Distance(a, b);
                    if (span < 4f || span > 42f) continue;

                    Vector3 dir = (b - a).normalized;
                    Vector3 perp = Vector3.Cross(Vector3.up, dir).normalized;
                    AppendCatenaryBundle(powerBp, a, b, perp, isArterial ? 5 : 4, segSeed + p * 31);
                }
            }
        }

        internal static void AppendCatenaryBundle(
            MeshBlueprint bp,
            Vector3 poleA,
            Vector3 poleB,
            Vector3 perp,
            int cableCount,
            int seed)
        {
            const int segments = 6;
            const float halfThick = 0.018f;
            var tris = bp.GetSubmeshTriangles(0);

            for (int c = 0; c < cableCount; c++)
            {
                float lat = (c - (cableCount - 1) * 0.5f) * 0.14f;
                int h = StreetDressingPlanner.HashInt(seed + c * 97);
                float baseH = PowerlineBaseHeight + ((h & 7) - 3) * 0.055f;
                float sag = 0.28f + ((h >> 4) & 7) * 0.045f;
                // Enforce strict clearance above buses (3.2m) and trucks
                sag = Mathf.Min(sag, Mathf.Max(0.10f, baseH - MinPowerlineClearanceHeight));

                Vector3 pStart = poleA + perp * lat + Vector3.up * baseH;
                Vector3 pEnd = poleB + perp * lat + Vector3.up * baseH;

                for (int i = 0; i < segments; i++)
                {
                    float t0 = i / (float)segments;
                    float t1 = (i + 1) / (float)segments;
                    Vector3 q0 = Vector3.Lerp(pStart, pEnd, t0) - Vector3.up * (4f * sag * t0 * (1f - t0));
                    Vector3 q1 = Vector3.Lerp(pStart, pEnd, t1) - Vector3.up * (4f * sag * t1 * (1f - t1));

                    // Crossed vertical + horizontal ribbon so cable is visible from both street level and overhead
                    AddThinCableQuad(bp, tris, q0, q1, Vector3.up * halfThick, perp);
                    AddThinCableQuad(bp, tris, q0, q1, perp * halfThick, Vector3.up);
                }
            }
        }

        private static void AddThinCableQuad(
            MeshBlueprint bp,
            List<int> tris,
            Vector3 a,
            Vector3 b,
            Vector3 halfOff,
            Vector3 normal)
        {
            int idx = bp.Vertices.Count;
            bp.Vertices.Add(a - halfOff);
            bp.Vertices.Add(b - halfOff);
            bp.Vertices.Add(a + halfOff);
            bp.Vertices.Add(b + halfOff);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Uvs.Add(Vector2.zero);
            bp.Uvs.Add(Vector2.right);
            bp.Uvs.Add(Vector2.up);
            bp.Uvs.Add(Vector2.one);
            tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
            tris.Add(idx + 2); tris.Add(idx + 3); tris.Add(idx + 1);
        }
    }
}
