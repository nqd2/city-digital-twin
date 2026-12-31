using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Map.Osm;

namespace Project.Map.Extraction
{
    public enum OsmWaterKind : byte
    {
        Lake = 0,
        Pond = 1,
        River = 2,
        Canal = 3,
        Stream = 4,
        Drain = 5,
        Reservoir = 6,
        Basin = 7
    }

    public enum OsmLandAreaKind : byte
    {
        Park = 0,
        Garden = 1,
        Grass = 2,
        Forest = 3,
        Flowerbed = 4,
        Playground = 5,
        Square = 6,
        Parking = 7,
        RoadArea = 8,
        Campus = 9,
        ResidentialBlock = 10,
        Commercial = 11,
        Industrial = 12,
        Sports = 13
    }

    public enum OsmTreeLeafKind : byte
    {
        Unknown = 0,
        Broadleaved = 1,
        Needleleaved = 2,
        Palm = 3
    }

    public class OsmWaterFeature
    {
        public ulong OsmId;
        public string Name = "";
        public OsmWaterKind Kind = OsmWaterKind.Lake;
        public bool IsArea = true;
        public float Width = 8.0f;
        public Vector3[] OuterPolygonLocal = Array.Empty<Vector3>();
        public List<Vector3[]> InnerHoles = new List<Vector3[]>();
        public Vector3[] CenterlineLocal = Array.Empty<Vector3>();
    }

    public class OsmLandAreaFeature
    {
        public ulong OsmId;
        public string Name = "";
        public OsmLandAreaKind Kind = OsmLandAreaKind.Park;
        public Vector3[] OuterPolygonLocal = Array.Empty<Vector3>();
        public List<Vector3[]> InnerHoles = new List<Vector3[]>();
    }

    public class OsmTreeFeature
    {
        public ulong OsmNodeId;
        public Vector3 Position;
        public float HeightMeters = 7.5f;
        public float CanopyRadius = 3.2f;
        public OsmTreeLeafKind LeafKind = OsmTreeLeafKind.Broadleaved;
        public int Seed;
    }

    public class OsmEnvironmentFeatures
    {
        public List<OsmWaterFeature> WaterBodies = new List<OsmWaterFeature>();
        public List<OsmLandAreaFeature> LandAreas = new List<OsmLandAreaFeature>();
        public List<OsmTreeFeature> Trees = new List<OsmTreeFeature>();
    }

