using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using UnityEngine;

namespace Project.Import.Osm
{
    /// <summary>
    /// Pure document/stream orchestration service importing OSM XML or pre-projected <c>"OSMP"</c> v1
    /// binary streams into canonical <see cref="RoadNetworkData"/> and lossless feature records.
    /// File path I/O is isolated to <see cref="OsmToRoadNetworkParser.ParseFile"/> and offline bakers.
    /// </summary>
    public sealed class OsmImportService
    {
        private const float BuildingGridCellMeters = 32.0f;
        private readonly RoadTopologyBuilder _topologyBuilder;

        public OsmImportService() : this(new RoadTopologyBuilder())
        {
        }

        public OsmImportService(RoadTopologyBuilder topologyBuilder)
        {
            _topologyBuilder = topologyBuilder ?? new RoadTopologyBuilder();
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical <see cref="RoadNetworkData"/>.
        /// </summary>
        public RoadNetworkData ImportXml(string osmXml, GeoAreaRequest? request = null)
        {
            return ImportXml(osmXml, request, worldOrigin: null);
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical <see cref="RoadNetworkData"/> projected into
        /// an explicit shared world <see cref="CoordinateTransform"/> for seamless chunk streaming.
        /// </summary>
        public RoadNetworkData ImportXml(string osmXml, GeoAreaRequest? request, CoordinateTransform worldOrigin)
        {
            OsmRawDocument rawDoc = OsmXmlReader.Read(osmXml, request, worldOrigin);
            MapMetadata metadata = MapMetadataFactory.Create(rawDoc, osmXml, request);
            return ImportDocument(rawDoc, metadata, request);
        }

        /// <summary>
        /// Imports an already-parsed <see cref="OsmRawDocument"/> using a precomputed legacy source hash.
        /// </summary>
        public RoadNetworkData ImportDocument(OsmRawDocument rawDoc, string sourceHash, GeoAreaRequest? request = null)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            string cacheKey = request.HasValue
                ? OsmRequestCacheKey.Compute(request.Value)
                : string.Empty;

            MapMetadata metadata = MapMetadataFactory.CreateFromDigests(
                rawDoc,
                sourceHash,
                cacheKey,
                sourceContentHash: string.Empty,
                request: request);

            return ImportDocument(rawDoc, metadata, request);
        }

        /// <summary>
        /// Imports an already-parsed <see cref="OsmRawDocument"/> with explicit <see cref="MapMetadata"/>.
        /// </summary>
        public RoadNetworkData ImportDocument(OsmRawDocument rawDoc, MapMetadata metadata, GeoAreaRequest? request = null)
        {
            if (rawDoc == null) throw new ArgumentNullException(nameof(rawDoc));

            List<TurnRestrictionInput> restrictionInputs = OsmRoadMapper.MapRestrictions(
                OsmRestrictionExtractor.Extract(rawDoc));
            List<RoadWayInput> roadWays = OsmRoadMapper.MapWays(
                OsmRoadExtractor.Extract(rawDoc));
            Dictionary<ulong, JunctionNodeInput> junctionNodes = OsmRoadMapper.MapJunctionNodes(rawDoc.Nodes);

            RoadTopologyBuildOptions options = RoadTopologyBuildOptions.FromRequest(request);
            RoadNetworkData network = _topologyBuilder.Build(
                roadWays,
                junctionNodes,
                restrictionInputs,
                options,
                metadata ?? new MapMetadata());

            List<OsmBuildingFeature> buildingFeatures = OsmBuildingExtractor.Extract(rawDoc);
            network.Buildings = OsmBuildingMapper.MapBuildings(buildingFeatures);
            network.Metadata.BuildingCount = network.Buildings.Count;

            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            OsmEnvironmentMapper.MapEnvironment(envFeatures, network);

            network.BuildIndexes();
            return network;
        }

        /// <summary>
        /// Imports a pre-projected <c>"OSMP"</c> v1 binary stream into canonical <see cref="RoadNetworkData"/>
        /// using full ordered way node sequences BEFORE spatial chunk partitioning, while emitting lossless
        /// case-sensitive <see cref="LosslessOsmFeatureRecord"/> entries for all in-scope features.
        /// </summary>
        public RoadNetworkData ImportProjectedBinary(
            Stream osmpStream,
            RoadTopologyBuildOptions topologyOptions,
            out List<LosslessOsmFeatureRecord> losslessFeatures,
            out HashSet<(OsmElementKind, ulong)> inScopeSet)
        {
            if (osmpStream == null) throw new ArgumentNullException(nameof(osmpStream));

            ProjectedOsmDocument projDoc = ProjectedOsmBinarySource.ReadProjectedBinary(osmpStream);
            return ImportProjectedDocument(projDoc, topologyOptions, out losslessFeatures, out inScopeSet);
        }

        public RoadNetworkData ImportProjectedDocument(
            ProjectedOsmDocument projDoc,
            RoadTopologyBuildOptions topologyOptions,
            out List<LosslessOsmFeatureRecord> losslessFeatures,
            out HashSet<(OsmElementKind, ulong)> inScopeSet)
        {
            if (projDoc == null) throw new ArgumentNullException(nameof(projDoc));

            ProjectedOsmHeader hdr = projDoc.Header ?? new ProjectedOsmHeader();
            int totalInScopeEst = projDoc.Nodes.Length + projDoc.Ways.Length + projDoc.Relations.Length;
            inScopeSet = new HashSet<(OsmElementKind, ulong)>(Math.Max(16, totalInScopeEst / 2));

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

            // 4. Build canonical road topology over full unsplit way sequences BEFORE chunk partitioning.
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

            List<TurnRestrictionInput> restrictionInputs = OsmRoadMapper.MapRestrictions(
                OsmRestrictionExtractor.Extract(rawDoc));
            List<RoadWayInput> roadWays = OsmRoadMapper.MapWays(
                OsmRoadExtractor.Extract(rawDoc));
            Dictionary<ulong, JunctionNodeInput> junctionNodes = OsmRoadMapper.MapJunctionNodes(rawDoc.Nodes);

            RoadNetworkData network = _topologyBuilder.Build(
                roadWays,
                junctionNodes,
                restrictionInputs,
                topologyOptions,
                metadata);

            // 5. Extract buildings (both standalone building ways and type=multipolygon/building relations).
            List<CanonicalBuilding> buildings = OsmBuildingMapper.MapBuildings(OsmBuildingExtractor.Extract(rawDoc));
            var buildingParentKinds = new List<OsmElementKind>(buildings.Count);
            var existingBuildingWayIds = new HashSet<ulong>();
            for (int i = 0; i < buildings.Count; i++)
            {
                buildingParentKinds.Add(OsmElementKind.Way);
                if (buildings[i].OsmWayId != 0) existingBuildingWayIds.Add(buildings[i].OsmWayId);
            }

            AppendMultipolygonBuildings(rawDoc, buildings, buildingParentKinds, existingBuildingWayIds);
            network.Buildings = buildings;

            // 6. Extract water bodies, land areas, and in-scope trees.
            OsmEnvironmentFeatures envFeatures = OsmEnvironmentExtractor.Extract(rawDoc);
            if (envFeatures.Trees != null && envFeatures.Trees.Count > 0)
            {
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
            OsmEnvironmentMapper.MapEnvironment(envFeatures, network);
            network.BuildIndexes();

            // 7. Build 2D spatial hash index over in-scope buildings for fast (<0.5s citywide) POI->Building parent linkage.
            SpatialBuildingIndex buildingIndex = SpatialBuildingIndex.Build(buildings, buildingParentKinds, BuildingGridCellMeters);

            // 8. Emit lossless case-sensitive feature records for all in-scope features.
            losslessFeatures = new List<LosslessOsmFeatureRecord>(
                Math.Max(64, projDoc.Ways.Length + projDoc.Relations.Length + 4096));

            // 8a. Tagged in-scope nodes (both standalone POIs and tagged vertex nodes; never untagged way vertices).
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                if (!n.InScope || n.Tags == null || n.Tags.Length == 0) continue;

                Vector3 pos = new Vector3(n.LocalX, 0f, n.LocalZ);
                OsmElementKind parentKind = OsmElementKind.None;
                ulong parentOsmId = 0UL;

                if (!wayReferencedNodes.Contains(n.Id))
                {
                    buildingIndex.TryFindContainingBuilding(pos, out parentKind, out parentOsmId);
                }

                losslessFeatures.Add(new LosslessOsmFeatureRecord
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

            // 8b. In-scope ways (tagged open/closed ways, plus multipolygon member ways linked to their parent relation).
            for (int i = 0; i < projDoc.Ways.Length; i++)
            {
                ProjectedOsmWay w = projDoc.Ways[i];
                if (!w.InScope) continue;

                bool hasTags = w.Tags != null && w.Tags.Length > 0;
                bool hasMpParent = wayToMultipolygonParent.TryGetValue(w.Id, out ulong parentRelId);
                if (!hasTags && !hasMpParent) continue;

                Vector3[] pts = BuildWayCoordinatesExact(w.NodeRefs, rawDoc.Nodes);
                if (pts == null || pts.Length < 2) continue;

                bool isClosed = w.NodeRefs != null && w.NodeRefs.Length >= 4 &&
                                w.NodeRefs[0] == w.NodeRefs[w.NodeRefs.Length - 1];
                bool isPolygon = isClosed && IsAreaWayTags(w.Tags);

                losslessFeatures.Add(new LosslessOsmFeatureRecord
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

            // 8c. All in-scope relations (MultiPolygon when stitchable, else NonGeometric with representative anchor).
            for (int i = 0; i < projDoc.Relations.Length; i++)
            {
                ProjectedOsmRelation r = projDoc.Relations[i];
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

                losslessFeatures.Add(new LosslessOsmFeatureRecord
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

            return network;
        }

        private static void AppendMultipolygonBuildings(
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

        private sealed class SpatialBuildingIndex
        {
            private struct BuildingBox
            {
                public ulong OsmId;
                public OsmElementKind Kind;
                public float MinX;
                public float MaxX;
                public float MinZ;
                public float MaxZ;
                public Vector3[] Footprint;
            }

            private readonly float _invCellSize;
            private readonly BuildingBox[] _boxes;
            private readonly Dictionary<long, List<int>> _cells;

            private SpatialBuildingIndex(float cellSize, BuildingBox[] boxes, Dictionary<long, List<int>> cells)
            {
                _invCellSize = 1.0f / cellSize;
                _boxes = boxes;
                _cells = cells;
            }

            public static SpatialBuildingIndex Build(
                List<CanonicalBuilding> buildings,
                List<OsmElementKind> parentKinds,
                float cellSize)
            {
                int count = buildings != null ? buildings.Count : 0;
                if (count == 0)
                {
                    return new SpatialBuildingIndex(cellSize, Array.Empty<BuildingBox>(), new Dictionary<long, List<int>>());
                }

                var boxes = new BuildingBox[count];
                var cells = new Dictionary<long, List<int>>(count);
                float inv = 1.0f / cellSize;

                for (int i = 0; i < count; i++)
                {
                    CanonicalBuilding b = buildings[i];
                    if (b == null || b.OsmWayId == 0 || b.FootprintLocal == null || b.FootprintLocal.Length < 3)
                        continue;

                    Vector3[] fp = b.FootprintLocal;
                    float minX = fp[0].x, maxX = fp[0].x;
                    float minZ = fp[0].z, maxZ = fp[0].z;
                    for (int k = 1; k < fp.Length; k++)
                    {
                        Vector3 p = fp[k];
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.z < minZ) minZ = p.z;
                        if (p.z > maxZ) maxZ = p.z;
                    }

                    boxes[i] = new BuildingBox
                    {
                        OsmId = b.OsmWayId,
                        Kind = i < parentKinds.Count ? parentKinds[i] : OsmElementKind.Way,
                        MinX = minX,
                        MaxX = maxX,
                        MinZ = minZ,
                        MaxZ = maxZ,
                        Footprint = fp
                    };

                    int cMinX = Mathf.FloorToInt(minX * inv);
                    int cMaxX = Mathf.FloorToInt(maxX * inv);
                    int cMinZ = Mathf.FloorToInt(minZ * inv);
                    int cMaxZ = Mathf.FloorToInt(maxZ * inv);

                    // Guard very large anomalies from flooding cell buckets
                    if ((long)(cMaxX - cMinX + 1) * (cMaxZ - cMinZ + 1) > 4096L) continue;

                    for (int cx = cMinX; cx <= cMaxX; cx++)
                    {
                        for (int cz = cMinZ; cz <= cMaxZ; cz++)
                        {
                            long key = PackCell(cx, cz);
                            if (!cells.TryGetValue(key, out List<int> list))
                            {
                                list = new List<int>(4);
                                cells[key] = list;
                            }
                            list.Add(i);
                        }
                    }
                }

                return new SpatialBuildingIndex(cellSize, boxes, cells);
            }

            public bool TryFindContainingBuilding(Vector3 pos, out OsmElementKind parentKind, out ulong parentOsmId)
            {
                parentKind = OsmElementKind.None;
                parentOsmId = 0UL;
                if (_boxes.Length == 0) return false;

                int cx = Mathf.FloorToInt(pos.x * _invCellSize);
                int cz = Mathf.FloorToInt(pos.z * _invCellSize);
                if (!_cells.TryGetValue(PackCell(cx, cz), out List<int> candidates))
                {
                    return false;
                }

                for (int i = 0; i < candidates.Count; i++)
                {
                    ref readonly BuildingBox box = ref _boxes[candidates[i]];
                    if (pos.x < box.MinX || pos.x > box.MaxX || pos.z < box.MinZ || pos.z > box.MaxZ)
                        continue;

                    if (OsmMultipolygonHelper.IsPointInPolygonXZ(pos, box.Footprint))
                    {
                        parentKind = box.Kind;
                        parentOsmId = box.OsmId;
                        return true;
                    }
                }

                return false;
            }

            private static long PackCell(int cx, int cz)
            {
                return ((long)cx << 32) | (uint)cz;
            }
        }
    }
}
