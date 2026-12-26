# World Streaming Architecture (Phase 3)

`Project.WorldStreaming` adds district-scale (2–5 km) chunk streaming while preserving every Phase 2 and Phase 2.5 invariant (`0` test failures, `0.0 B/step` Burst simulation thread GC, explicit `GeometryResourceOwner` lifecycle, and zero regional coupling outside `Configuration`/`Bootstrap`).

## Five-Way Ownership

| Axis | Owner | Rule |
| --- | --- | --- |
| Spatial | `WorldChunkGrid`, `ChunkFeatureOwnerRule` | Half-open `[Min, Max)` 256m XZ grid anchored to a single world `CoordinateTransform`. Every building, tree, water body, land area, junction, and road segment belongs to exactly one `ChunkCoord`. |
| Topology | `CrossChunkTopologyGraph` | Stitches loaded chunks by canonical `SegmentId`, `LaneId`, `JunctionId`, and `TurnRestriction` into a closed `RoadNetworkData` with zero dangling boundary references. |
| Geometry | `ChunkGeometryInstance` | Implements `IGeometryInstance` per chunk (`LOD0` or `LOD1`) with idempotent `Dispose()`. |
| Resource | `GeometryResourceOwner` | Destroys owned procedural meshes/materials once on unload or LOD switch; never destroys shared catalog materials or persistent prefabs. |
| Simulation | `SimulationResidencyCoordinator`, `TrafficSimulationEngine` | Independent `SimEnterRadiusMeters`/`SimExitRadiusMeters` window builds epoch `N+1` `TrafficGraphData` and swaps atomically at a step boundary, migrating vehicles by canonical `(ParentSegmentId, TravelDirection, RelativeLaneIndex)` and re-binding `VoronoiMesoCoordinator`. |

## Pipeline & Budgets

- **Data sources (`IChunkDataSource`):** deterministic offline `RoadNetworkPartitionSource` (with 1-ring boundary halo) and async `OsmTileChunkDataSource` (`IOsmDataProvider` + shared `CoordinateTransform`).
- **Scheduler (`ChunkPriorityScheduler`):** hysteresis bands for `LOD0` / `LOD1` / `Unloaded` plus velocity-projected predictive prefetch.
- **Async Blueprints (`AsyncChunkBlueprintBuilder`):** runs pure C# `ChunkMeshBlueprintGenerator` (`LOD0` full detail or `LOD1` batched road/building proxies) on background worker threads with concurrency cap and cooperative cancellation.
- **Main-Thread Upload & Eviction (`WorldStreamingController`):** time-sliced `ChunkUploadJob` (`<= 2.0 ms/frame` default) and deterministic LRU cap (`MaxResidentChunks`, `MaxResidentMeshBytes`).
