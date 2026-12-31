# Rendering overview

This document describes the current rendering architecture and the resource-lifetime boundaries implemented by `Veonex.Render`. It documents the existing renderer rather than a proposed decomposition. `RenderBackend` remains the main coordinator; extracting its responsibilities is tracked separately under M7.

## 1. Scope and ownership

`RenderBackend` coordinates the SDL3 window, Vulkan graphics device, frame submission, scene collection, render passes, GPU resources, UI rendering, and optional diagnostics.

The backend creates a Vulkan window through SDL3 and creates the `GraphicsDevice` with the current NeoVeldrid integration. The current platform-specific swapchain setup has Windows and Linux branches; other operating systems are rejected by the renderer. `WindowParameters` controls the requested window size, title, VSync, resizability, and fullscreen state. Its defaults are 1280x720, VSync disabled, resizable, and windowed.

The backend owns the graphics device and the resources created from its factory, including command lists, frame fences, pipelines, shader objects, camera and lighting resources, shadow and occlusion resources, mesh buffers, material resources, textures, samplers, the UI renderer, and the optional GPU texture compressor. The SDL window is also destroyed by the backend.

The renderer uses a zero-to-one depth range and the standard clip-space Y direction in its graphics-device options. The main camera rendering path uses the engine's Reverse-Z projection convention. Coordinate, matrix, and depth conventions are documented in [Coordinate system](../architecture/coordinate-system.md).

## 2. Frame flow

The public frame entry point is `RenderBackend.RenderFrame(scene, camera, time, uiDocument)`. Rendering and scene collection are synchronous on the calling thread; the backend does not build an immutable render snapshot or perform scene traversal on a worker thread.

A frame follows this order:

1. Increment the render-frame serial, poll completed submission fences, process queued mesh releases in the mesh cache and scene collector, and retire mesh resources whose last-use submissions have completed.
2. Return early when the current render-target extent is zero or negative. Resource-release processing occurs before this check.
3. Prepare the camera matrices and collect visible scene instances. The collector traverses the live `Scene`, validates renderable entities, calculates or retrieves mesh bounds, performs frustum culling, and builds opaque and transparent batches.
4. Sort transparent batches and pack instance data for GPU upload. Occlusion culling is selected only when the backend reports support and the opaque instance count reaches the current threshold of 64.
5. Prepare the optional UI document, prepare shader programs needed for the frame, find the directional light, and collect shadow casters when shadow mapping is supported and an enabled directional light is available.
6. Upload instance, camera, and lighting data.
7. Record the required command passes: the shadow pass when enabled, the Hi-Z/occlusion-culling work when selected, and the main pass.
8. Submit the command list with a newly created fence and monotonically increasing submission serial. Record the serial as the last-use submission for every mesh used by the submitted frame.
9. Present with `SwapBuffers`, poll completed fences again, process newly queued releases, and retire any mesh resources that are now safe to destroy.
10. Publish the completed frame's diagnostic snapshot when diagnostics are compiled in.

The backend allows at most three submitted frames to remain in flight. Before another submission would exceed that limit, it waits for the oldest frame fence. Fence completion, not the return from `SwapBuffers`, is the condition used to determine when a mesh buffer can be destroyed.

## 3. Scene collection and batching

`SceneCollector` reads the live `Scene` and considers an entity renderable when it has a visible `MeshRenderer`, a non-null mesh and material, a `Transform`, and mesh data with vertices, indices, and normals. Materials with zero opacity or zero albedo alpha are skipped.

Mesh positions are converted from the engine's double-precision values to float render-space values. The collector computes a local bounding sphere from mesh positions and scales its radius by the maximum absolute transform scale. It uses this sphere for frustum culling. Instance positions are made camera-relative before they are packed for rendering.

The current batch keys are:

- Opaque and transparent batches: mesh identity plus material identity.
- Shadow batches: mesh identity.

