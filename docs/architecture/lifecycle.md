# Entity, Module, and Scene Lifecycle

This document describes the lifecycle behavior currently implemented by `Veonex.Core.Entity`, `Veonex.Core.Module`, and `Veonex.Core.Scene`.

It covers entity creation and removal, module attachment and detachment, lifecycle callbacks, exception handling, structural mutation restrictions, and the distinction between Core and UI lifecycle semantics.

The document describes the inspected implementation. It does not specify planned behavior for future systems.

## 1. Core ownership model

Veonex Core uses a scene-owned Entity/Module model:

- A `Scene` owns the entities attached to it.
- An `Entity` belongs to one `Scene` during its active lifetime.
- An `Entity` stores its attached `Module` instances.
- A `Module` belongs to one `Entity` during its active lifetime.
- Lifecycle callbacks execute synchronously as part of the operation that changes the corresponding lifecycle state.

Entity and Module removal are terminal operations. A removed Entity cannot be attached to another Scene, and a removed Module instance cannot be attached to an Entity again.

Structural changes use fail-fast validation. They are not deferred through a command queue.

## 2. Entity lifecycle

### 2.1. States

An Entity has three lifecycle states:

| State | Description |
|---|---|
| `Active` | The Entity belongs to a Scene and accepts normal access and structural changes. |
| `Removing` | The Entity is being removed. Its Scene association and remaining registered modules are available to teardown callbacks, but structural changes are prohibited. |
| `Removed` | Teardown has completed. The Scene reference is cleared and guarded Entity access is rejected. |

The normal transition is:

```text
Active
  |
  | Scene.Remove(entity)
  v
Removing
  |
  | module teardown and entity cleanup complete
  v
Removed
```

There is no transition back to `Active`.

### 2.2. Creation and ownership

Entities are created through `Scene.Add()`:

```csharp
Scene scene = new();
Entity entity = scene.Add("Player");
```

The Entity constructor is internal. An Entity is created already associated with its owning Scene; application code cannot create a detached Entity directly.

An explicit non-whitespace name must be unique within the Scene. If no usable name is supplied, the Scene generates one.

An Entity cannot be transferred to another Scene. Once removed, it cannot be attached again.

### 2.3. Access while an Entity is being removed

While an Entity is in `Removing`, its guarded accessors still work:

- `Id`
- `Name`
- `Scene`
- `Has<T>()`
- `Get<T>()`, for modules that remain registered

The Entity is removed from the Scene's entity collection and name index before its module teardown begins. Therefore, the former Entity is no longer returned by `Scene.Find()` and is no longer present in `Scene.Entities` during its teardown callbacks.

The Entity cannot be structurally modified in this state. Operations that require an active Entity, such as `Rename`, `Add<T>()`, and `Remove<T>()`, fail.

After the Entity reaches `Removed`, guarded public access throws `ObjectDisposedException`. The Scene reference has been cleared.

## 3. Module lifecycle

### 3.1. States

A Module has four lifecycle states:

| State | Description |
|---|---|
| `Unattached` | The instance has not participated in an Entity lifecycle. |
| `Attached` | The module is registered on an Entity. |
| `Removing` | The module has been removed from its Entity's module collection and its `OnRemoved()` callback is executing. |
| `Removed` | The module's lifecycle has ended and its owner reference has been cleared. |

The normal transition is:

```text
Unattached
    |
    | Entity.Add<T>()
    v
 Attached
    |
    | Entity.Remove<T>() or Scene.Remove(entity)
    v
 Removing
    |
    | OnRemoved() returns or throws
    v
 Removed
```

A failed `OnAdded()` follows a rollback path from `Attached` directly to `Removed`:

```text
Unattached -> Attached -> Removed
                  |
                  | OnAdded() throws; registration is rolled back
```

A Module instance cannot be attached again after it reaches `Removed`. This also applies to an instance whose initial attachment failed during `OnAdded()`.

### 3.2. Owner access

`Module.Entity` exposes the current owner.

During `OnAdded()` and `OnRemoved()`, the owner reference is available. After removal or failed addition, the owner reference is cleared and accessing `Module.Entity` throws `ObjectDisposedException`.

