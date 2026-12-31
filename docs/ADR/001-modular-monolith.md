# 001: Keep one Unity application

**Accepted.** Keep a modular monolith with 13 production assemblies and two test assemblies. Add `Project.Import.Osm` as the thirteenth production assembly to convert Map features into RoadNetwork data. Without this seam, either the parser would depend on canonical topology or the domain would need OSM types.

Wire runtime collaborators in `Project.Bootstrap`. Use constructors and interfaces for headless tests. Retain Jobs and Burst for vehicle work. An ECS rewrite or a DI framework would change scheduling or object lifetimes outside the import and assembly changes we need.

Review new dependencies against the [assembly table](../architecture/dependency-rules.md). Keep Map and RoadNetwork free of references to each other.