Opaque batches share one draw submission per mesh/material batch and use instanced rendering. The optional occlusion path performs a depth pass, builds a Hi-Z mip chain, and dispatches compute culling before the main opaque pass.

Transparency is currently approximate at batch granularity. Instances are sorted back-to-front inside each transparent mesh/material batch, and batches are then ordered by their average view depth. This is not a global sort of every transparent instance across all batches. Materials are classified as transparent based on opacity, albedo alpha, alpha-blending state, or the referenced texture's alpha channel.

Texture-alpha classification can call the renderer's texture-loading path when the alpha result is not cached. Moving expensive image/texture work out of the scene-collection path remains a separate renderer task; it is not part of the M3 mesh ownership contract.

## 4. Mesh GPU resource lifetime

The CPU-side `Mesh` and `MeshData` lifetime and the renderer reference contract are defined in [Core lifecycle](../architecture/lifecycle.md), under *Mesh and renderer resource ownership*. This section describes the corresponding GPU-side behavior.

`MeshResourceCache<MeshBuffer>` is owned by `RenderBackend` and keyed by `Mesh.Id`. It maintains two states:

- **Live:** the GPU mesh resource is available for rendering while the mesh has at least one active `MeshRenderer` reference.
- **Pending disposal:** the final renderer reference has been released, but the GPU resource is retained until its last-use submission has completed.

When a render pass needs a mesh buffer, the backend acquires it from the cache. An existing live resource is reused. A pending resource is restored to the live cache if the mesh is reacquired before disposal. Otherwise the cache creates a `MeshBuffer` from the mesh data and subscribes to the mesh's final-reference-release notification.

The current `MeshBuffer` contains position, normal, UV, and index buffers. The renderer requires a normal stream. When source mesh data has no UVs, the renderer uploads a zero-filled UV stream. Buffer creation is failure-safe: buffers created before a later allocation or upload failure are disposed before the exception is propagated.

The final-reference callback does not mutate renderer dictionaries directly. It enqueues the released mesh in a thread-safe queue. The renderer thread drains that queue and moves the matching live resource to pending disposal. Each resource records the greatest submission serial of a frame that used it. The resource is disposed only after that serial is no greater than the completed submission serial reported by the frame-fence queue.

If a pending resource is reacquired before retirement, it returns to the live state instead of being destroyed and recreated. This avoids discarding a resource during short unload/reload cycles.

Pending disposal is allowed temporarily. The current pressure thresholds are:

- 16 pending resources;
- 64 MiB of estimated pending mesh-buffer bytes;
- 120 render frames since a resource entered the pending state.

When a threshold requires reclamation, the backend waits for the required last-use submission and retires completed resources. These values are cache-pressure thresholds, not a promise that the graphics driver commits or reports exactly the same physical memory amount.

During backend shutdown, the renderer waits for GPU idle, completes and disposes outstanding frame fences, and then disposes the remaining live and pending mesh resources with the other backend-owned resources.

## 5. SceneCollector metadata lifetime

`SceneCollector` caches a bounding sphere per mesh identity and retains mesh-keyed opaque, transparent, and shadow batches between collection operations. It subscribes to the mesh's final-reference-release notification while bounds metadata exists for that mesh.

The final-reference callback only enqueues the mesh. The collector processes queued releases on the renderer thread, removes the bounds entry, and removes the corresponding mesh-keyed batches. Shared meshes retain their bounds metadata and batches until their final renderer reference is released.

This cache is not cleared every frame. Its lifetime follows the mesh reference lifetime, while its contents are reused during subsequent scene collections. The collector is cleared during backend shutdown and unsubscribes from the remaining mesh notifications.

## 6. Other renderer caches

The mesh cache is the cache with the explicit per-mesh release and fence-based retirement policy established by M3. Other renderer caches currently have different ownership rules:

- Shader program resources are cached by resolved shader path.
- Material resources are cached by material identity and contain the material buffer and resource set.
- Textures and texture-alpha results are cached by normalized texture path.
- Samplers, shared layouts, pipelines, shadow resources, Hi-Z resources, instance buffers, and UI resources are owned by the backend or their corresponding renderer subsystem.

