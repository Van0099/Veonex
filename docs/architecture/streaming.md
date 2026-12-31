# Streaming and background generation

This document describes Terrain chunk streaming and the `WheatField` background-build and
shutdown contracts. It does not define the application frame phases; those remain M6 work.

## Thread ownership

`WheatField.UpdateStreaming()` and `WheatField.DisposeAsync()` must be called from the
thread that owns the `Scene`.

Background workers may generate CPU-side data and read the still-live `Terrain`. They do
not add/remove Entities, create renderer resources, or mutate Scene collections. Completed
results are consumed by `UpdateStreaming()` and committed on the scene-owning thread.
A PlantSeeds build or pending result is obsolete when the target has moved at least
`StreamingUpdateDistance` from its build center; the worker is cancelled or its pending
result is discarded before a replacement build is scheduled. Far-cover results are
committed only when their target chunk still matches the current chunk.

The worker types currently used by WheatField are:

- `WheatSeedGenerator`, which produces a bounded `WheatPlantSeed[]` result from the current coverage delta.
- Far cover generation, which produces CPU mesh arrays and metadata.

Plant placement is separated into three ownership scopes:

- `WheatPlacement` is the immutable deterministic policy snapshot created from the field settings. It owns the lattice coordinate conversion, per-cell jitter, scale and yaw variation, empty-cell selection, radial LOD classification, and density sampling. It does not read Terrain or access Scene/rendering types.
- `WheatSeedGenerator` is a CPU-only builder. It visits newly covered lattice cells, samples the still-live Terrain height function, and returns seed records sorted by radial distance. Equal-distance records use cell X and then cell Z as explicit tie-breakers, so the commit order does not depend on sort implementation details. It does not schedule jobs, reserve memory, mutate Scene, or create GPU resources.
- `WheatField` retains worker scheduling, cancellation, memory reservations, result validation, stale-result rejection, per-frame commit limits, LOD batch mutation, and instance/resource accounting.

The split is intentionally limited to two focused internal helpers. It does not introduce a general placement framework or job scheduler.

## Shutdown contract

`WheatField` implements both `IDisposable` and `IAsyncDisposable`.

Shutdown proceeds in this order:

1. Mark the field disposed so no later `UpdateStreaming()` call can schedule work.
2. Request cancellation for every outstanding worker.
3. Discard completed plant candidates that have not been committed.
4. Remove the far-cover Entity and the field Entity on the scene-owning thread.
5. Await every worker and observe every worker failure.
6. Release cancellation sources and all build-memory reservations.
7. Complete disposal. The owner may now dispose Terrain.

Synchronous `Dispose()` blocks until the same worker-completion contract has been met
and keeps the caller on the Scene-owning thread. This is the appropriate path for the
current console/SDL application, which has no synchronization context to marshal an
`await` continuation back to its main thread. `DisposeAsync()` is also available; call it
from the Scene-owning thread, and ensure any later Scene/Terrain teardown is marshalled
back to that thread when the caller has no synchronization context. A worker failure is
reported after all workers have completed and scene cleanup has been attempted. Multiple
failures are reported through `AggregateException`; cleanup failures are not silently
ignored.

The application must declare/dispose Terrain before WheatField and rely on reverse
resource-disposal order, so WheatField finishes before Terrain. `Program.cs` uses
synchronous `using` for both resources in that order, preserving the SDL/Scene owner thread
while waiting for WheatField workers.

## Temporary build-memory budget

`WheatFieldSettings.MaximumBackgroundBuildBytes` defaults to 256 MiB. With the current
`Program.cs` settings, the conservative PlantSeeds reservation is approximately 155.1 MiB
and the FarCover reservation is approximately 4.0 MiB; the default allows both jobs to
overlap. A smaller cap may intentionally serialize/defer those jobs.

The limit covers estimated CPU memory reserved for background generation and completed
results waiting for scene-thread commit. It does not include committed vegetation instances,
committed far-cover geometry, or source meshes. Those are reported through the separate
committed CPU/GPU geometry estimates; GPU values remain estimates rather than
driver-reported allocation.

The budget uses four transient states:

| State | Meaning |
|---|---|
| Reserved | A build request has acquired budget but its worker has not started yet. |
| InFlight | A worker is executing, or its task result has completed but has not yet been consumed on the scene thread. |
| PendingCommit | A worker completed successfully; its result is retained until the scene thread commits or discards it. |
| PendingRelease | Cancellation was requested, but the worker may still own memory until it exits. |

`AccountedBuildBytes` is the sum of these four states. The individual counters are exposed
separately through `ReservedBuildBytes`, `InFlightBuildBytes`, `PendingBuildBytes`, and
`PendingReleaseBuildBytes`. Committed CPU/GPU geometry estimates are separate properties.