Derived Module properties and methods should call the protected `ThrowIfRemoved()` helper before accessing their own state. The helper rejects the `Removed` state; it does not itself require the module to be attached and permits access while the module is `Removing`.

## 4. Adding modules

Modules are added through `Entity.Add<T>()`:

```csharp
Transform transform = entity.Add<Transform>();
Camera camera = entity.Add<Camera>();
```

Only one module of a given exact runtime type can be registered on an Entity. `Get<T>()`, `Has<T>()`, and `Remove<T>()` use exact runtime type matching; assignable/base-type lookup is not provided by these methods.

### 4.1. Attachment order

A successful addition follows this sequence:

1. Verify that the Entity is active.
2. Verify that structural mutation is allowed in the Scene.
3. Reject an existing module of the same exact runtime type.
4. Ensure module storage has sufficient capacity.
5. Begin a Scene lifecycle operation.
6. Construct the new module.
7. Attach the module to the Entity.
8. Register the module in the Entity's module collection.
9. Invoke `OnAdded()`.
10. On success, update the module and Scene structure versions.
11. End the lifecycle operation and return the module.

The module is registered before `OnAdded()` executes. It is therefore discoverable through `Entity.Get<T>()` and `Entity.Has<T>()` during its own callback.

This also allows an `OnAdded()` callback to inspect prerequisite modules already attached to the Entity. For example, `Light.OnAdded()` checks that a `Transform` is present.

The Scene lifecycle guard covers module construction as well as `OnAdded()`. A constructor or callback that attempts a nested structural change in the same Scene is rejected.

### 4.2. Rollback when OnAdded throws

If `OnAdded()` throws:

- The module is removed from the Entity's module collection.
- The module's owner reference is cleared.
- The module enters the terminal `Removed` state.
- The original exception propagates to the caller.
- The failed module is not left registered.
- A subsequent attempt to add a new instance of the same module type is allowed.

`OnRemoved()` is **not** called when `OnAdded()` fails.

A module that allocates resources during `OnAdded()` must release any partially initialized resources itself before propagating an exception. The Core rollback only restores the module registration and owner lifecycle state; it is not a general resource rollback mechanism.

The failed addition does not commit a module-structure version change or notify the Scene that the module structure changed.

## 5. Removing an individual module

Modules are removed through `Entity.Remove<T>()`:

```csharp
bool removed = entity.Remove<Camera>();
```

The method returns `false` if no module of the requested exact runtime type is registered.

A successful removal follows this sequence:

1. Verify that the Entity is active and structural mutation is allowed.
2. Find the registered module.
3. Begin a Scene lifecycle operation.
4. Move the module to `Removing`.
5. Remove it from the Entity's module collection.
6. Update the module and Scene structure versions.
7. Invoke `OnRemoved()`.
8. Clear the module's owner reference and move it to `Removed` in a `finally` block.
9. End the lifecycle operation.

### 5.1. State during OnRemoved

The module is already absent from the Entity's module collection when `OnRemoved()` executes.

Consequently:

- `Entity.Has<T>()` returns `false` for the removed module type.
- `Entity.Get<T>()` cannot retrieve the removed module.
- `Module.Entity` still returns the former owner.
- The module can access its own state while the callback executes, provided its derived members follow the `ThrowIfRemoved()` convention.

This ordering allows cleanup code to use the former Entity without leaving the module registered.

### 5.2. Exceptions during OnRemoved

If `OnRemoved()` throws:

- The module remains removed from the Entity.
- Its owner reference is cleared in `finally`.
- The module cannot be reattached.
- The callback exception propagates to the caller.

Removal is not rolled back when a callback fails. An individual `Entity.Remove<T>()` invokes only one module callback, so it propagates that callback's exception directly.

## 6. Removing an Entity from a Scene

Entity removal is performed through `Scene.Remove()`:

```csharp
bool removed = scene.Remove(entity);
```

Removing an Entity is a terminal operation, not a reversible detach.

### 6.1. Removal sequence

The operation follows this order:

