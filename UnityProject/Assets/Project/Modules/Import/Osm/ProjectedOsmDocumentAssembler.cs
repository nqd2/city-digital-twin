using System;
using System.Collections.Generic;
using System.Globalization;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Import.Osm
{
    /// <summary>
    /// Intermediate assembly state constructed from a <see cref="ProjectedOsmDocument"/>
    /// for topology building, multipolygon building extraction, and lossless feature emission.
    /// </summary>
    internal sealed class ProjectedOsmAssembly
    {
        internal OsmRawDocument RawDocument;
        internal HashSet<(OsmElementKind, ulong)> InScopeSet;
        internal HashSet<ulong> InScopeNodeIds;
        internal HashSet<ulong> WayReferencedNodes;
        internal Dictionary<ulong, RawOsmRelation> RawRelationsById;
        internal Dictionary<ulong, ulong> WayToMultipolygonParent;
        internal MapMetadata Metadata;
    }

    /// <summary>
    /// Assembles a canonical <see cref="OsmRawDocument"/>, scope indexes, multipolygon building
    /// footprints, and in-scope tree filtering from a pre-projected <see cref="ProjectedOsmDocument"/>.
    /// </summary>
    internal static class ProjectedOsmDocumentAssembler
    {
        internal static ProjectedOsmAssembly Assemble(ProjectedOsmDocument projDoc)
        {
            ProjectedOsmHeader hdr = projDoc.Header ?? new ProjectedOsmHeader();
            int totalInScopeEst = projDoc.Nodes.Length + projDoc.Ways.Length + projDoc.Relations.Length;
            var inScopeSet = new HashSet<(OsmElementKind, ulong)>(Math.Max(16, totalInScopeEst / 2));

            var rawDoc = new OsmRawDocument
            {
                OriginLatitude = hdr.OriginLatitude,
                OriginLongitude = hdr.OriginLongitude,
                ScaleCorrectionFactor = (float)hdr.ScaleCorrection,
                Nodes = new Dictionary<ulong, RawOsmNode>(projDoc.Nodes.Length),
                Ways = new List<RawOsmWay>(projDoc.Ways.Length),
                WayMap = new Dictionary<ulong, RawOsmWay>(projDoc.Ways.Length),
                Relations = new List<RawOsmRelation>(projDoc.Relations.Length),
                Multipolygons = new List<RawOsmRelation>()
            };

            var inScopeNodeIds = new HashSet<ulong>();
            Bounds localBounds = new Bounds(Vector3.zero, Vector3.zero);
            bool boundsInit = false;

            // 1. Populate all nodes (both in-scope and external dependency nodes so boundary-crossing ways stay complete).
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                Vector3 pos = new Vector3(n.LocalX, 0f, n.LocalZ);
                var rawNode = new RawOsmNode
                {
                    Id = n.Id,
                    Latitude = n.Latitude,
                    Longitude = n.Longitude,
                    LocalPosition = pos,
                    Tags = ToCaseInsensitiveDict(n.Tags)
                };
                rawDoc.Nodes[n.Id] = rawNode;

                if (n.InScope)
                {
                    inScopeSet.Add((OsmElementKind.Node, n.Id));
                    inScopeNodeIds.Add(n.Id);
                    if (!boundsInit)
                    {
                        localBounds = new Bounds(pos, Vector3.zero);
                        boundsInit = true;
                    }
                    else
                    {
                        localBounds.Encapsulate(pos);
                    }
                }
            }
            rawDoc.LocalBounds = localBounds;

            // 2. Populate ways: all ways enter WayMap (so multipolygon relations can stitch outer/inner rings);
            //    only in-scope ways enter rawDoc.Ways so external dependency ways never spawn out-of-scope features.
            var wayReferencedNodes = new HashSet<ulong>();
            for (int i = 0; i < projDoc.Ways.Length; i++)
            {
                ProjectedOsmWay w = projDoc.Ways[i];
                var refsList = w.NodeRefs != null && w.NodeRefs.Length > 0
                    ? new List<ulong>(w.NodeRefs)
                    : new List<ulong>();

                for (int k = 0; k < refsList.Count; k++)
                {
                    wayReferencedNodes.Add(refsList[k]);
                }

                var rawWay = new RawOsmWay
                {
                    Id = w.Id,
                    NodeRefs = refsList,
                    Tags = ToCaseInsensitiveDict(w.Tags)
                };

                rawDoc.WayMap[w.Id] = rawWay;
                if (w.InScope)
                {
                    inScopeSet.Add((OsmElementKind.Way, w.Id));
                    rawDoc.Ways.Add(rawWay);
                }
            }

            // 3. Populate in-scope relations and classify multipolygons.
            var rawRelById = new Dictionary<ulong, RawOsmRelation>(projDoc.Relations.Length);
            var wayToMultipolygonParent = new Dictionary<ulong, ulong>();
            for (int i = 0; i < projDoc.Relations.Length; i++)
            {
                ProjectedOsmRelation r = projDoc.Relations[i];
                var rawRel = new RawOsmRelation
                {
                    Id = r.Id,
                    Tags = ToCaseInsensitiveDict(r.Tags),
                    Members = ToRawMembers(r.Members)
                };
                rawRelById[r.Id] = rawRel;

                if (!r.InScope) continue;

                inScopeSet.Add((OsmElementKind.Relation, r.Id));
                rawDoc.Relations.Add(rawRel);

                if (IsMultipolygonLikeRelation(rawRel.Tags))
                {
                    rawDoc.Multipolygons.Add(rawRel);
                    if (r.Members != null)
                    {
                        for (int m = 0; m < r.Members.Length; m++)
                        {
                            LosslessOsmMember mem = r.Members[m];
                            if (mem.Type == OsmElementKind.Way &&
                                (string.IsNullOrEmpty(mem.Role) ||
                                 string.Equals(mem.Role, "outer", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(mem.Role, "inner", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (!wayToMultipolygonParent.ContainsKey(mem.Ref))
                                {
                                    wayToMultipolygonParent[mem.Ref] = r.Id;
                                }
                            }
                        }
                    }
                }
            }

            var metadata = new MapMetadata
            {
                SourceHash = hdr.SourcePbfSha256 ?? string.Empty,
                SourceContentHash = hdr.SourcePbfSha256 ?? string.Empty,
                DatasetVersion = hdr.SnapshotId ?? string.Empty,
                OriginLatitude = hdr.OriginLatitude,
                OriginLongitude = hdr.OriginLongitude,
                OriginElevation = 0.0,
                ScaleCorrection = (float)hdr.ScaleCorrection,
                BoundingBoxLocal = rawDoc.LocalBounds,
                AttributionNotice = !string.IsNullOrEmpty(hdr.Attribution)
                    ? hdr.Attribution
                    : "© OpenStreetMap contributors (ODbL)"
            };

            return new ProjectedOsmAssembly
            {
                RawDocument = rawDoc,
                InScopeSet = inScopeSet,
                InScopeNodeIds = inScopeNodeIds,
                WayReferencedNodes = wayReferencedNodes,
                RawRelationsById = rawRelById,
                WayToMultipolygonParent = wayToMultipolygonParent,
                Metadata = metadata
            };
        }

        internal static void AppendMultipolygonBuildings(
            OsmRawDocument rawDoc,
            List<CanonicalBuilding> buildings,
            List<OsmElementKind> buildingParentKinds,
            HashSet<ulong> existingBuildingIds)
        {
            for (int i = 0; i < rawDoc.Multipolygons.Count; i++)
            {
                RawOsmRelation rel = rawDoc.Multipolygons[i];
                if (!rel.Tags.TryGetValue("building", out string bldType) ||
                    string.IsNullOrEmpty(bldType) ||
                    bldType.Equals("no", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // If this relation is just a single-outer wrapper around a way that already had its own building tag, skip duplicate.
                int outerWayCount = 0;
                ulong singleOuterWayId = 0;
                for (int m = 0; m < rel.Members.Count; m++)
                {
                    var mem = rel.Members[m];
                    if (mem.Type == "way" && (string.IsNullOrEmpty(mem.Role) ||
                        string.Equals(mem.Role, "outer", StringComparison.OrdinalIgnoreCase)))
                    {
                        outerWayCount++;
                        singleOuterWayId = mem.Ref;
                    }
                }
                if (outerWayCount == 1 && existingBuildingIds.Contains(singleOuterWayId))
                {
                    continue;
                }

                List<Vector3[]> outerLoops = OsmMultipolygonHelper.StitchRoleLoops(
                    rel, "outer", rawDoc.Nodes, rawDoc.WayMap, null);
                if (outerLoops.Count == 0) continue;

                float levels = 3.0f;
                if (rel.Tags.TryGetValue("building:levels", out string lvlStr) &&
                    float.TryParse(lvlStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pLvl) &&
                    pLvl > 0f)
                {
                    levels = pLvl;
                }

                float height = levels * 3.5f;
                if (rel.Tags.TryGetValue("height", out string hStr) &&
                    float.TryParse(hStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pH) &&
                    pH > 0f)
                {
                    height = pH;
                }

                string name = OsmTagReader.ReadLocalizedName(rel.Tags, preferEnglish: true);
                string roofShape = rel.Tags.TryGetValue("roof:shape", out string rVal) ? rVal : "flat";
                sbyte layer = OsmTagReader.ParseLayer(rel.Tags, out _, out _);

                for (int o = 0; o < outerLoops.Count; o++)
                {
                    Vector3[] ring = outerLoops[o];
                    if (ring == null || ring.Length < 3) continue;

                    ulong id = o == 0 && !existingBuildingIds.Contains(rel.Id)
                        ? rel.Id
                        : ((1UL << 62) | (rel.Id * 31UL + (ulong)o));
                    existingBuildingIds.Add(id);

                    buildings.Add(new CanonicalBuilding
                    {
                        OsmWayId = id,
                        Layer = layer,
                        Name = name,
                        BuildingType = bldType,
                        BuildingLevels = levels,
                        Height = height,
                        RoofShape = roofShape,
                        FootprintLocal = ring,
                        OsmNodeIds = Array.Empty<ulong>()
                    });
                    buildingParentKinds.Add(OsmElementKind.Relation);
                }
            }
        }

        internal static void FilterInScopeTrees(
            OsmEnvironmentFeatures envFeatures,
            OsmRawDocument rawDoc,
            HashSet<ulong> inScopeNodeIds)
        {
            if (envFeatures.Trees == null || envFeatures.Trees.Count == 0) return;

            // Filter individual natural=tree nodes strictly to in-scope nodes (tree_row samples have synthetic IDs > max node ID or way-derived).
            for (int i = envFeatures.Trees.Count - 1; i >= 0; i--)
            {
                ulong treeNodeId = envFeatures.Trees[i].OsmNodeId;
                if (rawDoc.Nodes.ContainsKey(treeNodeId) && !inScopeNodeIds.Contains(treeNodeId))
                {
                    envFeatures.Trees.RemoveAt(i);
                }
            }
        }

        private static Dictionary<string, string> ToCaseInsensitiveDict(LosslessOsmTag[] tags)
        {
            if (tags == null || tags.Length == 0)
            {
                return new Dictionary<string, string>(0, StringComparer.OrdinalIgnoreCase);
            }

            var dict = new Dictionary<string, string>(tags.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tags.Length; i++)
            {
                string k = tags[i].Key;
                if (!string.IsNullOrEmpty(k) && !dict.ContainsKey(k))
                {
                    dict[k] = tags[i].Value ?? string.Empty;
                }
            }
            return dict;
        }

        private static List<RawOsmRelationMember> ToRawMembers(LosslessOsmMember[] members)
        {
            if (members == null || members.Length == 0) return new List<RawOsmRelationMember>(0);

            var list = new List<RawOsmRelationMember>(members.Length);
            for (int i = 0; i < members.Length; i++)
            {
                string typeStr;
                switch (members[i].Type)
                {
                    case OsmElementKind.Node: typeStr = "node"; break;
                    case OsmElementKind.Way: typeStr = "way"; break;
                    case OsmElementKind.Relation: typeStr = "relation"; break;
                    default: typeStr = string.Empty; break;
                }

                list.Add(new RawOsmRelationMember
                {
                    Type = typeStr,
                    Ref = members[i].Ref,
                    Role = members[i].Role ?? string.Empty
                });
            }
            return list;
        }

        private static bool IsMultipolygonLikeRelation(Dictionary<string, string> tags)
        {
            if (tags == null || !tags.TryGetValue("type", out string t)) return false;
            return t.Equals("multipolygon", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("building", StringComparison.OrdinalIgnoreCase);
        }
    }
}
