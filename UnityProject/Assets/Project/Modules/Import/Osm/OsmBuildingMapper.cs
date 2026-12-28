using System.Collections.Generic;
using Project.Map.Extraction;
using Project.RoadNetwork;

namespace Project.Import.Osm
{
    /// <summary>
    /// Maps extracted OSM building footprints into canonical <see cref="CanonicalBuilding"/> records.
    /// </summary>
    public static class OsmBuildingMapper
    {
        public static List<CanonicalBuilding> MapBuildings(IReadOnlyList<OsmBuildingFeature> features)
        {
            if (features == null || features.Count == 0)
            {
                return new List<CanonicalBuilding>();
            }

            var buildings = new List<CanonicalBuilding>(features.Count);
            for (int i = 0; i < features.Count; i++)
            {
                OsmBuildingFeature f = features[i];
                buildings.Add(new CanonicalBuilding
                {
                    OsmWayId = f.OsmWayId,
                    Layer = f.Layer,
                    Name = f.Name,
                    BuildingType = f.BuildingType,
                    BuildingLevels = f.BuildingLevels,
                    Height = f.Height,
                    MinHeight = f.MinHeight,
                    RoofShape = f.RoofShape,
                    FootprintLocal = f.FootprintLocal,
                    OsmNodeIds = f.OsmNodeIds
                });
            }

            return buildings;
        }
    }
}
