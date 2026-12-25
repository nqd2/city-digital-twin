using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Project.RoadNetwork;

namespace Project.RoadNetwork.Validation
{
    [Serializable]
    public class ValidationIssue
    {
        public enum SeverityLevel : byte { Info, Warning, Error }

        public SeverityLevel Severity;
        public string ElementType; // "Segment", "Lane", "Junction", "Restriction"
        public string ElementId;
        public string Message;

        public ValidationIssue(SeverityLevel severity, string elementType, string elementId, string message)
        {
            Severity = severity;
            ElementType = elementType;
            ElementId = elementId;
            Message = message;
        }

        public override string ToString()
        {
            return $"[{Severity}] {ElementType} ({ElementId}): {Message}";
        }
    }

    [Serializable]
    public class QualityDiagnosticsReport
    {
        public bool IsValid => ErrorCount == 0;
        public int ErrorCount;
        public int WarningCount;
        public int InfoCount;

        // Inventory counts
        public int TotalSegments;
        public int TotalLanes;
        public int TotalJunctions;
        public int TotalRestrictions;

        // Provenance counts
        public int ExplicitLanesCount;
        public int InferredLanesCount;
        public int ExplicitWidthCount;
        public int InferredWidthCount;
        public int ExplicitSpeedCount;
        public int InferredSpeedCount;

        public List<ValidationIssue> Issues = new List<ValidationIssue>();

        public string GenerateSummaryText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== RoadNetworkData Quality Diagnostics Report ===");
            sb.AppendLine($"Status: {(IsValid ? "VALID (PASSED)" : "INVALID (ERRORS DETECTED)")}");
            sb.AppendLine($"Elements: {TotalSegments} segments, {TotalLanes} lanes, {TotalJunctions} junctions, {TotalRestrictions} restrictions");
            sb.AppendLine($"Issues: {ErrorCount} errors, {WarningCount} warnings, {InfoCount} infos");
            sb.AppendLine("Provenance Summary:");
            sb.AppendLine($"  Lanes: {ExplicitLanesCount} explicit, {InferredLanesCount} inferred");
            sb.AppendLine($"  Widths: {ExplicitWidthCount} explicit, {InferredWidthCount} inferred");
            sb.AppendLine($"  Speeds: {ExplicitSpeedCount} explicit, {InferredSpeedCount} inferred");

            if (Issues.Count > 0)
            {
                sb.AppendLine("Details:");
                foreach (var issue in Issues)
                {
                    sb.AppendLine($"  - {issue}");
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// Validates canonical RoadNetworkData instances against structural, topological,
    /// and geometric integrity constraints (Goal.md M2-05).
    /// </summary>
    public static class RoadNetworkValidator
    {
        public static QualityDiagnosticsReport Validate(RoadNetworkData network)
        {
            var report = new QualityDiagnosticsReport();

            if (network == null)
            {
                report.Issues.Add(new ValidationIssue(ValidationIssue.SeverityLevel.Error, "Network", "null", "RoadNetworkData instance is null."));
                report.ErrorCount++;
                return report;
            }

            network.BuildIndexes();

            report.TotalSegments = network.Segments.Count;
            report.TotalLanes = network.Lanes.Count;
            report.TotalJunctions = network.Junctions.Count;
            report.TotalRestrictions = network.Restrictions.Count;

            HashSet<long> seenSegmentIds = new HashSet<long>();
            HashSet<string> seenLaneIds = new HashSet<string>();
            HashSet<ulong> seenJunctionIds = new HashSet<ulong>();

            // 1. Validate Road Segments
            foreach (var seg in network.Segments)
            {
                if (seg == null)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", "null", "Null segment reference in Segments list.");
                    continue;
                }

                string idStr = seg.SegmentId.ToString();

                // Duplicate ID check
                if (!seenSegmentIds.Add(seg.SegmentId))
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", idStr, $"Duplicate segment ID: {seg.SegmentId}.");
                }

                // Polyline geometry checks
                if (seg.Polyline == null || seg.Polyline.Length < 2)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", idStr, "Segment has null or fewer than 2 polyline vertices.");
                }
                else
                {
                    for (int i = 0; i < seg.Polyline.Length; i++)
                    {
                        var pt = seg.Polyline[i];
                        if (float.IsNaN(pt.x) || float.IsNaN(pt.y) || float.IsNaN(pt.z) ||
                            float.IsInfinity(pt.x) || float.IsInfinity(pt.y) || float.IsInfinity(pt.z))
                        {
                            AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", idStr, $"Vertex {i} contains NaN or Infinity coordinates.");
                        }
                    }
                }

                // Length and width checks
                if (seg.Length <= 0.001f)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Warning, "Segment", idStr, $"Segment length is near zero ({seg.Length:F3}m).");
                }

                if (seg.TotalWidth <= 0.0f)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", idStr, $"Total width is non-positive ({seg.TotalWidth}m).");
                }

