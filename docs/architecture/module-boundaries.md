# Module boundaries

Use the entry points below across assembly boundaries. Keep the implementation details in the last column inside the owning module, even where a helper has public visibility.

| Module | Call or implement | Keep local |
| --- | --- | --- |
| Foundation | `CoordinateTransform`, `GeoAreaRequest` | Spatial conversions |
| Map | `IOsmDataProvider`, `OverpassClient`, `IOsmCache`, `OsmXmlReader` | HTTP fallback, endpoint policy, document merging |
| RoadNetwork | `RoadNetworkData`, `RoadNetworkAsset`, `RoadTopologyBuilder` | Canonical topology and width rules |
| Import.Osm | `OsmImportService.ImportXml` or `ImportDocument`, `OsmToRoadNetworkParser.ParseFile` | Feature mapping and metadata assembly |
| Geometry.Core | `MeshBlueprint`, `IPolygonTriangulator2D` | Ribbon, junction and taper calculations |
| Geometry.Unity | `RoadSceneBuilder`, `BuildingSceneBuilder`, `EnvironmentSceneBuilder`, `IGeometryInstance` | Mesh binding and hierarchy construction |
| Configuration | `HanoiMaterialCatalog`, `HanoiTrimAtlasAdapter` | Regional paths, variants and lighting |
| Geometry.Editor | `RoadNetworkEditorWindow`, `HanoiMaterialManager` | Fetch, scene setup, Poly2Tri adapter and asset import |
| Traffic | `TrafficGraphBuilder`, `TrafficSimulationSession`, `TrafficSimulationEngine`, `ITrafficDecisionProvider` | Graph stages, native buffers, Meso commitments |
| TrafficAI | `TrafficBrainHost`, `TrafficMesoHost`, `BrainFrameworkDecisionProvider` | Brain scopes, decisions and telemetry |
| Visualization | `TrafficSimulationHud`, `TrafficVisualRenderer` | `TrafficHudPresenter`, panel widgets and `BrainRoleColorPalette` |
| Bootstrap | `TrafficSimulationManager` | Renderer hooks and scene wiring |
| Diagnostics.Editor | `PairedExperimentRunner`, `LaneTopologyAuditExporter`, `TrafficBrainVideoRecorder` | Delay accounting, capture sessions and reports |

Keep file reads in `ParseFile`. For in-memory XML, use `ImportXml` so callers need no file or Editor context. Map and RoadNetwork can each change without importing the other.

For Meso control, supply a region policy through TrafficAI. Keep region ownership and commitment transfers in Traffic. To tint vehicles, read `IVehicleBrainRoleProvider.TryGetVehicleBrainId` from Visualization. Use the core instance color as a fallback. Keep HUD actions separate from the AI adapter.
