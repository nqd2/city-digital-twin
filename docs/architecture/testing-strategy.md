# Testing strategy

Start with the [commands in AGENTS.md](../../AGENTS.md#verify-from-the-repository-root). The Python guard needs no Unity installation and checks assembly boundaries, GUID uniqueness, anchored `.gitignore` rules, and the 83 tracked Hanoi building models and prefabs. For the full suite, use Unity 2022.3.62f3 on an unfiltered checkout. Set `-UnityPath` explicitly because automatic discovery prefers Unity 6 when installed.

## What to run

- **EditMode:** Runs all 221 tests including `RefactorCharacterizationTests` (topology order, conflict masks, geometry digests, and seed-12345 checkpoints), `Tests/EditMode/Architecture/` (assembly isolation, regional contracts, script GUIDs, scene/prefab integrity, resource ownership), `VoronoiMesoTests`, and `TrafficBenchmarkTests`.
- **PlayMode:** Runs all 14 tests including live `NguyenTrai_{200,500,1000,2000}.unity` scene checks, host/AI integration, `GeometryResourcePlayModeTests`, and `TrafficFrameTimingPlayModeTests`.

## Interpret the XML and baseline gate

Keep both fresh `TestResults/results-*.xml` files and run `scripts/verify-test-baseline.ps1` with `-MinTimestampUtc` and `scripts/test-baseline-known-failures.json`.

- **Zero known failures:** After Phase 2.5 stabilization, `known_failures` is empty (`[]`). Every active EditMode (218) and PlayMode (14) test must pass on a clean checkout, including `AuditedScenes_HaveZeroMissingScripts`, `HanoiBuildingPrefabs_HaveZeroMissingScripts` (all 83 prefabs), and all four `NguyenTraiScenePlayModeTests`.
- **Explicit tests (3 skipped):** Two live Overpass network tests in `RealWorldOsmTests` and one experimental FlowPacing rollout gate (`VoronoiMesoTests.PairedABExperiment_TwoJunctionCorridor_DedicatedBay_MultiSeed`). That gate keeps its unweakened `>= 5.0%` delay-reduction threshold for future pacing/signal research because `EnableExperimentalFlowPacing` is disabled by default on `TrafficMesoHost` and upstream speed pacing alone cannot increase fixed-time green discharge capacity on a segregated dedicated bay; the paired `ZeroDeadlockAndNoDegradation` test guards the active corridor invariants on every run.
- **Ratchet discipline:** Never delete a baseline test to silence a failure. When adding new tests, refresh `scripts/test-baseline-known-failures.json` via `-GenerateBaseline` once the full suite is green so the manifest protects the entire inventory against accidental drops.

## Compare performance

- **Simulation CPU & GC (`TrafficBenchmarkTests`):** Runs warm-up (15 steps) plus 10 independent seeded runs of 60 steps (`dt = 1/30s`, seed `12345`) per fleet size (`50, 100, 500, 1000, 2000`). Reports Median, Run-Median range, Mean, P95, and P99 simulation step time alongside exact `GC.GetAllocatedBytesForCurrentThread()` (`0.0 B/step` on the simulation thread), Unity `ProfilerRecorder` (`GC Allocated In Frame` / `GC Allocation In Frame Count`), and `GC.GetTotalMemory` delta. Writes `TestResults/benchmark_results.json` under the Unity working directory.
- **PlayMode frame & render separation (`TrafficFrameTimingPlayModeTests`):** Profiles `NguyenTrai_500.unity` with `ProfilerRecorder` to separate `SimCPU` (`LastStepDurationMs`), `Main Thread`, `Render Thread`, and managed `GC Allocated In Frame` per frame (`TestResults/benchmark_playmode_frame.json`). Note that batchmode headless runs report `RenderThread = 0.000 ms`; run in interactive Editor graphics mode to capture GPU/render timings.
