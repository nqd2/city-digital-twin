using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# RGBA ground mask rasterizer (zero UnityEditor / AssetDatabase dependencies):
    ///   R = Road &amp; Sidewalk corridor mask
    ///   G = Park / Grass / Garden / Forest / Playground vegetation mask (with holes)
    ///   B = Building footprint contact AO halo
    ///   A = Water body suppression mask
    /// </summary>
    internal static class OsmGroundMaskRasterizer
    {
        public const int DefaultResolution = 1024;

        public static Vector2 WorldToMaskUV(Vector3 worldPos, Vector3 southWestLocal, Vector3 northEastLocal)
        {
            float spanX = Mathf.Max(0.001f, northEastLocal.x - southWestLocal.x);
            float spanZ = Mathf.Max(0.001f, northEastLocal.z - southWestLocal.z);
            return new Vector2(
                (worldPos.x - southWestLocal.x) / spanX,
                (worldPos.z - southWestLocal.z) / spanZ);
        }

        public static Vector4 ComputeMaskBoundsVector(Vector3 southWestLocal, Vector3 northEastLocal)
        {
            float invW = 1f / Mathf.Max(0.001f, northEastLocal.x - southWestLocal.x);
            float invH = 1f / Mathf.Max(0.001f, northEastLocal.z - southWestLocal.z);
            return new Vector4(southWestLocal.x, southWestLocal.z, invW, invH);
        }

        public static Color32[] Rasterize(
            RoadNetworkData data,
            Vector3 southWestLocal,
            Vector3 northEastLocal,
            int resolution,
            out int clampedRes)
        {
            clampedRes = Mathf.Clamp(resolution, 128, 2048);
            int res = clampedRes;
            float minX = southWestLocal.x;
            float minZ = southWestLocal.z;
            float spanX = Mathf.Max(1f, northEastLocal.x - southWestLocal.x);
            float spanZ = Mathf.Max(1f, northEastLocal.z - southWestLocal.z);
            float metersPerPx = (spanX + spanZ) * 0.5f / res;

            float[] roadBuf = new float[res * res];
            float[] parkBuf = new float[res * res];
            float[] bldgBuf = new float[res * res];
            float[] waterBuf = new float[res * res];

            if (data != null)
            {
                if (data.Segments != null)
                {
                    foreach (var seg in data.Segments)
                    {
                        if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                            continue;
                        float sidewalkExtra = GetSidewalkAllowance(seg.RoadClass);
                        float coreHalfW = Mathf.Max(1.2f, seg.TotalWidth * 0.5f + sidewalkExtra);
                        RasterizePolylineCapsule(roadBuf, res, minX, minZ, spanX, spanZ, seg.Polyline, coreHalfW, 2.4f);
                    }
                }

                if (data.Junctions != null && data.Segments != null)
                {
                    var segHalfW = new Dictionary<long, float>(data.Segments.Count);
                    foreach (var seg in data.Segments)
                    {
                        if (seg != null) segHalfW[seg.SegmentId] = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                    }
                    foreach (var junc in data.Junctions)
                    {
                        if (junc == null || junc.Layer != 0 || junc.ConnectedSegmentIds == null || junc.ConnectedSegmentIds.Count < 3)
                            continue;
                        float maxHw = 3.5f;
                        foreach (long sid in junc.ConnectedSegmentIds)
                        {
                            if (segHalfW.TryGetValue(sid, out float hw) && hw > maxHw) maxHw = hw;
                        }
                        var dot = new[] { junc.Position, junc.Position + new Vector3(0.05f, 0f, 0f) };
                        RasterizePolylineCapsule(roadBuf, res, minX, minZ, spanX, spanZ, dot, maxHw + 3.2f, 2.0f);
                    }
                }

                if (data.LandAreas != null)
                {
                    foreach (var area in data.LandAreas)
                    {
                        if (area == null || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                            continue;
                        if (!IsGreenLandArea(area.Kind))
                            continue;

                        RasterizePolygon(parkBuf, res, minX, minZ, spanX, spanZ, area.OuterPolygonLocal, 1f);
                        if (area.InnerHoles != null)
                        {
                            foreach (var hole in area.InnerHoles)
                            {
                                if (hole?.Points != null && hole.Points.Length >= 3)
                                    RasterizePolygon(parkBuf, res, minX, minZ, spanX, spanZ, hole.Points, 0f);
                            }
                        }
                    }
                    BoxBlurInPlace(parkBuf, res, radius: Mathf.Clamp(Mathf.RoundToInt(1.8f / metersPerPx), 1, 4));
                }

                if (data.Buildings != null)
                {
                    foreach (var bldg in data.Buildings)
                    {
                        if (bldg == null || bldg.FootprintLocal == null || bldg.FootprintLocal.Length < 3)
                            continue;
                        RasterizePolygon(bldgBuf, res, minX, minZ, spanX, spanZ, bldg.FootprintLocal, 1f);
                    }
                    int aoRadiusPx = Mathf.Clamp(Mathf.RoundToInt(2.6f / metersPerPx), 1, 5);
                    BoxBlurInPlace(bldgBuf, res, radius: aoRadiusPx);
                    BoxBlurInPlace(bldgBuf, res, radius: Mathf.Max(1, aoRadiusPx / 2));
                }

                if (data.WaterBodies != null)
                {
                    foreach (var wb in data.WaterBodies)
                    {
                        if (wb == null) continue;
                        if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                        {
                            RasterizePolygon(waterBuf, res, minX, minZ, spanX, spanZ, wb.OuterPolygonLocal, 1f);
                            if (wb.InnerHoles != null)
                            {
                                foreach (var hole in wb.InnerHoles)
                                {
                                    if (hole?.Points != null && hole.Points.Length >= 3)
                                        RasterizePolygon(waterBuf, res, minX, minZ, spanX, spanZ, hole.Points, 0f);
                                }
                            }
                        }
                        else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                        {
                            float halfW = Mathf.Max(1.0f, wb.Width * 0.5f);
                            RasterizePolylineCapsule(waterBuf, res, minX, minZ, spanX, spanZ, wb.CenterlineLocal, halfW, 1.5f);
                        }
                    }
                    BoxBlurInPlace(waterBuf, res, radius: 1);
                }
            }

            var pixels = new Color32[res * res];
            for (int i = 0; i < pixels.Length; i++)
            {
                byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(roadBuf[i] * 255f), 0, 255);
                byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(parkBuf[i] * 255f), 0, 255);
                byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(bldgBuf[i] * 255f), 0, 255);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(waterBuf[i] * 255f), 0, 255);
                pixels[i] = new Color32(r, g, b, a);
            }
            return pixels;
        }

        private static bool IsGreenLandArea(LandAreaKind kind)
        {
            return kind == LandAreaKind.Park
                || kind == LandAreaKind.Garden
                || kind == LandAreaKind.Grass
                || kind == LandAreaKind.Forest
                || kind == LandAreaKind.Playground
                || kind == LandAreaKind.Flowerbed;
        }

        public static float GetSidewalkAllowance(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Motorway:
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return SidewalkMetrics.KerbWidth + 2.5f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Residential:
                case RoadClass.Unclassified:
                    return SidewalkMetrics.KerbWidth + 1.8f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return SidewalkMetrics.KerbWidth + 1.5f;
                default:
                    return 0.4f;
            }
        }

        private static void RasterizePolylineCapsule(
            float[] buf, int res, float minX, float minZ, float spanX, float spanZ,
            Vector3[] poly, float coreHalfW, float featherM)
        {
            float outerHalfW = coreHalfW + featherM;
            float outerSq = outerHalfW * outerHalfW;
            float invFeather = 1f / Mathf.Max(0.01f, featherM);
            float scaleX = res / spanX;
            float scaleZ = res / spanZ;
            float invRes = 1f / res;

            for (int s = 0; s < poly.Length - 1; s++)
            {
                float ax = poly[s].x, az = poly[s].z;
                float bx = poly[s + 1].x, bz = poly[s + 1].z;

                float segMinX = Mathf.Min(ax, bx) - outerHalfW;
                float segMaxX = Mathf.Max(ax, bx) + outerHalfW;
                float segMinZ = Mathf.Min(az, bz) - outerHalfW;
                float segMaxZ = Mathf.Max(az, bz) + outerHalfW;

                int px0 = Mathf.Clamp(Mathf.FloorToInt((segMinX - minX) * scaleX), 0, res - 1);
                int px1 = Mathf.Clamp(Mathf.CeilToInt((segMaxX - minX) * scaleX), 0, res - 1);
                int py0 = Mathf.Clamp(Mathf.FloorToInt((segMinZ - minZ) * scaleZ), 0, res - 1);
                int py1 = Mathf.Clamp(Mathf.CeilToInt((segMaxZ - minZ) * scaleZ), 0, res - 1);

                float abx = bx - ax, abz = bz - az;
                float abLenSq = abx * abx + abz * abz;

                for (int py = py0; py <= py1; py++)
                {
                    float wz = minZ + (py + 0.5f) * invRes * spanZ;
                    int rowOffset = py * res;
                    for (int px = px0; px <= px1; px++)
                    {
                        float wx = minX + (px + 0.5f) * invRes * spanX;
                        float dx, dz;
                        if (abLenSq < 1e-6f)
                        {
                            dx = wx - ax;
                            dz = wz - az;
                        }
                        else
                        {
                            float t = Mathf.Clamp01(((wx - ax) * abx + (wz - az) * abz) / abLenSq);
                            dx = wx - (ax + t * abx);
                            dz = wz - (az + t * abz);
                        }

                        float dSq = dx * dx + dz * dz;
                        if (dSq >= outerSq) continue;

                        float d = Mathf.Sqrt(dSq);
                        float v = d <= coreHalfW ? 1f : Mathf.Clamp01(1f - (d - coreHalfW) * invFeather);
                        int idx = rowOffset + px;
                        if (v > buf[idx]) buf[idx] = v;
                    }
                }
            }
        }

        private static void RasterizePolygon(
            float[] buf, int res, float minX, float minZ, float spanX, float spanZ,
            Vector3[] ring, float fillValue)
        {
            int n = ring.Length;
            if (n < 3) return;

            float polyMinZ = float.MaxValue, polyMaxZ = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                if (ring[i].z < polyMinZ) polyMinZ = ring[i].z;
                if (ring[i].z > polyMaxZ) polyMaxZ = ring[i].z;
            }

            float scaleX = res / spanX;
            float scaleZ = res / spanZ;
            float invRes = 1f / res;

            int py0 = Mathf.Clamp(Mathf.FloorToInt((polyMinZ - minZ) * scaleZ), 0, res - 1);
            int py1 = Mathf.Clamp(Mathf.CeilToInt((polyMaxZ - minZ) * scaleZ), 0, res - 1);
            var nodesX = new List<float>(16);

            for (int py = py0; py <= py1; py++)
            {
                float wz = minZ + (py + 0.5f) * invRes * spanZ;
                nodesX.Clear();

                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float zi = ring[i].z, zj = ring[j].z;
                    if ((zi <= wz && zj > wz) || (zj <= wz && zi > wz))
                    {
                        float xi = ring[i].x, xj = ring[j].x;
                        float ix = xi + (wz - zi) / (zj - zi) * (xj - xi);
                        nodesX.Add(ix);
                    }
                }

                if (nodesX.Count < 2) continue;
                nodesX.Sort();

                int rowOffset = py * res;
                for (int k = 0; k + 1 < nodesX.Count; k += 2)
                {
                    int px0 = Mathf.Clamp(Mathf.FloorToInt((nodesX[k] - minX) * scaleX), 0, res - 1);
                    int px1 = Mathf.Clamp(Mathf.CeilToInt((nodesX[k + 1] - minX) * scaleX), 0, res - 1);
                    for (int px = px0; px <= px1; px++)
                    {
                        buf[rowOffset + px] = fillValue;
                    }
                }
            }
        }

        private static void BoxBlurInPlace(float[] buf, int res, int radius)
        {
            if (radius <= 0) return;
            float[] temp = new float[res * res];
            float invDiam = 1f / (2 * radius + 1);

            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                    sum += buf[row + Mathf.Clamp(k, 0, res - 1)];
                for (int x = 0; x < res; x++)
                {
                    temp[row + x] = sum * invDiam;
                    int xOut = Mathf.Clamp(x - radius, 0, res - 1);
                    int xIn = Mathf.Clamp(x + radius + 1, 0, res - 1);
                    sum += buf[row + xIn] - buf[row + xOut];
                }
            }

            for (int x = 0; x < res; x++)
            {
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                    sum += temp[Mathf.Clamp(k, 0, res - 1) * res + x];
                for (int y = 0; y < res; y++)
                {
                    buf[y * res + x] = sum * invDiam;
                    int yOut = Mathf.Clamp(y - radius, 0, res - 1);
                    int yIn = Mathf.Clamp(y + radius + 1, 0, res - 1);
                    sum += temp[yIn * res + x] - temp[yOut * res + x];
                }
            }
        }
    }
}
