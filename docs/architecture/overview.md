# Architecture overview

Build one Unity application from 11 runtime assemblies and two Editor assemblies. Run EditMode and PlayMode tests in separate test assemblies. Under `UnityProject/Assets/Project`, look in `Modules/` for most code and in `Configuration/` and `Bootstrap/` for regional assets and scene wiring.

For a map import, start at `OsmImportService.ImportXml`. Use the resulting `RoadNetworkData` for two independent tasks: build road meshes with `RoadSceneBuilder` or prepare a `TrafficMapDescriptor` with `OsmRoadNetworkMapAdapter`. You can run the traffic engine without a camera, HUD or scene builder.

## Dependency graph

Read each arrow as “depends on”. This graph omits transitive shortcuts, package and test edges. See [all direct references](dependency-rules.md) for the full allowlist. Names omit `Project.`.

```mermaid
flowchart TD
    D["Diagnostics.Editor"] --> E["Geometry.Editor"]
    E --> I["Import.Osm"]
    E --> B["Bootstrap"]
    I --> M["Map"]
    I --> R["RoadNetwork"]
    B --> M
    B --> C["Configuration"]
    B --> A["TrafficAI"]
    B --> V["Visualization"]
    C --> U["Geometry.Unity"]
    U --> G["Geometry.Core"]
    G --> R
    A --> T["Traffic"]
    V --> T
    T --> R
    R --> F["Foundation"]
    M --> F
```

For entry points, see [module boundaries](module-boundaries.md). Before changing lifetimes, read [geometry ownership](resource-ownership.md) and [job scheduling](threading-model.md). Run the [regression checks](testing-strategy.md) after changes.
