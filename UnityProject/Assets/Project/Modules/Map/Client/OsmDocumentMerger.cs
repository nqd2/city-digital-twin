using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace Project.Map.Client
{
    /// <summary>
    /// Merges multiple tiled OSM XML documents into a single XML document with element ID deduplication.
    /// </summary>
    internal static class OsmDocumentMerger
    {
        /// <summary>
        /// Merges several OSM XML documents into one, de-duplicating nodes/ways/relations by ID
        /// (elements shared across tile borders appear in more than one tile).
        /// </summary>
        public static string MergeOsmDocuments(IList<string> documents, double minLon, double minLat, double maxLon, double maxLat)
        {
            var merged = new XmlDocument();
            merged.AppendChild(merged.CreateXmlDeclaration("1.0", "UTF-8", null));
            XmlElement root = merged.CreateElement("osm");
            root.SetAttribute("version", "0.6");
            root.SetAttribute("generator", "OSM2Unity OverpassClient tile merge");
            root.SetAttribute("copyright", "OpenStreetMap and contributors");
            root.SetAttribute("license", "http://opendatacommons.org/licenses/odbl/1-0/");
            merged.AppendChild(root);

            XmlElement bounds = merged.CreateElement("bounds");
            bounds.SetAttribute("minlat", minLat.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("minlon", minLon.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("maxlat", maxLat.ToString("F7", CultureInfo.InvariantCulture));
            bounds.SetAttribute("maxlon", maxLon.ToString("F7", CultureInfo.InvariantCulture));
            root.AppendChild(bounds);

            var seen = new HashSet<string>();
            var buckets = new Dictionary<string, List<XmlNode>>
            {
                { "node", new List<XmlNode>() },
                { "way", new List<XmlNode>() },
                { "relation", new List<XmlNode>() }
            };

            foreach (string xml in documents)
            {
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                XmlNode osm = doc.SelectSingleNode("/osm");
                if (osm == null) continue;

                foreach (XmlNode child in osm.ChildNodes)
                {
                    if (child.NodeType != XmlNodeType.Element) continue;
                    if (!buckets.TryGetValue(child.Name, out var list)) continue;

                    string id = child.Attributes?["id"]?.Value;
                    if (id == null || !seen.Add(child.Name + ":" + id)) continue;

                    list.Add(merged.ImportNode(child, true));
                }
            }

            foreach (string kind in new[] { "node", "way", "relation" })
            {
                foreach (XmlNode n in buckets[kind]) root.AppendChild(n);
            }

            return merged.OuterXml;
        }
    }
}
