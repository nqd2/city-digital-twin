using System;
using System.Collections.Generic;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Runtime no-texture wireframe renderer for inspecting lane centerlines, travel directions,
    /// and junction transition curves directly in Game View (URP compatible via Graphics.DrawMesh).
    /// When enabled, temporarily hides scene MeshRenderers (buildings, roads, satellite ground, trees)
    /// and draws a dark solid backdrop so lane/path topology and anomalous turns stand out clearly.
    /// </summary>
    public sealed class TrafficLaneWireframeRenderer : IDisposable
    {
        private Mesh _lineMesh;
        private Material _lineMaterial;
        private bool _sceneHidden;
        private readonly List<MeshRenderer> _hiddenRenderers = new List<MeshRenderer>();
        private UnityEngine.Camera _styledCamera;
        private CameraClearFlags _savedClearFlags;
        private Color _savedBgColor;
        private int _builtLaneCount = -1;
        private int _builtTransitionCount = -1;

        public void Render(TrafficSimulationEngine engine, bool noTextureMode, UnityEngine.Camera targetCamera = null)
        {
            if (engine == null || !engine.IsInitialized)
            {
                RestoreSceneVisuals();
                return;
            }

            if (!noTextureMode)
            {
                RestoreSceneVisuals();
                return;
            }

            if (targetCamera == null)
            {
                HideSceneVisuals();
            }
            EnsureLineResources(engine.Graph);

            if (_lineMesh != null && _lineMaterial != null)
            {
                Graphics.DrawMesh(_lineMesh, Matrix4x4.identity, _lineMaterial, 0, targetCamera);
            }
        }

        public void RestoreSceneVisuals()
        {
            if (!_sceneHidden) return;
            _sceneHidden = false;

            for (int i = 0; i < _hiddenRenderers.Count; i++)
            {
                if (_hiddenRenderers[i] != null)
                {
                    _hiddenRenderers[i].enabled = true;
                }
            }
            _hiddenRenderers.Clear();

            if (_styledCamera != null)
            {
                _styledCamera.clearFlags = _savedClearFlags;
                _styledCamera.backgroundColor = _savedBgColor;
                _styledCamera = null;
            }
        }

        public void Dispose()
        {
            RestoreSceneVisuals();
            if (_lineMesh != null)
            {
                UnityEngine.Object.Destroy(_lineMesh);
                _lineMesh = null;
            }
            if (_lineMaterial != null)
            {
                UnityEngine.Object.Destroy(_lineMaterial);
                _lineMaterial = null;
            }
            _builtLaneCount = -1;
            _builtTransitionCount = -1;
        }

        private void HideSceneVisuals()
        {
            if (_sceneHidden) return;
            _sceneHidden = true;
            _hiddenRenderers.Clear();

            var renderers = UnityEngine.Object.FindObjectsOfType<MeshRenderer>();
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr != null && mr.enabled)
                {
                    mr.enabled = false;
                    _hiddenRenderers.Add(mr);
                }
            }

            UnityEngine.Camera cam = UnityEngine.Camera.main;
            if (cam == null) cam = UnityEngine.Object.FindObjectOfType<UnityEngine.Camera>();
            if (cam != null)
            {
                _styledCamera = cam;
                _savedClearFlags = cam.clearFlags;
                _savedBgColor = cam.backgroundColor;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.07f, 0.10f, 1f);
            }
        }

        private void EnsureLineResources(TrafficGraphData graph)
        {
            if (_lineMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) shader = Shader.Find("Unlit/Color");
                if (shader != null)
                {
                    _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
            }

            if (_lineMesh != null &&
                _builtLaneCount == graph.Lanes.Length &&
                _builtTransitionCount == graph.Transitions.Length)
            {
                return;
            }

            RebuildMesh(graph);
        }

        private void RebuildMesh(TrafficGraphData graph)
        {
            var verts = new List<Vector3>(graph.LaneCenterlinePoints.Length * 3 + graph.TransitionCurvePoints.Length * 2);
            var colors = new List<Color>(verts.Capacity);
            var indices = new List<int>(verts.Capacity);

            void AddLine(Vector3 a, Vector3 b, Color c)
            {
                int idx = verts.Count;
                verts.Add(a);
                verts.Add(b);
                colors.Add(c);
                colors.Add(c);
                indices.Add(idx);
                indices.Add(idx + 1);
            }

            Vector3 laneLift = new Vector3(0f, 0.25f, 0f);
            Vector3 curveLift = new Vector3(0f, 0.42f, 0f);
            Vector3 anomalyLift = new Vector3(0f, 0.65f, 0f);

            Color fwdColor = new Color(0.20f, 0.85f, 1.00f, 0.90f);
            Color bwdColor = new Color(1.00f, 0.58f, 0.22f, 0.90f);
            Color straightColor = new Color(0.20f, 0.95f, 0.45f, 0.85f);
            Color leftColor = new Color(1.00f, 0.85f, 0.15f, 0.90f);
            Color rightColor = new Color(0.75f, 0.42f, 1.00f, 0.90f);
            Color anomalyColor = new Color(1.00f, 0.15f, 0.18f, 1.00f);
            Color junctionColor = new Color(0.92f, 0.95f, 1.00f, 0.85f);

            // 1. Lane centerlines + arrowheads
            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                LaneData lane = graph.Lanes[l];
                if (lane.CenterlineCount < 2) continue;
                Color c = lane.TravelDirection > 0 ? fwdColor : bwdColor;

                int start = lane.CenterlineStart;
                for (int p = 0; p < lane.CenterlineCount - 1; p++)
                {
                    AddLine((Vector3)graph.LaneCenterlinePoints[start + p] + laneLift,
                            (Vector3)graph.LaneCenterlinePoints[start + p + 1] + laneLift, c);
                }

                if (lane.Length > 3.0f)
                {
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                        lane.CenterlineStart, lane.CenterlineCount,
                        lane.Length * 0.5f, lane.EntryPosition, lane.EntryForward,
                        out float3 mid, out float3 fwd);
                    Vector3 m = (Vector3)mid + laneLift;
                    Vector3 f = (Vector3)fwd;
                    Vector3 r = new Vector3(f.z, 0f, -f.x);
                    AddLine(m, m - f * 1.4f + r * 0.6f, c);
                    AddLine(m, m - f * 1.4f - r * 0.6f, c);
                }
            }

            // 2. Junction transition curves (highlighting suspect/anomalous curves in bright red)
            for (int t = 0; t < graph.Transitions.Length; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.CurvePointCount < 2) continue;

                bool anomalous = IsTransitionAnomalous(graph, tr);
                Color c = anomalous
                    ? anomalyColor
                    : (tr.TurnType == (byte)TurnKind.Straight
                        ? straightColor
                        : (tr.TurnType == (byte)TurnKind.Left ? leftColor : rightColor));
                Vector3 lift = anomalous ? anomalyLift : curveLift;

                int start = tr.CurvePointStart;
                for (int p = 0; p < tr.CurvePointCount - 1; p++)
                {
                    AddLine((Vector3)graph.TransitionCurvePoints[start + p] + lift,
                            (Vector3)graph.TransitionCurvePoints[start + p + 1] + lift, c);
                }
            }

            // 3. Junction markers
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                Vector3 jp = (Vector3)graph.Junctions[j].Position + curveLift;
                AddLine(jp + new Vector3(-0.9f, 0f, 0f), jp + new Vector3(0.9f, 0f, 0f), junctionColor);
                AddLine(jp + new Vector3(0f, 0f, -0.9f), jp + new Vector3(0f, 0f, 0.9f), junctionColor);
            }

            if (_lineMesh == null)
            {
                _lineMesh = new Mesh { name = "TrafficLaneWireframeMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            }
            else
            {
                _lineMesh.Clear();
            }

            _lineMesh.SetVertices(verts);
            _lineMesh.SetColors(colors);
            _lineMesh.SetIndices(indices, MeshTopology.Lines, 0);
            _lineMesh.RecalculateBounds();

            _builtLaneCount = graph.Lanes.Length;
            _builtTransitionCount = graph.Transitions.Length;
        }

        private static bool IsTransitionAnomalous(TrafficGraphData graph, in LaneTransition tr)
        {
            if (tr.TurnType == (byte)TurnKind.UTurn) return true;
            if (tr.FromLaneIndex < 0 || tr.FromLaneIndex >= graph.Lanes.Length ||
                tr.ToLaneIndex < 0 || tr.ToLaneIndex >= graph.Lanes.Length)
                return false;

            LaneData src = graph.Lanes[tr.FromLaneIndex];
            LaneData dst = graph.Lanes[tr.ToLaneIndex];
            float3 f0 = math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z), new float3(0f, 0f, 1f));
            float3 f1 = math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z), new float3(0f, 0f, 1f));

            float cumAbsYawDeg = 0f;
            float3 prevDir = f0;
            for (int p = 0; p < tr.CurvePointCount - 1; p++)
            {
                float3 seg = graph.TransitionCurvePoints[tr.CurvePointStart + p + 1] - graph.TransitionCurvePoints[tr.CurvePointStart + p];
                seg.y = 0f;
                if (math.lengthsq(seg) < 1e-4f) continue;
                float3 dir = math.normalize(seg);
                float deg = math.degrees(math.acos(math.clamp(math.dot(prevDir, dir), -1f, 1f)));
                cumAbsYawDeg += deg;
                prevDir = dir;
            }
            cumAbsYawDeg += math.degrees(math.acos(math.clamp(math.dot(prevDir, f1), -1f, 1f)));

            return cumAbsYawDeg > 135f;
        }
    }
}
