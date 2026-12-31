using System;
using System.Collections.Generic;
using Project.Map.Osm;

namespace Project.Map.Extraction
{
    /// <summary>
    /// Raw turn restriction relation extracted from an <see cref="OsmRawDocument"/>.
    /// </summary>
    public class OsmRestrictionFeature
    {
        public ulong RelationId;
        public string RestrictionTag;
        public ulong FromWayId;
        public ulong ViaNodeId;
        public ulong ToWayId;
    }

    /// <summary>
    /// Extracts raw <c>type=restriction</c> relations from an <see cref="OsmRawDocument"/>.
    /// Has zero dependency on RoadNetwork domain types.
    /// </summary>
    public static class OsmRestrictionExtractor
    {
        public static List<OsmRestrictionFeature> Extract(OsmRawDocument doc)
        {
            var results = new List<OsmRestrictionFeature>();
            if (doc == null) return results;

            foreach (var rel in doc.Relations)
            {
                if (!rel.Tags.TryGetValue("type", out string relType) ||
                    !relType.Equals("restriction", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!rel.Tags.TryGetValue("restriction", out string restrVal) ||
                    string.IsNullOrEmpty(restrVal))
                {
                    continue;
                }

                ulong fromWay = 0;
                ulong viaNode = 0;
                ulong toWay = 0;

                foreach (var m in rel.Members)
                {
                    if (m.Type == "way" && m.Role == "from") fromWay = m.Ref;
                    else if (m.Type == "node" && m.Role == "via") viaNode = m.Ref;
                    else if (m.Type == "way" && m.Role == "to") toWay = m.Ref;
                }

                if (fromWay != 0 && toWay != 0 && viaNode != 0)
                {
                    results.Add(new OsmRestrictionFeature
                    {
                        RelationId = rel.Id,
                        RestrictionTag = restrVal,
                        FromWayId = fromWay,
                        ViaNodeId = viaNode,
                        ToWayId = toWay
                    });
                }
            }

            return results;
        }
    }
}
