# Veonex Engine Stabilization and Audit Remediation Plan

**Status (2026-12-31):** Overall plan In Progress — M0–M4 Complete; M5–M9 Not Started

---

## 1. Purpose

This plan defines a practical, ordered response to the findings in the Veonex full-engine audit.

The goal is not to redesign Veonex from scratch, replace its architecture with a different programming model, or add features merely because other engines have them. The goal is to make the systems that already exist predictable, safe to extend, and understandable to developers who did not write them.

The audit identified several places where individual subsystems have useful implementations but do not share sufficiently clear contracts. The most important examples are:

- `Entity`, `Module`, and `Scene` do not yet have fully consistent exception-safe lifecycle semantics.
- Removing a scene object does not currently imply that its CPU-side metadata and GPU resources are released.
- Physics collision shapes are coupled to visual mesh rendering.
- The frame order and the point at which streamed world changes become visible are defined by the demo loop rather than by a documented engine contract.
- Background generation and shutdown do not have a sufficiently strict completion and ownership contract.
- Several important mathematical, rendering, and asset conventions are implicit rather than documented and tested.

The work must address these foundations before Veonex grows more complex systems on top of them.

## 2. Desired outcome

At the end of this plan, Veonex should have the following properties:

1. **Predictable object lifecycle.** Adding, removing, detaching, and tearing down modules and entities has explicit behavior, including when callbacks throw exceptions.
2. **Explicit resource ownership.** CPU and GPU resources have clear owners, release conditions, and diagnostics. Streaming can unload resources rather than only removing scene references.
3. **Independent physics geometry.** A primitive collider does not need a `MeshRenderer` or a renderable mesh to exist.
4. **Deterministic world updates.** Structural world changes, streaming commits, physics synchronization, and rendering happen at documented boundaries.
5. **Safe asynchronous work.** Background jobs cannot commit into a disposed system, use destroyed dependencies, or exceed configured in-flight memory reservations without accounting.
6. **Testable conventions.** Core lifecycle, mathematics, and critical physics/resource semantics have automated regression coverage.
7. **Understandable subsystem boundaries.** `RenderBackend`, `WheatField`, and the application entry point do not continue accumulating unrelated responsibilities.
8. **Accurate documentation.** Repository documentation describes the actual implementation and explicitly lists unsupported or unfinished behavior.

These are architectural outcomes, not a requirement to introduce a specific class hierarchy or framework.

## 3. Scope and non-goals

### 3.1. In scope

- Fixes for confirmed P0 defects from the audit.
- High-risk P1 architecture work that blocks correct streaming or subsystem independence.
- Tests and diagnostics needed to prove the changes.
- The minimum architecture and subsystem documentation required to explain the new contracts.
- Incremental refactoring that preserves existing rendering and gameplay behavior unless a behavior change is explicitly part of a fix.

### 3.2. Out of scope for this stabilization effort

The following systems are not prerequisites for completing this plan:

- A complete ECS rewrite.
- A generalized job-system framework.
- A full editor or visual scripting system.
- An animation graph or skeletal animation system.
- Audio, networking, scripting VM, or navigation systems.
- A generalized asset database or hot-reload framework before the basic asset lifetime contract exists.
- A complete UI framework with every interaction feature.
- A transform hierarchy before matrix and transform conventions are documented and tested.
- A generic render graph introduced only to reorganize existing render passes.

These may become valid future projects. They should not be mixed into foundational fixes unless a concrete requirement makes them necessary.

### 3.3. Preserve existing strengths

The work should preserve and build on existing useful mechanisms, including:

- the current project separation between Core, Mathematics, Assets, Render, Physics, Input, UI, and Game;
- double-precision world mathematics;
- the current entity/module model unless tests demonstrate that a specific part cannot meet its contract;
- existing batching, instancing, shadows, Hi-Z, and shader functionality;
- the Physics reference-counted collision-shape cache as a useful ownership pattern;
- the separation already attempted between CPU-side WheatField generation and scene/GPU-side commit work.

A refactor is not successful merely because the resulting code looks more abstract. It must improve a measurable contract without introducing unnecessary complexity.

## 4. Rules for carrying out the work

### 4.1. One contract at a time

Each change should address one clearly stated behavior or ownership rule. Avoid combining a lifecycle rewrite, renderer pass rewrite, and performance optimization in the same change.

### 4.2. Preserve behavior unless behavior is the defect

For example, extracting a renderer resource cache should not also change shadow filtering, depth conventions, batching order, or shader semantics. Any intentional behavior change must be named and tested separately.

### 4.3. Do not solve demo-specific problems inside generic engine types

`Scene` should not contain Terrain or WheatField knowledge. `RenderBackend` should not gain special-case knowledge of a demo module or a specific vegetation system. Demo-specific generation and world policy belong in the demo/application layer; generic engine interfaces should expose only the capabilities actually needed by multiple systems.

### 4.4. Keep modules lightweight

A `Module` should describe or update behavior attached to an entity. Avoid turning modules into large managers that schedule jobs, own global caches, or coordinate unrelated systems. Place orchestration in an appropriate subsystem or application service.

### 4.5. Make ownership visible

For every resource introduced or cached, answer:

- Who creates it?
- Who owns it?
- Can it be shared?
- How is sharing represented?
- Who releases it?
- When is release safe?
- What happens if creation fails halfway through?
- How can its live and pending memory usage be measured?

If these questions do not have explicit answers, the resource contract is not complete.

### 4.6. No silent fallbacks for invalid state

Do not hide lifecycle or ownership defects behind broad catch-and-ignore blocks. Cleanup should be best-effort where necessary, but failures must remain observable through a defined exception or diagnostic policy.

### 4.7. Document decisions, not implementation trivia

Documentation should explain externally relevant guarantees and limitations. Private helper methods do not need documentation merely because they exist. Public settings that have no effect must be implemented, removed, or explicitly marked as unsupported.

### 4.8. Validate each phase before building on it

A phase is complete only when its acceptance criteria are met. Do not start a dependent refactor while the ownership or lifecycle contract it relies on is still ambiguous.

---

## 5. Priority model

The audit uses P0–P3. This plan keeps that priority model but clarifies how to act on it.

| Priority | Meaning | Expected action |
|---|---|---|
| **P0** | Correctness, lifecycle, or resource problem that can corrupt state, leak resources during normal use, or make shutdown unsafe. | Fix before expanding the affected subsystem. |
| **P1** | Significant architectural or performance issue that limits expected engine use or makes future work unsafe. | Address in the next stabilization milestones. |
| **P2** | API ambiguity, missing capability, maintainability concern, or feature limitation. | Resolve when a real use case or adjacent refactor requires it. |
| **P3** | Optional system or future capability. | Do not schedule as part of this plan without a concrete requirement. |

P0 and P1 do not automatically mean that every finding must be implemented in one large branch. They define order and urgency, not commit size.

---

## 6. Workstream overview and dependency order

The work is divided into milestones. The ordering is intentional: later work depends on guarantees established earlier.

| Milestone | Workstream | Main outcome | Depends on |
|---|---|---|---|
| M0 | Baseline and verification | Reproducible build/test baseline and diagnostics plan | None |
| M1 | Mathematics correctness | Correct plane normalization and tested math conventions | M0 |
| M2 | Core lifecycle | Exception-safe module/entity lifecycle and explicit detach behavior | M0 |
| M3 | Mesh and renderer resource ownership | Explicit CPU/GPU resource lifetime, eviction, and bounded caches | M0, M2 design where applicable |
| M4 | Streaming and asynchronous shutdown | Safe job completion, memory reservations, incremental terrain updates | M3 for reliable unload |
| M5 | Physics decoupling | Collider shapes independent of render meshes and correct gravity-relative grounding | M0, M2 |
| M6 | Frame and world-update contract | Documented phases and safe streaming/physics commit boundary | M2, M4, M5 design |
| M7 | Renderer responsibility refactor | Smaller ownership-focused renderer types without changing rendering behavior | M3 |
| M8 | Assets, platform, UI, and repository consistency | Clear paths, package versions, support matrix, and documented limitations | M0; can overlap after M2 design is stable |
| M9 | Stabilization verification | Regression, stress, and runtime verification on supported hardware | M1–M8 |

**Current progress (2026-12-31):**

- M0 — Complete.
- M1 — Complete.
- M2 — Complete. Core lifecycle implementation, regression tests, lifecycle documentation, repository-wide compatibility review, and runtime verification are complete.
- M3 — Complete. Resource ownership, GPU deferred disposal, bounds-cache eviction, diagnostics, automated tests, and target-machine streaming runtime verification are complete.
- M4 — Complete. Incremental Terrain updates, renderer resource-release integration, WheatField generation and placement separation, deterministic ordering, build-memory reservations, cancellation, awaited shutdown, regression tests, and target-machine runtime verification are complete. The reported automated test run passed **335/335** tests. The runtime record and follow-up verification are documented in §11.7.
- M5–M9 — Not started.

M1 and M2 conventions are documented and covered by regression tests. M3 runtime resource cleanup was verified on the target machine as recorded in §10.7. M4 automated regression coverage and target-machine streaming/shutdown verification are complete. The runtime record preserves the distinction between estimated CPU build memory, requested GPU buffer sizes, and measured process/driver memory; no physical VRAM measurement is claimed.

---


### 7.1. Tasks