1. Begin a Scene lifecycle operation.
2. Verify that the Entity is actively attached to this Scene.
3. Move the Entity to `Removing`.
4. Remove it from the Scene's entity collection.
5. Remove its former name from the Scene's name index, if the index maps that name to this Entity.
6. Notify the Scene that its structure has changed.
7. Remove all attached modules in reverse attachment order.
8. Complete the Entity teardown and clear its Scene reference.
9. Report any collected callback failures.
10. End the Scene lifecycle operation.

If the Entity is not actively attached to the Scene on which `Remove()` was called, the method returns `false`.

A successfully removed Entity cannot be added to another Scene.

### 6.2. Module teardown order

Modules are removed in reverse attachment order.

For example, if an Entity contains modules in this order:

```text
Transform
Camera
MeshRenderer
Light
```

The teardown callback order is:

```text
Light.OnRemoved()
MeshRenderer.OnRemoved()
Camera.OnRemoved()
Transform.OnRemoved()
```

Each module is removed from the Entity's collection before its callback executes. Its owner reference is cleared in a `finally` block after that callback.

### 6.3. Exception handling

An exception from one module's `OnRemoved()` does not prevent the remaining module callbacks from being attempted.

During Entity teardown:

- Each module callback is attempted in reverse attachment order.
- Callback exceptions are collected.
- Module detachment continues after a callback failure.
- Entity teardown is completed after the module loop.
- Failures are reported after cleanup.

The exception policy is:

| Callback failures | Reported result |
|---|---|
| None | `Scene.Remove()` returns `true`. |
| One | The original exception is rethrown with its original stack trace preserved. |
| More than one | An `AggregateException` is thrown. Its inner exceptions follow callback/teardown order. |

The Entity remains removed even when `Scene.Remove()` throws because one or more callbacks failed. The exception reports cleanup failures; it does not indicate that Entity removal was rolled back.

These guarantees concern exceptions thrown by module callbacks. They do not imply recovery from arbitrary runtime failures such as process termination or resource exhaustion during the teardown machinery itself.

## 7. Scene update behavior

`Scene.Update(double deltaTime)` updates registered modules sequentially.

The update order is deterministic:

1. Entities in Scene insertion order.
2. Modules in attachment order within each Entity.

The Scene maintains an update-module cache. Structural changes mark the cache dirty and clear stale cached module references. The cache is rebuilt when required before a subsequent update.

If a module's `Update()` throws, the exception propagates and the remaining modules are not updated during that invocation. The Scene's updating flag is reset in a `finally` block, allowing a later update attempt.

Calling `Scene.Update()` recursively is prohibited. Calling it while a lifecycle operation is active is also prohibited.

## 8. Structural mutation restrictions

Structural mutation is prohibited during:

- `Scene.Update()`;
- an active lifecycle operation on the same Scene.

These restrictions apply to operations that change Scene or Entity structure, including:

- `Scene.Add()`;
- `Scene.Remove()`;
- `Entity.Add<T>()`;
- `Entity.Remove<T>()`;
- `Entity.Rename()`.

Renaming is treated as a structural operation even though it does not change the module update cache.

### 8.1. Lifecycle callback restrictions

Lifecycle callbacks execute while the Scene lifecycle guard is active. A callback cannot start another structural operation on the same Scene, even if it attempts to modify a different Entity.

For example, an `OnAdded()` callback cannot add another Entity or rename another Entity in the same Scene.

The restriction prevents nested changes from observing or producing partially completed structural operations.

### 8.2. Update restrictions

Modules cannot add or remove Entities or modules from `Update()`. They also cannot rename Entities during that update.

An attempted structural mutation throws `InvalidOperationException` before the requested change is applied.

The current implementation uses fail-fast behavior. It does not queue mutations for a later frame.

Non-structural changes to module properties remain possible during update, subject to the individual module API.

### 8.3. Threading

The lifecycle guards prevent reentrant structural operations; they are not synchronization primitives.

`Scene`, `Entity`, and their module collections do not provide a general thread-safety guarantee. Concurrent structural access and update execution are unsupported unless externally synchronized.

Worker threads should produce data for later application by the appropriate Scene-owning execution context rather than directly modifying Scene structure.

