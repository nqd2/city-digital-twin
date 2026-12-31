# 002: Give runtime geometry an explicit lifetime

**Accepted.** Two generated maps can share a material and have roads with the same names. Global searches and blanket destruction can affect the wrong map.

Define material and building contracts in `Project.Geometry.Unity`. Implement them in `Project.Configuration` with `HanoiMaterialCatalog`. Keep Editor asset loading outside the runtime builders.

Return `IGeometryInstance` for disposal and use `RoadSceneReferences` for lookups within one hierarchy. Track owned, shared, borrowed and persistent resources through `GeometryResourceOwner`. Callers must retain the handle and [dispose it](../architecture/resource-ownership.md) when replacing a map.
