using System;
using System.Collections.Generic;
using Project.Map.Extraction;
using Project.Map.Osm;
using UnityEngine;

namespace Project.Import.Osm
{
    /// <summary>
    /// Emits lossless case-sensitive <see cref="LosslessOsmFeatureRecord"/> entries for all
    /// in-scope nodes, ways, and relations in deterministic order.
    /// </summary>
    internal static class OsmLosslessFeatureEmitter
    {
        internal static List<LosslessOsmFeatureRecord> Emit(
            ProjectedOsmDocument projDoc,
            ProjectedOsmAssembly assembly,
            OsmBuildingSpatialIndex buildingIndex)
        {
            var losslessFeatures = new List<LosslessOsmFeatureRecord>(
                Math.Max(64, projDoc.Ways.Length + projDoc.Relations.Length + 4096));

            EmitInScopeNodes(projDoc.Nodes, assembly.WayReferencedNodes, buildingIndex, losslessFeatures);
            EmitInScopeWays(projDoc.Ways, assembly.RawDocument.Nodes, assembly.WayToMultipolygonParent, losslessFeatures);
            EmitInScopeRelations(projDoc.Relations, assembly.RawRelationsById, assembly.RawDocument, losslessFeatures);

            return losslessFeatures;
        }

        private static void EmitInScopeNodes(
            ProjectedOsmNode[] nodes,
            HashSet<ulong> wayReferencedNodes,
            OsmBuildingSpatialIndex buildingIndex,
            List<LosslessOsmFeatureRecord> output)
        {
            // Tagged in-scope nodes (both standalone POIs and tagged vertex nodes; never untagged way vertices).
            for (int i = 0; i < nodes.Length; i++)
            {
                ProjectedOsmNode n = nodes[i];
                if (!n.InScope || n.Tags == null || n.Tags.Length == 0) continue;

                Vector3 pos = new Vector3(n.LocalX, 0f, n.LocalZ);
                OsmElementKind parentKind = OsmElementKind.None;
                ulong parentOsmId = 0UL;

                if (!wayReferencedNodes.Contains(n.Id))
                {
                    buildingIndex.TryFindContainingBuilding(pos, out parentKind, out parentOsmId);
                }

                output.Add(new LosslessOsmFeatureRecord
                {
                    Kind = OsmElementKind.Node,
                    OsmId = n.Id,
                    Version = n.Version,
                    IsInScope = true,
                    GeometryKind = LosslessGeometryKind.Point,
                    Layer = ParseLayerCaseInsensitive(n.Tags),
                    PartIndex = 0,
                    ParentKind = parentKind,
                    ParentOsmId = parentOsmId,
                    Tags = n.Tags,
                    Rings = new[] { new[] { pos } },
                    RingRoles = new byte[] { 0 }
                });
            }
        }

        private static void EmitInScopeWays(
            ProjectedOsmWay[] ways,
            Dictionary<ulong, RawOsmNode> rawNodes,
            Dictionary<ulong, ulong> wayToMultipolygonParent,
            List<LosslessOsmFeatureRecord> output)
        {
            // In-scope ways (tagged open/closed ways, plus multipolygon member ways linked to their parent relation).
            for (int i = 0; i < ways.Length; i++)
            {
                ProjectedOsmWay w = ways[i];
                if (!w.InScope) continue;

                bool hasTags = w.Tags != null && w.Tags.Length > 0;
                bool hasMpParent = wayToMultipolygonParent.TryGetValue(w.Id, out ulong parentRelId);
                if (!hasTags && !hasMpParent) continue;

                Vector3[] pts = BuildWayCoordinatesExact(w.NodeRefs, rawNodes);
                if (pts == null || pts.Length < 2) continue;

                bool isClosed = w.NodeRefs != null && w.NodeRefs.Length >= 4 &&
                                w.NodeRefs[0] == w.NodeRefs[w.NodeRefs.Length - 1];
                bool isPolygon = isClosed && IsAreaWayTags(w.Tags);

                output.Add(new LosslessOsmFeatureRecord
                {
                    Kind = OsmElementKind.Way,
                    OsmId = w.Id,
                    Version = w.Version,
                    IsInScope = true,
                    GeometryKind = isPolygon ? LosslessGeometryKind.Polygon : LosslessGeometryKind.Line,
                    Layer = ParseLayerCaseInsensitive(w.Tags),
                    PartIndex = 0,
                    ParentKind = hasMpParent ? OsmElementKind.Relation : OsmElementKind.None,
                    ParentOsmId = hasMpParent ? parentRelId : 0UL,
                    Tags = w.Tags ?? Array.Empty<LosslessOsmTag>(),
                    Rings = new[] { pts },
                    RingRoles = new byte[] { 0 },
                    NodeRefs = w.NodeRefs ?? Array.Empty<ulong>()
                });
            }
        }