## 9. Access and exception reference

| Situation | Behavior |
|---|---|
| `Entity.Get<T>()` for an attached module | Returns the registered module. |
| `Entity.Get<T>()` for a missing module | Throws `InvalidOperationException`. |
| Duplicate exact module type | `Entity.Add<T>()` throws `InvalidOperationException`. |
| Access to Entity during `Removing` | Guarded diagnostic properties and remaining registered modules are accessible. |
| Access to Entity after `Removed` | Guarded public access throws `ObjectDisposedException`. |
| Access to `Module.Entity` before attachment | Throws `InvalidOperationException`. |
| Access to `Module.Entity` during `OnRemoved()` | Returns the former owner. |
| Access to `Module.Entity` after removal | Throws `ObjectDisposedException`. |
| Add after failed `OnAdded()` | A new module instance may be added. |
| Reattach a previously removed module instance | Prohibited. |
| Remove a missing module | Returns `false`. |
| Remove an Entity not attached to the specified Scene | Returns `false`. |
| Structural mutation during update or lifecycle callbacks | Throws `InvalidOperationException`. |

Derived module members must call `ThrowIfRemoved()` to enforce the terminal access policy for their own properties and methods.

## 10. Resource ownership boundary

The Entity/Module lifecycle defines ownership of module attachment and access to the owning Entity. It does not automatically define ownership or disposal of every object referenced by a module.

For example, `MeshRenderer` stores references to `Mesh` and `Material`. Removing the module does not, by itself, dispose those objects or establish that they are no longer used elsewhere.

Mesh and GPU resource lifetime is a separate resource-ownership concern addressed by the renderer/resource ownership workstream.

## 11. Mesh and renderer resource ownership

`MeshRenderer` owns one logical reference to the `Mesh` assigned to its `Mesh` property. This reference is independent of ordinary managed references held by application code.

- Assigning a different mesh acquires the new mesh before releasing the previous mesh.
- Assigning the same mesh again is a no-op.
- Assigning `null`, removing `MeshRenderer`, or removing its Entity releases the renderer's reference.
- Multiple renderers may reference the same mesh. The mesh's final-release notification is raised only when the last renderer reference is released.
- A `Mesh` strongly references its `MeshData`. `MeshData` retains the arrays supplied to its constructor; it does not copy them or implement explicit disposal. The application may also retain the `Mesh` independently of any renderer.

The renderer owns the GPU `MeshBuffer` independently from the managed `MeshData`:

1. The GPU mesh cache creates one resource for a mesh on first use and shares it across renderers.
2. The final renderer release moves the GPU resource from the live cache to a pending-disposal cache. A later acquire can restore the same resource before it is destroyed.
3. Every submitted frame that used a mesh is associated with a monotonically increasing submission serial and a GPU fence.
4. A pending resource is disposed only after the fence for its last using submission has completed. Pending-resource pressure (16 resources, 64 MiB estimated bytes, or 120 frames) may cause the renderer to wait for the required fence to reclaim resources.
5. Renderer shutdown waits for GPU idle before disposing the remaining mesh resources and frame fences.

The renderer keeps at most three frame submissions in flight. Fence completion, rather than `SwapBuffers()`, is the condition used for mesh-buffer destruction.

`SceneCollector` subscribes to the mesh's final-release notification while it has bounds metadata for that mesh. It removes the bounds entry and mesh-keyed opaque, transparent, and shadow batches when the final reference is released. Release callbacks only enqueue work; cache mutation happens on the renderer thread, including frames where the window's render target is temporarily unavailable.

GPU byte diagnostics sum the requested sizes of mesh vertex/index buffers. They are estimates of buffer allocation size, not measurements of physical GPU memory committed by the driver. Pending-disposal metrics report resources whose last using submission has not yet completed. Resource, buffer, and bounds-entry counters are logical cache counts.

The current cache is keyed by mesh identity. `MeshData` exposes its backing arrays, and mutating those arrays after renderer residency does not invalidate or rebuild the cached GPU buffers or bounds. Treat mesh geometry as immutable while it is in use; versioned geometry updates are a separate unresolved API decision.