- [x] Record the exact .NET SDK/runtime versions used by the repository.
- [x] Confirm the target framework and record package versions used by every project.
- [x] Run `dotnet restore` and `dotnet build --no-restore`.
- [x] Record build results and known warning-count limitations.
- [x] Create separate test projects for Mathematics, Core, and Physics.
- [x] Configure the automated test command using Microsoft Testing Platform.
- [x] Verify that the test projects can execute without opening a graphics window.
- [x] Separate headless test execution from GPU/window runtime verification.
- [x] Record the demo startup procedure and content-path behavior.
- [x] Identify the location of runtime performance diagnostics.
- [x] Verify that renderer statistics are visible and diagnostic JSON files are saved.
- [x] Record the diagnostic build configuration and the observed Vulkan validation/debug output.

### 7.2. Verification notes and limitations

The baseline is documented in:

`docs/development/baseline.md`

Verified results:

- .NET SDK `11.0.100`, target framework `net11.0`.
- `dotnet restore` completed successfully.
- `dotnet build --no-restore` completed successfully.
- `dotnet test` discovered and executed all three test projects.
- The recorded test run had zero failures and zero skipped tests.
- The test classes did not yet contain meaningful behavioral regression checks.
- The game was confirmed to launch, run, and close normally after the content-path issue was fixed.
- Renderer statistics were visible in the HUD.
- Vulkan validation/debug messages were observed.
- Performance diagnostic JSON files were saved under `Logs/Performance/`.
- No vulnerable packages were reported by `dotnet list package --vulnerable --include-transitive`.

Known limitations:

- The exact compiler warning count was not retained.
- The final content-root resolution implementation was not recorded.
- Individual Vulkan message contents and severity were not classified.
- The successful test run confirms test infrastructure execution, not engine correctness.
- Release-build verification after the dependency updates was not included in the recorded results.
- Package version centralization and remaining version drift are tracked separately under M8.

### 7.3. Acceptance criteria

- [x] The expected SDK and build commands are documented.
- [x] The solution restores and builds successfully.
- [x] A headless test command exists and executes successfully.
- [x] The distinction between unit tests and GPU/runtime tests is explicit.
- [x] A baseline test/build result is stored in `docs/development/baseline.md`.

**M0 Status: COMPLETE — 2026-12-19.**

All M0 acceptance criteria have been satisfied. Known limitations and follow-up work are documented in the baseline and subsequent milestones.

---


## 8. Milestone M1 — Mathematics correctness and conventions

**Priority:** P0  
**Status:** COMPLETE — 2026-12-20

**Primary files:**

- `Veonex.Mathematics/DPlane.cs`
- `Veonex.Mathematics/DMatrix4x4.cs`
- `Veonex.Mathematics/DQuaternion.cs`
- `Veonex.Mathematics/DTransform.cs`
- `Veonex.Core/Modules/Transform.cs`
- `Veonex.Core/Modules/Camera.cs`
- `docs/architecture/coordinate-system.md`
- `Veonex.Mathematics.Tests`
- `Veonex.Core.Tests`

**Goal:** remove the confirmed plane-normalization defect and establish tested, documented mathematical conventions used throughout the engine.

### 8.1. MATH-01 — Fix `DPlane` normalization

The original `(normal, d)` constructor normalized the normal without applying the same scale factor to `D`, changing the represented plane.

Completed tasks:

- [x] Normalize the normal and `D` using the same magnitude.
- [x] Define deterministic behavior for zero-length and invalid normals.
- [x] Ensure all constructors accepting plane coefficients follow the same convention.
- [x] Add tests for signed distance, projection, and equivalent scaled plane equations.
- [x] Add tests for invalid input according to the selected API policy.

The implementation preserves the represented geometric plane during normalization.

### 8.2. MATH-02 — Define coordinate and matrix conventions

Documented and tested:

- [x] Handedness.
- [x] World up direction.
- [x] Forward direction.
- [x] Vector/matrix multiplication convention.
- [x] Matrix storage and row/column interpretation.
- [x] Translation placement.
- [x] Quaternion composition order.
- [x] Camera view/projection convention.
- [x] Clip-space depth range.
- [x] Reverse-Z behavior used by the main renderer pass.
- [x] Render-target and shader Y conventions.
- [x] Conversion between double-precision CPU values and float GPU values.
- [x] Core Camera and Transform behavior documented and covered by tests.
- [x] Camera/render smoke test performed in the running game.

The coordinate and matrix conventions are documented in:

`docs/architecture/coordinate-system.md`

The renderer was not modified as part of M1. Its existing Reverse-Z and forward-Z paths were retained.

The source-level view-space Z convention observation is documented separately. The in-game camera/render smoke test completed successfully, with no visible rendering artifacts.

### 8.3. MATH-03 — Establish regression coverage

Completed regression coverage:

- [x] Vector operations and normalization.
- [x] Quaternion identity, composition, rotation, and round-trip behavior.
- [x] Matrix identity, multiplication, inversion, and transform composition.
- [x] Core `Transform` matrix generation.
- [x] Plane normalization and signed distance.
- [x] AABB containment/intersection and ray tests.
- [x] Edge cases including zero vectors, nearly singular matrices, non-finite inputs, and degenerate geometry according to the public API contract.
- [x] Core Camera view and projection behavior.
- [x] Transform property updates and quaternion normalization.

The complete automated test run passed:

- **283 / 283 tests passed.**
- No test failures were reported.

### 8.4. Verification results

- Mathematics and Core regression tests completed successfully: **283/283 passed**.
- The game was launched for a camera/render smoke test.
- Camera movement and rendering were checked in the running game.
- No visible rendering artifacts were observed.
- Existing renderer behavior, including Reverse-Z, was preserved.
- Coordinate and matrix conventions were documented in `docs/architecture/coordinate-system.md`.

### 8.5. Acceptance criteria

- [x] `DPlane` represents the same geometric plane after normalization.
- [x] The zero-normal policy is deterministic and tested.
- [x] The coordinate/matrix document matches the inspected implementation.
- [x] Core math operations have automated regression coverage.
- [x] Camera and transform tests agree with the documented conventions.
- [x] Camera/render smoke test completed successfully in the running game.

**M1 Status: COMPLETE — 2026-12-20.**

All M1 acceptance criteria have been satisfied. Mathematics, Core Camera/Transform, documentation, automated regression tests, and the in-game camera/render verification are complete.

## 9. Milestone M2 — Core lifecycle and structural mutation

**Status:** COMPLETE — 2026-12-20

**Priority:** P0  
**Primary files:**

- `Veonex.Core/Entity.cs`
- `Veonex.Core/Module.cs`
- `Veonex.Core/Scene.cs`
- `Veonex.UI/Core/Element.cs` for comparison of owner/lifecycle semantics
- `docs/architecture/lifecycle.md`

**Goal:** make `Add`, `Remove`, and scene teardown predictable even when lifecycle callbacks fail.

### 9.1. CORE-01 — Make `Entity.Add<T>()` transactional

Current risk: a module is registered before `OnAdded()` completes. If the callback throws, the caller sees a failed operation while the module remains registered.

Tasks:

- [x] Decide whether a module is visible through `Entity.Get/Has` while `OnAdded()` is executing.
- [x] Implement a transaction/rollback strategy that respects that decision.
- [x] On failure, restore module storage and structural-version invariants.
- [x] Clear the owner reference on failed registration.
- [x] Ensure a subsequent add attempt is valid after a failed add.
- [x] Preserve the behavior required by existing modules that check for prerequisites in `OnAdded()`.

Do not simply move `OnAdded()` before registration without checking whether callbacks expect the module to be discoverable from its Entity.

**Resolved contract:**

- A module is attached and registered before `OnAdded()` executes.
- The module is discoverable through `Entity.Get<T>()` and `Entity.Has<T>()` during its own callback.
- If `OnAdded()` throws, registration is rolled back and the module owner reference is cleared.
- The failed module instance enters the terminal `Removed` state.
- `OnRemoved()` is not invoked when `OnAdded()` fails.
- A subsequent addition of a new instance of the same module type is allowed.
- Failed registration does not commit a module structural-version change.
- The Scene lifecycle guard covers module construction, attachment, registration, and `OnAdded()`.

Completed tasks:

- [x] Decide whether a module is visible through `Entity.Get/Has` while `OnAdded()` is executing.
- [x] Implement a transaction/rollback strategy that respects that decision.
- [x] On failure, restore module storage and structural-version invariants.
- [x] Clear the owner reference on failed registration.
- [x] Ensure a subsequent add attempt is valid after a failed add.
- [x] Preserve the behavior required by existing modules that check for prerequisites in `OnAdded()`.

### 9.2. CORE-02 — Define module detach semantics

Current risk: removing a module leaves its `Entity` reference pointing to the former owner.

Choose and document one consistent contract. The recommended simple contract is:

1. The module remains associated with the old Entity while `OnRemoved()` runs.
2. The module is detached in a `finally` block after the callback.
3. After detachment, APIs that require an owner fail predictably rather than silently using the old Entity.
4. Re-adding the same module instance is either explicitly supported or explicitly prohibited.

Tasks:

- [x] Decide owner visibility during `OnRemoved()`.
- [x] Make owner nullability or owner access reflect detached state.
- [x] Ensure cleanup occurs even if `OnRemoved()` throws.
- [x] Define whether module instances can be reused.
- [x] Add tests for normal removal, throwing removal, and repeated removal/add attempts.

**Resolved contract:**

- A module remains associated with its Entity while `OnRemoved()` executes.
- The module is removed from the Entity collection before `OnRemoved()` is called.
- `Module.Entity` remains available during the callback.
- The owner reference is cleared in `finally`, including when `OnRemoved()` throws.
- A removed module instance cannot be attached again.
- The current `Entity.Add<T>()` API constructs new module instances; it does not accept an existing instance.

Completed tasks:

- [x] Decide owner visibility during `OnRemoved()`.
- [x] Make owner access reflect detached state.
- [x] Ensure cleanup occurs even if `OnRemoved()` throws.
- [x] Define whether module instances can be reused.
- [x] Add regression coverage for normal removal, throwing removal, and repeated removal.

### 9.3. CORE-03 — Make `Scene.Remove()` exception-safe

Current risk: one throwing `OnRemoved()` callback prevents later modules from cleaning up after the Entity has already been removed from the Scene.

Tasks:

- [x] Remove/detach the Entity in a deterministic order.
- [x] Attempt every module teardown callback even if one fails.
- [x] Collect callback failures and report them using a documented exception policy.
- [x] Ensure Entity state is consistent after teardown.
- [x] Define behavior when callbacks attempt to mutate the Scene during removal.
- [x] Add tests proving later callbacks still run after an earlier callback throws.

Cleanup must not silently swallow exceptions. The goal is to complete as much teardown as possible and then report failures.

**Resolved contract:**

- The Entity enters `Removing` before being removed from the Scene collection and name index.
- All modules are processed in reverse attachment order.
- Each module is removed from the Entity collection before its `OnRemoved()` callback.
- Exceptions from individual callbacks are collected without stopping subsequent teardown.
- The Entity reaches `Removed` even when one or more callbacks throw.
- A single callback exception is rethrown with its original stack trace.
- Multiple callback exceptions are reported through `AggregateException`, preserving teardown order.
- Structural changes to the same Scene are prohibited during teardown callbacks.

Completed tasks:

- [x] Remove/detach the Entity in a deterministic order.
- [x] Attempt every module teardown callback even if one fails.
- [x] Collect callback failures and report them using a documented exception policy.
- [x] Ensure Entity state is consistent after callback exceptions.
- [x] Define behavior when callbacks attempt to mutate the Scene during removal.
- [x] Add tests proving later callbacks still run after an earlier callback throws.

### 9.4. CORE-04 / CORE-05 — Define structural mutation and Entity state

Document the allowed state transitions for an Entity. A minimal state model may be sufficient; do not introduce a complex lifecycle state machine without a use case.

Decisions required:

- Can an Entity be attached to a Scene more than once over its lifetime?
- Can a detached Entity be attached to another Scene?
- Is `Remove` a detach operation or a permanent destroy operation?
- What does `Entity.Scene` mean after detachment?
- Can modules or entities be added/removed during `Module.Update()`?
- If structural changes are prohibited during update, how is the restriction surfaced?
- Do Core and UI use compatible mutation semantics?

Tasks:

- [x] Choose the minimal Entity lifecycle model.
- [x] Enforce valid/invalid transitions in code.
- [x] Define whether `Scene.Remove` is reversible.
- [x] Document mutation restrictions during update and lifecycle callbacks.
- [x] Add regression tests for invalid transitions.

A deferred command queue is not an automatic requirement. Keep the current fail-fast behavior if it is the simplest valid contract. Add deferred mutation only when real gameplay or streaming cases require it.

**Resolved Entity lifecycle contract:**

- Entity states are `Active`, `Removing`, and `Removed`.
- `Scene.Remove()` is terminal; it does not detach an Entity for later reuse.
- An Entity cannot be transferred to another Scene.
- During `Removing`, diagnostic properties and remaining registered modules are accessible to teardown callbacks.
- After `Removed`, guarded Entity access throws `ObjectDisposedException`.
- `Entity.Scene` is not available after terminal removal.

**Resolved structural mutation contract:**

- Structural changes are prohibited during `Scene.Update()`.
- Structural changes are prohibited during lifecycle callbacks.
- The restrictions cover Scene/entity addition and removal, module addition and removal, and Entity renaming.
- Recursive `Scene.Update()` calls are prohibited.
- Calling `Scene.Update()` during a lifecycle operation is prohibited.
- Violations fail immediately with `InvalidOperationException`.
- There is no deferred structural command queue.

Completed tasks:

- [x] Choose the minimal Entity lifecycle model.
- [x] Enforce valid/invalid transitions in code.
- [x] Define whether `Scene.Remove` is reversible.
- [x] Document mutation restrictions during update and lifecycle callbacks.
- [x] Add regression tests for invalid transitions.

### 9.4.1. Core/UI lifecycle comparison

The current Core and UI lifecycle implementations do not provide identical semantics.

The differences are documented rather than unified as part of M2.

| Behavior | Core | UI |
|---|---|---|
| Module registration before `OnAdded()` | Yes | Yes |
| Module visible during `OnAdded()` | Yes | Yes |
| Rollback after `OnAdded()` failure | Yes | Yes |
| Owner available during `OnRemoved()` | Yes | Yes |
| Owner cleared after removal | Yes | Yes |
| Module instance reusable after removal | No | Yes |
| Nested structural mutation from lifecycle callbacks | Prohibited | Not explicitly prohibited |
| Structural mutation during update | Prohibited | Allowed |
| Update traversal during mutation | Cached module array | Snapshot lists with attachment/parent validation |

Core uses explicit lifecycle states and terminal module removal. UI modules use a simpler owner-reference model and can be attached again after removal.

`Element.UpdateTree()` uses snapshots of module and child collections and validates that each item still belongs to the expected Element before updating it.

No UI lifecycle rewrite or forced behavioral unification is included in M2. The UI interaction and layout contract remains a separate concern.

### 9.5. CORE-06 through CORE-11 — API questions to resolve separately

These findings do not need to be bundled into the P0 lifecycle changes:

- [ ] Decide whether module lookup is exact-type-only or whether a separate assignable lookup API is needed.
- [x] Document the current lack of Transform hierarchy and World Transform semantics.
- [x] Explain the distinction between Core `Transform` and Mathematics `DTransform`, or consolidate them if that is clearly better.
- [ ] Choose an immutable or versioned-mutable `MeshData` contract. The audit favors immutable mesh data for the current design.
- [x] Resolve the source of truth for camera projection settings.
- [x] Document and validate the public `Material` API.

These are separate API decisions. Avoid changing all of them while fixing `Entity.Add` and `Entity.Remove`.

### 9.6. Acceptance criteria

- [x] Failed `OnAdded()` leaves no partially registered module.
- [x] Module ownership after removal is explicit and enforced.
- [x] Every module teardown is attempted when an Entity is removed.
- [x] Scene/Entity state is deterministic after callback exceptions.
- [x] Structural mutation behavior is documented and tested.
- [x] Existing Core consumers have been checked for compatibility with the chosen contract.

The Core/UI comparison was completed. Their lifecycle differences are documented; no UI behavior changes are required by M2.

**M2 Status: COMPLETE — 2026-12-20.**

All M2 implementation, documentation, regression testing, compatibility review, and runtime verification criteria have been satisfied.

### Final compatibility review

The repository-wide Core lifecycle compatibility review was completed on 2026-12-20.

Reviewed production lifecycle callbacks:

- `Light.OnAdded()` — checks for an existing `Transform`. Compatible with registration-before-`OnAdded()` semantics.
- `MeshRenderer.OnAdded()` — checks for an existing `Transform`. Compatible with registration-before-`OnAdded()` semantics.
- `Collider.OnRemoved()` — clears trigger event subscribers. Does not depend on Entity or Scene access during teardown.

No additional production overrides of Core `OnAdded()` or `OnRemoved()` were found.

Reviewed structural mutation call sites:

- `Program.cs` creates initial scene entities and modules before the scene update loop.
- `Terrain.cs` performs its scene additions and removals before `Scene.Update()`.
- `WheatField.cs` performs its scene additions and removals before `Scene.Update()`.
- No gameplay call sites of `Entity.Remove<T>()` were found.
- Entity renaming is not used by the current repository consumers.
- Existing lifecycle regression tests cover rejected structural mutation during update and lifecycle callbacks.

No compatibility changes were required.

Final verification:

- `dotnet build` completed successfully.
- `dotnet test` completed successfully.
- The game launched and ran successfully.
- No visible rendering artifacts or lifecycle-related runtime errors were observed.

The recorded regression test result is 295 / 295 passed.

**M2 Status: COMPLETE — 2026-12-20.**

All M2 implementation, documentation, regression testing, compatibility review, and runtime verification criteria have been satisfied.

---

## 10. Milestone M3 — Mesh and renderer resource ownership

**Priority:** P0  
**Status:** COMPLETE — 2026-12-25

**Primary files / areas:**

- `Veonex.Core/Meshes/Mesh.cs`
- `Veonex.Core/Meshes/MeshData.cs`
- `Veonex.Render/RenderBackend.cs`
- `Veonex.Render/Scene/SceneCollector.cs`
- `Veonex.Render/MeshBuffer.cs`
- renderer diagnostics/statistics

**Goal:** make resource lifetime explicit so removing an Entity or streamed chunk can eventually release the resources that were created for it.

This is the most important renderer foundation in the audit. Do not begin with a generic asset manager or arbitrary LRU cache. Begin with the resource types and ownership rules that are already present.

### 10.1. RENDER-01 — GPU mesh cache eviction and ownership

Current risk: GPU mesh buffers are cached by mesh identity and retained until renderer disposal. Streaming creates new mesh identities and removes old entities, but the renderer cache does not have a corresponding per-mesh release path.

Tasks:

- [x] Define `Mesh`/`MeshData` managed lifetime and the renderer reference contract in `docs/architecture/lifecycle.md`.
- [x] Notify the renderer on the final `MeshRenderer` reference release.
- [x] Implement renderer reference counting and a GPU resource cache acquire/release lifecycle.
- [x] Keep shared mesh resources live until the final renderer reference is released.
- [x] Move released resources to a pending-disposal state.
- [x] Retire resources only after the fence for their last using submission has completed.
- [x] Handle renderer shutdown, partial mesh-buffer creation, and backend initialization failure cleanup.
- [x] Add tests for cache acquisition, sharing, final release, reacquisition, duplicate release, and repeated release cycles.

