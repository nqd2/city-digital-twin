using System;
using System.IO;
using System.Xml;
using UnityEngine;
using Project.Foundation.Spatial;

namespace Project.Map.Osm
{
    /// <summary>
    /// Streaming XML reader that parses raw OpenStreetMap XML into an <see cref="OsmRawDocument"/>
    /// and projects all node coordinates into local Unity metric space.
    /// </summary>
    public static class OsmXmlReader
    {
        public static OsmRawDocument Read(string osmXml, GeoAreaRequest? request = null)
        {
            return Read(osmXml, request, worldOrigin: null);
        }

        /// <summary>
        /// Parses raw OpenStreetMap XML and projects all nodes using <paramref name="worldOrigin"/>
        /// when provided, ensuring streamed tiles share a single world metric coordinate frame.
        /// </summary>
        public static OsmRawDocument Read(string osmXml, GeoAreaRequest? request, CoordinateTransform worldOrigin)
        {
            if (string.IsNullOrEmpty(osmXml))
            {
                throw new ArgumentException("OSM XML content cannot be null or empty.", nameof(osmXml));
            }

            var doc = new OsmRawDocument();

            double originLat = 0.0;
            double originLon = 0.0;
            bool originFound = false;

            if (request.HasValue)
            {
                originLat = request.Value.Latitude;
                originLon = request.Value.Longitude;
                originFound = true;
            }

            bool hasFirstNode = false;
            double firstNodeLat = 0.0;
            double firstNodeLon = 0.0;

            var settings = new XmlReaderSettings
            {
                IgnoreComments = true,
                IgnoreWhitespace = true,
                DtdProcessing = DtdProcessing.Ignore
            };

            using (var stringReader = new StringReader(osmXml))
            using (var reader = XmlReader.Create(stringReader, settings))
            {
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;

                    switch (reader.Name)
                    {
                        case "bounds":
                            if (!originFound)
                            {
                                double minLat = OsmTagReader.ParseDouble(reader.GetAttribute("minlat"));
                                double maxLat = OsmTagReader.ParseDouble(reader.GetAttribute("maxlat"));
                                double minLon = OsmTagReader.ParseDouble(reader.GetAttribute("minlon"));
                                double maxLon = OsmTagReader.ParseDouble(reader.GetAttribute("maxlon"));
                                originLat = (minLat + maxLat) * 0.5;
                                originLon = (minLon + maxLon) * 0.5;
                                originFound = true;
                            }
                            break;

                        case "node":
                        {
                            var node = ReadNode(reader);
                            if (node != null)
                            {
                                if (!hasFirstNode)
                                {
                                    hasFirstNode = true;
                                    firstNodeLat = node.Latitude;
                                    firstNodeLon = node.Longitude;
                                }
                                doc.Nodes[node.Id] = node;
                            }
                            break;
                        }

                        case "way":
                        {
                            var way = ReadWay(reader);
                            if (way != null)
                            {
                                doc.Ways.Add(way);
                                doc.WayMap[way.Id] = way;
                            }
                            break;
                        }

                        case "relation":
                        {
                            var rel = ReadRelation(reader);
                            if (rel != null)
                            {
                                doc.Relations.Add(rel);
                            }
                            break;
                        }
                    }
                }
            }

            // Fallback origin from first node if bounds missing
            if (!originFound && hasFirstNode)
            {
                originLat = firstNodeLat;
                originLon = firstNodeLon;
            }

            // Initialize CoordinateTransform with double precision and project all nodes
            CoordinateTransform transform = worldOrigin ?? new CoordinateTransform(originLat, originLon);
            doc.OriginLatitude = transform.OriginLatitude;
            doc.OriginLongitude = transform.OriginLongitude;
            doc.ScaleCorrectionFactor = transform.ScaleCorrectionFactor;

            Bounds localBounds = new Bounds(Vector3.zero, Vector3.zero);
            bool boundsInitialized = false;
            foreach (var kvp in doc.Nodes)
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
            doc.LocalBounds = localBounds;

