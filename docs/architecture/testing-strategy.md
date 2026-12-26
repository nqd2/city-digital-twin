# Testing strategy

Start with the [commands in AGENTS.md](../../AGENTS.md#verify-from-the-repository-root). The Python check needs no Unity installation. For the full run, use Unity 2022.3.62f3 and an unfiltered checkout. Set `-UnityPath` to your Editor executable if you use a custom install path. The runner prefers Unity 6 during automatic discovery.

## What to run

- **EditMode:** Run `RefactorCharacterizationTests` for the P0 goldens from `2e58a23`. Compare topology order and conflict masks on seven fixtures, geometry on two synthetic maps, and seed-12345 spawn and simulation checkpoints on Nguyen Trai and a simple crossroad. Use `Tests/EditMode/Architecture/` for assembly isolation, regional contracts, script identity and geometry cleanup.
- **PlayMode:** Check live scenes, host integration and AI adapters. Run `GeometryResourcePlayModeTests` across frame boundaries to catch premature releases and leaks.

## Interpret the XML

Keep both fresh `TestResults/results-*.xml` files even if Unity reports failures. Run `verify-test-baseline.ps1` with the start timestamp and `scripts/test-baseline-known-failures.json`. Compare by full NUnit name, including the five `ArchitectureBoundaryTests` compatibility methods. Expect the same skipped labels and normalized failure signatures. Investigate unexpected passes before requesting a baseline change. New tests must pass.

Use a clean checkout for the prefab audit. Without `Hanoi/Library/Prefabs`, expect an ignored test. An empty directory or a local asset library changes the result. Keep local assets intact. Check the scene-open error against the recorded signature; a passing baseline gate does not certify clean scenes.

## Compare performance

Read `TrafficBenchmarkTests` output or `TestResults/benchmark_results.json` under the Unity working directory. Compare mean, P95, P99 and GC KB/frame with P0 on the same machine and Editor settings. Require a mean below 16 ms at 50, 100, 500 and 1,000 vehicles and below 25 ms at 2,000. Investigate a rise from 0.00 KB/frame in the Unity Profiler: the benchmark estimates heap growth with `GC.GetTotalMemory`, which can miss transient allocations.