The exact mechanism must match the guarantees provided by the current NeoVeldrid/Vulkan integration. Do not assume that immediate disposal is safe merely because the CPU-side object is no longer referenced.

### 10.2. RENDER-02 — Bound CPU-side mesh metadata caches

`SceneCollector` retains mesh bounds metadata keyed by mesh identity. The cache currently has no normal per-mesh eviction path.

Tasks:

- [x] Tie bounds metadata and mesh-keyed batches to final mesh-reference release.
- [x] Keep bounds entries across frames while their mesh remains referenced.
- [x] Preserve shared mesh metadata until the final renderer reference is released.
- [x] Add live bounds-entry and release-event counters.
- [x] Add 256 repeated mesh create/remove cycles asserting that bounds-cache entries return to zero.

### 10.3. RENDER-03 — Introduce diagnostics before changing eviction policy

Add or expose a diagnostic snapshot containing, where measurable:

- live mesh resource count;
- live GPU mesh buffer count;
- estimated allocated GPU mesh bytes;
- CPU mesh bounds-cache entry count;
- pending GPU disposal count/bytes;
- resource acquire/release counts;
- cache hits and misses.

Clearly distinguish measured allocation, estimated allocation, and pending disposal. Do not label an estimate as actual GPU memory usage.

### 10.4. RENDER-04 — Make resource creation failure-safe

Review renderer construction and resource initialization for partial-failure cleanup.

Tasks:

- [x] Identify renderer, UI, texture compressor, GPU mesh cache, fence, graphics-device, and SDL-window ownership boundaries.
- [x] Dispose initialized renderer subsystems and the graphics device/window when backend initialization fails.
- [x] Make the mesh cache the owner of created `MeshBuffer` instances; subsystem owners dispose their own resources.
- [x] Route mesh replacement and removal through the same final-reference notification path.

### 10.5. Related renderer issues to track, not mix into the ownership change

- [ ] Avoid expensive alpha/texture detection on the render-critical scene collection path.
- [ ] Verify resource-set replacement against in-flight GPU work.
- [ ] Define transparency sorting guarantees or limitations; current batch-level average-depth sorting is not equivalent to globally sorting individual transparent instances.
- [ ] Document shader/material descriptor ABI.
- [ ] Define material/texture cache invalidation when source paths or content change.
- [ ] Make platform and Vulkan validation settings discoverable.

These are valid renderer tasks, but should be separate changes from resource ownership unless a shared prerequisite requires otherwise.

### 10.6. Acceptance criteria

- [x] A mesh with remaining renderer references stays live; final release queues its resource for retirement.
- [x] GPU destruction is deferred until the last-use fence completes.
- [x] CPU bounds metadata and mesh-keyed batches are evicted on final release.
- [x] Unit stress tests cover 256 resource and bounds-cache acquire/release cycles.
- [x] Renderer statistics and sandbox JSON/overlay diagnostics expose live, pending, buffer, byte-estimate, bounds, and cache-hit/miss counters.
- [x] Partial backend initialization and partial mesh-buffer creation have cleanup paths.
- [x] Verify on the target machine that streamed mesh resources and bounds metadata are released, and the pending GPU disposal queue drains after streaming settles.

**Verification update (2026-12-25):** At this point the project build and test suite passed and the game launched successfully; the final streamed-world stability check was still pending. The subsequent target-machine session recorded in §10.7 completed that check and supersedes this intermediate status note. Frame-time/LOD tuning remains separate from M3 resource ownership.

### 10.7. Runtime verification

Target-machine streaming verification completed on 2026-12-25.

Session:
- Duration: 8 minutes 21 seconds.
- Graphics API: Vulkan.
- Resolution: 1920x1080.
- VSync: disabled.
- WheatField: 40,504 plants and 21 loaded chunks.

Observed maximum resource counts:
- 120 live mesh resources.
- 480 live GPU mesh buffers.
- 168 mesh bounds cache entries.
- 12 pending GPU disposals.
- 48 pending GPU buffers.

Final frame:
- 37 live mesh resources.
- 148 live GPU mesh buffers.
- 37 mesh bounds cache entries.
- 0 pending GPU disposals.
- 0 pending GPU buffers.
- 0 pending GPU disposal bytes.

Resource accounting:
- 1,908 acquisitions.
- 1,871 releases.
- 37 remaining live mesh resources.

The pending disposal queue was empty at the end of the session.
Mesh resource counts and bounds metadata decreased as streamed resources were released.

The runtime verification confirmed the expected resource cleanup behavior.

---

## 11. Milestone M4 — Streaming, asynchronous generation, and shutdown

**Priority:** P0/P1  
**Status:** COMPLETE — 2026-12-31

**Primary files:**

- `Veonex.Game/game/Terrain.cs`
- `Veonex.Game/game/WheatField.cs`
- the application shutdown path in `Veonex.Game/Program.cs`
- the renderer resource-lifetime API introduced in M3

**Goal:** make the demo's dynamic world a reliable stress test for the engine rather than a source of uncontrolled allocation, stale work, or shutdown races.

### 11.1. TERRAIN-01 — Replace full visual terrain rebuilds with chunk updates

The original full-window rebuild has been replaced by stable, world-aligned visual chunk groups. Visual and collision chunk identities are retained independently, and only groups entering or leaving the active window are created or removed. Automated regression coverage for overlap retention and unload has passed, and target-machine resource stability is recorded in §11.7.

Tasks:

- [x] Define stable terrain chunk coordinates and identity.
- [x] Retain chunks that remain inside the visible window after the center moves.
- [x] Generate only newly required visual and collision chunks.
- [x] Unload only chunks that leave the active window.
- [x] Keep mesh generation separate from Scene/GPU ownership and commit.
- [x] Reuse existing chunk results where the underlying deterministic terrain data has not changed.
- [x] Keep collision chunk generation and visual chunk generation coordinated through the logical chunk coordinate contract.

Do not replace one large mesh with one Entity per terrain cell. The target is a bounded set of chunk resources.

### 11.2. TERRAIN-02 — Connect terrain unload to renderer release

A Terrain Entity being removed is not sufficient. Ensure the corresponding mesh reference is released through the M3 ownership contract, and that renderer cache eviction eventually disposes the GPU buffers safely.

Implementation and automated verification:

- [x] Visual and collision chunk removal uses `Scene.Remove()`.
- [x] `MeshRenderer.OnRemoved()` releases the corresponding logical Mesh reference through M3.
- [x] Terrain disposal attempts cleanup of all owned chunks and reports cleanup failures.
- [x] Regression tests cover retained chunk identity and released chunks outside the active window.
- [x] Target-machine runtime verification confirms live mesh resources and bounds metadata remain bounded and the pending GPU disposal queue drains after streaming settles; results are recorded in §11.7.

### 11.3. WHEAT-01 — Make shutdown await background work

Current risk: cancellation is requested but background tasks are not necessarily awaited before dictionaries, entities, terrain dependencies, or buffers are disposed.

Tasks:

- [x] Stop accepting new generation requests once shutdown begins.
- [x] Cancel all outstanding generation jobs.
- [x] Await all jobs before disposing dependencies they may access.
- [x] Discard results from cancelled or obsolete generations.
- [x] Remove committed Scene entities on the Scene-owning thread.
- [x] Release cancellation sources, temporary buffers, and reservations after workers have completed.
- [x] Implement both `IDisposable` and `IAsyncDisposable` with one completion contract.
- [x] Define shutdown ordering: WheatField completes before Terrain is disposed; renderer resources remain owned by the M3 renderer lifecycle.

A continuation that runs eventually is not a substitute for a completed shutdown contract.

### 11.4. WHEAT-02 — Reserve in-flight generation budgets

Current loaded-geometry counters do not strictly bound memory allocated by generation tasks that have not yet committed.

Tasks:

- [x] Estimate requested work before starting a generation task.
- [x] Reserve vertex/index/temporary-memory budget before allocation.
- [x] Defer a request when the shared budget is temporarily unavailable; reject configurations where one job cannot fit.
- [x] Release reservations on cancellation and failure.
- [x] Move completed results into pending-commit accounting and release the temporary reservation after commit/discard.
- [x] Track reserved, in-flight, pending-commit, and pending-release bytes separately from committed geometry.
- [x] Reject and report a result that exceeds its conservative reservation estimate.

Counters must represent distinct states: reserved, in-flight, committed, and pending release. Avoid combining them into a single ambiguous "memory" figure.

### 11.5. WHEAT-03 through WHEAT-06 — Resolve API and class-boundary issues

- [x] Resolve the `TransitionHysteresis` question: no such property exists in the current `WheatFieldSettings` API. `LodUpdateDistance` is the implemented movement threshold for LOD re-evaluation; no separate hysteresis band is claimed.
- [x] Centralize the specialized normal-magnitude vertex encoding in `WheatVertexEncoding` and document its matching `Wheat.ves` decode. The generic renderer vertex layout remains unchanged.
- [x] Separate deterministic cell placement/LOD policy (`WheatPlacement`) and CPU seed generation (`WheatSeedGenerator`) from WheatField scheduling, reservations, Scene commit, and instance accounting.
- [x] Keep the decomposition proportional: two focused internal helpers, without a generalized job framework or a helper class per method.
- [x] Make nearest-first ordering deterministic by using cell X/Z as tie-breakers for equal-distance seeds; add same-seed and placement regression tests.

### 11.6. Acceptance criteria