            ClassifyMultipolygons(doc);

            return doc;
        }

        private static RawOsmNode ReadNode(XmlReader reader)
        {
            string idStr = reader.GetAttribute("id");
            if (string.IsNullOrEmpty(idStr)) return null;

            var rawNode = new RawOsmNode
            {
                Id = ulong.Parse(idStr),
                Latitude = OsmTagReader.ParseDouble(reader.GetAttribute("lat")),
                Longitude = OsmTagReader.ParseDouble(reader.GetAttribute("lon"))
            };

            if (!reader.IsEmptyElement)
            {
                int depth = reader.Depth;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.Name == "node")
                        break;

                    if (reader.NodeType == XmlNodeType.Element && reader.Name == "tag")
                    {
                        string k = reader.GetAttribute("k");
                        string v = reader.GetAttribute("v");
                        if (k != null && v != null) rawNode.Tags[k] = v;
                    }
                }
            }

            return rawNode;
        }

        private static RawOsmWay ReadWay(XmlReader reader)
        {
            string idStr = reader.GetAttribute("id");
            if (string.IsNullOrEmpty(idStr)) return null;

            var rawWay = new RawOsmWay { Id = ulong.Parse(idStr) };

            if (!reader.IsEmptyElement)
            {
                int depth = reader.Depth;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.Name == "way")
                        break;

                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        if (reader.Name == "nd")
                        {
                            if (ulong.TryParse(reader.GetAttribute("ref"), out ulong refId))
                            {
                                rawWay.NodeRefs.Add(refId);
                            }
                        }
                        else if (reader.Name == "tag")
                        {
                            string k = reader.GetAttribute("k");
                            string v = reader.GetAttribute("v");
                            if (k != null && v != null) rawWay.Tags[k] = v;
                        }
                    }
                }
            }

            return rawWay;
        }

        private static RawOsmRelation ReadRelation(XmlReader reader)
        {
            string idStr = reader.GetAttribute("id");
            if (string.IsNullOrEmpty(idStr)) return null;

            var rel = new RawOsmRelation { Id = ulong.Parse(idStr) };

            if (!reader.IsEmptyElement)
            {
                int depth = reader.Depth;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.Name == "relation")
                        break;

                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        if (reader.Name == "member")
                        {
                            string mType = reader.GetAttribute("type") ?? "";
                            string mRole = reader.GetAttribute("role") ?? "";
                            if (ulong.TryParse(reader.GetAttribute("ref"), out ulong mRef))
                            {
                                rel.Members.Add(new RawOsmRelationMember { Type = mType, Ref = mRef, Role = mRole });
                            }
                        }
                        else if (reader.Name == "tag")
                        {
                            string k = reader.GetAttribute("k");
                            string v = reader.GetAttribute("v");
                            if (k != null && v != null) rel.Tags[k] = v;
                        }
                    }
                }
            }

            return rel;
        }

        private static void ClassifyMultipolygons(OsmRawDocument doc)
        {
            foreach (var relObj in doc.Relations)
            {
                if (!relObj.Tags.TryGetValue("type", out string mType)) continue;
                if (!mType.Equals("multipolygon", StringComparison.OrdinalIgnoreCase) &&
                    !mType.Equals("building", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                doc.Multipolygons.Add(relObj);

                // Propagate building tags to simple single-outer member way (existing F-02 path)
                if (relObj.Tags.ContainsKey("building"))
                {
                    foreach (var m in relObj.Members)
                    {
                        if (m.Type == "way" && m.Role == "outer" && doc.WayMap.TryGetValue(m.Ref, out var outerWay) && !outerWay.Tags.ContainsKey("building"))
                        {
                            foreach (var kvp in relObj.Tags)
                            {
                                if (!outerWay.Tags.ContainsKey(kvp.Key)) outerWay.Tags[kvp.Key] = kvp.Value;
                            }
                            break;
                        }
                    }
                }
            }
        }
    }
}