                // Lane count consistency
                if (seg.TotalLaneCount != (seg.ForwardLaneCount + seg.BackwardLaneCount))
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Segment", idStr,
                        $"TotalLaneCount ({seg.TotalLaneCount}) does not equal ForwardLaneCount ({seg.ForwardLaneCount}) + BackwardLaneCount ({seg.BackwardLaneCount}).");
                }

                // Provenance counts
                if (seg.LaneConfidence == SourceConfidence.Explicit) report.ExplicitLanesCount++;
                else report.InferredLanesCount++;

                if (seg.WidthConfidence == SourceConfidence.Explicit) report.ExplicitWidthCount++;
                else report.InferredWidthCount++;

                if (seg.SpeedConfidence == SourceConfidence.Explicit) report.ExplicitSpeedCount++;
                else report.InferredSpeedCount++;
            }

            // 2. Validate Lanes
            foreach (var lane in network.Lanes)
            {
                if (lane == null)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", "null", "Null lane reference in Lanes list.");
                    continue;
                }

                string id = lane.LaneId;

                // Duplicate ID check
                if (!seenLaneIds.Add(id))
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", id, $"Duplicate lane ID: {id}.");
                }

                // Parent reference check
                if (!network.TryGetSegment(lane.ParentSegmentId, out var parentSeg))
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", id, $"Parent segment ID {lane.ParentSegmentId} does not exist in network.");
                }

                // Centerline checks
                if (lane.Centerline == null || lane.Centerline.Length < 2)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", id, "Lane has null or fewer than 2 centerline points.");
                }
                else
                {
                    for (int i = 0; i < lane.Centerline.Length; i++)
                    {
                        var pt = lane.Centerline[i];
                        if (float.IsNaN(pt.x) || float.IsNaN(pt.y) || float.IsNaN(pt.z))
                        {
                            AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", id, $"Centerline point {i} contains NaN.");
                        }
                    }
                }

                if (lane.Length <= 0.001f)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Warning, "Lane", id, $"Lane length is near zero ({lane.Length:F3}m).");
                }

                // Successor integrity check
                foreach (var succId in lane.SuccessorLaneIds)
                {
                    if (!network.TryGetLane(succId, out _))
                    {
                        AddIssue(report, ValidationIssue.SeverityLevel.Error, "Lane", id, $"Successor lane ID '{succId}' does not exist in network.");
                    }
                }
            }

            // 3. Validate Junctions
            foreach (var junc in network.Junctions)
            {
                if (junc == null)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Junction", "null", "Null junction reference in Junctions list.");
                    continue;
                }

                string idStr = junc.JunctionId.ToString();

                if (!seenJunctionIds.Add(junc.JunctionId))
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Error, "Junction", idStr, $"Duplicate junction ID: {junc.JunctionId}.");
                }

                if (junc.ConnectedSegmentIds.Count < 2)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Warning, "Junction", idStr,
                        $"Junction only connects {junc.ConnectedSegmentIds.Count} segment(s).");
                }

                // Verify layer consistency across all connected segments
                foreach (var segId in junc.ConnectedSegmentIds)
                {
                    if (network.TryGetSegment(segId, out var seg))
                    {
                        if (seg.Layer != junc.Layer)
                        {
                            AddIssue(report, ValidationIssue.SeverityLevel.Error, "Junction", idStr,
                                $"Grade separation violation: Segment {seg.SegmentId} layer ({seg.Layer}) does not match Junction layer ({junc.Layer}).");
                        }
                    }
                }

                // Verify turn connections
                foreach (var conn in junc.TurnConnections)
                {
                    if (!network.TryGetLane(conn.FromLaneId, out _))
                    {
                        AddIssue(report, ValidationIssue.SeverityLevel.Error, "TurnConnection", conn.ConnectionId,
                            $"FromLaneId '{conn.FromLaneId}' does not exist.");
                    }
                    if (!network.TryGetLane(conn.ToLaneId, out _))
                    {
                        AddIssue(report, ValidationIssue.SeverityLevel.Error, "TurnConnection", conn.ConnectionId,
                            $"ToLaneId '{conn.ToLaneId}' does not exist.");
                    }
                }
            }

            // 4. Validate Turn Restrictions
            foreach (var restr in network.Restrictions)
            {
                if (restr == null) continue;
                string idStr = restr.RelationId.ToString();

                bool fromFound = false;
                bool toFound = false;
                foreach (var seg in network.Segments)
                {
                    if (seg.OsmWayId == restr.FromWayId) fromFound = true;
                    if (seg.OsmWayId == restr.ToWayId) toFound = true;
                }

                if (!fromFound)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Warning, "Restriction", idStr,
                        $"FromWayId {restr.FromWayId} not found in parsed road segments.");
                }
                if (!toFound)
                {
                    AddIssue(report, ValidationIssue.SeverityLevel.Warning, "Restriction", idStr,
                        $"ToWayId {restr.ToWayId} not found in parsed road segments.");
                }
            }

            return report;
        }

        private static void AddIssue(QualityDiagnosticsReport report, ValidationIssue.SeverityLevel level, string elementType, string id, string message)
        {
            report.Issues.Add(new ValidationIssue(level, elementType, id, message));
            if (level == ValidationIssue.SeverityLevel.Error) report.ErrorCount++;
            else if (level == ValidationIssue.SeverityLevel.Warning) report.WarningCount++;
            else report.InfoCount++;
        }
    }
}