- [x] Moving the terrain window generates only the visual/collision chunks that are newly required.
- [x] Chunks that remain in range retain their Entity/Mesh identity where appropriate.
- [x] Removed chunks release their mesh references through M3.
- [x] Automated tests cover shutdown during active generation and prevent workers from outliving Terrain dependencies.
- [x] Automated tests cover cancellation/failure reservation release and shared in-flight budget deferral.
- [x] Regression tests cover `LodUpdateDistance`, radial `StartDistance`, density rules, and deterministic placement/seed generation; user-reported `dotnet test`: **335/335 passed, 0 failed, 0 skipped**.
- [x] Long target-machine traversal and repeated load/unload runtime tests show bounded CPU and GPU resource counts and a drained pending-disposal queue; results are recorded in §11.7.

### 11.7. Runtime and shutdown verification

**Status:** COMPLETE — 2026-12-31.

Automated regression coverage and target-machine runtime verification are complete. The user confirmed that the outstanding shutdown and repeat-cycle checks were performed and completed normally, with no errors or abnormal behavior.

#### Automated verification

- [x] The solution was built and the demo was launched after the streaming changes.
- [x] The reported automated regression run passed **335/335 tests, 0 failed, 0 skipped**.
- [x] Coverage includes deterministic placement/seed generation, LOD and density rules, chunk retention/unload, cancellation, reservation release, and shutdown while generation work is active.

#### Target-machine runtime procedure

- [x] Start the demo and allow Terrain and WheatField to reach a stable loaded state.
- [x] Traverse across multiple logical Terrain chunk boundaries and visual-group boundaries, including long straight runs, reversals, and movement back into previously unloaded regions.
- [x] Let streaming settle after route segments and inspect current/maximum Terrain, WheatField, build-memory, and renderer resource counters.
- [x] Verify overlapping chunks retain identity while chunks outside the active window are unloaded and recreated when revisited.
- [x] Exercise movement while plant and FarCover generation work is active; verify obsolete work is not committed and the in-flight accounting remains within `MaximumBackgroundBuildBytes`.
- [x] Close the application with generation work active and confirm cancellation/await completes without disposed-Terrain access, stale Scene mutation, unobserved worker failure, lifecycle exception, or abnormal hang.
- [x] Verify generation/build accounting is released after shutdown.
- [x] Repeat a shorter traversal/shutdown cycle to check for cumulative growth and one-time cleanup behavior.
- [x] Confirm pending GPU disposal returns to zero after the final submissions settle, with remaining live resources owned by the active scene/backend lifecycle.

#### Recorded runtime run — 2026-12-26

The user ran the demo for **994.11 seconds (16m 34s)** using Vulkan at 1920×1080, fullscreen, VSync disabled. The reported route was: long forward traversal, reverse traversal, approximately one minute stationary, a sharp direction change followed by further traversal, a brief stop, then window close. The user reported no errors or visible shutdown hang. CPU/GPU model, graphics-driver version, .NET SDK/runtime, and build configuration were not included in this run record.

**Scene and workload snapshot:** 16 Terrain visual chunks, 169 collision chunks, 179,750 Wheat plants, LOD counts `[4809, 26773, 83145, 65023]`, FarCover present, estimated 9,103,902 triangles. The snapshot reports `wheatLoadedChunkCount = 0`; this field does not provide a usable per-chunk history for this run.

**Observed maximums:** 16 Terrain visual chunks; 169 collision chunks; 110,126 visible instances; 26 draw calls; 22 live mesh resources; 88 live GPU mesh buffers; 17,242,056 estimated allocated GPU mesh bytes; 22 bounds-cache entries; 4 pending GPU disposals / 16 buffers / 3,702,912 estimated bytes; 2 WheatField in-flight jobs; 166,799,464 in-flight build bytes; 162,605,280 pending-release build bytes; 15,352,768 pending-build bytes; 166,799,464 accounted build bytes. These are independently observed maxima and must not be assumed to have occurred in the same frame.

**Final recorded frame (before window close):** 21 live mesh resources, 84 live GPU mesh buffers, 16,316,328 estimated allocated GPU mesh bytes, 22 bounds-cache entries, and **0 pending GPU disposals / 0 pending buffers / 0 pending disposal bytes**. WheatField reported 0 in-flight jobs, 0 in-flight bytes, 0 reserved bytes, 0 pending-release bytes, but **15,330,304 pending-build bytes** and the same accounted build bytes. Thus the renderer's deferred GPU disposal queue was drained in the final snapshot, while WheatField pending-build accounting had not yet reached zero in that snapshot. The 21 live meshes/84 buffers are not by themselves evidence of a leak; the snapshot does not identify their owners.

**Performance context:** 13.78 average renderer FPS over the session. Average CPU timings included 24.04 ms SceneCollection, 25.85 ms FramePreparation, and 32.12 ms SwapBuffers. These are CPU-side timings; SwapBuffers is not GPU execution time. Renderer GPU-byte figures are requested buffer-size estimates, not physical VRAM measurements. WheatField build-memory values are conservative CPU-side estimates, not process working set.

**Runtime interpretation:** The traversal exercised long movement, reversal, a stationary settling interval, and a sharp direction change. The observed in-flight build budget remained below the configured 256 MiB maximum. Renderer live-resource counts remained bounded in the recorded maxima, and pending GPU disposal drained to zero in the final recorded frame. The final pre-close snapshot alone did not prove that WheatField pending-build accounting had reached zero or that generation work was active at the exact moment of close; those points were checked separately in the follow-up verification below.

#### Follow-up shutdown and repeat-cycle verification — 2026-12-31

The user confirmed that the remaining checks were performed after the recorded traversal:

- Shutdown was checked with background generation work active; the application completed normally without errors or a visible hang.
- Generation/build accounting and cleanup behavior were checked after shutdown and reported normal.
- A repeated traversal/shutdown cycle was completed without observed cumulative growth or one-time cleanup failures.
- No Terrain/WheatField lifecycle errors, stale Scene mutations, or worker-related exceptions were observed.

No separate diagnostic JSON or numeric post-shutdown counter snapshot was supplied for this follow-up. The result is therefore recorded as user-confirmed runtime verification, without inventing additional counter values.

The CPU build-memory counters are conservative estimates, not process working-set or physical VRAM measurements. Renderer byte counters are requested-buffer-size estimates, not driver-reported VRAM. The recorded 16m 34s run and the subsequent clean shutdown/repeat-cycle check satisfy the M4 runtime acceptance criteria.

**M4 Status: COMPLETE — 2026-12-31.**
---

## 12. Milestone M5 — Physics geometry and synchronization

**Priority:** P0/P1  
**Primary files:**

- `Veonex.Physics/Modules/Collider.cs`
- `Veonex.Physics/Physics.cs`
- `Veonex.Physics/PhysicsObject.cs`
- `Veonex.Physics/PhysicsNarrowPhaseCallbacks.cs`
- `Veonex.Physics/TriggerSystem.cs`

**Goal:** make physics describe collision geometry independently from the renderer and make synchronization cost depend on changes where practical.

### 12.1. PHYS-01 — Introduce collider shapes independent of rendering

Current behavior requires `Transform`, `MeshRenderer`, and a render mesh to construct a collider. This prevents a clean separation between visible geometry and collision geometry.

Tasks:

- [ ] Define a collision-shape representation owned by Physics.
- [ ] Add primitive shapes first: Box, Sphere, and Capsule.
- [ ] Define local offset/orientation and scale behavior for each shape.
- [ ] Keep triangle mesh collision as a separate explicit shape type.
- [ ] Do not silently use the render mesh as the collider unless a collider explicitly requests that behavior.
- [ ] Preserve reference-counted sharing for reusable collision shapes where valid.
- [ ] Add tests for shape creation, transform changes, disposal, and shape-cache reference counts.

The first iteration should be small. Do not add a large shape hierarchy or editor-facing collider authoring framework before the runtime contract works.

### 12.2. PHYS-02 — Make grounded detection gravity-relative

Current grounded detection uses world Y. The public gravity setting permits other gravity directions, so the two behaviors are inconsistent.

Tasks:

- [ ] Derive the up direction from the configured gravity vector.
- [ ] Define contact-normal orientation for the grounded test.
- [ ] Define behavior for zero gravity.
- [ ] Test world-down gravity and at least one non-world-Y gravity direction.
- [ ] Ensure character grounding remains stable around slopes and contact transitions.

### 12.3. PHYS-03 / PHYS-04 — Clarify trigger and contact lifecycle

Audit findings:

- static-static pairs may be excluded from contact generation, including trigger use cases;
- `TriggerSystem` reports begin overlap but does not expose a complete enter/stay/exit lifecycle.

Tasks:

- [ ] Decide whether static-static triggers are supported.
- [ ] Define `Enter`, `Stay`, and `Exit` semantics, or explicitly document a smaller supported event model.
- [ ] Ensure destruction/removal of an overlapping entity cannot leave a stale trigger state.
- [ ] Test overlapping, separating, disabling, and removing entities.

Do not expand the public event API until the underlying pair tracking is correct.

### 12.4. PHYS-05 / PHYS-06 — Reduce unnecessary scene reconciliation

Current `ReconcileScene()` walks the full scene on each physics update and may rebuild PhysicsObjects when properties change.

Tasks:

- [ ] Measure the current cost on representative scenes.
- [ ] Identify which changes require rebuilding a shape/body and which require only updating pose or velocity.
- [ ] Add dirty/change notifications or a narrow synchronization mechanism only where it reduces real work.
- [ ] Keep an explicit full reconciliation path for initialization, recovery, or diagnostics if useful.
- [ ] Ensure add/remove/change notifications cannot be lost during streaming.

Avoid introducing a generalized event bus solely for this purpose. Prefer small, direct contracts between Core and Physics.

