using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Project.Map.Osm;

namespace Project.Map.Extraction
{
    /// <summary>
    /// Raw building polygon feature extracted from an <see cref="OsmRawDocument"/>.
    /// </summary>
    public class OsmBuildingFeature
    {
        public ulong OsmWayId;
        public sbyte Layer;
        public string Name = "";
        public string BuildingType = "yes";
        public float BuildingLevels = 3.0f;
        public float Height = 10.5f;
        public float MinHeight = 0.0f;
        public string RoofShape = "flat";
        public Vector3[] FootprintLocal;
        public ulong[] OsmNodeIds;
    }

    /// <summary>
    /// Extracts raw building footprints, height/levels, roof shape, and names from an <see cref="OsmRawDocument"/>.
    /// </summary>
    public static class OsmBuildingExtractor
    {
        public static List<OsmBuildingFeature> Extract(OsmRawDocument doc)
        {
            var buildings = new List<OsmBuildingFeature>();
            if (doc == null) return buildings;

            foreach (var rawWay in doc.Ways)
            {
                if (!rawWay.Tags.TryGetValue("building", out string bldType) ||
                    string.IsNullOrEmpty(bldType) ||
                    bldType.Equals("no", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (rawWay.NodeRefs == null || rawWay.NodeRefs.Count < 3) continue;

                var footprint = new List<Vector3>(rawWay.NodeRefs.Count);
                var nodeIds = new List<ulong>(rawWay.NodeRefs.Count);

                foreach (var refId in rawWay.NodeRefs)
                {
                    if (doc.Nodes.TryGetValue(refId, out RawOsmNode node))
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
                if (rawWay.Tags.TryGetValue("building:levels", out string lvlStr) &&
                    float.TryParse(lvlStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pLvl) &&
                    pLvl > 0)
                {
                    levels = pLvl;
                }

                float height = levels * 3.5f;
                if (rawWay.Tags.TryGetValue("height", out string hStr) &&
                    float.TryParse(hStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pH) &&
                    pH > 0)
                {
                    height = pH;
                }

                float minHeight = 0.0f;
                if (rawWay.Tags.TryGetValue("min_height", out string minHStr))
                {
                    float parsedMinH = OsmTagReader.ParseWidthValue(minHStr);
                    if (parsedMinH > 0f && height > parsedMinH + 0.5f)
                    {
                        minHeight = parsedMinH;
                    }
                }

                string name = OsmTagReader.ReadLocalizedName(rawWay.Tags, preferEnglish: true);

                string roofShape = "flat";
                if (rawWay.Tags.TryGetValue("roof:shape", out string rVal)) roofShape = rVal;

                buildings.Add(new OsmBuildingFeature
                {
                    OsmWayId = rawWay.Id,
                    Layer = OsmTagReader.ParseLayer(rawWay.Tags, out _, out _),
                    Name = name,
                    BuildingType = bldType,
                    BuildingLevels = levels,
                    Height = height,
                    MinHeight = minHeight,
                    RoofShape = roofShape,
                    FootprintLocal = footprint.ToArray(),
                    OsmNodeIds = nodeIds.ToArray()
                });
            }

            return buildings;
        }
    }
}
