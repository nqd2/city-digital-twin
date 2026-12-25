using Project.Traffic.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Scene-view Gizmos & debug visualization helper for the traffic graph and live state:
    /// - Lane centerlines + direction arrows
    /// - TM:PE-style congestion heatmap (Green -> Yellow -> Red by RelativeMeanSpeed)
    /// - Junction Bezier turn curves
    /// - Sample active vehicle O-D routes
    /// </summary>
    public static class TrafficDebugOverlay
    {
        public static void DrawGizmos(
            TrafficSimulationEngine engine,
            bool showLaneCenterlines,
            bool showCongestionHeatmap,
            bool showJunctionCurves,
            bool showSampleRoutes,
            int maxSampleRoutes = 12)
        {
            if (engine == null || !engine.IsInitialized) return;

            TrafficGraphData graph = engine.Graph;
            TrafficSimulationState state = engine.State;
            Vector3 lift = new Vector3(0f, 0.25f, 0f);

            // 1. Lane centerlines / Congestion Heatmap
            if (showLaneCenterlines || showCongestionHeatmap)
            {
                int laneCount = graph.Lanes.Length;
                for (int l = 0; l < laneCount; l++)
                {
                    LaneData lane = graph.Lanes[l];
                    if (lane.CenterlineCount < 2) continue;

                    if (showCongestionHeatmap)
                    {
                        float rel = state.LaneStats[l].RelativeMeanSpeed;
                        Gizmos.color = EvaluateHeatmapColor(rel);
                    }
                    else
                    {
                        Gizmos.color = lane.TravelDirection > 0
                            ? new Color(0.2f, 0.85f, 1.0f, 0.8f)
                            : new Color(1.0f, 0.55f, 0.2f, 0.8f);
                    }

                    int start = lane.CenterlineStart;
                    for (int p = 0; p < lane.CenterlineCount - 1; p++)
                    {
                        Vector3 a = (Vector3)graph.LaneCenterlinePoints[start + p] + lift;
                        Vector3 b = (Vector3)graph.LaneCenterlinePoints[start + p + 1] + lift;
                        Gizmos.DrawLine(a, b);
                    }

                    // Direction arrow near midpoint
                    if (showLaneCenterlines && lane.Length > 4.0f)
                    {
                        TrafficGraphQueries.EvaluatePolyline(
                            graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                            lane.CenterlineStart, lane.CenterlineCount,
                            lane.Length * 0.5f, lane.EntryPosition, lane.EntryForward,
                            out float3 mid, out float3 fwd);

                        Vector3 m = (Vector3)mid + lift;
                        Vector3 f = (Vector3)fwd;
                        Vector3 r = new Vector3(f.z, 0f, -f.x);
                        Gizmos.DrawLine(m, m - f * 1.4f + r * 0.6f);
                        Gizmos.DrawLine(m, m - f * 1.4f - r * 0.6f);
                    }
                }
            }

            // 2. Junction Bezier turn curves
            if (showJunctionCurves)
            {
                Vector3 curveLift = new Vector3(0f, 0.35f, 0f);
                int trCount = graph.Transitions.Length;
                for (int t = 0; t < trCount; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    if (tr.CurvePointCount < 2) continue;

                    Gizmos.color = tr.TurnType == (byte)TurnKind.Straight
                        ? new Color(0.2f, 0.95f, 0.4f, 0.7f)
                        : tr.TurnType == (byte)TurnKind.Left
                            ? new Color(1.0f, 0.8f, 0.1f, 0.7f)
                            : new Color(0.75f, 0.4f, 1.0f, 0.7f);

                    int start = tr.CurvePointStart;
                    for (int p = 0; p < tr.CurvePointCount - 1; p++)
                    {
                        Vector3 a = (Vector3)graph.TransitionCurvePoints[start + p] + curveLift;
                        Vector3 b = (Vector3)graph.TransitionCurvePoints[start + p + 1] + curveLift;
                        Gizmos.DrawLine(a, b);
                    }
                }
            }

            // 3. Sample active vehicle O-D routes
            if (showSampleRoutes)
            {
                Vector3 routeLift = new Vector3(0f, 0.6f, 0f);
                int drawn = 0;
                for (int v = 0; v < state.Capacity && drawn < maxSampleRoutes; v++)
                {
                    if (state.Active[v] == 0) continue;

                    VehicleRouteHeader hdr = state.RouteHeaders[v];
                    if (hdr.RouteLength < 2) continue;

                    float hue = (v * 0.137f) % 1.0f;
                    Gizmos.color = Color.HSVToRGB(hue, 0.85f, 1.0f);

                    int routeBase = v * TrafficSimulationState.MaxRouteLength;
                    for (int s = hdr.CurrentStep; s < hdr.RouteLength; s++)
                    {
                        int lIdx = state.RouteLaneBuffer[routeBase + s];
                        if (lIdx < 0 || lIdx >= graph.Lanes.Length) break;

                        LaneData lane = graph.Lanes[lIdx];
                        int start = lane.CenterlineStart;
                        for (int p = 0; p < lane.CenterlineCount - 1; p++)
                        {
                            Vector3 a = (Vector3)graph.LaneCenterlinePoints[start + p] + routeLift;
                            Vector3 b = (Vector3)graph.LaneCenterlinePoints[start + p + 1] + routeLift;
                            Gizmos.DrawLine(a, b);
                        }
                    }

                    drawn++;
                }
            }
        }

        private static Color EvaluateHeatmapColor(float relativeSpeed)
        {
            float t = Mathf.Clamp01(relativeSpeed);
            if (t < 0.5f)
            {
                return Color.Lerp(new Color(0.95f, 0.15f, 0.15f, 0.9f), new Color(1.0f, 0.85f, 0.1f, 0.9f), t * 2f);
            }
            return Color.Lerp(new Color(1.0f, 0.85f, 0.1f, 0.9f), new Color(0.15f, 0.9f, 0.35f, 0.9f), (t - 0.5f) * 2f);
        }
    }
}