### 12.5. PHYS-07 through PHYS-09 — Document timestep and body semantics

- [ ] Define fixed timestep, maximum substeps, and excess-time/backlog policy.
- [ ] Define pause and time-scale behavior.
- [ ] Clarify static, dynamic, and kinematic body semantics supported by the current API.
- [ ] Document force, impulse, velocity, and teleport behavior.
- [ ] Add collision filtering/material APIs only when required by actual gameplay cases.

### 12.6. Acceptance criteria

- [ ] Box/Sphere/Capsule colliders work without a `MeshRenderer`.
- [ ] Triangle mesh collider behavior remains explicit and tested.
- [ ] Grounded detection follows configured gravity.
- [ ] Trigger semantics are documented and regression-tested.
- [ ] Physics no longer needs to rebuild unchanged scene objects every update without measurement or justification.
- [ ] Timestep and body-type behavior are documented.

---

## 13. Milestone M6 — Formalize frame phases and world mutation boundaries

**Priority:** P1  
**Primary areas:**

- `Veonex.Game/Program.cs`
- current Scene and Physics entry points
- Terrain/WheatField world adapter or equivalent integration layer

**Goal:** move important update-order assumptions out of the demo's incidental call order and into a documented application/engine contract.

### 13.1. Define the phase model

The current demo loop determines the order of scene updates, physics, and streaming. The audit notes that Terrain/WheatField changes currently occur after Physics in the relevant loop. This can delay the visibility of newly created collision data until a later physics update.

The project must define a stable set of phases. The exact names can differ, but the contract should cover:

1. platform events and input polling;
2. gameplay/module update;
3. background job scheduling and result collection;
4. controlled world/scene mutation commit;
5. physics synchronization and fixed simulation steps;
6. post-physics transform/event synchronization;
7. immutable or otherwise stable render collection;
8. rendering and presentation;
9. shutdown and resource-release boundaries.

The ordering of gameplay updates, streaming commits, and physics must be chosen based on the intended collision behavior. In particular, decide whether a chunk committed during a frame is expected to participate in the next physics step or only a later one.

### 13.2. Keep worker threads away from scene mutation

Background jobs should produce data. They should not directly add/remove Entities, create GPU resources, or mutate shared scene collections from worker threads.

Tasks:

- [ ] Define where completed job results are placed.
- [ ] Define which thread/phase applies them to the world.
- [ ] Define stale-result handling when the player has moved or the request has been superseded.
- [ ] Define cancellation and failure reporting.
- [ ] Ensure Physics sees committed collider changes at the documented boundary.

### 13.3. Render snapshot decision

The audit identified that `RenderBackend` currently receives a live `Scene` and collects render data directly. A separate immutable render snapshot may eventually make threading and mutation boundaries clearer, but it should be introduced only when the ownership and frame phase model is understood.

Tasks:

- [ ] Document current scene-read restrictions during render collection.
- [ ] Decide whether a render snapshot is needed for current performance/threading goals.
- [ ] If introduced, define ownership and lifetime of mesh/material references held by the snapshot.
- [ ] Do not duplicate the whole scene model in a snapshot without a measurable reason.

### 13.4. Acceptance criteria

- [ ] A single document describes the order and purpose of all frame phases.
- [ ] The demo loop follows that contract instead of being the only place where the order is discoverable.
- [ ] Worker jobs do not mutate Scene or create GPU resources directly.
- [ ] Streaming commits have deterministic physics visibility semantics.
- [ ] Tests cover at least one chunk add/remove boundary relative to physics.

---

## 14. Milestone M7 — Refactor renderer responsibilities after ownership is stable

**Priority:** P1/P2  
**Primary file:** `Veonex.Render/RenderBackend.cs` and the existing render subsystem types  
**Goal:** reduce the number of unrelated responsibilities in `RenderBackend` without changing rendering behavior.

`RenderBackend` currently owns or coordinates window/device initialization, frame coordination, scene collection, GPU resource caches, shaders/pipelines, shadows, Hi-Z, UI drawing, and diagnostics. This is too many independent reasons for the type to change.

### 14.1. Refactoring rules

- [ ] Start by identifying actual ownership boundaries from the M3 resource contract.
- [ ] Extract one responsibility at a time.
- [ ] Keep the top-level backend as a coordinator where appropriate.
- [ ] Prefer concrete owners over layers of generic interfaces.
- [ ] Avoid adding special-case hooks for Terrain, WheatField, or other demo systems.
- [ ] Do not change render-pass behavior while moving ownership.
- [ ] Keep each extraction independently buildable and testable.

Possible responsibility areas to evaluate:

- GPU mesh/resource cache;
- texture/material resource management;
- shader and pipeline ownership;
- shadow resources and pass execution;
- Hi-Z resources and pass execution;
- UI rendering resources;
- renderer diagnostics.

This is a candidate decomposition, not a requirement to create exactly these classes. Merge responsibilities that share a real lifetime and split responsibilities that have independent lifetimes or change reasons.

### 14.2. Other renderer issues to resolve as separate tasks

- [ ] Define transparency sorting guarantees and known limitations.
- [ ] Move texture alpha detection/decode work out of the scene collection critical path where appropriate.
- [ ] Verify resource-set replacement against in-flight frames.
- [ ] Document shader/material ABI and descriptor bindings.
- [ ] Define cache invalidation behavior for changed textures/shaders.
- [ ] Improve diagnostics for resource lifetime and pending disposal.
- [ ] Document supported graphics API/platform requirements and debug/validation settings.

### 14.3. Acceptance criteria

- [ ] `RenderBackend` has fewer unrelated ownership responsibilities.
- [ ] Extracted types own resources with explicit lifetime rules.
- [ ] Existing rendering output and pass behavior remain unchanged unless an explicit bug fix says otherwise.
- [ ] No demo-specific subsystem is hard-coded into the renderer.
- [ ] Renderer diagnostics remain available across the refactor.

---

## 15. Milestone M8 — Assets, platform, UI, and repository consistency

**Priority:** mostly P1/P2  
**Goal:** make public behavior and constraints understandable without prematurely building a large content or UI framework.

This milestone can progress in parallel once the core lifecycle and resource ownership decisions are stable. It should not delay P0 work.

### 15.1. Assets and content paths

Audit findings include inconsistent asset path resolution, a limited model import representation, no clear shared asset lifecycle, and a lack of obvious image decoding resource limits.

Tasks:

- [ ] Define one content root/path resolution policy.
- [ ] Remove dependence on whichever working directory happens to launch the process.
- [ ] Define behavior for missing files and unsupported formats.
- [ ] Add sensible limits/validation for decoded image dimensions and resource sizes.
- [ ] Document the current model import result and its limitations.
- [ ] Decide how source asset identity maps to runtime mesh/material/texture objects.
- [ ] Align asset lifetime with the renderer resource contract rather than inventing a second unrelated ownership model.

A complete asset database, editor import pipeline, or hot-reload system is not required for this milestone.

### 15.2. Input and platform boundary

Tasks:

- [ ] Document the platforms and graphics APIs actually supported by the current implementation.
- [ ] Clarify which layer owns SDL initialization/shutdown.
- [ ] Ensure SDL lifecycle is not initialized or terminated independently by unrelated subsystems.
- [ ] Centralize package versions where practical.
- [ ] Resolve package version drift between project references.
- [ ] Document current polling-only Input behavior and its limitations.

An action-mapping/context system is deferred unless a current gameplay requirement needs it.

### 15.3. UI contract

The current UI should be described accurately as an overlay/layout-oriented system unless and until the missing interaction model is implemented.

Tasks:

- [ ] Document current layout behavior and its limitations.
- [ ] Decide whether layout invalidation should become dirty-based after profiling.
- [ ] Document supported font character ranges.
- [ ] Define clipping/scissor behavior.
- [ ] Resolve path comparer behavior across supported operating systems.
- [ ] Add hit testing, focus, pointer, keyboard, scrolling, and richer layout only when required by the demo or a concrete application.

### 15.4. Repository and demo cleanup

Tasks:

- [ ] Update README to match the actual .NET and renderer stack.
- [ ] Document the three root patch files or move them into an explained location.
- [ ] Explain trimming/deployment assumptions.
- [ ] Remove, complete, or clearly label the unused `RenderSceneCollector` placeholder.
- [ ] Replace fragile magic indexes into imported mesh arrays with named data or validated lookup where practical.
- [ ] Reduce `Program.cs` responsibility by extracting application composition and startup/shutdown only where it improves clarity.
- [ ] Add CI restore/build/test steps.

### 15.5. Acceptance criteria

- [ ] README accurately describes the current implementation.
- [ ] Asset paths behave consistently from documented launch locations.
- [ ] Package versions have one documented/centralized policy.
- [ ] SDL lifecycle ownership is clear.
- [ ] UI and Input limitations are explicit.
- [ ] Demo startup/shutdown and patch files are understandable to a new contributor.

---

## 16. Milestone M9 — Stabilization verification

**Priority:** P0 completion gate  
**Goal:** demonstrate that the fixes work together, especially under streaming and shutdown stress.

### 16.1. Automated tests

Minimum coverage should include:

**Mathematics**
- [x] `DPlane` normalization and signed distance.
- [x] vector/quaternion/matrix/transform conventions.
- [x] degenerate and invalid input behavior.

**Core**
- [x] `OnAdded()` failure rollback.
- [x] Module owner availability during and after `OnRemoved()`.
- [x] Exception-safe Scene teardown.
- [x] Terminal Entity removal and repeated removal behavior.
- [x] Update-time structural mutation policy.

