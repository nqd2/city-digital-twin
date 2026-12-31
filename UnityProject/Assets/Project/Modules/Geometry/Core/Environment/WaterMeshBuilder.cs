using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    internal sealed class WaterMeshSet
    {
        public readonly MeshBlueprint Lakes = new MeshBlueprint("Water_Lakes_Mesh", 1024);
        public readonly MeshBlueprint RiversAndCanals = new MeshBlueprint("Water_RiversAndCanals_Mesh", 1024);
        public readonly MeshBlueprint ShorelineEmbankments = new MeshBlueprint("Water_ShorelineEmbankments_Mesh", 1024);
    }

    /// <summary>
    /// Pure C# builder for lakes/ponds (with InnerHoles), linear waterways, and stone shoreline embankments.
    /// </summary>
    internal static class WaterMeshBuilder
    {
        public const float WaterElevationY = -0.18f;
        private const float EmbankmentSlopeWidth = 0.45f;
        private const float EmbankmentRimWidth = 0.55f;
        private const float EmbankmentTotalWidth = EmbankmentSlopeWidth + EmbankmentRimWidth;

        public static WaterMeshSet Build(
            IReadOnlyList<CanonicalWaterBody> waterBodies,
            IPolygonTriangulator2D triangulator = null,
            float bankTopY = 0.04f,
            IReadOnlyList<CanonicalWaterBody> contextWaterBodies = null)
        {
            var result = new WaterMeshSet();
            if (waterBodies == null || waterBodies.Count == 0) return result;
            triangulator ??= EarClippingTriangulator2D.Instance;

            var clipper = new WaterEmbankmentClipper(waterBodies, contextWaterBodies);

            for (int i = 0; i < waterBodies.Count; i++)
            {
                var wb = waterBodies[i];
                if (wb == null) continue;
                bool isLakeStyle = wb.Kind == WaterBodyKind.Lake || wb.Kind == WaterBodyKind.Pond || wb.Kind == WaterBodyKind.Reservoir;
                MeshBlueprint target = isLakeStyle ? result.Lakes : result.RiversAndCanals;

                if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                {
                    List<IReadOnlyList<Vector2>> holes2D = null;
                    if (wb.InnerHoles != null && wb.InnerHoles.Count > 0)
                    {
                        holes2D = new List<IReadOnlyList<Vector2>>(wb.InnerHoles.Count);
                        foreach (var ring in wb.InnerHoles)
                        {
                            if (ring?.Points != null && ring.Points.Length >= 3)
                                holes2D.Add(PolylineMath2D.ToXZ(ring.Points));
                        }
                    }

                    TriangulatePolygonIntoBlueprint(wb.OuterPolygonLocal, holes2D, WaterElevationY, target, 0.04f, triangulator);

                    EmitShoreEmbankment(wb, wb.OuterPolygonLocal, WaterElevationY, outwardIsLeft: false, result.ShorelineEmbankments, bankTopY, clipper);
                    if (wb.InnerHoles != null)
                    {
                        foreach (var ring in wb.InnerHoles)
                        {
                            if (ring?.Points != null && ring.Points.Length >= 3)
                                EmitShoreEmbankment(wb, ring.Points, WaterElevationY, outwardIsLeft: true, result.ShorelineEmbankments, bankTopY, clipper);
                        }
                    }
                }
                else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                {
                    EmitWaterwayRibbon(wb, wb.CenterlineLocal, wb.Width, WaterElevationY, target, result.ShorelineEmbankments, bankTopY, clipper);
                }
            }

            return result;
        }

        internal static void TriangulatePolygonIntoBlueprint(
            Vector3[] outerRing,
            IReadOnlyList<IReadOnlyList<Vector2>> holes2D,
            float elevationY,
            MeshBlueprint bp,
            float uvWorldScale,
            IPolygonTriangulator2D triangulator)
        {
            var outer2D = PolylineMath2D.ToXZ(outerRing);
            if (outer2D == null || outer2D.Length < 3) return;

            var triRes = (triangulator ?? EarClippingTriangulator2D.Instance).Triangulate(outer2D, holes2D);
            if (!triRes.Success)
            {
                // Always fall back to pure ear-clipper if a custom triangulator throws or fails
                if (triangulator != EarClippingTriangulator2D.Instance)
                {
                    triRes = EarClippingTriangulator2D.Instance.Triangulate(outer2D, holes2D);
                }
                if (!triRes.Success) return;
            }

            int baseV = bp.Vertices.Count;
            for (int i = 0; i < triRes.Vertices.Length; i++)
            {
                Vector2 v = triRes.Vertices[i];
                bp.Vertices.Add(new Vector3(v.x, elevationY, v.y));
                bp.Normals.Add(Vector3.up);
                bp.Uvs.Add(v * uvWorldScale);
            }

            for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
            {
                bp.AddUpwardTriangle(baseV + triRes.Triangles[t], baseV + triRes.Triangles[t + 1], baseV + triRes.Triangles[t + 2]);
            }
        }

        private static void EmitWaterwayRibbon(
            CanonicalWaterBody self,
            Vector3[] line,
            float width,
            float y,
            MeshBlueprint waterBuf,
            MeshBlueprint shoreBuf,
            float bankTopY,
            WaterEmbankmentClipper clipper)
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
                    waterBuf.AddUpwardTriangle(prev, cur, prev + 1);
                    waterBuf.AddUpwardTriangle(prev + 1, cur, cur + 1);

                    Vector3 prevL = waterBuf.Vertices[prev];
                    Vector3 prevR = waterBuf.Vertices[prev + 1];
                    Vector3 bankOutL = (prevL - prevR).normalized;
                    EmitClippedEmbankmentSegment(self, prevL, l, bankOutL, y, shoreBuf, bankTopY, clipper);
                    EmitClippedEmbankmentSegment(self, r, prevR, -bankOutL, y, shoreBuf, bankTopY, clipper);
                }
            }
        }

        private static void EmitShoreEmbankment(
            CanonicalWaterBody self,
            Vector3[] ring,
            float waterY,
            bool outwardIsLeft,
            MeshBlueprint shoreBuf,
            float bankTopY,
            WaterEmbankmentClipper clipper)
        {
            if (ring == null || ring.Length < 3) return;

            float area = PolylineMath2D.SignedAreaXZ(ring);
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
                EmitClippedEmbankmentSegment(self, a, b, outward, waterY, shoreBuf, bankTopY, clipper);
            }
        }

        private static void EmitClippedEmbankmentSegment(
            CanonicalWaterBody self,
            Vector3 a,
            Vector3 b,
            Vector3 outward,
            float waterY,
            MeshBlueprint shoreBuf,
            float topY,
            WaterEmbankmentClipper clipper)
        {
            if (clipper == null)
            {
                EmitEmbankmentSegment(a, b, outward, waterY, shoreBuf, topY);
                return;
            }

            IReadOnlyList<WaterEmbankmentClipper.ParamInterval> surviving = clipper.ClipSegment(
                self,
                new Vector2(a.x, a.z),
                new Vector2(b.x, b.z),
                new Vector2(outward.x, outward.z),
                EmbankmentTotalWidth);

            for (int i = 0; i < surviving.Count; i++)
            {
                WaterEmbankmentClipper.ParamInterval interval = surviving[i];
                Vector3 subA = interval.T0 <= 1e-6f ? a : Vector3.Lerp(a, b, interval.T0);
                Vector3 subB = interval.T1 >= 1f - 1e-6f ? b : Vector3.Lerp(a, b, interval.T1);
                EmitEmbankmentSegment(subA, subB, outward, waterY, shoreBuf, topY);
            }
        }

        private static void EmitEmbankmentSegment(Vector3 a, Vector3 b, Vector3 outward, float waterY, MeshBlueprint shoreBuf, float topY)
        {
            float bottomY = waterY - 0.16f;
            const float slopeW = EmbankmentSlopeWidth;
            const float rimW = EmbankmentRimWidth;

            Vector3 aIn = new Vector3(a.x, bottomY, a.z);
            Vector3 bIn = new Vector3(b.x, bottomY, b.z);
            Vector3 aTop = new Vector3(a.x + outward.x * slopeW, topY, a.z + outward.z * slopeW);
            Vector3 bTop = new Vector3(b.x + outward.x * slopeW, topY, b.z + outward.z * slopeW);
            Vector3 aOut = new Vector3(a.x + outward.x * (slopeW + rimW), topY, a.z + outward.z * (slopeW + rimW));
            Vector3 bOut = new Vector3(b.x + outward.x * (slopeW + rimW), topY, b.z + outward.z * (slopeW + rimW));

            float len = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
            AddEmbankmentQuad(shoreBuf, aIn, bIn, aTop, bTop, len);
            AddEmbankmentQuad(shoreBuf, aTop, bTop, aOut, bOut, len);
        }

        private static void AddEmbankmentQuad(MeshBlueprint buf, Vector3 a0, Vector3 b0, Vector3 a1, Vector3 b1, float len)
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

            buf.AddUpwardTriangle(idx, idx + 2, idx + 1);
            buf.AddUpwardTriangle(idx + 1, idx + 2, idx + 3);
        }
    }
}
