using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using Project.RoadNetwork;

namespace Project.RoadNetwork.Unity
{
    /// <summary>
    /// Component attached to procedural road GameObjects to preserve canonical metadata in the scene.
    /// Provides Scene view Gizmos for inspecting lane centerlines, direction, and segment bounds.
    /// </summary>
    [MovedFrom(true, "Project.Runtime.MapData", "Project.Runtime.MapData", "RoadSegmentMetadata")]
    [ExecuteAlways]
    [SelectionBase]
    public class RoadSegmentMetadata : MonoBehaviour
    {
        [Header("Canonical Identity")]
        public long SegmentId;
        public ulong OsmWayId;
        public int SubSegmentIndex;
        public string RoadName = "";

        [Header("Road Characteristics")]
        public RoadClass RoadClass;
        public OnewayType Oneway;
        public float TotalWidth;
        public float ForwardWidth;
        public float BackwardWidth;
        public int ForwardLaneCount;
        public int BackwardLaneCount;
        public int TotalLaneCount;
        public float SpeedLimitMps;
        public sbyte Layer;
        public bool IsBridge;
        public bool IsTunnel;
        public bool IsRoundabout;

        [Header("Lane References")]
        public List<string> ForwardLaneIds = new List<string>();
        public List<string> BackwardLaneIds = new List<string>();

        [Header("Gizmo Settings")]
        public bool ShowCenterlines = true;
        public bool ShowLaneArrows = true;
        public Color ForwardColor = new Color(0.2f, 0.8f, 0.2f, 0.9f);
        public Color BackwardColor = new Color(0.9f, 0.5f, 0.1f, 0.9f);

        // Cached centerline points for gizmo drawing
        [HideInInspector] public List<Vector3[]> CachedForwardCenterlines = new List<Vector3[]>();
        [HideInInspector] public List<Vector3[]> CachedBackwardCenterlines = new List<Vector3[]>();

        private void OnDrawGizmosSelected()
        {
            if (!ShowCenterlines) return;

            // Draw Forward Lane centerlines
            Gizmos.color = ForwardColor;
            foreach (var line in CachedForwardCenterlines)
            {
                if (line == null || line.Length < 2) continue;
                for (int i = 1; i < line.Length; i++)
                {
                    Gizmos.DrawLine(line[i - 1], line[i]);
                    if (ShowLaneArrows && i == line.Length / 2)
                    {
                        DrawArrow(line[i - 1], line[i], ForwardColor);
                    }
                }
            }

            // Draw Backward Lane centerlines
            Gizmos.color = BackwardColor;
            foreach (var line in CachedBackwardCenterlines)
            {
                if (line == null || line.Length < 2) continue;
                for (int i = 1; i < line.Length; i++)
                {
                    Gizmos.DrawLine(line[i - 1], line[i]);
                    if (ShowLaneArrows && i == line.Length / 2)
                    {
                        DrawArrow(line[i - 1], line[i], BackwardColor);
                    }
                }
            }
        }

        private void DrawArrow(Vector3 from, Vector3 to, Color color)
        {
            Vector3 dir = (to - from).normalized;
            if (dir == Vector3.zero) return;

            Vector3 mid = (from + to) * 0.5f;
            Vector3 right = Vector3.Cross(dir, Vector3.up).normalized * 0.5f;

            Gizmos.color = color;
            Gizmos.DrawLine(mid, mid - dir * 1.0f + right);
            Gizmos.DrawLine(mid, mid - dir * 1.0f - right);
        }
    }
}
