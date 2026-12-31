# Runtime geometry ownership

Keep one `GeometryResourceOwner` per generated hierarchy. Return an `IGeometryInstance` with `Root`, `IsDisposed` and `Dispose()`. For road-specific operations use `IRoadGeometryInstance` and `RoadSceneReferences` to access segment IDs, junctions and marking roots. Avoid global name searches when two maps coexist.

| Kind | Example | Release rule |
| --- | --- | --- |
| Owned | New mesh or material for this instance | Register on creation. Destroy once after the last binding or on disposal. |
| Shared | Catalog material or cached template mesh | Unbind. Leave destruction to the external owner. |
| Borrowed | Collider binding to the filter's mesh | Count the binding and detach it before releasing the mesh. |
| Persistent | Asset on disk | Supply an `isPersistentAsset` predicate where available. Keep the asset alive. |

Use `AttachMesh` and `ReplaceMesh` for filter/collider pairs. Call `DestroyTrackedBranch` for a subtree. On a partial build failure, dispose the owner before propagating the exception. You can dispose a completed instance twice without releasing a sibling's resources.

In EditMode, check cleanup after `DestroyImmediate`. In PlayMode, yield a frame after `Destroy` before counting live objects. See `ResourceOwnershipTests` for repeated builds and `GeometryResourcePlayModeTests` for deferred destruction.