This contract covers mesh buffers and mesh bounds metadata. It does not establish ownership or eviction policy for material, texture, shader, or descriptor caches.

## 12. UI lifecycle comparison

`Veonex.UI.Element` and `Veonex.UI.UIModule` use a related owner/module pattern, but they do not implement the same lifecycle contract as Core. The differences below describe the currently inspected UI code and should not be mistaken for Core guarantees.

### 12.1. UI module attachment and removal

`Element.Add(module)` performs the following operations:

1. Rejects a duplicate exact runtime module type.
2. Rejects a module whose `Element` property is already non-null.
3. Assigns `module.Element` to the target Element.
4. Registers the module in the Element's module dictionary.
5. Invokes `OnAdded()`.

If `OnAdded()` throws, the module is removed from the dictionary, `module.Element` is set to `null`, and the exception propagates. `OnRemoved()` is not called for this failed addition.

`Element.Remove<T>()` removes the module from the dictionary before invoking `OnRemoved()`. The `Element` reference remains available during the callback and is set to `null` in `finally`, including when the callback throws.

### 12.2. UI module reuse

Unlike Core `Module`, `UIModule` has no explicit `Unattached/Attached/Removing/Removed` state and no terminal `ThrowIfRemoved()` guard.

After a successful removal, the module's `Element` property is set to `null`, so the same instance can be added to an Element again. An instance whose `OnAdded()` failed can also be added again after rollback.

The `Element` property is declared non-nullable in the source but is assigned `null!` when detached. UI module implementations must therefore treat it as unavailable outside an attachment callback/lifetime.

### 12.3. UI structural mutation and updates

The UI code does not have the Scene lifecycle guard used by Core. UI lifecycle callbacks can perform nested Element/module mutations.

`Element.UpdateTree()` takes snapshots of the current module and child collections before iterating them. Before updating a module, it verifies that the module is still owned by the Element and still registered under its exact runtime type. Before updating a child, it verifies that the child still has the current Element as its parent.

As a result, additions made after a snapshot are not processed by that snapshot, while removed/reparented entries are skipped when their ownership checks fail. This is a different mutation policy from Core's fail-fast prohibition during `Scene.Update()`.

The supplied UI implementation does not establish a general thread-safety or reentrant-update guarantee.

### 12.4. Element hierarchy

An Element can have at most one parent. `AddChild()` rejects self-parenting, an already-parented child, and hierarchy cycles. `RemoveChild()` and `ClearChildren()` clear the affected children's `Parent` references. A detached child can subsequently be attached elsewhere.

Element hierarchy mutation is separate from Core Scene/Entity ownership. Removing a child from its parent is not equivalent to permanently removing an Entity from a Scene.

## 13. Current limitations

The inspected Core lifecycle implementation does not provide:

- reattaching an Entity to another Scene;
- reusing a Module instance after removal or failed addition;
- deferred structural mutation;
- automatic `OnRemoved()` cleanup after a failed `OnAdded()`;
- general thread-safe Scene mutation;
- automatic disposal of arbitrary resources referenced by modules; `MeshRenderer` has the specific mesh-reference contract documented in section 11;
- a parent/child Entity hierarchy.

The inspected UI lifecycle does not provide:

- a terminal UI module state equivalent to Core `ModuleState.Removed`;
- a Core-style Scene lifecycle mutation guard;
- a general thread-safe or reentrant update contract.

These statements describe current implementation limits, not commitments about future functionality.

## 14. Summary

The Core lifecycle is based on three rules:

1. **Registration precedes `OnAdded()`.** A module is discoverable during initialization, and failed initialization rolls back registration and ownership.
2. **Detachment precedes completion of `OnRemoved()`.** A removed module is no longer registered, but its former owner remains accessible during cleanup.
3. **Entity removal is terminal and completes teardown after callback failures.** Module callbacks are attempted in reverse attachment order, the Entity reaches `Removed`, and callback failures are reported afterward.

Core structural changes are synchronous and fail fast during updates and lifecycle operations. UI uses a related but different lifecycle and update-mutation policy, as described above.
