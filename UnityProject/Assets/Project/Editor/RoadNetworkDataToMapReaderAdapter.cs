using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using UnityEngine;
using Project.Runtime.MapData;

[assembly: InternalsVisibleTo("Project.Tests.EditMode")]

namespace Project.Editor
{
    /// <summary>
    /// Bidirectional adapter between canonical RoadNetworkData and OSM2Unity MapReader / OSM XML (M3-01).
    /// Allows RoadNetworkData to be fed directly into legacy OSM2Unity systems or exported to standard OSM XML.
    /// </summary>
    public static class RoadNetworkDataToMapReaderAdapter
    {
        /// <summary>
        /// Converts canonical RoadNetworkData into an OSM XML formatted string.
        /// </summary>
        public static string ExportToOsmXml(RoadNetworkData data)
        {
            if (data == null) return "<osm version=\"0.6\"></osm>";

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<osm version=\"0.6\" generator=\"OSM2Unity_CanonicalAdapter\">");

            // 1. Bounds
            var bounds = data.Metadata.BoundingBoxLocal;
            double originLat = data.Metadata.OriginLatitude;
            double originLon = data.Metadata.OriginLongitude;

            // Approximate bounding lat/lon from origin
            double minLon = originLon - 0.01;
            double maxLon = originLon + 0.01;
            double minLat = originLat - 0.01;
            double maxLat = originLat + 0.01;

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  <bounds minlat=\"{0}\" minlon=\"{1}\" maxlat=\"{2}\" maxlon=\"{3}\"/>",
                minLat, minLon, maxLat, maxLon));

            // 2. Nodes
            var writtenNodes = new System.Collections.Generic.HashSet<ulong>();
            foreach (var segment in data.Segments)
            {
                if (segment.OsmNodeIds == null || segment.Polyline == null) continue;

                int count = Mathf.Min(segment.OsmNodeIds.Length, segment.Polyline.Length);
                for (int i = 0; i < count; i++)
                {
                    ulong nodeId = segment.OsmNodeIds[i];
                    if (writtenNodes.Add(nodeId))
                    {
                        Vector3 pos = segment.Polyline[i];
                        // Convert local X,Z back to approximate lat/lon
                        double nodeLat = originLat + (pos.z / 111320.0);
                        double nodeLon = originLon + (pos.x / (111320.0 * Mathf.Cos((float)(originLat * Mathf.Deg2Rad))));

                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  <node id=\"{0}\" lat=\"{1}\" lon=\"{2}\" version=\"1\"/>",
                            nodeId, nodeLat, nodeLon));
                    }
                }
            }

            if (data.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b.OsmNodeIds == null || b.FootprintLocal == null) continue;
                    int count = Mathf.Min(b.OsmNodeIds.Length, b.FootprintLocal.Length);
                    for (int i = 0; i < count; i++)
                    {
                        ulong nodeId = b.OsmNodeIds[i];
                        if (writtenNodes.Add(nodeId))
                        {
                            Vector3 pos = b.FootprintLocal[i];
                            double nodeLat = originLat + (pos.z / 111320.0);
                            double nodeLon = originLon + (pos.x / (111320.0 * Mathf.Cos((float)(originLat * Mathf.Deg2Rad))));
                            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                                "  <node id=\"{0}\" lat=\"{1}\" lon=\"{2}\" version=\"1\"/>",
                                nodeId, nodeLat, nodeLon));
                        }
                    }
                }
            }

            // 3. Ways
            foreach (var segment in data.Segments)
            {
                if (segment.OsmNodeIds == null || segment.OsmNodeIds.Length < 2) continue;

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  <way id=\"{0}\" version=\"1\">", segment.OsmWayId));

                foreach (var nodeId in segment.OsmNodeIds)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <nd ref=\"{0}\"/>", nodeId));
                }

                // Tags
                string highwayType = segment.RoadClass.ToString().ToLowerInvariant();
                sb.AppendLine($"    <tag k=\"highway\" v=\"{highwayType}\"/>");

                if (!string.IsNullOrEmpty(segment.RoadName))
                {
                    sb.AppendLine($"    <tag k=\"name\" v=\"{System.Security.SecurityElement.Escape(segment.RoadName)}\"/>");
                }

                if (segment.TotalLaneCount > 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"lanes\" v=\"{0}\"/>", segment.TotalLaneCount));
                }

                if (segment.TotalWidth > 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"width\" v=\"{0}\"/>", segment.TotalWidth));
                }

                if (segment.Oneway == OnewayType.Forward)
                {
                    sb.AppendLine("    <tag k=\"oneway\" v=\"yes\"/>");
                }
                else if (segment.Oneway == OnewayType.Backward)
                {
                    sb.AppendLine("    <tag k=\"oneway\" v=\"-1\"/>");
                }

                if (segment.Layer != 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"layer\" v=\"{0}\"/>", segment.Layer));
                }

                if (segment.IsBridge)
                {
                    sb.AppendLine("    <tag k=\"bridge\" v=\"yes\"/>");
                }

                sb.AppendLine("  </way>");
            }

            // 4. Buildings (F-02)
            if (data.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b.OsmNodeIds == null || b.OsmNodeIds.Length < 3) continue;

                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  <way id=\"{0}\" version=\"1\">", b.OsmWayId));

                    foreach (var nodeId in b.OsmNodeIds)
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "    <nd ref=\"{0}\"/>", nodeId));
                    }

                    // Ensure closed polygon
                    if (b.OsmNodeIds.Length > 0 && b.OsmNodeIds[0] != b.OsmNodeIds[b.OsmNodeIds.Length - 1])
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "    <nd ref=\"{0}\"/>", b.OsmNodeIds[0]));
                    }

                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"building\" v=\"{0}\"/>", string.IsNullOrEmpty(b.BuildingType) ? "yes" : b.BuildingType));

                    if (!string.IsNullOrEmpty(b.Name))
                    {
                        sb.AppendLine($"    <tag k=\"name\" v=\"{System.Security.SecurityElement.Escape(b.Name)}\"/>");
                    }

                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"building:levels\" v=\"{0}\"/>", b.BuildingLevels));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    <tag k=\"height\" v=\"{0}\"/>", b.Height));

                    if (!string.IsNullOrEmpty(b.RoofShape))
                    {
                        sb.AppendLine($"    <tag k=\"roof:shape\" v=\"{b.RoofShape}\"/>");
                    }

                    sb.AppendLine("  </way>");
                }
            }

            sb.AppendLine("</osm>");
            return sb.ToString();
        }

        /// <summary>
        /// Populates an OSM2Unity MapReader instance from canonical RoadNetworkData.
        /// </summary>
        internal static MapReader CreateMapReader(RoadNetworkData data)
        {
            string xml = ExportToOsmXml(data);

            var mapReader = new MapReader();
            mapReader.nodes = new System.Collections.Generic.Dictionary<ulong, OsmNode>();
            mapReader.ways = new System.Collections.Generic.List<OsmWay>();
            mapReader.relations = new System.Collections.Generic.List<OsmRelation>();

            var doc = new XmlDocument();
            doc.LoadXml(xml);

            var boundsNode = doc.SelectSingleNode("/osm/bounds");
            if (boundsNode != null)
            {
                mapReader.bounds = new OsmBounds(boundsNode);
            }

            var nodeNodes = doc.SelectNodes("/osm/node");
            if (nodeNodes != null)
            {
                foreach (XmlNode n in nodeNodes)
                {
                    var osmNode = new OsmNode(n);
                    mapReader.nodes[osmNode.ID] = osmNode;
                }
            }

            var wayNodes = doc.SelectNodes("/osm/way");
            if (wayNodes != null)
            {
                foreach (XmlNode w in wayNodes)
                {
                    var osmWay = new OsmWay(w);
                    mapReader.ways.Add(osmWay);
                }
            }

            return mapReader;
        }
    }
}
