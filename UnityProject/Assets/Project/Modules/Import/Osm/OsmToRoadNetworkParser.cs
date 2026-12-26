using System.IO;
using Project.Foundation.Spatial;
using Project.RoadNetwork;

namespace Project.Import.Osm
{
    /// <summary>
    /// Backward-compatible entry point converting OpenStreetMap XML files or strings into
    /// canonical <see cref="RoadNetworkData"/>. File I/O is isolated in <see cref="ParseFile"/>;
    /// document orchestration delegates to <see cref="OsmImportService"/>.
    /// </summary>
    public class OsmToRoadNetworkParser
    {
        private readonly OsmImportService _importService;

        public OsmToRoadNetworkParser() : this(new OsmImportService())
        {
        }

        public OsmToRoadNetworkParser(OsmImportService importService)
        {
            _importService = importService ?? new OsmImportService();
        }

        /// <summary>
        /// Parses an OSM XML file from disk into canonical <see cref="RoadNetworkData"/>.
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
        /// Parses raw OSM XML text into canonical <see cref="RoadNetworkData"/>.
        /// </summary>
        public RoadNetworkData Parse(string osmXml, GeoAreaRequest? request = null)
        {
            return _importService.ImportXml(osmXml, request);
        }
    }
}
