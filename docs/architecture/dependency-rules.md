# Direct dependency rules

Use [architecture-policy.json](../../scripts/architecture-policy.json) for exact assembly identifiers, allowed edges, friend grants and pinned script GUIDs. In the first two columns, prepend `Project.` to each name. In the last column, Math = `Unity.Mathematics`, Collections = `Unity.Collections`, Burst = `Unity.Burst`, UI = `UnityEngine.UI`, Nav = `Unity.AI.Navigation`, URP = `Unity.RenderPipelines.Universal.Runtime` and RP = `Unity.RenderPipelines.Core.Runtime`.

| Consumer | Allowed project references | Allowed external references |
| --- | --- | --- |
| Foundation | None | Math |
| Map | Foundation | None |
| RoadNetwork | Foundation | None |
| Import.Osm | Foundation, Map, RoadNetwork | None |
| Geometry.Core | Foundation, RoadNetwork | Math |
| Geometry.Unity | Foundation, RoadNetwork, Geometry.Core | URP, RP, Math |
| Configuration | Foundation, RoadNetwork, Geometry.Core, Geometry.Unity | URP, RP |
| Traffic | Foundation, RoadNetwork | Burst, Collections, Math |
| TrafficAI | Foundation, Traffic | BrainFramework, Math |
| Visualization | Foundation, RoadNetwork, Traffic | UI, InputSystem, Collections, Math |
| Bootstrap | Foundation, Map, RoadNetwork, Configuration, Geometry.Core, Geometry.Unity, Traffic, TrafficAI, Visualization, WorldStreaming | BrainFramework, Collections, Math |
| WorldStreaming | Foundation, Map, RoadNetwork, Import.Osm, Geometry.Core, Geometry.Unity, Traffic | Collections, Math |
| Geometry.Editor | Foundation, Map, RoadNetwork, Import.Osm, Configuration, Geometry.Core, Geometry.Unity, Traffic, Visualization, WorldStreaming, Bootstrap | OSM2Unity, OSM2Unity.Editor, Nav, Unity.AI.Navigation.Editor, URP, RP, Math, Collections |
| Diagnostics.Editor | All 12 runtime assemblies, Geometry.Editor | BrainFramework, Collections, Math, URP, Nav |
| Tests.EditMode | All 14 production assemblies | BrainFramework, OSM2Unity, OSM2Unity.Editor, Burst, Collections, Math, Nav |
| Tests.PlayMode | All 12 runtime assemblies | BrainFramework, Burst, Collections, Math, UI |

## Internal access

Grant `InternalsVisibleTo` from Geometry.Core to Geometry.Unity, Geometry.Editor and Tests.EditMode; from Geometry.Unity to Geometry.Editor and Tests.EditMode; and from Geometry.Editor to Tests.EditMode. Traffic and TrafficAI may grant access to both test assemblies. Leave other assemblies, including Import.Osm, without friends.

## Enforcement

Run `python scripts/verify-architecture-ci.py` before review. On pull requests and pushes to `main`, GitHub Actions runs the same command. Check the reported asmdef or source file before changing policy. Keep runtime code free of `UnityEditor`, even inside conditional compilation blocks.

In Unity, run EditMode category `Architecture` for graph, type, migration, scene and resource checks. Use the [full suites](testing-strategy.md) for a baseline verdict.