Plant placement retains all candidates for the requested coverage so the existing
nearest-first commit order and deferred candidates are preserved. Before starting, it
reserves for a conservative geometric upper bound on candidate count, the
`List<WheatPlantSeed>` backing-array growth, and the final `ToArray()` copy.

Far-cover generation reserves for the maximum index grid, all output vertex streams, and
the temporary padded-height array before allocating those arrays.

If the total budget is temporarily occupied, the new request is deferred and retried by a
later `UpdateStreaming()` call. If one configured build cannot fit into the budget by
itself, construction fails with an argument-range error rather than leaving the streamer
permanently unable to start that work. If a completed result exceeds its conservative
reservation estimate, the result is rejected and an `InvalidOperationException` is
reported; the engine does not silently undercount it.

These are conservative CPU-side estimates, not measurements of the process working set.
The diagnostics JSON records the configured cap and the per-state current/observed-maximum
values separately.


## Wheat placement and LOD semantics

The placement lattice is anchored at `WheatFieldSettings.CenterX` and `CenterZ`. Cell
coordinates use `floor(localPosition / Spacing)`, including for negative positions.
Per-cell position jitter, scale, yaw, empty-cell selection, and LOD density selection are
computed from the configured `Seed` and independent fixed hash salts. The same seed and
settings therefore produce the same placement values independent of worker scheduling.

Radial LOD selection compares squared distance with each configured `StartDistance` in
ascending order. A point exactly on a boundary selects the farther LOD. The selected LOD's
density is then tested using the cell's deterministic density hash. `LodUpdateDistance`
controls how far the target must move before existing plants are reclassified; it is an
update threshold, not a boundary hysteresis band. The current `WheatFieldSettings` API has
no `TransitionHysteresis` property, so no such setting is documented or implied.

`WheatVertexEncoding` defines the specialized input convention used by the `Wheat` shader.
For a source vertex, the normal is normalized and its magnitude becomes
`1 + clamp(localY + 0.5, 0, 1)`. `Wheat.ves` decodes the magnitude to recover the blade-height
weight while preserving the normal direction. This is intentionally scoped to meshes
prepared by `WheatField`; the generic `MeshData` and renderer vertex ABI remain unchanged.

## Terrain visual and collision chunks

`Terrain.Update()` keeps two coordinate-keyed sets in sync:

- Visual chunks use stable world-aligned `VisualChunkCoordinate` keys. Each visual mesh covers a group of logical terrain segments and uses the same per-segment vertex spacing as collision geometry.
- Collision chunks use one `ChunkCoordinate` per logical segment. Their renderers remain hidden because the current Physics API obtains triangle geometry from `MeshRenderer.MeshData`.

The visual group span is selected from the active logical window diameter:

| Logical window diameter | Visual segments per mesh edge |
|---:|---:|
| 1–4 | 1 |
| 5–11 | 2 |
| 12 or more | 4 |

For the current sandbox settings (`RenderDistance = 6`), the logical collision window contains 13 × 13 = 169 chunks. World alignment produces a 4 × 4 set of 16 visual meshes. The visual window may extend beyond the collision window by less than one visual group at its edges; collision coverage remains exactly the configured logical window.

This grouping avoids one draw batch per logical collision chunk. The current renderer batches opaque renderers by mesh and material identity, so every independently generated visual chunk still requires its own mesh batch. The selected grouping keeps that count bounded while allowing the visual chunks that remain in range to retain their Entity, Mesh, GPU cache entry, and bounds metadata.

Visual and collision mesh generation remains CPU-only. `BuildGridMesh()` produces a managed `Mesh`; the corresponding Entity, Transform, MeshRenderer, and optional Collider are attached afterward on the Scene-owning thread. No worker accesses Scene or creates GPU resources. Both visual and collision chunks are created before obsolete chunks are removed. If creation fails, newly created chunks are rolled back and the previous active window remains tracked.

When a chunk leaves the active range, Terrain removes its Entity through `Scene.Remove()`. `MeshRenderer.OnRemoved()` releases its logical Mesh reference. The M3 renderer cache then moves the GPU buffers to pending disposal and retires them only after their last-use submission fence completes. Terrain does not dispose GPU resources directly.

The performance diagnostic JSON records the current and observed-maximum visual and collision chunk counts. For the default sandbox settings, the expected stable counts are 16 visual chunks and 169 collision chunks. The runtime test must also verify that live mesh-resource and bounds-cache counts return to a stable range during long traversal, and that the pending GPU disposal queue drains after streaming settles.