        private static void EmitInScopeRelations(
            ProjectedOsmRelation[] relations,
            Dictionary<ulong, RawOsmRelation> rawRelById,
            OsmRawDocument rawDoc,
            List<LosslessOsmFeatureRecord> output)
        {
            // All in-scope relations (MultiPolygon when stitchable, else NonGeometric with representative anchor).
            for (int i = 0; i < relations.Length; i++)
            {
                ProjectedOsmRelation r = relations[i];
                if (!r.InScope) continue;

                RawOsmRelation rawRel = rawRelById[r.Id];
                LosslessGeometryKind geomKind = LosslessGeometryKind.NonGeometric;
                Vector3[][] rings = Array.Empty<Vector3[]>();
                byte[] ringRoles = Array.Empty<byte>();

                if (IsMultipolygonOrBoundaryRelation(rawRel.Tags))
                {
                    List<Vector3[]> outers = OsmMultipolygonHelper.StitchRoleLoops(
                        rawRel, "outer", rawDoc.Nodes, rawDoc.WayMap, null);
                    if (outers.Count > 0)
                    {
                        List<Vector3[]> inners = OsmMultipolygonHelper.StitchRoleLoops(
                            rawRel, "inner", rawDoc.Nodes, rawDoc.WayMap, null);
                        int ringTotal = outers.Count + inners.Count;
                        rings = new Vector3[ringTotal][];
                        ringRoles = new byte[ringTotal];
                        int idx = 0;
                        for (int o = 0; o < outers.Count; o++)
                        {
                            rings[idx] = outers[o];
                            ringRoles[idx] = 0;
                            idx++;
                        }
                        for (int h = 0; h < inners.Count; h++)
                        {
                            rings[idx] = inners[h];
                            ringRoles[idx] = 1;
                            idx++;
                        }
                        geomKind = LosslessGeometryKind.MultiPolygon;
                    }
                }

                if (geomKind == LosslessGeometryKind.NonGeometric &&
                    TryResolveRelationAnchor(r.Members, rawDoc.Nodes, rawDoc.WayMap, out Vector3 relAnchor))
                {
                    rings = new[] { new[] { relAnchor } };
                    ringRoles = new byte[] { 0 };
                }

                output.Add(new LosslessOsmFeatureRecord
                {
                    Kind = OsmElementKind.Relation,
                    OsmId = r.Id,
                    Version = r.Version,
                    IsInScope = true,
                    GeometryKind = geomKind,
                    Layer = ParseLayerCaseInsensitive(r.Tags),
                    PartIndex = 0,
                    ParentKind = OsmElementKind.None,
                    ParentOsmId = 0UL,
                    Tags = r.Tags ?? Array.Empty<LosslessOsmTag>(),
                    Rings = rings,
                    RingRoles = ringRoles,
                    RelationMembers = r.Members ?? Array.Empty<LosslessOsmMember>()
                });
            }
        }

