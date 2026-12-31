using Project.Map.Extraction;
using Project.RoadNetwork;

namespace Project.Import.Osm
{
    /// <summary>
    /// Maps extracted OSM water bodies, land areas, and trees into canonical <see cref="RoadNetworkData"/> collections.
    /// </summary>
    public static class OsmEnvironmentMapper
    {
        public static void MapEnvironment(OsmEnvironmentFeatures env, RoadNetworkData network)
        {
            if (env == null || network == null) return;

            foreach (var w in env.WaterBodies)
            {
                var wb = new CanonicalWaterBody
                {
                    OsmId = w.OsmId,
                    Name = w.Name,
                    Kind = MapWaterKind(w.Kind),
                    IsArea = w.IsArea,
                    Width = w.Width,
                    OuterPolygonLocal = w.OuterPolygonLocal,
                    CenterlineLocal = w.CenterlineLocal
                };
                foreach (var hole in w.InnerHoles)
                {
                    wb.InnerHoles.Add(new PolygonRing(hole));
                }
                network.WaterBodies.Add(wb);
            }

            foreach (var a in env.LandAreas)
            {
                var area = new CanonicalLandArea
                {
                    OsmId = a.OsmId,
                    Name = a.Name,
                    Kind = MapLandAreaKind(a.Kind),
                    OuterPolygonLocal = a.OuterPolygonLocal
                };
                foreach (var hole in a.InnerHoles)
                {
                    area.InnerHoles.Add(new PolygonRing(hole));
                }
                network.LandAreas.Add(area);
            }

            foreach (var t in env.Trees)
            {
                network.Trees.Add(new CanonicalTree
                {
                    OsmNodeId = t.OsmNodeId,
                    Position = t.Position,
                    HeightMeters = t.HeightMeters,
                    CanopyRadius = t.CanopyRadius,
                    LeafType = MapTreeLeafKind(t.LeafKind),
                    Seed = t.Seed
                });
            }
        }

        private static WaterBodyKind MapWaterKind(OsmWaterKind kind)
        {
            switch (kind)
            {
                case OsmWaterKind.Lake: return WaterBodyKind.Lake;
                case OsmWaterKind.Pond: return WaterBodyKind.Pond;
                case OsmWaterKind.River: return WaterBodyKind.River;
                case OsmWaterKind.Canal: return WaterBodyKind.Canal;
                case OsmWaterKind.Stream: return WaterBodyKind.Stream;
                case OsmWaterKind.Drain: return WaterBodyKind.Drain;
                case OsmWaterKind.Reservoir: return WaterBodyKind.Reservoir;
                case OsmWaterKind.Basin: return WaterBodyKind.Basin;
                default: return WaterBodyKind.Lake;
            }
        }

        private static LandAreaKind MapLandAreaKind(OsmLandAreaKind kind)
        {
            switch (kind)
            {
                case OsmLandAreaKind.Park: return LandAreaKind.Park;
                case OsmLandAreaKind.Garden: return LandAreaKind.Garden;
                case OsmLandAreaKind.Grass: return LandAreaKind.Grass;
                case OsmLandAreaKind.Forest: return LandAreaKind.Forest;
                case OsmLandAreaKind.Flowerbed: return LandAreaKind.Flowerbed;
                case OsmLandAreaKind.Playground: return LandAreaKind.Playground;
                case OsmLandAreaKind.Square: return LandAreaKind.Square;
                case OsmLandAreaKind.Parking: return LandAreaKind.Parking;
                case OsmLandAreaKind.RoadArea: return LandAreaKind.RoadArea;
                case OsmLandAreaKind.Campus: return LandAreaKind.Campus;
                case OsmLandAreaKind.ResidentialBlock: return LandAreaKind.ResidentialBlock;
                case OsmLandAreaKind.Commercial: return LandAreaKind.Commercial;
                case OsmLandAreaKind.Industrial: return LandAreaKind.Industrial;
                case OsmLandAreaKind.Sports: return LandAreaKind.Sports;
                default: return LandAreaKind.Park;
            }
        }

        private static TreeLeafType MapTreeLeafKind(OsmTreeLeafKind kind)
        {
            switch (kind)
            {
                case OsmTreeLeafKind.Broadleaved: return TreeLeafType.Broadleaved;
                case OsmTreeLeafKind.Needleleaved: return TreeLeafType.Needleleaved;
                case OsmTreeLeafKind.Palm: return TreeLeafType.Palm;
                default: return TreeLeafType.Unknown;
            }
        }
    }
}