    /// <summary>
    /// Extracts water bodies, urban land-use / park / plaza areas, and individual/row trees
    /// from an <see cref="OsmRawDocument"/> into Map-level DTOs (zero dependency on RoadNetwork).
    /// </summary>
    public static class OsmEnvironmentExtractor
    {
        public static OsmEnvironmentFeatures Extract(OsmRawDocument doc)
        {
            var features = new OsmEnvironmentFeatures();
            if (doc == null) return features;

            var consumedWaterWays = new HashSet<ulong>();
            var consumedLandWays = new HashSet<ulong>();

            // 1. Multipolygon relations (lakes with islands like Hoan Kiem, riverbanks, parks, forests)
            foreach (var rel in doc.Multipolygons)
            {
                if (TryClassifyWater(rel.Tags, out OsmWaterKind waterKind))
                {
                    var outerLoops = OsmGeometryStitcher.StitchRoleLoops(rel, "outer", doc.Nodes, doc.WayMap, consumedWaterWays);
                    var innerLoops = OsmGeometryStitcher.StitchRoleLoops(rel, "inner", doc.Nodes, doc.WayMap, consumedWaterWays);
                    if (outerLoops.Count > 0)
                    {
                        string name = OsmTagReader.ReadLocalizedName(rel.Tags);
                        for (int i = 0; i < outerLoops.Count; i++)
                        {
                            var wb = new OsmWaterFeature
                            {
                                OsmId = rel.Id,
                                Name = name,
                                Kind = waterKind,
                                IsArea = true,
                                OuterPolygonLocal = outerLoops[i]
                            };
                            if (i == 0)
                            {
                                foreach (var hole in innerLoops)
                                    wb.InnerHoles.Add(hole);
                            }
                            else
                            {
                                foreach (var hole in innerLoops)
                                {
                                    if (hole.Length > 0 && OsmGeometryStitcher.IsPointInPolygonXZ(hole[0], outerLoops[i]))
                                        wb.InnerHoles.Add(hole);
                                }
                            }
                            features.WaterBodies.Add(wb);
                        }
                    }
                    continue;
                }

                if (TryClassifyLandArea(rel.Tags, isClosedOrArea: true, out OsmLandAreaKind landKind))
                {
                    var outerLoops = OsmGeometryStitcher.StitchRoleLoops(rel, "outer", doc.Nodes, doc.WayMap, consumedLandWays);
                    var innerLoops = OsmGeometryStitcher.StitchRoleLoops(rel, "inner", doc.Nodes, doc.WayMap, consumedLandWays);
                    if (outerLoops.Count > 0)
                    {
                        string name = OsmTagReader.ReadLocalizedName(rel.Tags);
                        for (int i = 0; i < outerLoops.Count; i++)
                        {
                            var area = new OsmLandAreaFeature
                            {
                                OsmId = rel.Id,
                                Name = name,
                                Kind = landKind,
                                OuterPolygonLocal = outerLoops[i]
                            };
                            foreach (var hole in innerLoops)
                            {
                                if (outerLoops.Count == 1 || (hole.Length > 0 && OsmGeometryStitcher.IsPointInPolygonXZ(hole[0], outerLoops[i])))
                                    area.InnerHoles.Add(hole);
                            }
                            features.LandAreas.Add(area);
                        }
                    }
                }
            }

            // 2. Standalone Ways (lakes, ponds, linear rivers/canals, parks, grass, squares, parking, tree rows)
            foreach (var rawWay in doc.Ways)
            {
                if (rawWay.NodeRefs == null || rawWay.NodeRefs.Count < 2) continue;

                // Skip buildings (handled by OsmBuildingExtractor)
                if (rawWay.Tags.TryGetValue("building", out string bld) && !string.IsNullOrEmpty(bld) && !bld.Equals("no", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Water ways (both closed areas and linear channels)
                if (!consumedWaterWays.Contains(rawWay.Id) && TryClassifyWater(rawWay.Tags, out OsmWaterKind wKind))
                {
                    bool isClosed = rawWay.NodeRefs.Count >= 4 && rawWay.NodeRefs[0] == rawWay.NodeRefs[rawWay.NodeRefs.Count - 1];
                    bool explicitArea = (rawWay.Tags.TryGetValue("area", out string aVal) && aVal.Equals("yes", StringComparison.OrdinalIgnoreCase))
                        || wKind == OsmWaterKind.Lake || wKind == OsmWaterKind.Pond || wKind == OsmWaterKind.Reservoir || wKind == OsmWaterKind.Basin
                        || (rawWay.Tags.TryGetValue("waterway", out string ww) && ww.Equals("riverbank", StringComparison.OrdinalIgnoreCase))
                        || (rawWay.Tags.TryGetValue("natural", out string nat) && nat.Equals("water", StringComparison.OrdinalIgnoreCase));

                    if (isClosed && explicitArea)
                    {
                        Vector3[] poly = OsmGeometryStitcher.ExtractPolygonRing(rawWay.NodeRefs, doc.Nodes);
                        if (poly != null && Mathf.Abs(OsmGeometryStitcher.SignedAreaXZ(poly)) >= 2.0f)
                        {
                            features.WaterBodies.Add(new OsmWaterFeature
                            {
                                OsmId = rawWay.Id,
                                Name = OsmTagReader.ReadLocalizedName(rawWay.Tags),
                                Kind = wKind,
                                IsArea = true,
                                OuterPolygonLocal = poly
                            });
                        }
                    }
                    else if (!explicitArea)
                    {
                        Vector3[] line = OsmGeometryStitcher.ExtractPolyline(rawWay.NodeRefs, doc.Nodes);
                        if (line != null && line.Length >= 2)
                        {
                            float width = 0f;
                            if (rawWay.Tags.TryGetValue("width", out string wStr))
                                width = OsmTagReader.ParseWidthValue(wStr);
                            if (width <= 0.5f)
                                width = GetDefaultWaterwayWidth(wKind);

                            features.WaterBodies.Add(new OsmWaterFeature
                            {
                                OsmId = rawWay.Id,
                                Name = OsmTagReader.ReadLocalizedName(rawWay.Tags),
                                Kind = wKind,
                                IsArea = false,
                                Width = Mathf.Clamp(width, 1.5f, 80f),
                                CenterlineLocal = line
                            });
                        }
                    }
                    continue;
                }

                // Land areas (parks, grass, flowerbeds, squares, parking, area:highway)
                bool isClosedLoop = rawWay.NodeRefs.Count >= 4 && rawWay.NodeRefs[0] == rawWay.NodeRefs[rawWay.NodeRefs.Count - 1];
                if (!consumedLandWays.Contains(rawWay.Id) && isClosedLoop &&
                    TryClassifyLandArea(rawWay.Tags, isClosedOrArea: true, out OsmLandAreaKind lKind))
                {
                    Vector3[] poly = OsmGeometryStitcher.ExtractPolygonRing(rawWay.NodeRefs, doc.Nodes);
                    if (poly != null && Mathf.Abs(OsmGeometryStitcher.SignedAreaXZ(poly)) >= 2.0f)
                    {
                        features.LandAreas.Add(new OsmLandAreaFeature
                        {
                            OsmId = rawWay.Id,
                            Name = OsmTagReader.ReadLocalizedName(rawWay.Tags),
                            Kind = lKind,
                            OuterPolygonLocal = poly
                        });
                    }
                    continue;
                }

                // Tree rows (way["natural"="tree_row"]) -> sample trees every 7.5 m
                if (rawWay.Tags.TryGetValue("natural", out string natTag) && natTag.Equals("tree_row", StringComparison.OrdinalIgnoreCase))
                {
                    Vector3[] rowLine = OsmGeometryStitcher.ExtractPolyline(rawWay.NodeRefs, doc.Nodes);
                    if (rowLine != null && rowLine.Length >= 2)
                    {
                        SampleTreeRow(rowLine, rawWay.Id, features.Trees);
                    }
                }
            }

            // 3. Individual OSM Trees (node["natural"="tree"])
            foreach (var kvp in doc.Nodes)
            {
                var n = kvp.Value;
                if (n.Tags.TryGetValue("natural", out string nat) && nat.Equals("tree", StringComparison.OrdinalIgnoreCase))
                {
                    features.Trees.Add(BuildTreeFeature(n.Id, n.LocalPosition, n.Tags));
                }
            }

            return features;
        }

        public static bool TryClassifyWater(Dictionary<string, string> tags, out OsmWaterKind kind)
        {
            kind = OsmWaterKind.Lake;
            if (tags == null) return false;

            if (tags.TryGetValue("natural", out string nat) && nat.Equals("water", StringComparison.OrdinalIgnoreCase))
            {
                if (tags.TryGetValue("water", out string wVal))
                {
                    switch (wVal.Trim().ToLowerInvariant())
                    {
                        case "pond": kind = OsmWaterKind.Pond; return true;
                        case "river": kind = OsmWaterKind.River; return true;
                        case "canal": kind = OsmWaterKind.Canal; return true;
                        case "stream": kind = OsmWaterKind.Stream; return true;
                        case "reservoir": kind = OsmWaterKind.Reservoir; return true;
                        case "basin": kind = OsmWaterKind.Basin; return true;
                        default: kind = OsmWaterKind.Lake; return true;
                    }
                }
                kind = OsmWaterKind.Lake;
                return true;
            }

            if (tags.TryGetValue("waterway", out string ww) && !string.IsNullOrEmpty(ww))
            {
                switch (ww.Trim().ToLowerInvariant())
                {
                    case "riverbank": kind = OsmWaterKind.River; return true;
                    case "river": kind = OsmWaterKind.River; return true;
                    case "canal": kind = OsmWaterKind.Canal; return true;
                    case "stream": kind = OsmWaterKind.Stream; return true;
                    case "drain":
                    case "ditch": kind = OsmWaterKind.Drain; return true;
                }
            }

            if (tags.TryGetValue("landuse", out string lu))
            {
                if (lu.Equals("reservoir", StringComparison.OrdinalIgnoreCase)) { kind = OsmWaterKind.Reservoir; return true; }
                if (lu.Equals("basin", StringComparison.OrdinalIgnoreCase)) { kind = OsmWaterKind.Basin; return true; }
            }

            return false;
        }

        public static float GetDefaultWaterwayWidth(OsmWaterKind kind)
        {
            switch (kind)
            {
                case OsmWaterKind.River: return 18.0f;
                case OsmWaterKind.Canal: return 8.0f;
                case OsmWaterKind.Stream: return 4.0f;
                case OsmWaterKind.Drain: return 2.0f;
                default: return 6.0f;
            }
        }

        public static bool TryClassifyLandArea(Dictionary<string, string> tags, bool isClosedOrArea, out OsmLandAreaKind kind)
        {
            kind = OsmLandAreaKind.Park;
            if (tags == null || !isClosedOrArea) return false;

            // Never classify a 3D building footprint as a flat open land area
            if (tags.ContainsKey("building")) return false;

            if (tags.TryGetValue("leisure", out string lei))
            {
                switch (lei.Trim().ToLowerInvariant())
                {
                    case "park":
                    case "nature_reserve":
                        kind = OsmLandAreaKind.Park; return true;
                    case "garden":
                        kind = OsmLandAreaKind.Garden; return true;
                    case "playground":
                        kind = OsmLandAreaKind.Playground; return true;
                    case "pitch":
                    case "stadium":
                    case "sports_centre":
                    case "track":
                    case "recreation_ground":
                    case "swimming_pool":
                        kind = OsmLandAreaKind.Sports; return true;
                }
            }

            if (tags.TryGetValue("amenity", out string am))
            {
                switch (am.Trim().ToLowerInvariant())
                {
                    case "parking":
                    case "bicycle_parking":
                    case "motorcycle_parking":
                    case "bus_station":
                    case "taxi":
                    case "fuel":
                        kind = OsmLandAreaKind.Parking; return true;
                    case "university":
                    case "college":
                    case "school":
                    case "kindergarten":
                    case "hospital":
                    case "clinic":
                    case "police":
                    case "courthouse":
                    case "townhall":
                    case "community_centre":
                    case "place_of_worship":
                    case "embassy":
                    case "research_institute":
                    case "public_building":
                    case "post_office":
                    case "library":
                    case "arts_centre":
                    case "theatre":
                    case "marketplace":
                        kind = OsmLandAreaKind.Campus; return true;
                }
            }

            if (tags.TryGetValue("landuse", out string lu))
            {
                string l = lu.Trim().ToLowerInvariant();
                switch (l)
                {
                    case "grass":
                    case "meadow":
                    case "village_green":
                    case "farmland":
                    case "orchard":
                    case "cemetery":
                        kind = OsmLandAreaKind.Grass; return true;
                    case "forest":
                    case "wood":
                        kind = OsmLandAreaKind.Forest; return true;
                    case "flowerbed":
                        kind = OsmLandAreaKind.Flowerbed; return true;
                    case "recreation_ground":
                        kind = OsmLandAreaKind.Sports; return true;
                    case "institutional":
                    case "education":
                    case "religious":
                    case "military":
                    case "government":
                        kind = OsmLandAreaKind.Campus; return true;
                    case "commercial":
                    case "retail":
                        kind = OsmLandAreaKind.Commercial; return true;
                    case "industrial":
                    case "construction":
                    case "brownfield":
                    case "railway":
                    case "garages":
                    case "depot":
                    case "warehouse":
                        kind = OsmLandAreaKind.Industrial; return true;
                    case "residential":
                    case "allotments":
                        kind = OsmLandAreaKind.ResidentialBlock; return true;
                    case "reservoir":
                    case "basin":
                        return false; // Already handled by TryClassifyWater
                    default:
                        kind = OsmLandAreaKind.ResidentialBlock; return true;
                }
            }

            if (tags.TryGetValue("natural", out string nat))
            {
                switch (nat.Trim().ToLowerInvariant())
                {
                    case "wood":
                    case "scrub":
                        kind = OsmLandAreaKind.Forest; return true;
                    case "grassland":
                    case "heath":
                        kind = OsmLandAreaKind.Grass; return true;
                    case "sand":
                    case "beach":
                        kind = OsmLandAreaKind.Playground; return true;
                }
            }

            if (tags.TryGetValue("place", out string pl) && pl.Equals("square", StringComparison.OrdinalIgnoreCase))
            {
                kind = OsmLandAreaKind.Square;
                return true;
            }

            if (tags.TryGetValue("highway", out string hw) &&
                tags.TryGetValue("area", out string areaVal) &&
                areaVal.Equals("yes", StringComparison.OrdinalIgnoreCase) &&
                (hw.Equals("pedestrian", StringComparison.OrdinalIgnoreCase) || hw.Equals("footway", StringComparison.OrdinalIgnoreCase)))
            {
                kind = OsmLandAreaKind.Square;
                return true;
            }

            if (tags.TryGetValue("area:highway", out string ahw))
            {
                kind = ahw.Equals("traffic_island", StringComparison.OrdinalIgnoreCase)
                    ? OsmLandAreaKind.Square
                    : OsmLandAreaKind.RoadArea;
                return true;
            }

            return false;
        }

        public static OsmTreeFeature BuildTreeFeature(ulong id, Vector3 pos, Dictionary<string, string> tags)
        {
            int seed = (int)((id * 2654435761UL) & 0x7FFFFFFFUL);
            float rand01 = (seed % 1000) / 999.0f;

            float height = 6.2f + rand01 * 4.5f;
            if (tags != null && tags.TryGetValue("height", out string hStr))
            {
                float parsed = OsmTagReader.ParseWidthValue(hStr);
                if (parsed >= 1.5f) height = Mathf.Clamp(parsed, 2.0f, 22.0f);
            }

            float radius = Mathf.Clamp(height * 0.42f, 1.4f, 6.5f);
            if (tags != null && tags.TryGetValue("diameter_crown", out string dcStr))
            {
                float crown = OsmTagReader.ParseWidthValue(dcStr);
                if (crown >= 1.0f) radius = Mathf.Clamp(crown * 0.5f, 1.0f, 7.0f);
            }

            OsmTreeLeafKind leaf = OsmTreeLeafKind.Broadleaved;
            if (tags != null && tags.TryGetValue("leaf_type", out string lt))
            {
                if (lt.Equals("needleleaved", StringComparison.OrdinalIgnoreCase)) leaf = OsmTreeLeafKind.Needleleaved;
                else if (lt.Equals("palm", StringComparison.OrdinalIgnoreCase)) leaf = OsmTreeLeafKind.Palm;
            }

            return new OsmTreeFeature
            {
                OsmNodeId = id,
                Position = pos,
                HeightMeters = height,
                CanopyRadius = radius,
                LeafKind = leaf,
                Seed = seed
            };
        }

        public static void SampleTreeRow(Vector3[] rowLine, ulong wayId, List<OsmTreeFeature> trees)
        {
            const float spacing = 7.5f;
            float accum = 0f;
            int idx = 0;

            trees.Add(BuildTreeFeature(wayId * 1000UL + (ulong)(idx++), rowLine[0], null));
            for (int i = 1; i < rowLine.Length; i++)
            {
                Vector3 a = rowLine[i - 1];
                Vector3 b = rowLine[i];
                float len = Vector3.Distance(a, b);
                if (len < 0.1f) continue;

                float d = spacing - accum;
                while (d <= len)
                {
                    Vector3 p = Vector3.Lerp(a, b, d / len);
                    trees.Add(BuildTreeFeature(wayId * 1000UL + (ulong)(idx++), p, null));
                    d += spacing;
                }
                accum = len - (d - spacing);
            }
        }
    }
}