        private static bool IsMultipolygonOrBoundaryRelation(Dictionary<string, string> tags)
        {
            if (tags == null || !tags.TryGetValue("type", out string t)) return false;
            return t.Equals("multipolygon", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("building", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("boundary", StringComparison.OrdinalIgnoreCase);
        }

        private static sbyte ParseLayerCaseInsensitive(LosslessOsmTag[] tags)
        {
            if (tags == null || tags.Length == 0) return 0;

            sbyte layer = 0;
            bool hasExplicit = false;
            bool isBridge = false;
            bool isTunnel = false;

            for (int i = 0; i < tags.Length; i++)
            {
                string k = tags[i].Key;
                string v = tags[i].Value;
                if (string.Equals(k, "layer", StringComparison.OrdinalIgnoreCase) && sbyte.TryParse(v, out sbyte parsed))
                {
                    layer = parsed;
                    hasExplicit = true;
                }
                else if (string.Equals(k, "bridge", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrEmpty(v) && !string.Equals(v, "no", StringComparison.OrdinalIgnoreCase))
                {
                    isBridge = true;
                }
                else if (string.Equals(k, "tunnel", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrEmpty(v) && !string.Equals(v, "no", StringComparison.OrdinalIgnoreCase))
                {
                    isTunnel = true;
                }
            }

            if (!hasExplicit)
            {
                if (isBridge) layer = 1;
                else if (isTunnel) layer = -1;
            }
            return layer;
        }

        private static Vector3[] BuildWayCoordinatesExact(ulong[] nodeRefs, Dictionary<ulong, RawOsmNode> nodes)
        {
            if (nodeRefs == null || nodeRefs.Length < 2) return null;

            var pts = new List<Vector3>(nodeRefs.Length);
            for (int i = 0; i < nodeRefs.Length; i++)
            {
                if (nodes.TryGetValue(nodeRefs[i], out RawOsmNode node))
                {
                    pts.Add(node.LocalPosition);
                }
            }
            return pts.Count >= 2 ? pts.ToArray() : null;
        }

        private static bool IsAreaWayTags(LosslessOsmTag[] tags)
        {
            if (tags == null || tags.Length == 0) return false;

            bool areaCandidate = false;
            for (int i = 0; i < tags.Length; i++)
            {
                string k = tags[i].Key;
                string v = tags[i].Value ?? string.Empty;

                if (string.Equals(k, "area", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(v, "no", StringComparison.OrdinalIgnoreCase)) return false;
                    if (string.Equals(v, "yes", StringComparison.OrdinalIgnoreCase)) return true;
                }

                if (string.Equals(k, "building", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "landuse", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "leisure", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "amenity", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "shop", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "tourism", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "historic", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "place", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, "area:highway", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(v, "no", StringComparison.OrdinalIgnoreCase)) areaCandidate = true;
                }
                else if (string.Equals(k, "natural", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(v, "tree_row", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(v, "coastline", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(v, "cliff", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(v, "ridge", StringComparison.OrdinalIgnoreCase))
                    {
                        areaCandidate = true;
                    }
                }
                else if (string.Equals(k, "waterway", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(v, "riverbank", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(v, "dock", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(v, "boatyard", StringComparison.OrdinalIgnoreCase))
                    {
                        areaCandidate = true;
                    }
                }
            }

            return areaCandidate;
        }

        private static bool TryResolveRelationAnchor(
            LosslessOsmMember[] members,
            Dictionary<ulong, RawOsmNode> nodes,
            Dictionary<ulong, RawOsmWay> ways,
            out Vector3 anchor)
        {
            anchor = Vector3.zero;
            if (members == null || members.Length == 0) return false;

            // Prefer explicit 'via' node (e.g. turn restrictions) or 'admin_centre'/'label' node first
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Type == OsmElementKind.Node &&
                    nodes.TryGetValue(members[i].Ref, out RawOsmNode viaNode))
                {
                    anchor = viaNode.LocalPosition;
                    return true;
                }
            }

            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Type == OsmElementKind.Way &&
                    ways.TryGetValue(members[i].Ref, out RawOsmWay way) &&
                    way.NodeRefs != null && way.NodeRefs.Count > 0)
                {
                    ulong midNodeId = way.NodeRefs[way.NodeRefs.Count / 2];
                    if (nodes.TryGetValue(midNodeId, out RawOsmNode wn))
                    {
                        anchor = wn.LocalPosition;
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
