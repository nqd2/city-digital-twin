using System;
using System.Collections.Generic;
using Project.Foundation.Spatial;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    public enum GroundImageryProvider
    {
        EsriWorldImagery = 0,
        EsriClarity = 1,
        OsmStandardRaster = 2,
        ProceduralOnly = 3
    }

    internal readonly struct TileChunkSpec
    {
        public readonly int Row;
        public readonly int Col;
        public readonly int MinTileX;
        public readonly int MaxTileX;
        public readonly int MinTileY;
        public readonly int MaxTileY;

        public int Cols => MaxTileX - MinTileX + 1;
        public int Rows => MaxTileY - MinTileY + 1;

        public TileChunkSpec(int row, int col, int minTileX, int maxTileX, int minTileY, int maxTileY)
        {
            Row = row;
            Col = col;
            MinTileX = minTileX;
            MaxTileX = maxTileX;
            MinTileY = minTileY;
            MaxTileY = maxTileY;
        }
    }

    /// <summary>
    /// Pure Web Mercator (EPSG:3857) slippy-map tile coordinate math matching CoordinateTransform.
    /// Zero UnityEditor dependencies — usable in Runtime builds and EditMode tests.
    /// </summary>
    internal static class SlippyTileMath
    {
        public static void LatLonToTile(double latDeg, double lonDeg, int zoom, out int tileX, out int tileY)
        {
            latDeg = Math.Max(-85.05112878, Math.Min(85.05112878, latDeg));
            double n = Math.Pow(2.0, zoom);
            tileX = (int)Math.Floor((lonDeg + 180.0) / 360.0 * n);
            double latRad = latDeg * Math.PI / 180.0;
            tileY = (int)Math.Floor((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) * 0.5 * n);

            int maxIdx = (int)n - 1;
            tileX = Math.Max(0, Math.Min(maxIdx, tileX));
            tileY = Math.Max(0, Math.Min(maxIdx, tileY));
        }

        public static double TileXToLon(int tileX, int zoom)
        {
            double n = Math.Pow(2.0, zoom);
            return tileX / n * 360.0 - 180.0;
        }

        public static double TileYToLat(int tileY, int zoom)
        {
            double n = Math.Pow(2.0, zoom);
            double rad = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * tileY / n)));
            return rad * 180.0 / Math.PI;
        }

        public static int ChooseZoomForExtent(
            double originLat,
            double originLon,
            float extentMeters,
            int maxZoom = 19,
            int minZoom = 14,
            int maxTilesPerAxis = 18,
            int maxTotalTiles = 324)
        {
            var ct = new CoordinateTransform(originLat, originLon);
            ct.Inverse(new Vector3(-extentMeters, 0f, -extentMeters), out double southLat, out double westLon);
            ct.Inverse(new Vector3(extentMeters, 0f, extentMeters), out double northLat, out double eastLon);

            for (int z = maxZoom; z >= minZoom; z--)
            {
                LatLonToTile(northLat, westLon, z, out int x0, out int y0);
                LatLonToTile(southLat, eastLon, z, out int x1, out int y1);
                int cols = Math.Abs(x1 - x0) + 1;
                int rows = Math.Abs(y1 - y0) + 1;
                if (cols <= maxTilesPerAxis && rows <= maxTilesPerAxis && cols * rows <= maxTotalTiles)
                {
                    return z;
                }
            }
            return minZoom;
        }

        public static List<TileChunkSpec> ComputeChunkGrid(
            int minTileX,
            int maxTileX,
            int minTileY,
            int maxTileY,
            int maxTilesPerChunk = 8)
        {
            var chunks = new List<TileChunkSpec>();
            if (maxTileX < minTileX || maxTileY < minTileY) return chunks;
            maxTilesPerChunk = Math.Max(1, maxTilesPerChunk);

            int totalCols = maxTileX - minTileX + 1;
            int totalRows = maxTileY - minTileY + 1;
            int chunkCols = (totalCols + maxTilesPerChunk - 1) / maxTilesPerChunk;
            int chunkRows = (totalRows + maxTilesPerChunk - 1) / maxTilesPerChunk;

            for (int cr = 0; cr < chunkRows; cr++)
            {
                int yStart = minTileY + (cr * totalRows) / chunkRows;
                int yEnd = minTileY + ((cr + 1) * totalRows) / chunkRows - 1;
                for (int cc = 0; cc < chunkCols; cc++)
                {
                    int xStart = minTileX + (cc * totalCols) / chunkCols;
                    int xEnd = minTileX + ((cc + 1) * totalCols) / chunkCols - 1;
                    chunks.Add(new TileChunkSpec(cr, cc, xStart, xEnd, yStart, yEnd));
                }
            }
            return chunks;
        }

        public static void ComputeTileGridLocalBounds(
            double originLat,
            double originLon,
            int zoom,
            int minTileX,
            int maxTileX,
            int minTileY,
            int maxTileY,
            out Vector3 southWestLocal,
            out Vector3 northEastLocal)
        {
            double westLon = TileXToLon(minTileX, zoom);
            double eastLon = TileXToLon(maxTileX + 1, zoom);
            double northLat = TileYToLat(minTileY, zoom);
            double southLat = TileYToLat(maxTileY + 1, zoom);

            var ct = new CoordinateTransform(originLat, originLon);
            southWestLocal = ct.Forward(southLat, westLon);
            northEastLocal = ct.Forward(northLat, eastLon);
        }

        public static bool IsLikelyEsriPlaceholderTile(byte[] rawBytes, Color32[] decodedPixels)
        {
            if (rawBytes == null || rawBytes.Length < 100) return true;
            if (rawBytes.Length >= 4200) return false;
            if (decodedPixels == null || decodedPixels.Length == 0) return rawBytes.Length < 3000;

            int step = Math.Max(1, decodedPixels.Length / 256);
            double sumR = 0, sumG = 0, sumB = 0;
            double sumR2 = 0, sumG2 = 0, sumB2 = 0;
            int count = 0;

            for (int i = 0; i < decodedPixels.Length; i += step)
            {
                var p = decodedPixels[i];
                sumR += p.r; sumG += p.g; sumB += p.b;
                sumR2 += p.r * p.r; sumG2 += p.g * p.g; sumB2 += p.b * p.b;
                count++;
            }

            if (count == 0) return true;
            double inv = 1.0 / count;
            double varR = sumR2 * inv - (sumR * inv) * (sumR * inv);
            double varG = sumG2 * inv - (sumG * inv) * (sumG * inv);
            double varB = sumB2 * inv - (sumB * inv) * (sumB * inv);
            double avgStd = Math.Sqrt(Math.Max(0.0, (varR + varG + varB) / 3.0));

            double meanR = sumR * inv;
            double meanG = sumG * inv;
            double meanB = sumB * inv;
            double maxChDiff = Math.Max(Math.Abs(meanR - meanG), Math.Max(Math.Abs(meanG - meanB), Math.Abs(meanR - meanB)));

            return avgStd < 22.0 && maxChDiff < 12.0;
        }
    }
}