Material, texture, and shader caches do not use the mesh reference-count/pending-disposal contract. Their current cleanup boundary is backend disposal; a general per-item eviction or content-invalidation policy is not established by M3. Resource-set replacement safety against in-flight GPU work and cache invalidation for changed content remain separate renderer tasks.

## 7. Specialized Wheat vertex convention

The generic renderer vertex layout remains Position, Normal, and UV. `MeshData` and
`MeshBuffer` do not expose an optional custom vertex stream as part of this stabilization
work.

`WheatField` prepares its source meshes through the internal `WheatVertexEncoding`
convention. The source normal is normalized, then scaled by a magnitude that stores the
normalized blade-height weight:

```text
heightWeight = clamp(localY + 0.5, 0, 1)
encodedNormal = normalize(sourceNormal) * (1 + heightWeight)
```

The `Wheat.ves` vertex shader decodes the weight with
`clamp(length(Normal) - 1, 0, 1)`, applies the existing `pow(weight, 1.35)` blade response,
and normalizes the vector before using it as a normal. The encoded magnitude is therefore
not a general-purpose normal value.

This convention is valid only for meshes prepared by `WheatField` and rendered with the
matching `Wheat` shader. It must not be reused as an ordinary shading normal stream or
assumed by unrelated materials. Adding a generic custom vertex attribute remains a
separate renderer API decision.

## 8. Diagnostics

When `VEONEX_RENDER_DIAGNOSTICS` is defined, `RenderBackend.LastFrameStatistics` exposes the most recently completed frame's counters and CPU-side timing measurements. The render project enables this symbol by default unless `VeonexRenderDiagnostics` is overridden. The game can also compile its HUD/session diagnostics under the same symbol.

The M3 resource counters include:

- live mesh resource count;
- live GPU mesh buffer count;
- estimated live mesh-buffer bytes;
- pending GPU disposal count, buffer count, and estimated bytes;
- scene bounds-cache entry and release counts;
- mesh resource acquire/release counts;
- mesh cache hit/miss counts;
- material and texture cache counts.

The resource and buffer counts are logical cache counts. Estimated mesh-buffer bytes are calculated from the requested sizes of the position, normal, UV, and index buffers; they are not a measurement of physical VRAM committed by the graphics driver. Pending-disposal values represent resources waiting for completion of their last-use submission.

Frame timing values are CPU-side durations. In particular, `SubmitCommands` and `SwapBuffers` measure the duration of those CPU calls, not GPU execution time. `FramePreparation` includes scene collection, transparent sorting, and instance packing; these substage timings must not be added to the enclosing frame-preparation value.

## 9. Current constraints and open work

The following limitations are intentional boundaries of the current implementation and must not be mistaken for completed renderer features:

- Scene traversal and render collection are synchronous and read the live `Scene`; there is no immutable render snapshot.
- `MeshData` exposes its backing arrays. Mutating geometry after the mesh becomes renderer-resident does not rebuild its GPU buffers or cached bounds. Treat mesh geometry as immutable while it is in use. A versioned geometry-update contract remains an open API decision.
- Mesh resource lifetime is explicit, but material, texture, shader, and descriptor cache eviction/invalidation policies are not generalized.
- Transparent ordering is batch-level, not a global per-instance ordering guarantee.
- Texture alpha detection may trigger texture loading during scene collection.
- Renderer ownership boundaries have not yet been fully extracted from `RenderBackend`; that refactor is tracked under M7.

For the mesh/CPU ownership contract, see [Core lifecycle](../architecture/lifecycle.md). For coordinate, matrix, camera, and depth conventions, see [Coordinate system](../architecture/coordinate-system.md). The next streaming and shutdown work is tracked in [the engine stabilization plan](../plans/engine-stabilization-plan.md), under M4.
