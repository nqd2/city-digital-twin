# Traffic threading model

On Unity's main thread, initialize a `TrafficSimulationSession`, then call `Advance` with the fixed step and substep limit. For headless runs, call `TrafficSimulationEngine.Step` with a fixed delta. Keep scene changes, drawing and UI on the main thread.

## Inside a step

1. Schedule `BuildLaneOccupancyJob`, then chain `UpdateTrafficLightsJob` for signaled junctions.
2. Complete those dependencies before Meso or decision code reads live lane and signal data. Chain `DynamicLaneSelectionJob` when enabled.
3. Schedule the Burst `VehicleMicroSimJob` (`IJobParallelFor`) across capacity. In `Execute(v)`, write vehicle slot `v` and its route slice. Use the queue's parallel writer for stop-line events. Keep shared input arrays read-only.
4. Complete the movement handle before reading results, notifying providers or releasing memory.

## Lifetime and replay

Allocate persistent graph and state buffers, pathfinder and request storage with the engine. Pass `NativeArray` handles to jobs as borrowed views. Dispose the session to release the engine, or dispose the engine yourself if you constructed it. A caller that builds a standalone `TrafficGraphData` must dispose it.

Keep the hot loop at zero managed allocations. Reuse buffers. Avoid LINQ, closures and logging in job code. Pass `Unity.Mathematics.Random` by `ref` through spawning and retries. Preserve sample order, graph indices and trip counter increments. The initial seed is `RandomSeed`, with `1` for zero. Check the seed-12345 replay before accepting a change.
