# 003: Keep simulation state in Traffic

**Accepted.** Keep `NativeArray` ownership in Traffic Core. Build the graph in order: indices, adjacency, junction approaches, centerlines, transitions, conflicts, then allocation. Preserve lane order across stages so seeded trips and conflict masks remain reproducible.

Use `RegionOwnershipTracker` for a vehicle's current region and `CommitmentStore` for active commitments. Transfer commitments through `VehicleHandoffService` on region changes. Retire the old trip's state before a new trip reuses the slot. Keep decisions in TrafficAI without a second mutable copy of these records.

Expose brain IDs through Traffic's read-only `IVehicleBrainRoleProvider`. Map IDs to buckets in Visualization with `BrainRoleColorPalette`. This lets us change tint rules without writing simulation `InstanceColors` from AI or importing BrainFramework into the renderer.