**Renderer resource lifetime**
- [ ] shared mesh acquisition/release.
- [ ] final release and duplicate release behavior.
- [ ] deferred disposal queue semantics.
- [ ] bounds metadata eviction.
- [ ] partial resource creation cleanup.

**Physics**
- [ ] primitive colliders without render modules.
- [ ] gravity-relative grounded detection.
- [ ] trigger lifecycle and entity removal.
- [ ] fixed timestep and substep policy.

**Streaming**
- [ ] chunk generation produces deterministic results for fixed inputs.
- [ ] stale jobs do not commit.
- [ ] cancellation releases reservations.
- [ ] disposal during active generation is safe.
- [ ] chunk unload releases corresponding mesh references.

### 16.2. Runtime/stress tests

Run the demo on the intended minimum hardware and record:

- startup and shutdown behavior;
- stable-state entity/chunk counts;
- renderer mesh-cache and bounds-cache counts;
- allocated and pending GPU resource estimates;
- in-flight generation bytes and job counts;
- memory behavior during long-distance traversal;
- memory behavior after returning to previously visited areas;
- behavior when streaming is cancelled during rapid movement;
- behavior when shutdown begins while jobs are active;
- physics correctness at terrain chunk boundaries;
- performance before and after each relevant optimization.

Use a repeatable route and settings profile. Record the machine, graphics driver, SDK, build configuration, and test duration with each result.

### 16.3. Runtime-only verification that must not be claimed from source inspection

The following require actual execution against the selected graphics stack:

- safety of GPU resource disposal relative to in-flight Vulkan work;
- actual VRAM behavior under long streaming sessions;
- shader compilation and descriptor compatibility;
- texture compression/upload stalls;
- platform-specific window/surface behavior;
- real performance impact of physics reconciliation and scene collection.

### 16.4. Acceptance criteria

- [ ] Automated regression suite passes.
- [ ] Solution builds with the documented SDK.
- [ ] Demo starts and shuts down without lifecycle exceptions.
- [ ] Long traversal does not produce unbounded mesh-cache growth.
- [ ] Returning to an unloaded region does not leave stale resource ownership.
- [ ] Terrain and WheatField jobs cannot outlive required dependencies.
- [ ] Physics colliders remain correct across streaming boundaries.
- [ ] Runtime results are recorded rather than described only from memory.

---

## 17. First implementation sequence

The following sequence defines the implementation backlog. Completed items are retained for historical traceability. Each remaining item should be a focused commit or pull request.

| Order | Change | Main files | Exit condition | Status |
|---:|---|---|---|---|
| 1 | Fix `DPlane` coefficient normalization and add tests | `DPlane.cs`, Mathematics tests | Equivalent plane equations remain equivalent after normalization. | Complete — M1 |
| 2 | Make `Entity.Add<T>()` transactional | `Entity.cs`, Core tests | A throwing `OnAdded()` leaves no registered module. | Complete — M2 |
| 3 | Define and implement module detach semantics | `Entity.cs`, `Module.cs`, Core tests | Owner state is valid during/after `OnRemoved()` and on exceptions. | Complete — M2 |
| 4 | Make `Scene.Remove()` exception-safe | `Scene.cs`, Core tests | All teardown callbacks are attempted and final state is deterministic. | Complete — M2 |
| 5 | Write the Core lifecycle contract documentation | `docs/architecture/lifecycle.md` | Documentation matches the implemented and tested Entity/Module/Scene behavior. | Complete — M2 |
| 6 | Add renderer cache/resource diagnostics | `RenderBackend.cs`, `SceneCollector.cs`, diagnostics | Cache growth and pending disposal are observable. | Complete — M3 |
| 7 | Introduce explicit GPU mesh resource ownership | Renderer resource cache, GPU mesh-buffer implementation, mesh lifetime API | Shared resources release only after final owner and safe GPU completion. | 	Complete — M3 |
| 8 | Tie `SceneCollector` bounds cache to mesh lifetime | `SceneCollector.cs`, Mesh types | CPU cache remains bounded during create/unload cycles. | 	Complete — M3 |
| 9 | Make WheatField shutdown await active jobs and reserve temporary build memory | `WheatField.cs`, `Program.cs`, Game streaming tests | All jobs are cancelled/awaited; reservation states return to zero on completion, cancellation, and failure. | Complete — M4 |
| 10 | Replace Terrain full-window rebuilds with stable visual chunks | `Terrain.cs`, Terrain streaming tests | Overlapping visual chunks retain Entity/Mesh identity; only entering/leaving groups are created/removed. | Complete — M4 |
| 11 | Connect Terrain unload to M3 Mesh/GPU release | `Terrain.cs`, Core/Render lifecycle, Game tests | Removed chunks release Mesh references; pending GPU disposal remains fence-controlled. | Complete — M4 |
| 12 | Separate Wheat placement, CPU seed generation, and specialized vertex encoding | `WheatPlacement.cs`, `WheatSeedGenerator.cs`, `WheatVertexEncoding.cs`, `WheatField.cs`, `Wheat.ves`, docs/tests | Same seed/settings produce identical placement and instance order; shader encoding is documented and tested. | Complete — M4 |
| 13 | Run final streaming, resource-stability, cancellation, and shutdown verification | Demo runtime, diagnostics, performance logs | Automated tests cover stale-result rejection; target-machine runtime verification confirms bounded counts and drained GPU disposal. | Complete — M4; runtime verification recorded in §11.7 |
| 14 | Introduce collider shapes independent of rendering | Physics Collider/API/object types | Primitive colliders work without `MeshRenderer`. | Planned — M5 |
| 15 | Make grounded detection gravity-relative | Narrow-phase callbacks, Physics tests | Grounding works with configured gravity direction. | Planned — M5 |
| 16 | Centralize content root and package versions | `ModelLoader.cs`, shader paths, project files | Asset lookup and package policy are deterministic. | Planned — M8 |
| 17 | Formalize frame phases and streaming commit boundary | Application loop, Terrain/WheatField integration | Physics and render observe changes at documented phases. | Planned — M6 |
| 18 | Split renderer responsibilities | `RenderBackend.cs` and extracted owners | Responsibilities are separated without changing pass behavior. | Planned — M7 |

Do not skip directly to item 14 because it appears to be the most visible architectural refactor. The renderer cannot be split cleanly until its resource ownership is understood.

---

## 18. Documentation deliverables

Documentation is part of the stabilization work because these fixes change contracts that other developers will rely on.

### 18.1. Documentation order

1. `README.md` — current project status, requirements, build/run steps, project map, limitations.
2. `docs/architecture/overview.md` — project boundaries, dependency direction, runtime composition.
3. `docs/architecture/lifecycle.md` — Entity/Module/Scene lifecycle and exception semantics.
4. `docs/architecture/frame-loop.md` — update phases, structural mutation boundary, physics/render ordering.
5. `docs/architecture/coordinate-system.md` — coordinate, matrix, quaternion, camera, clip/depth conventions.
6. `docs/rendering/overview.md` — renderer flow and resource ownership.
7. `docs/rendering/shaders.md` — shader stages, descriptors, vertex inputs, material ABI.
8. `docs/physics/overview.md` — collider shapes, body types, timestep, events, synchronization.
9. `docs/assets/content-pipeline.md` — paths, imports, runtime identities and lifetimes.
10. `docs/ui/overview.md` and `docs/getting-started.md` — supported UI behavior and a small first application.

### 18.2. Documentation rules

- Document actual implemented behavior, not intended future behavior.
- Mark planned or unsupported features explicitly.
- Keep examples buildable against the current public API.
- Update a document in the same change that changes its described contract.
- Prefer diagrams for ownership and phase relationships when they clarify more than prose.
- Do not use documentation to disguise an unresolved design decision. Record it as an open question.

### 18.3. Proposed documentation tree

```text
docs/
├── plans/
│   └── engine-stabilization-plan.md
├── architecture/
│   ├── overview.md
│   ├── lifecycle.md
│   ├── frame-loop.md
│   └── coordinate-system.md
├── rendering/
│   ├── overview.md
│   └── shaders.md
├── physics/
│   └── overview.md
├── assets/
│   └── content-pipeline.md
├── ui/
│   └── overview.md
└── getting-started.md
```

This is a proposed structure. Add files when their content is ready; do not create empty placeholder documents just to match the tree.

---

## 19. New systems: what is justified and when

The audit identified several systems that may be useful. Their timing matters.

| System/capability | Decision | Reason |
|---|---|---|
| Renderer resource lifetime/cache owner | **Required in M3** | Existing GPU caches need explicit release and safe deferred disposal. |
| Frame phase coordination | **Required in M6** | Streaming, physics, and rendering need a stable update boundary. |
| Collider shape model | **Required in M5** | Physics must not depend on visual mesh components for primitive collision. |
| Dirty state/change notification | **Introduce narrowly when needed** | Useful to avoid full reconciliation, but avoid a generic event system without measured need. |
| Scene deferred mutation queue | **Optional** | Keep fail-fast mutation rules until actual runtime requirements justify a queue. |
| Background job scheduler | **Do not build a general framework yet** | Existing async work first needs correct cancellation, reservation, and commit semantics. |
| Expanded diagnostics | **Required incrementally** | Resource lifetime and streaming cannot be verified without counters. |
| Input actions/contexts | **Deferred** | Current polling API may be sufficient for the present demo. |
| Full UI interaction system | **Deferred** | Implement based on actual settings/menu/gameplay requirements. |
| Asset database/hot reload | **Deferred** | First define content paths and asset/resource identity/lifetime. |

Do not add Editor, audio, animation, networking, navigation, scripting VM, or visual scripting as part of this plan. Their absence is not the reason current stability work is needed.

---

## 20. Open design decisions

