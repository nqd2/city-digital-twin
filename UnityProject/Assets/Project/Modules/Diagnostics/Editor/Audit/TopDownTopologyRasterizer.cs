using System.IO;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    internal static class TopDownTopologyRasterizer
    {
        internal static void ExportImages(TrafficGraphData graph, LaneTopologyAnalyzer.Analysis analysis,
            string outputDir, int[] pinnedJunctions)
        {
            var focusJunctions = analysis.FocusJunctions;
            // Render crisp No-Texture Overview PNG (2048x2048)
            float2 minB = new float2(float.MaxValue, float.MaxValue);
            float2 maxB = new float2(float.MinValue, float.MinValue);
            for (int i = 0; i < graph.LaneCenterlinePoints.Length; i++)
            {
                float2 p = graph.LaneCenterlinePoints[i].xz;
                minB = math.min(minB, p);
                maxB = math.max(maxB, p);
            }
            float2 centerAll = (minB + maxB) * 0.5f;
            float spanAll = math.max(maxB.x - minB.x, maxB.y - minB.y) * 1.06f;
            RenderTopDownPng(
                graph, analysis,
                centerAll, spanAll, 2048,
                Path.Combine(outputDir, "overview_400m.png"),
                drawArrows: false, drawEndpoints: false, drawFocusCircles: true);

            // Render zoomed-in 52m x 52m close-ups of top 6 anomalous junctions
            for (int i = 0; i < focusJunctions.Count; i++)
            {
                var fj = focusJunctions[i];
                RenderTopDownPng(
                    graph, analysis,
                    fj.center, 52f, 1024,
                    Path.Combine(outputDir, $"zoom_{i + 1:D2}_j{fj.juncIdx}_{fj.tag}.png"),
                    drawArrows: true, drawEndpoints: true, drawFocusCircles: false);
            }

            if (pinnedJunctions != null)
            {
                for (int i = 0; i < pinnedJunctions.Length; i++)
                {
                    int jIdx = pinnedJunctions[i];
                    if (jIdx < 0 || jIdx >= graph.Junctions.Length) continue;
                    RenderTopDownPng(
                        graph, analysis,
                        graph.Junctions[jIdx].Position.xz, 52f, 1024,
                        Path.Combine(outputDir, $"pinned_j{jIdx}.png"),
                        drawArrows: true, drawEndpoints: true, drawFocusCircles: false);
                }
            }
        }

        private static void RenderTopDownPng(
            TrafficGraphData graph,
            LaneTopologyAnalyzer.Analysis analysis,
            float2 worldCenter,
            float worldSpan,
            int size,
            string path,
            bool drawArrows,
            bool drawEndpoints,
            bool drawFocusCircles)
        {
            var pixels = new Color32[size * size];
            Color32 bg = new Color32(13, 17, 23, 255);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = bg;

            float scale = size / math.max(1f, worldSpan);
            float half = size * 0.5f;

            Vector2Int ToPx(float2 w)
            {
                int px = Mathf.RoundToInt(half + (w.x - worldCenter.x) * scale);
                int py = Mathf.RoundToInt(half + (w.y - worldCenter.y) * scale);
                return new Vector2Int(px, py);
            }

            bool InView(float2 w) => math.abs(w.x - worldCenter.x) <= worldSpan * 0.65f &&
                                     math.abs(w.y - worldCenter.y) <= worldSpan * 0.65f;

            // Subtle 10m grid in zoomed views
            if (worldSpan <= 100f)
            {
                Color32 grid = new Color32(28, 36, 48, 255);
                int gx0 = Mathf.FloorToInt((worldCenter.x - worldSpan * 0.5f) / 10f) * 10;
                int gx1 = Mathf.CeilToInt((worldCenter.x + worldSpan * 0.5f) / 10f) * 10;
                int gz0 = Mathf.FloorToInt((worldCenter.y - worldSpan * 0.5f) / 10f) * 10;
                int gz1 = Mathf.CeilToInt((worldCenter.y + worldSpan * 0.5f) / 10f) * 10;
                for (int x = gx0; x <= gx1; x += 10)
                    DrawLine(pixels, size, ToPx(new float2(x, gz0)), ToPx(new float2(x, gz1)), grid, 1);
                for (int z = gz0; z <= gz1; z += 10)
                    DrawLine(pixels, size, ToPx(new float2(gx0, z)), ToPx(new float2(gx1, z)), grid, 1);
            }

            // 1. Draw lane centerlines
            Color32 fwdLane = new Color32(45, 200, 245, 255);
            Color32 bwdLane = new Color32(245, 145, 55, 255);
            int laneThick = worldSpan <= 80f ? 2 : 1;

            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                LaneData lane = graph.Lanes[l];
                if (lane.CenterlineCount < 2) continue;
                if (!InView(lane.EntryPosition.xz) && !InView(lane.ExitPosition.xz)) continue;

                Color32 c = lane.TravelDirection > 0 ? fwdLane : bwdLane;
                int start = lane.CenterlineStart;
                for (int p = 0; p < lane.CenterlineCount - 1; p++)
                {
                    DrawLine(pixels, size,
                        ToPx(graph.LaneCenterlinePoints[start + p].xz),
                        ToPx(graph.LaneCenterlinePoints[start + p + 1].xz),
                        c, laneThick);
                }

                if (drawArrows && lane.Length > 2.0f)
                {
                    float sampleD = math.max(0.5f, lane.Length - 2.5f);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                        lane.CenterlineStart, lane.CenterlineCount,
                        sampleD, lane.EntryPosition, lane.EntryForward,
                        out float3 tip3, out float3 fwd3);
                    float2 tip = tip3.xz;
                    float2 f = math.normalizesafe(fwd3.xz);
                    float2 r = new float2(f.y, -f.x);
                    DrawLine(pixels, size, ToPx(tip), ToPx(tip - f * 1.4f + r * 0.65f), c, 2);
                    DrawLine(pixels, size, ToPx(tip), ToPx(tip - f * 1.4f - r * 0.65f), c, 2);
                }

                if (drawEndpoints)
                {
                    DrawCircleFilled(pixels, size, ToPx(lane.EntryPosition.xz), 4, new Color32(80, 140, 255, 255)); // blue = entry
                    DrawCircleFilled(pixels, size, ToPx(lane.ExitPosition.xz), 4, new Color32(60, 235, 120, 255));  // green = exit
                }
            }

            // 2. Draw normal transitions first, then anomalous transitions on top in bright red
            Color32 straightCol = new Color32(55, 210, 105, 255);
            Color32 leftCol = new Color32(250, 215, 45, 255);
            Color32 rightCol = new Color32(190, 110, 255, 255);
            Color32 badCol = new Color32(255, 45, 55, 255);

            for (int pass = 0; pass < 2; pass++)
            {
                bool drawBad = pass == 1;
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    bool isBad = analysis.IsAnomalousTransition(t);
                    if (isBad != drawBad) continue;

                    LaneTransition tr = graph.Transitions[t];
                    if (tr.CurvePointCount < 2) continue;
                    float2 p0 = graph.TransitionCurvePoints[tr.CurvePointStart].xz;
                    float2 pEnd = graph.TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1].xz;
                    if (!InView(p0) && !InView(pEnd)) continue;

                    Color32 c = isBad
                        ? badCol
                        : (tr.TurnType == (byte)TurnKind.Straight
                            ? straightCol
                            : (tr.TurnType == (byte)TurnKind.Left ? leftCol : rightCol));
                    int thick = isBad ? (worldSpan <= 80f ? 4 : 2) : (worldSpan <= 80f ? 2 : 1);

                    for (int p = 0; p < tr.CurvePointCount - 1; p++)
                    {
                        DrawLine(pixels, size,
                            ToPx(graph.TransitionCurvePoints[tr.CurvePointStart + p].xz),
                            ToPx(graph.TransitionCurvePoints[tr.CurvePointStart + p + 1].xz),
                            c, thick);
                    }
                }
            }

            // 3. Draw dynamic vehicle spin trails in bright white/magenta on zoomed views
            if (worldSpan <= 80f)
            {
                var spinEvents = analysis.SpinEvents;
                Color32 trailCol = new Color32(255, 255, 255, 255);
                for (int i = 0; i < spinEvents.Count; i++)
                {
                    var ev = spinEvents[i];
                    if (!InView(ev.JunctionPos.xz) || ev.TrailXZ == null || ev.TrailXZ.Count < 2) continue;
                    for (int p = 0; p < ev.TrailXZ.Count - 1; p++)
                    {
                        DrawLine(pixels, size, ToPx(ev.TrailXZ[p]), ToPx(ev.TrailXZ[p + 1]), trailCol, 2);
                    }
                }
            }

            // 4. Draw junction markers & focus circles
            Color32 juncCol = new Color32(235, 240, 250, 255);
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                float2 jp = graph.Junctions[j].Position.xz;
                if (!InView(jp)) continue;
                var px = ToPx(jp);
                DrawLine(pixels, size, new Vector2Int(px.x - 4, px.y), new Vector2Int(px.x + 4, px.y), juncCol, 1);
                DrawLine(pixels, size, new Vector2Int(px.x, px.y - 4), new Vector2Int(px.x, px.y + 4), juncCol, 1);
            }

            if (drawFocusCircles)
            {
                var focusJunctions = analysis.FocusJunctions;
                Color32 ring = new Color32(255, 60, 80, 255);
                for (int i = 0; i < focusJunctions.Count; i++)
                {
                    DrawCircleOutline(pixels, size, ToPx(focusJunctions[i].center), 34, ring, 3);
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static void DrawLine(Color32[] pixels, int size, Vector2Int a, Vector2Int b, Color32 c, int thickness)
        {
            int dx = Mathf.Abs(b.x - a.x);
            int dy = Mathf.Abs(b.y - a.y);
            int steps = Mathf.Max(dx, dy);
            if (steps == 0)
            {
                PutDot(pixels, size, a.x, a.y, c, thickness);
                return;
            }
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(a.x, b.x, t));
                int y = Mathf.RoundToInt(Mathf.Lerp(a.y, b.y, t));
                PutDot(pixels, size, x, y, c, thickness);
            }
        }

        private static void PutDot(Color32[] pixels, int size, int cx, int cy, Color32 c, int thickness)
        {
            int r = thickness / 2;
            for (int dy = -r; dy <= r; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= size) continue;
                int row = y * size;
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = cx + dx;
                    if (x < 0 || x >= size) continue;
                    pixels[row + x] = c;
                }
            }
        }

        private static void DrawCircleFilled(Color32[] pixels, int size, Vector2Int center, int radius, Color32 c)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int y = center.y + dy;
                if (y < 0 || y >= size) continue;
                int row = y * size;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy > r2) continue;
                    int x = center.x + dx;
                    if (x < 0 || x >= size) continue;
                    pixels[row + x] = c;
                }
            }
        }

        private static void DrawCircleOutline(Color32[] pixels, int size, Vector2Int center, int radius, Color32 c, int thickness)
        {
            int steps = math.max(36, radius * 6);
            for (int i = 0; i < steps; i++)
            {
                float ang = (i / (float)steps) * math.PI * 2f;
                int x = center.x + Mathf.RoundToInt(math.cos(ang) * radius);
                int y = center.y + Mathf.RoundToInt(math.sin(ang) * radius);
                PutDot(pixels, size, x, y, c, thickness);
            }
        }
    }
}
