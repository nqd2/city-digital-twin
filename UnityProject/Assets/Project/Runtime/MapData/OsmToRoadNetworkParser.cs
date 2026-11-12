using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using UnityEngine;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// High-fidelity parser converting OpenStreetMap XML documents into the canonical RoadNetworkData model.
    /// Handles coordinate transformation, rich highway tags (oneway=-1/yes/no, multi-lane forward/backward,
    /// turn:lanes, layer/bridge/tunnel grade separation, speed limits), turn restriction relations,
    /// and establishes directed lane-to-lane successor links through junctions.
    /// </summary>
    public class OsmToRoadNetworkParser
    {
        private class RawOsmNode
        {
            public ulong Id;
            public double Latitude;
            public double Longitude;
            public Vector3 LocalPosition;
            public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private class RawOsmWay
        {
            public ulong Id;
            public List<ulong> NodeRefs = new List<ulong>();
            public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parses an OSM XML file from disk into canonical RoadNetworkData.
        /// </summary>
        public RoadNetworkData ParseFile(string filePath, GeoAreaRequest? request = null)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException($"OSM file not found: {filePath}");
            }

            string xmlContent = File.ReadAllText(filePath);
            return Parse(xmlContent, request);
        }

        /// <summary>
        /// Parses raw OSM XML text into canonical RoadNetworkData.
        /// </summary>
        public RoadNetworkData Parse(string osmXml, GeoAreaRequest? request = null)
        {
            if (string.IsNullOrEmpty(osmXml))
            {
                throw new ArgumentException("OSM XML content cannot be null or empty.", nameof(osmXml));
            }

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(osmXml);

            // 1. Determine geographic bounds and coordinate origin
            double originLat = 0.0;
            double originLon = 0.0;
            bool originFound = false;

            if (request.HasValue)
            {
                originLat = request.Value.Latitude;
                originLon = request.Value.Longitude;
                originFound = true;
            }

            XmlNode boundsNode = doc.SelectSingleNode("/osm/bounds");
            if (boundsNode != null && boundsNode.Attributes != null)
            {
                double minLat = ParseDouble(boundsNode.Attributes["minlat"]?.Value);
                double maxLat = ParseDouble(boundsNode.Attributes["maxlat"]?.Value);
                double minLon = ParseDouble(boundsNode.Attributes["minlon"]?.Value);
                double maxLon = ParseDouble(boundsNode.Attributes["maxlon"]?.Value);

                if (!originFound)
                {
                    originLat = (minLat + maxLat) * 0.5;
                    originLon = (minLon + maxLon) * 0.5;
                    originFound = true;
                }
            }

            // 2. Parse raw nodes
            Dictionary<ulong, RawOsmNode> rawNodes = new Dictionary<ulong, RawOsmNode>();
            XmlNodeList nodeElements = doc.SelectNodes("/osm/node");
            if (nodeElements != null)
            {
                foreach (XmlNode n in nodeElements)
                {
                    if (n.Attributes == null) continue;
                    ulong id = ulong.Parse(n.Attributes["id"].Value);
                    double lat = ParseDouble(n.Attributes["lat"].Value);
                    double lon = ParseDouble(n.Attributes["lon"].Value);

                    var rawNode = new RawOsmNode
                    {
                        Id = id,
                        Latitude = lat,
                        Longitude = lon
                    };

                    XmlNodeList tagList = n.SelectNodes("tag");
                    if (tagList != null)
                    {
                        foreach (XmlNode t in tagList)
                        {
                            string k = t.Attributes?["k"]?.Value;
                            string v = t.Attributes?["v"]?.Value;
                            if (k != null && v != null) rawNode.Tags[k] = v;
                        }
                    }

                    rawNodes[id] = rawNode;
                }
            }

            // Fallback origin from first node if bounds missing
            if (!originFound && rawNodes.Count > 0)
            {
                foreach (var first in rawNodes.Values)
                {
                    originLat = first.Latitude;
                    originLon = first.Longitude;
                    originFound = true;
                    break;
                }
            }

            // Initialize CoordinateTransform with double precision
            CoordinateTransform transform = new CoordinateTransform(originLat, originLon);

            // Compute local positions for all nodes
            Bounds localBounds = new Bounds(Vector3.zero, Vector3.zero);
            bool boundsInitialized = false;
            foreach (var kvp in rawNodes)
            {
                var n = kvp.Value;
                n.LocalPosition = transform.Forward(n.Latitude, n.Longitude);
                if (!boundsInitialized)
                {
                    localBounds = new Bounds(n.LocalPosition, Vector3.zero);
                    boundsInitialized = true;
                }
                else
                {
                    localBounds.Encapsulate(n.LocalPosition);
                }
            }

            // 3. Parse raw ways
            List<RawOsmWay> rawWays = new List<RawOsmWay>();
            XmlNodeList wayElements = doc.SelectNodes("/osm/way");
            if (wayElements != null)
            {
                foreach (XmlNode w in wayElements)
                {
                    if (w.Attributes == null) continue;
                    ulong id = ulong.Parse(w.Attributes["id"].Value);
                    var rawWay = new RawOsmWay { Id = id };

                    XmlNodeList nds = w.SelectNodes("nd");
                    if (nds != null)
                    {
                        foreach (XmlNode nd in nds)
                        {
                            if (ulong.TryParse(nd.Attributes?["ref"]?.Value, out ulong refId))
                            {
                                rawWay.NodeRefs.Add(refId);
                            }
                        }
                    }

                    XmlNodeList tagList = w.SelectNodes("tag");
                    if (tagList != null)
                    {
                        foreach (XmlNode t in tagList)
                        {
                            string k = t.Attributes?["k"]?.Value;
                            string v = t.Attributes?["v"]?.Value;
                            if (k != null && v != null) rawWay.Tags[k] = v;
                        }
                    }

                    rawWays.Add(rawWay);
                }
            }

            // 4. Parse turn restriction relations
            List<TurnRestriction> restrictions = new List<TurnRestriction>();
            XmlNodeList relationElements = doc.SelectNodes("/osm/relation");
            if (relationElements != null)
            {
                foreach (XmlNode r in relationElements)
                {
                    if (r.Attributes == null) continue;
                    ulong relId = ulong.Parse(r.Attributes["id"].Value);

                    Dictionary<string, string> relTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    XmlNodeList tagList = r.SelectNodes("tag");
                    if (tagList != null)
                    {
                        foreach (XmlNode t in tagList)
                        {
                            string k = t.Attributes?["k"]?.Value;
                            string v = t.Attributes?["v"]?.Value;
                            if (k != null && v != null) relTags[k] = v;
                        }
                    }

                    if (relTags.TryGetValue("type", out string relType) && relType.Equals("restriction", StringComparison.OrdinalIgnoreCase))
                    {
                        if (relTags.TryGetValue("restriction", out string restrVal) &&
                            RestrictionHelper.TryParse(restrVal, out RestrictionType type, out bool isBanned))
                        {
                            ulong fromWay = 0;
                            ulong viaNode = 0;
                            ulong toWay = 0;

                            XmlNodeList members = r.SelectNodes("member");
                            if (members != null)
                            {
                                foreach (XmlNode m in members)
                                {
                                    string mType = m.Attributes?["type"]?.Value;
                                    string mRole = m.Attributes?["role"]?.Value;
                                    if (ulong.TryParse(m.Attributes?["ref"]?.Value, out ulong mRef))
                                    {
                                        if (mType == "way" && mRole == "from") fromWay = mRef;
                                        else if (mType == "node" && mRole == "via") viaNode = mRef;
                                        else if (mType == "way" && mRole == "to") toWay = mRef;
                                    }
                                }
                            }

                            if (fromWay != 0 && toWay != 0 && viaNode != 0)
                            {
                                restrictions.Add(new TurnRestriction
                                {
                                    RelationId = relId,
                                    RestrictionType = type,
                                    FromWayId = fromWay,
                                    ViaNodeId = viaNode,
                                    ToWayId = toWay,
                                    IsBanned = isBanned
                                });
                            }
                        }
                    }
                    else if (relTags.TryGetValue("type", out string mType) &&
                             (mType.Equals("multipolygon", StringComparison.OrdinalIgnoreCase) || mType.Equals("building", StringComparison.OrdinalIgnoreCase)) &&
                             relTags.ContainsKey("building"))
                    {
                        XmlNode outerNode = r.SelectSingleNode("member[@type='way' and @role='outer']");
                        if (outerNode != null && ulong.TryParse(outerNode.Attributes?["ref"]?.Value, out ulong outerWayId))
                        {
                            var w = rawWays.Find(x => x.Id == outerWayId);
                            if (w != null && !w.Tags.ContainsKey("building"))
                            {
                                foreach (var kvp in relTags)
                                {
                                    if (!w.Tags.ContainsKey(kvp.Key)) w.Tags[kvp.Key] = kvp.Value;
                                }
                            }
                        }
                    }
                }
            }

            // 5. Build RoadNetworkData
            RoadNetworkData network = new RoadNetworkData();
            network.Metadata = new MapMetadata
            {
                SourceHash = request.HasValue ? new LocalOsmCache().GetCacheKey(request.Value) : osmXml.GetHashCode().ToString("x8"),
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                OriginLatitude = originLat,
                OriginLongitude = originLon,
                RadiusMeters = request.HasValue ? request.Value.RadiusMeters : Mathf.Max(localBounds.extents.x, localBounds.extents.z),
                ScaleCorrection = transform.ScaleCorrectionFactor,
                BoundingBoxLocal = localBounds
            };
            network.Restrictions = restrictions;

            // Track road ways for junction detection: key is (osmNodeId, layer)
            // Ways on different layers NEVER share a junction (T-12 Grade Separation)
            var nodeWaysOnLayer = new Dictionary<(ulong nodeId, sbyte layer), HashSet<ulong>>();

            // First pass: index nodes shared by 2+ road ways on the same layer
            foreach (var rawWay in rawWays)
            {
                if (!rawWay.Tags.TryGetValue("highway", out string hw) || string.IsNullOrEmpty(hw)) continue;
                if (hw.Equals("crossing", StringComparison.OrdinalIgnoreCase) && !rawWay.Tags.ContainsKey("lanes")) continue;

                sbyte l = 0;
                if (rawWay.Tags.TryGetValue("layer", out string lStr) && sbyte.TryParse(lStr, out sbyte pL)) l = pL;
                if (rawWay.Tags.TryGetValue("bridge", out string br) && br.Equals("yes", StringComparison.OrdinalIgnoreCase) && l == 0) l = 1;
                if (rawWay.Tags.TryGetValue("tunnel", out string tn) && tn.Equals("yes", StringComparison.OrdinalIgnoreCase) && l == 0) l = -1;

                foreach (var refId in rawWay.NodeRefs)
                {
                    var key = (refId, l);
                    if (!nodeWaysOnLayer.TryGetValue(key, out var set))
                    {
                        set = new HashSet<ulong>();
                        nodeWaysOnLayer[key] = set;
                    }
                    set.Add(rawWay.Id);
                }
            }

            var nodeJunctionRegistry = new Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>>();

            foreach (var rawWay in rawWays)
            {
                // Must have a valid highway tag
                if (!rawWay.Tags.TryGetValue("highway", out string highwayVal) || string.IsNullOrEmpty(highwayVal))
                {
                    continue;
                }

                RoadClass roadClass = RoadClassExtensions.ParseHighwayTag(highwayVal);
                // Filter out non-road types like crossing/footway if way only has pedestrian/other
                if (highwayVal.Equals("crossing", StringComparison.OrdinalIgnoreCase) && !rawWay.Tags.ContainsKey("lanes"))
                {
                    continue;
                }

                // Node validation
                List<ulong> validNodeIds = new List<ulong>();
                List<Vector3> polylinePoints = new List<Vector3>();
                foreach (var refId in rawWay.NodeRefs)
                {
                    if (rawNodes.TryGetValue(refId, out RawOsmNode node))
                    {
                        validNodeIds.Add(refId);
                        polylinePoints.Add(node.LocalPosition);
                    }
                }

                if (validNodeIds.Count < 2) continue;

                // Layer / Bridge / Tunnel resolution
                sbyte layer = 0;
                if (rawWay.Tags.TryGetValue("layer", out string layerStr) && sbyte.TryParse(layerStr, out sbyte parsedLayer))
                {
                    layer = parsedLayer;
                }

                bool isBridge = rawWay.Tags.TryGetValue("bridge", out string brVal) && brVal.Equals("yes", StringComparison.OrdinalIgnoreCase);
                bool isTunnel = rawWay.Tags.TryGetValue("tunnel", out string tnVal) && tnVal.Equals("yes", StringComparison.OrdinalIgnoreCase);

                if (isBridge && layer == 0) layer = 1;
                if (isTunnel && layer == 0) layer = -1;

                // Oneway resolution
                rawWay.Tags.TryGetValue("oneway", out string onewayVal);
                rawWay.Tags.TryGetValue("junction", out string junctionVal);
                OnewayType oneway = OnewayHelper.ParseOnewayTag(onewayVal, junctionVal, roadClass);

                // Lane counts resolution
                int forwardLanes = 0;
                int backwardLanes = 0;
                int totalLanes = 0;
                SourceConfidence laneConf = SourceConfidence.Inferred;

                int parsedFwd = 0;
                int parsedBwd = 0;
                int parsedTot = 0;
                bool hasFwd = rawWay.Tags.TryGetValue("lanes:forward", out string fwdStr) && int.TryParse(fwdStr, out parsedFwd);
                bool hasBwd = rawWay.Tags.TryGetValue("lanes:backward", out string bwdStr) && int.TryParse(bwdStr, out parsedBwd);
                bool hasTot = rawWay.Tags.TryGetValue("lanes", out string totStr) && int.TryParse(totStr, out parsedTot);

                if (hasFwd && hasBwd)
                {
                    forwardLanes = Math.Max(1, parsedFwd);
                    backwardLanes = Math.Max(1, parsedBwd);
                    totalLanes = forwardLanes + backwardLanes;
                    laneConf = SourceConfidence.Explicit;
                }
                else if (hasTot)
                {
                    totalLanes = Math.Max(1, parsedTot);
                    laneConf = SourceConfidence.Explicit;

                    if (oneway == OnewayType.Forward)
                    {
                        forwardLanes = totalLanes;
                        backwardLanes = 0;
                    }
                    else if (oneway == OnewayType.Backward)
                    {
                        forwardLanes = 0;
                        backwardLanes = totalLanes;
                    }
                    else // Two-way
                    {
                        if (totalLanes % 2 == 0)
                        {
                            forwardLanes = totalLanes / 2;
                            backwardLanes = totalLanes / 2;
                        }
                        else
                        {
                            forwardLanes = (totalLanes + 1) / 2;
                            backwardLanes = totalLanes / 2;
                        }
                    }
                }
                else
                {
                    // Inferred defaults per road class
                    totalLanes = roadClass.GetDefaultTotalLanes();
                    laneConf = SourceConfidence.Inferred;

                    if (oneway == OnewayType.Forward)
                    {
                        forwardLanes = totalLanes;
                        backwardLanes = 0;
                    }
                    else if (oneway == OnewayType.Backward)
                    {
                        forwardLanes = 0;
                        backwardLanes = totalLanes;
                    }
                    else
                    {
                        forwardLanes = Math.Max(1, totalLanes / 2);
                        backwardLanes = Math.Max(1, totalLanes / 2);
                        totalLanes = forwardLanes + backwardLanes;
                    }
                }

                // Width resolution
                float totalWidth = 0.0f;
                SourceConfidence widthConf = SourceConfidence.Inferred;
                if (rawWay.Tags.TryGetValue("width", out string widthStr))
                {
                    float parsedWidth = ParseWidthValue(widthStr);
                    if (parsedWidth > 0.0f)
                    {
                        totalWidth = parsedWidth;
                        widthConf = SourceConfidence.Explicit;
                    }
                }

                if (totalWidth <= 0.0f)
                {
                    totalWidth = totalLanes * roadClass.GetDefaultLaneWidth();
                    widthConf = SourceConfidence.Inferred;
                }

                float forwardWidth = totalLanes > 0 ? (totalWidth * forwardLanes / totalLanes) : 0f;
                float backwardWidth = totalLanes > 0 ? (totalWidth * backwardLanes / totalLanes) : 0f;

                // Speed limit resolution
                float speedLimitMps = 0.0f;
                SourceConfidence speedConf = SourceConfidence.Inferred;
                if (rawWay.Tags.TryGetValue("maxspeed", out string speedStr))
                {
                    float parsedSpeed = ParseSpeedValue(speedStr);
                    if (parsedSpeed > 0.0f)
                    {
                        speedLimitMps = parsedSpeed;
                        speedConf = SourceConfidence.Explicit;
                    }
                }

                if (speedLimitMps <= 0.0f)
                {
                    speedLimitMps = roadClass.GetDefaultSpeedLimitMps();
                    speedConf = SourceConfidence.Inferred;
                }

                // Turn:lanes parsing
                string turnLanesFwd = null;
                string turnLanesBwd = null;
                if (rawWay.Tags.TryGetValue("turn:lanes:forward", out string tlf)) turnLanesFwd = tlf;
                else if (rawWay.Tags.TryGetValue("turn:lanes", out string tl) && oneway != OnewayType.Backward) turnLanesFwd = tl;

                if (rawWay.Tags.TryGetValue("turn:lanes:backward", out string tlb)) turnLanesBwd = tlb;
                else if (rawWay.Tags.TryGetValue("turn:lanes", out string tl2) && oneway == OnewayType.Backward) turnLanesBwd = tl2;

                TurnDirection[] fwdTurns = TurnDirectionHelper.ParseTurnLanes(turnLanesFwd, forwardLanes);
                TurnDirection[] bwdTurns = TurnDirectionHelper.ParseTurnLanes(turnLanesBwd, backwardLanes);

                // Slice the way at intermediate junction nodes into sub-segments
                List<List<ulong>> subNodeSlices = new List<List<ulong>>();
                List<List<Vector3>> subPolySlices = new List<List<Vector3>>();

                List<ulong> curNodes = new List<ulong> { validNodeIds[0] };
                List<Vector3> curPolys = new List<Vector3> { polylinePoints[0] };

                for (int i = 1; i < validNodeIds.Count; i++)
                {
                    curNodes.Add(validNodeIds[i]);
                    curPolys.Add(polylinePoints[i]);

                    bool isJunctionNode = nodeWaysOnLayer.TryGetValue((validNodeIds[i], layer), out var waySet) && waySet.Count >= 2;
                    if (isJunctionNode && i < validNodeIds.Count - 1)
                    {
                        subNodeSlices.Add(curNodes);
                        subPolySlices.Add(curPolys);

                        curNodes = new List<ulong> { validNodeIds[i] };
                        curPolys = new List<Vector3> { polylinePoints[i] };
                    }
                }
                subNodeSlices.Add(curNodes);
                subPolySlices.Add(curPolys);

                rawWay.Tags.TryGetValue("name", out string roadName);

                for (int sliceIdx = 0; sliceIdx < subNodeSlices.Count; sliceIdx++)
                {
                    var sliceNodes = subNodeSlices[sliceIdx];
                    var slicePolys = subPolySlices[sliceIdx];

                    // Compute length of this sub-segment polyline
                    float length = 0.0f;
                    for (int i = 0; i < slicePolys.Count - 1; i++)
                    {
                        length += Vector3.Distance(slicePolys[i], slicePolys[i + 1]);
                    }

                    // Create CanonicalRoadSegment
                    CanonicalRoadSegment segment = new CanonicalRoadSegment
                    {
                        SegmentId = CanonicalRoadSegment.CreateStableId(rawWay.Id, sliceIdx),
                        OsmWayId = rawWay.Id,
                        SubSegmentIndex = sliceIdx,
                        RoadName = roadName ?? "",
                        RoadClass = roadClass,
                        Oneway = oneway,
                        ForwardLaneCount = forwardLanes,
                        BackwardLaneCount = backwardLanes,
                        TotalLaneCount = totalLanes,
                        TotalWidth = totalWidth,
                        ForwardWidth = forwardWidth,
                        BackwardWidth = backwardWidth,
                        SpeedLimitMps = speedLimitMps,
                        Layer = layer,
                        IsBridge = isBridge,
                        IsTunnel = isTunnel,
                        IsRoundabout = junctionVal != null && junctionVal.Equals("roundabout", StringComparison.OrdinalIgnoreCase),
                        Polyline = slicePolys.ToArray(),
                        OsmNodeIds = sliceNodes.ToArray(),
                        Length = length,
                        LaneConfidence = laneConf,
                        WidthConfidence = widthConf,
                        SpeedConfidence = speedConf
                    };

                    // Create Forward Lanes (Travel Direction: +1, following polyline)
                    float fwdLaneWidth = forwardLanes > 0 ? (forwardWidth / forwardLanes) : roadClass.GetDefaultLaneWidth();
                    for (int l = 0; l < forwardLanes; l++)
                    {
                        string laneId = CanonicalLane.GenerateLaneId(segment.SegmentId, +1, l);
                        float offset = ComputeLateralOffset(+1, l, forwardLanes, fwdLaneWidth, oneway, totalWidth);
                        Vector3[] laneCenterline = OffsetPolyline(segment.Polyline, offset);

                        CanonicalLane lane = new CanonicalLane
                        {
                            LaneId = laneId,
                            ParentSegmentId = segment.SegmentId,
                            OsmWayId = segment.OsmWayId,
                            RelativeLaneIndex = l,
                            TravelDirection = +1,
                            Width = fwdLaneWidth,
                            SpeedLimitMps = speedLimitMps,
                            TurnMask = fwdTurns[l],
                            Centerline = laneCenterline,
                            Length = ComputePolylineLength(laneCenterline),
                            Confidence = laneConf
                        };

                        segment.ForwardLaneIds.Add(laneId);
                        network.Lanes.Add(lane);
                    }

                    // Create Backward Lanes (Travel Direction: -1)
                    float bwdLaneWidth = backwardLanes > 0 ? (backwardWidth / backwardLanes) : roadClass.GetDefaultLaneWidth();
                    for (int l = 0; l < backwardLanes; l++)
                    {
                        string laneId = CanonicalLane.GenerateLaneId(segment.SegmentId, -1, l);
                        float offset = ComputeLateralOffset(-1, l, backwardLanes, bwdLaneWidth, oneway, totalWidth);
                        Vector3[] laneCenterline = OffsetPolyline(segment.Polyline, offset);

                        // Reverse centerline order so index 0 is entrance, index last is exit
                        Array.Reverse(laneCenterline);

                        CanonicalLane lane = new CanonicalLane
                        {
                            LaneId = laneId,
                            ParentSegmentId = segment.SegmentId,
                            OsmWayId = segment.OsmWayId,
                            RelativeLaneIndex = l,
                            TravelDirection = -1,
                            Width = bwdLaneWidth,
                            SpeedLimitMps = speedLimitMps,
                            TurnMask = bwdTurns[l],
                            Centerline = laneCenterline,
                            Length = ComputePolylineLength(laneCenterline),
                            Confidence = laneConf
                        };

                        segment.BackwardLaneIds.Add(laneId);
                        network.Lanes.Add(lane);
                    }

                    network.Segments.Add(segment);

                    // Register endpoints for junction detection (scoped strictly by layer!)
                    ulong startNode = segment.StartNodeId;
                    ulong endNode = segment.EndNodeId;

                    var startKey = (startNode, segment.Layer);
                    if (!nodeJunctionRegistry.TryGetValue(startKey, out var startList))
                    {
                        startList = new List<CanonicalRoadSegment>();
                        nodeJunctionRegistry[startKey] = startList;
                    }
                    startList.Add(segment);

                    var endKey = (endNode, segment.Layer);
                    if (!nodeJunctionRegistry.TryGetValue(endKey, out var endList))
                    {
                        endList = new List<CanonicalRoadSegment>();
                        nodeJunctionRegistry[endKey] = endList;
                    }
                    endList.Add(segment);
                }
            }

            // 6. Build Canonical Junctions and Lane-to-Lane Turn Connections
            network.BuildIndexes();

            foreach (var kvp in nodeJunctionRegistry)
            {
                ulong nodeId = kvp.Key.nodeId;
                sbyte layer = kvp.Key.layer;
                var connectedSegs = kvp.Value;

                // A junction requires 2 or more connected segments sharing the same grade layer
                if (connectedSegs.Count < 2) continue;

                if (!rawNodes.TryGetValue(nodeId, out RawOsmNode juncNode)) continue;

                // Determine junction control type
                TrafficControlType ctrlType = TrafficControlType.Uncontrolled;
                if (juncNode.Tags.TryGetValue("highway", out string hwTag))
                {
                    if (hwTag.Equals("traffic_signals", StringComparison.OrdinalIgnoreCase))
                        ctrlType = TrafficControlType.TrafficSignal;
                    else if (hwTag.Equals("stop", StringComparison.OrdinalIgnoreCase))
                        ctrlType = TrafficControlType.Stop;
                    else if (hwTag.Equals("give_way", StringComparison.OrdinalIgnoreCase))
                        ctrlType = TrafficControlType.Yield;
                }

                CanonicalJunction junction = new CanonicalJunction
                {
                    JunctionId = nodeId,
                    OsmNodeId = nodeId,
                    Position = juncNode.LocalPosition,
                    Layer = layer,
                    ControlType = ctrlType,
                    SignalCycleTime = 60.0f
                };

                // Identify incoming and outgoing lanes for this junction
                List<CanonicalLane> incomingLanes = new List<CanonicalLane>();
                List<CanonicalLane> outgoingLanes = new List<CanonicalLane>();

                foreach (var seg in connectedSegs)
                {
                    if (!junction.ConnectedSegmentIds.Contains(seg.SegmentId))
                    {
                        junction.ConnectedSegmentIds.Add(seg.SegmentId);
                    }

                    // Forward lanes
                    foreach (var fwdLaneId in seg.ForwardLaneIds)
                    {
                        if (network.TryGetLane(fwdLaneId, out CanonicalLane fwdLane))
                        {
                            // If segment ends at this junction, forward lane is incoming
                            if (seg.EndNodeId == nodeId)
                            {
                                incomingLanes.Add(fwdLane);
                                junction.IncomingLaneIds.Add(fwdLane.LaneId);
                            }
                            // If segment starts at this junction, forward lane is outgoing
                            if (seg.StartNodeId == nodeId)
                            {
                                outgoingLanes.Add(fwdLane);
                                junction.OutgoingLaneIds.Add(fwdLane.LaneId);
                            }
                        }
                    }

                    // Backward lanes
                    foreach (var bwdLaneId in seg.BackwardLaneIds)
                    {
                        if (network.TryGetLane(bwdLaneId, out CanonicalLane bwdLane))
                        {
                            // Backward lanes travel from EndNode to StartNode!
                            // If segment starts at this junction, backward lane is incoming
                            if (seg.StartNodeId == nodeId)
                            {
                                incomingLanes.Add(bwdLane);
                                junction.IncomingLaneIds.Add(bwdLane.LaneId);
                            }
                            // If segment ends at this junction, backward lane is outgoing
                            if (seg.EndNodeId == nodeId)
                            {
                                outgoingLanes.Add(bwdLane);
                                junction.OutgoingLaneIds.Add(bwdLane.LaneId);
                            }
                        }
                    }
                }

                // Connect incoming lanes to legal outgoing lanes
                foreach (var inLane in incomingLanes)
                {
                    Vector3 inForward = inLane.ExitForward;

                    foreach (var outLane in outgoingLanes)
                    {
                        // Disallow immediate U-turns on same segment
                        if (inLane.ParentSegmentId == outLane.ParentSegmentId) continue;

                        // Check turn restriction relations (T-09)
                        bool isRestricted = false;
                        foreach (var restr in network.Restrictions)
                        {
                            if (restr.ViaNodeId == nodeId && restr.FromWayId == inLane.OsmWayId)
                            {
                                if (restr.IsBanned && restr.ToWayId == outLane.OsmWayId)
                                {
                                    isRestricted = true;
                                    break;
                                }
                                if (!restr.IsBanned && restr.ToWayId != outLane.OsmWayId)
                                {
                                    isRestricted = true;
                                    break;
                                }
                            }
                        }

                        if (isRestricted) continue;

                        // Check turn direction mask
                        Vector3 outForward = outLane.EntryForward;
                        float angle = Vector3.SignedAngle(inForward, outForward, Vector3.up);
                        TurnDirection maneuver = AngleToTurnDirection(angle);

                        // If turn:lanes mask is specified and does not allow this maneuver, skip
                        if (inLane.TurnMask != TurnDirection.None && inLane.TurnMask != TurnDirection.All)
                        {
                            if ((inLane.TurnMask & maneuver) == 0)
                            {
                                continue;
                            }
                        }

                        // Legal connection!
                        if (!inLane.SuccessorLaneIds.Contains(outLane.LaneId))
                        {
                            inLane.SuccessorLaneIds.Add(outLane.LaneId);
                        }
                        if (!outLane.PredecessorLaneIds.Contains(inLane.LaneId))
                        {
                            outLane.PredecessorLaneIds.Add(inLane.LaneId);
                        }

                        // Generate cubic connection curve through intersection
                        Vector3 p0 = inLane.ExitPosition;
                        Vector3 p3 = outLane.EntryPosition;
                        float dist = Vector3.Distance(p0, p3) * 0.4f;
                        Vector3 p1 = p0 + inForward * dist;
                        Vector3 p2 = p3 - outForward * dist;
                        Vector3[] curve = GenerateBezierCurve(p0, p1, p2, p3, 6);

                        junction.TurnConnections.Add(new LaneTurnConnection
                        {
                            ConnectionId = LaneTurnConnection.GenerateId(inLane.LaneId, outLane.LaneId),
                            FromLaneId = inLane.LaneId,
                            ToLaneId = outLane.LaneId,
                            TurnType = maneuver,
                            CurveGeometry = curve,
                            Length = ComputePolylineLength(curve)
                        });
                    }
                }

                network.Junctions.Add(junction);
            }

            // 7. Parse building ways (F-02)
            List<CanonicalBuilding> buildings = new List<CanonicalBuilding>();
            foreach (var rawWay in rawWays)
            {
                if (!rawWay.Tags.TryGetValue("building", out string bldType) || string.IsNullOrEmpty(bldType) || bldType.Equals("no", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (rawWay.NodeRefs == null || rawWay.NodeRefs.Count < 3) continue;

                var footprint = new List<Vector3>(rawWay.NodeRefs.Count);
                var nodeIds = new List<ulong>(rawWay.NodeRefs.Count);

                foreach (var refId in rawWay.NodeRefs)
                {
                    if (rawNodes.TryGetValue(refId, out RawOsmNode node))
                    {
                        footprint.Add(node.LocalPosition);
                        nodeIds.Add(refId);
                    }
                }

                if (footprint.Count < 3) continue;

                // Remove closing node if duplicate so polygon is a clean simple loop
                if (footprint.Count > 3 && Vector3.Distance(footprint[0], footprint[footprint.Count - 1]) < 0.1f)
                {
                    footprint.RemoveAt(footprint.Count - 1);
                    nodeIds.RemoveAt(nodeIds.Count - 1);
                }

                if (footprint.Count < 3) continue;

                float levels = 3.0f;
                if (rawWay.Tags.TryGetValue("building:levels", out string lvlStr) && float.TryParse(lvlStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pLvl) && pLvl > 0)
                {
                    levels = pLvl;
                }

                float height = levels * 3.5f;
                if (rawWay.Tags.TryGetValue("height", out string hStr) && float.TryParse(hStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pH) && pH > 0)
                {
                    height = pH;
                }

                string name = "";
                if (rawWay.Tags.TryGetValue("name", out string nVal)) name = nVal;
                else if (rawWay.Tags.TryGetValue("name:en", out string neVal)) name = neVal;
                else if (rawWay.Tags.TryGetValue("name:vi", out string nvVal)) name = nvVal;

                string roofShape = "flat";
                if (rawWay.Tags.TryGetValue("roof:shape", out string rVal)) roofShape = rVal;

                buildings.Add(new CanonicalBuilding
                {
                    OsmWayId = rawWay.Id,
                    Name = name,
                    BuildingType = bldType,
                    BuildingLevels = levels,
                    Height = height,
                    RoofShape = roofShape,
                    FootprintLocal = footprint.ToArray(),
                    OsmNodeIds = nodeIds.ToArray()
                });
            }

            network.Buildings = buildings;
            network.Metadata.BuildingCount = buildings.Count;

            network.BuildIndexes();
            return network;
        }

        private static float ComputeLateralOffset(int direction, int laneIndex, int laneCount, float laneWidth, OnewayType oneway, float totalWidth)
        {
            if (oneway == OnewayType.Forward)
            {
                // Leftmost is at -totalWidth / 2
                return -totalWidth * 0.5f + (laneIndex + 0.5f) * laneWidth;
            }
            if (oneway == OnewayType.Backward)
            {
                // One-way backward: lanes span [-totalWidth/2, +totalWidth/2]
                return -totalWidth * 0.5f + (laneIndex + 0.5f) * laneWidth;
            }

            // Two-way road: divider at 0
            if (direction > 0)
            {
                // Forward lanes to the right: positive offset
                return (laneIndex + 0.5f) * laneWidth;
            }
            else
            {
                // Backward lanes to the left: negative offset
                return -(laneIndex + 0.5f) * laneWidth;
            }
        }

        private static Vector3[] OffsetPolyline(Vector3[] polyline, float lateralOffset)
        {
            if (polyline == null || polyline.Length == 0) return Array.Empty<Vector3>();
            if (polyline.Length == 1 || Math.Abs(lateralOffset) < 1e-4f)
            {
                Vector3[] copy = new Vector3[polyline.Length];
                Array.Copy(polyline, copy, polyline.Length);
                return copy;
            }

            Vector3[] result = new Vector3[polyline.Length];
            for (int i = 0; i < polyline.Length; i++)
            {
                Vector3 forward;
                if (i == 0) forward = (polyline[1] - polyline[0]).normalized;
                else if (i == polyline.Length - 1) forward = (polyline[i] - polyline[i - 1]).normalized;
                else forward = (polyline[i + 1] - polyline[i - 1]).normalized;

                // Unity Left-Handed: Cross(Up, Forward) = Right
                Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
                result[i] = polyline[i] + right * lateralOffset;
            }

            return result;
        }

        private static Vector3[] GenerateBezierCurve(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, int segments)
        {
            Vector3[] pts = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                float u = 1f - t;
                pts[i] = u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
            }
            return pts;
        }

        private static float ComputePolylineLength(Vector3[] points)
        {
            if (points == null || points.Length < 2) return 0f;
            float sum = 0f;
            for (int i = 0; i < points.Length - 1; i++)
            {
                sum += Vector3.Distance(points[i], points[i + 1]);
            }
            return sum;
        }

        private static TurnDirection AngleToTurnDirection(float signedAngle)
        {
            if (signedAngle < -120f) return TurnDirection.SharpLeft;
            if (signedAngle < -45f) return TurnDirection.Left;
            if (signedAngle < -15f) return TurnDirection.SlightLeft;
            if (signedAngle <= 15f) return TurnDirection.Straight;
            if (signedAngle <= 45f) return TurnDirection.SlightRight;
            if (signedAngle <= 120f) return TurnDirection.Right;
            return TurnDirection.SharpRight;
        }

        private static double ParseDouble(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0;
            return double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0.0;
        }

        private static float ParseWidthValue(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0f;
            str = str.Trim().ToLowerInvariant().Replace("m", "");
            return float.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : 0.0f;
        }

        private static float ParseSpeedValue(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0f;
            str = str.Trim().ToLowerInvariant();

            if (str.EndsWith("mph"))
            {
                string num = str.Replace("mph", "").Trim();
                if (float.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out float mph))
                {
                    return (mph * 1.60934f) / 3.6f;
                }
            }

            str = str.Replace("km/h", "").Replace("kph", "").Trim();
            if (float.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out float kmh))
            {
                return kmh / 3.6f;
            }

            return 0.0f;
        }
    }
}