The following questions must be answered explicitly during implementation. They should not be decided accidentally by whichever implementation is easiest in the first patch.

### Core

- [x] Is `OnAdded()` called before or after a module becomes discoverable through its Entity? **Resolved:** after registration; the module is visible during the callback.
- [x] Is a removed module detached and reusable, or permanently associated with its first Entity? **Resolved:** terminal removal; reuse is prohibited.
- [x] Does `Scene.Remove()` detach or destroy an Entity? **Resolved:** terminal removal; the Entity cannot be reused.
- [x] Can an Entity move between Scenes? **Resolved:** no.
- [x] Are structural changes allowed during update, or must they be queued? **Resolved:** fail-fast rejection during update and lifecycle operations; no deferred queue.
- [ ] Is module lookup exact-type-only by design?
- [ ] Is `MeshData` immutable, or does it require versioned mutation?

### Renderer/resources

- [x] Who owns the CPU `Mesh` object: application, scene, entity, asset, or an explicit shared handle? **Resolved for the current API:** application/content code creates and retains the managed `Mesh`; each `MeshRenderer` owns one logical renderer reference. `Mesh` strongly retains `MeshData`; renderer references govern GPU residency, not managed object disposal.
- [x] How is shared mesh usage counted? **Resolved:** an atomic reference count on `Mesh`, incremented/released by `MeshRenderer.Mesh` assignment and module removal.
- [x] Which GPU completion primitive determines when a resource can be destroyed? **Resolved:** a `Fence` attached to each submitted frame; retirement waits for the last-use submission serial to complete.
- [x] Are resource caches allowed to retain unused entries temporarily, and what is the upper bound/eviction policy? **Resolved:** released resources may remain pending until their last-use fence completes; pressure thresholds are 16 resources, 64 MiB estimated bytes, or 120 render frames, after which the renderer waits for the required submission.
- [x] Which resource statistics are exact, and which are estimates? **Resolved:** cache/resource/buffer/bounds counts are logical counts; GPU mesh bytes sum requested buffer sizes and are explicitly estimates, not driver-reported physical memory.
- [x] Is a separate render snapshot needed now, or can it wait until after phase contracts are established? **Deferred:** current Scene traversal/collection remains synchronous; a snapshot is not introduced as part of M3.

### Streaming

- [x] Is terrain sampling immutable during a chunk build? **Resolved for the current generator:** `Terrain.GetHeight()` evaluates deterministic height from the immutable terrain configuration/seed and does not mutate chunk collections. The Terrain owner remains alive until WheatField workers have completed.
- [x] What happens to completed results after their target becomes obsolete? **Resolved:** obsolete PlantSeeds work is cancelled or discarded when the target moves beyond `StreamingUpdateDistance`; FarCover results are committed only when their requested chunk still matches the current target.
- [ ] Are memory budget estimates conservative enough to bound actual temporary allocations? **Partially resolved:** reservations cover the known list/array growth and FarCover arrays before allocation, but the values remain CPU estimates, not measured process working set. Runtime diagnostics validate the configured accounting limits; they do not measure process working set or physical VRAM.
- [ ] Which phase commits Scene and collider changes? **Deferred to M6:** current commits happen synchronously from the Scene-owning application update path; the formal frame/physics visibility boundary is not yet documented.
- [x] What is the required shutdown order? **Resolved for the current demo:** WheatField shutdown/cancellation/await completes before Terrain disposal; renderer/GPU resources remain owned by the M3 backend lifecycle.

### Physics

- [ ] Which primitive collider dimensions and local transform conventions are supported?
- [ ] Are static-static triggers required?
- [ ] Does the public trigger API expose enter only, or enter/stay/exit?
- [ ] What is the fixed timestep/backlog policy?
- [ ] Which body types and force operations are required by the current demo?

### Platform/content

- [ ] Which operating systems and graphics APIs are officially supported today?
- [ ] Which subsystem owns SDL initialization and shutdown?
- [ ] What is the single content root policy?
- [ ] Which texture/image size limits are required?

Record the answer close to the implementation and in the relevant architecture document.

---

## 21. Risks and safeguards

| Risk | Why it matters | Safeguard |
|---|---|---|
| Over-refactoring | A foundational cleanup can become a rewrite that changes many behaviors at once. | Keep changes narrow; preserve rendering behavior during extraction. |
| Incorrect GPU disposal timing | A resource may still be referenced by submitted GPU work. | Validate the actual backend guarantees and defer destruction until safe. |
| Breaking module lifecycle consumers | Existing callbacks may assume current registration order. | Inspect all `OnAdded`/`OnRemoved` implementations and add compatibility tests. |
| Hidden ownership of shared meshes | A simple refcount can release data still used elsewhere. | Define ownership at the public API boundary and test shared acquisition. |
| Streaming jobs committing stale data | The player may move before a job completes. | Track request/chunk generation identity and reject obsolete results. |
| Memory estimates being optimistic | Concurrent jobs may allocate before loaded counters change. | Reserve in-flight budgets before allocation and measure peak memory. |
| Physics/streaming phase mismatch | A visible terrain chunk may not yet have active collision. | Define and test exactly when committed colliders enter simulation. |
| Premature generalized frameworks | Additional abstractions may make a small engine harder to understand. | Require at least two concrete consumers or a measurable need before generalizing. |
| Documentation drifting from code | Developers may rely on obsolete lifecycle or renderer behavior. | Update docs with the contract-changing code change. |

---

## 22. Completion criteria for the whole plan

The stabilization effort is complete when the following conditions are satisfied:

### Correctness and lifecycle

- [x] `Entity.Add` is transactional under lifecycle callback failure.
- [x] Module ownership after detachment is explicit and enforced.
- [x] `Scene.Remove` attempts every teardown callback and reports failures deterministically.
- [x] Entity/Scene state transitions are documented and tested.
- [x] Update-time structural mutation rules are consistent and documented.
- [x] `DPlane` normalization is correct and covered by tests.
- [x] Coordinate, matrix, camera, and depth conventions are documented and tested.

### Resources and rendering

- [x] Mesh/resource ownership and sharing are explicit.
- [x] GPU mesh resources can be released after their final owner is gone.
- [x] GPU destruction is deferred until the last-use submission fence completes.
- [x] CPU bounds metadata is evicted with the final mesh reference.
- [x] Renderer diagnostics expose live and pending resources.
- [x] Long streaming sessions do not create unbounded renderer cache growth (target-machine resource-stability verification recorded in §10.7).
- [ ] Shader/material descriptor ABI and transparency limitations are documented.
- [x] The Wheat-specific normal-magnitude vertex convention and matching shader decode are documented; this does not complete the general shader/material ABI task.

### Streaming and asynchronous work

- [x] Terrain updates only newly required chunks when the active window moves (automated regression coverage; target runtime stress is recorded in §11.7).
- [x] Streamed chunk unload releases associated Mesh references through M3 (GPU retirement runtime stress is recorded in §11.7).
- [x] WheatField shutdown cancels and awaits outstanding work (automated lifecycle coverage).
- [x] Background jobs cannot mutate a disposed Scene or access disposed Terrain dependencies (automated lifecycle coverage).
- [x] In-flight memory budgets are reserved and released correctly (automated state/deferral coverage).
- [x] Run the LOD/placement regression tests; `TransitionHysteresis` is confirmed absent from the current API and the existing `LodUpdateDistance` behavior is documented (335/335 tests passed).
- [x] Active-worker shutdown and repeat-cycle runtime checks are complete; the results are recorded in §11.7.

### Physics

- [ ] Primitive collision shapes are independent of render geometry.
- [ ] Grounding is based on configured gravity direction.
- [ ] Trigger behavior has an explicit supported lifecycle.
- [ ] Physics synchronization policy is measured and documented.
- [ ] Timestep and body semantics are clear.

### Repository and verification

- [ ] README and subsystem documents match the implementation.
- [ ] Content paths and package versions follow a documented policy.
- [ ] SDL/platform ownership and supported targets are documented.
- [ ] Automated build and regression tests run in CI.
- [ ] Runtime stress tests have recorded results on the intended target hardware.

A checkbox should be marked complete only when the corresponding code, test, and documentation evidence exists. A planned design or an unverified assumption is not completion evidence.

---

## 23. Final direction

The order of work matters more than the number of systems added.

The initial stabilization milestones are complete:

- M0 established the build and test baseline.
- M1 fixed the mathematics correctness issue and documented the engine's coordinate and matrix conventions.
- M2 established exception-safe Core lifecycle semantics, structural mutation rules, regression coverage, and lifecycle documentation.
- M3 established explicit resource ownership, GPU resource lifetime management, deferred disposal, bounds-cache eviction, diagnostics, and runtime verification.
- M4 established incremental Terrain streaming, bounded WheatField generation accounting, deterministic placement/LOD generation, safe cancellation and awaited shutdown, automated regression coverage, and target-machine runtime verification. The reported regression run passed **335/335** tests; the runtime traversal and subsequent clean shutdown/repeat-cycle confirmation are recorded in §11.7.

M5 is the next implementation milestone and addresses independent physics collision shapes and gravity-consistent grounding. M6 formalizes the update phases through which these systems exchange changes. M7 then evaluates renderer responsibility boundaries using the ownership model established by M3.

The guiding principle remains:

> Stabilize ownership, lifecycle, and update boundaries before adding more engine features.

Veonex should remain a focused engine whose architecture is justified by its actual requirements. This plan is intended to make its existing capabilities dependable and its next steps deliberate—not to turn the project into a framework for every feature an engine might someday contain.iberate—not to turn the project into a framework for every feature an engine might someday contain.deliberate—not to turn the project into a framework for every feature an engine might someday contain.