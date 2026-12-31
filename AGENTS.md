# Working in this repository

Use Unity **2022.3.62f3**. Start in `UnityProject/Assets/Project/`.

## Where to change code

Keep 14 production assemblies plus `Project.Tests.EditMode` and `Project.Tests.PlayMode`. Names below omit `Project.`. See the [direct reference table](docs/architecture/dependency-rules.md) before changing an asmdef or a friend grant.

- `Modules/Foundation` holds spatial primitives. Keep `Map` and `RoadNetwork` independent. Convert OSM to canonical roads in `Import/Osm`.
- Build blueprints in `Geometry/Core` and scene objects in `Geometry/Unity`. Define provider contracts in the consumer. Supply Hanoi assets from `Configuration/`. Keep editor generation tools in `Geometry/Editor`.
- Put graph data, jobs and Meso ownership in `Traffic`. Implement decisions in `TrafficAI`. Read roles in `Visualization` through `IVehicleBrainRoleProvider`. Coordinate spatial chunk partitioning, async blueprints, LOD residency, and step-boundary traffic epoch swaps in `WorldStreaming`. Wire hosts in `Bootstrap/`. Keep recordings and experiments in `Diagnostics/Editor`.

## Invariants

- Use explicit scene references. Dispose each `IGeometryInstance`. Destroy owned resources through `GeometryResourceOwner`; detach borrowed bindings and leave shared and persistent assets intact.
- Finish jobs before accessing or disposing native buffers. Keep Burst jobs free of managed allocations (`0.0 B/step` on the simulation thread) and scene APIs. Preserve graph order, seeds, `ref` RNG draws and trip IDs. See [threading](docs/architecture/threading-model.md).
- Move each Unity asset with its `.meta`; preserve GUIDs, serialized fields and `[MovedFrom]`. Give new assets unique metadata. Keep Unity cache ignores anchored to `/UnityProject/` (never add an unanchored `[Ll]ibrary/` rule that hides `Assets/Project/Hanoi/Library/`). Keep personal paths, build caches and test output out of Git.
- Limit edits to the task. Leave packages, vendored code, scenes and characterization goldens alone unless the task requires an explicit behavior fix. Use dependency and behavior checks rather than line counts or visibility quotas.

## Verify from the repository root

Close the project in Unity. Use Python 3.9+ and PowerShell:

```powershell
python scripts/verify-architecture-ci.py
$start = [DateTime]::UtcNow.ToString('o')
$editor = "$env:ProgramFiles\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe"
.\scripts\run-tests.ps1 -UnityPath $editor -TestPlatform Both -NoExit
.\scripts\verify-test-baseline.ps1 -EditModeXml TestResults/results-EditMode.xml -PlayModeXml TestResults/results-PlayMode.xml -BaselineJson scripts/test-baseline-known-failures.json -MinTimestampUtc $start
git diff --check
```

Expect **0 failures** across EditMode and PlayMode on a clean checkout (`known_failures: []`). Report raw Unity counts and the baseline gate verdict separately. Keep NUnit full names stable. Read the [testing guide](docs/architecture/testing-strategy.md) before interpreting benchmarks or explicit experiments.
