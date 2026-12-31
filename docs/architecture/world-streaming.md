# World Streaming Architecture (Phase 3)

`Project.WorldStreaming` adds district- and city-scale chunk streaming while preserving every Phase 2 and Phase 2.5 invariant (`0` test failures, `0.0 B/step` Burst simulation thread GC, explicit `GeometryResourceOwner` lifecycle, and zero regional coupling outside `Configuration`/`Bootstrap`).

## Five-Way Ownership

| Axis | Owner | Rule |
| --- | --- | --- |
| Spatial | `WorldChunkGrid`, `ChunkFeatureOwnerRule` | Half-open `[Min, Max)` 256m XZ grid (128m in frozen Nguyen Trai v4/v5 comparison) anchored to a single world `CoordinateTransform`. Every building, tree, water body, land area, junction, and road segment belongs to exactly one `ChunkCoord`. |
| Topology | `CrossChunkTopologyGraph` | Stitches loaded chunks by canonical `SegmentId`, `LaneId`, `JunctionId`, and `TurnRestriction` into a closed `RoadNetworkData` with zero dangling boundary references. Offline pre-indexed sources ignore pure LOD re-registrations. |
| Geometry | `ChunkGeometryInstance` | Implements `IGeometryInstance` per chunk (`LOD0` or `LOD1`) with idempotent `Dispose()`, hosting `Roads/`, `Intersections/`, `Environment/`, `Features/` (H2a–H2d), and toggleable `TechnicalLayer/` (inactive by default). |
| Resource | `GeometryResourceOwner` | Destroys owned procedural meshes/materials once on unload or LOD switch; never destroys shared catalog materials (`HanoiMaterialCatalog`, `HanoiFeatureCatalog`) or persistent prefabs. |
| Simulation | `SimulationResidencyCoordinator`, `TraversalRetention`, `TrafficSimulationEngine` | Step-boundary `PreStepGate` decouples epoch swaps from render frame rate, retains owning chunks for active junction turns (bounded by `MaxRetainedChunks = 8`), holds steps on pending async disk I/O (`WaitingForData`), and migrates vehicles transactionally by canonical `(ParentSegmentId, TravelDirection, RelativeLaneIndex)` with continuous analytic curve projection and `TripId`-stable colors. |

## Pipeline & Budgets

- **Data sources (`IChunkDataSource`):**
  - `RoadNetworkPartitionSource` (deterministic in-memory offline partitioning with synchronous topology pre-indexing and 1-ring boundary halo).
  - `OfflineChunkStore` (citywide read-only disk store backed by `manifest.json`, `index.bin` [`OCIX`], `elements.idx` [`OCEL`, O(log N) binary search], and `chunks.pack` [`OCPK`] split into Stream A traffic topology and Stream B geometry + lossless case-sensitive `LosslessOsmFeatureRecord`s; CRC-32 verified per chunk and index table, zero HTTP/Overpass fallback).
  - `OsmTileChunkDataSource` (optional live `IOsmDataProvider` + shared `CoordinateTransform`).
- **Scheduler (`ChunkPriorityScheduler`):** hysteresis bands for `LOD0` / `LOD1` / `Unloaded` plus velocity-projected predictive prefetch and `RequestGeneration` fencing on viewer teleports.
- **Async Blueprints (`AsyncChunkBlueprintBuilder`):** runs pure C# `ChunkMeshBlueprintGenerator` (`LOD0` full detail or `LOD1` batched road/building proxies) plus `FeatureMeshBuilder` (dedicated multi-part 3D models across H2a–H2d using `FeatureClassification` + `FeatureModelRules`) on background worker threads with concurrency cap and cooperative cancellation.
- **Main-Thread Upload & Eviction (`WorldStreamingController`):** time-sliced `ChunkUploadJob` (`<= 2.0 ms/frame` default) and deterministic LRU cap (`MaxResidentChunks`, `MaxResidentMeshBytes`).
