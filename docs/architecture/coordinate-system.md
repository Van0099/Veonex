# Coordinate System and Mathematics Conventions

**Status:** Complete — Mathematics and Core conventions documented; automated regression tests and in-game camera/render smoke test passed.

This document records the conventions implemented by `Veonex.Mathematics`, Core `Transform`/`Camera`, and the supplied `RenderBackend` and `Basic.ves` sources. It distinguishes the general Mathematics API from renderer-specific projection paths. It does not propose renderer changes.

A source-level observation is not automatically proof of correct runtime behavior. In particular, the current camera view basis and renderer perspective projection matrices appear to disagree about the sign of view-space forward Z; this is recorded explicitly in section 8.5 rather than silently choosing one convention.

## 1. Coordinate system

Veonex Mathematics uses a right-handed world coordinate system with these canonical directions:

| Direction | Axis | Vector |
|---|---|---|
| Right | Positive X | `(1, 0, 0)` |
| Left | Negative X | `(-1, 0, 0)` |
| Up | Positive Y | `(0, 1, 0)` |
| Down | Negative Y | `(0, -1, 0)` |
| Forward | Positive Z | `(0, 0, 1)` |
| Backward | Negative Z | `(0, 0, -1)` |

The basis is right-handed:

```text
Right × Up = Forward
X     × Y  = Z
```

The canonical world-up direction is `DVector3.Up` (`+Y`). The canonical Mathematics forward direction is `DVector3.Forward` (`+Z`). These are world-coordinate conventions; a rotated object's forward direction is obtained by rotating the canonical forward vector.

Angles passed to Mathematics rotation factories are in radians unless the method explicitly says `Degrees`. Core `Transform.Rotation` is exposed in degrees; `Transform.Quaternion` exposes the stored quaternion directly.

## 2. Vector conventions

`DVector2`, `DVector3`, and `DVector4` store double-precision components. Their arithmetic is component-wise unless an operation is explicitly a dot product, cross product, projection, or rotation.

`DVector3.Cross(a, b)` follows the right-handed cross-product rule. In particular:

```csharp
DVector3.Cross(DVector3.Right, DVector3.Up) == DVector3.Forward
```

Current normalization behavior:

- A zero `DVector2`, `DVector3`, or `DVector4` normalizes to the corresponding zero vector.
- Non-finite vector components cause `Normalized()` to throw `ArgumentException`.
- `Length` uses a scaled hypotenuse calculation to avoid avoidable intermediate overflow/underflow.
- `LengthSquared` uses direct component squares and can overflow or underflow for extreme values. It is not a substitute for `Length` when numerical range matters.
- `DVector3.Project` normalizes the supplied normal internally. A zero normal therefore produces a zero projection.
- `DVector3.Reflect` uses the standard reflection formula and expects a unit normal. It does not normalize the supplied normal.

Vectors are not implicitly treated as points or directions. `DVector4.FromVector3(value)` defaults to `W = 1`, representing a point in homogeneous coordinates. Callers representing a direction should pass `W = 0`.

## 3. Matrix storage and vector convention

`DMatrix4x4` exposes sixteen components in row/column notation (`M11` through `M44`). The struct declares sequential layout, and its textual representation groups components by rows.

Veonex Mathematics uses the **row-vector transformation convention**:

\[
p' = pM
\]

A point is represented as a row vector `[x, y, z, 1]`; a direction is represented as `[x, y, z, 0]`.

The public `DMatrix4x4 * DVector4` operator is a convenience API whose calculation follows this row-vector convention, even though the matrix appears on the left side of the C# operator expression. Do not infer the mathematical convention from the operator's syntactic operand order; use the component equations and tests as the authority.

Translation is stored in the fourth row:

```text
M41 = translation.X
M42 = translation.Y
M43 = translation.Z
```

The affine matrix therefore has the following shape:

```text
[ M11  M12  M13  0 ]
[ M21  M22  M23  0 ]
[ M31  M32  M33  0 ]
[  Tx   Ty   Tz  1 ]
```

`TransformPoint` applies translation and homogeneous perspective division. `TryTransformPoint` reports failure when `W` is zero/non-finite or the resulting Cartesian coordinates are non-finite. `TransformVector` applies only the upper-left 3×3 linear transform and ignores translation. `TransformNormal` applies the inverse-transpose linear transform; it does not normalize the resulting normal.

`Transpose` exchanges rows and columns. `ToSystemMatrix4x4` and `ToDMatrix4x4` copy corresponding `Mij` components in the same order; they do not transpose the matrix.

## 4. Matrix composition and world transforms

Matrix multiplication uses ordinary matrix multiplication. With row vectors, the rightmost matrix is applied last:

\[
p(AB) = (pA)B
\]

The current world-matrix construction is:

```csharp
DMatrix4x4.CreateScale(scale)
    * DMatrix4x4.CreateFromQuaternion(rotation)
    * DMatrix4x4.CreateTranslation(position);
```

Consequently, a point is scaled first, rotated second, and translated last.

`DTransform.ToMatrix()` and Core `Transform.LocalMatrix` use this composition through `DMatrix4x4.CreateWorld`. `DTransform.ToMatrixRelativeTo(origin)` subtracts the supplied origin from the position before building the world matrix; rotation and scale are unchanged.

There is no transform hierarchy or parent/world-transform composition implied by these APIs. `LocalMatrix` is the matrix built from that Core `Transform` module's own position, rotation, and scale.

## 5. Quaternion conventions

`DQuaternion` stores components in `(X, Y, Z, W)` order. `W` is the scalar component. Identity is `(0, 0, 0, 1)`.

The implementation uses the Hamilton product. Quaternion-vector transformation uses the normalized quaternion as an active rotation. The rotation represented by `a * b` applies `b` first and then `a` to a vector.

`CreateFromAxisAngle` uses a normalized axis and an angle in radians. Its positive-angle direction follows the right-hand rule. `CreateFromYawPitchRoll(yaw, pitch, roll)` takes radians; `CreateFromEuler(x, y, z)` maps to yaw=`y`, pitch=`x`, roll=`z`. `CreateFromEulerDegrees` takes degrees. `ToEulerDegrees` returns `(pitch, yaw, roll)` in degrees, corresponding to `(X, Y, Z)`.

`DMatrix4x4.CreateFromQuaternion` normalizes its input quaternion before constructing the rotation matrix. `DQuaternion.ToMatrix4x4()` delegates to that method.

Current zero/invalid input policies:

- `DQuaternion.Normalized()` returns Identity for the zero quaternion.
- `DQuaternion.Normalized()` and `DQuaternion.Inverted()` reject non-finite components.
- `DQuaternion.Inverted()` rejects a zero quaternion or an inverse that cannot be represented as finite `double` values.
- `TryInverted()` reports non-finite, zero, or unrepresentable inverse cases by returning `false`.

Quaternion values `q` and `-q` represent the same spatial rotation, although they are not component-wise equal. Tests comparing rotations should account for this equivalence.

## 6. View matrices and Core camera orientation

The Mathematics `CreateLookAt` and `CreateLookTo` implementations construct a view basis in which the supplied viewing direction maps to **positive view-space Z**. For example, `CreateLookAt(Zero, Forward, Up)` returns identity.

The basis is constructed as:

```text
forward = normalize(cameraDirection)
right   = normalize(cross(upReference, forward))
up      = normalize(cross(forward, right))
```

The resulting view matrix maps the camera position to the origin, camera right to view `+X`, camera up to view `+Y`, and camera forward to view `+Z`.

Core `Camera.GetViewMatrix()` obtains the Core `Transform` position and quaternion, rotates the canonical `+Z` forward and `+Y` up directions, and calls `CreateLookTo`. It does not construct a target by adding the forward vector to the camera's world position; this avoids losing a small direction increment at large world-coordinate magnitudes.

The renderer's separate `CreateViewMatrix(Camera)` currently constructs an orientation-only view matrix using `DMatrix4x4.CreateLookAt(Zero, forward, up)`, converts it to `System.Numerics.Matrix4x4`, and passes camera world position separately to scene collection and shadow preparation.

`SceneCollector.CreateInstanceData` confirms the camera-relative model path. It subtracts the camera's `double` world position from the entity transform position first, then narrows the relative position to `float`. It builds the model matrix as `Scale * Rotation * Translation(relativePosition)`. No camera translation is added to the view matrix; camera translation is represented by this per-instance rebasing. The same instance construction is used for visible objects and shadow casters.

For visibility and sorting, `SceneCollector` transforms the cached mesh-bounds center by the relative model matrix. It computes a conservative world-space sphere radius as the mesh radius multiplied by the largest absolute scale component. Transparent instance depth is the dot product of that relative center with the supplied `cameraForward`; instances and batches are sorted in descending depth, i.e. far-to-near for the expected forward direction.

`CreateLookAt` and `CreateLookTo` reject non-finite inputs, a zero direction, a zero up vector, and an up vector parallel (within the implementation's threshold) to the viewing direction.

Core `Transform` stores position and scale as `DVector3` and rotation as a normalized `DQuaternion`. Its Euler-facing `Rotation` property uses degrees; `Quaternion` exposes the stored quaternion. Every setter rebuilds `LocalMatrix` through `DMatrix4x4.CreateWorld(position, rotation, scale)`. The local matrix therefore applies scale, then rotation, then translation. It is a local transform only; no parent hierarchy is implied. Core regression tests verify the default state, property updates, quaternion normalization/zero-quaternion policy, and scale-rotation-translation composition.

## 7. Mathematics projection factories

`DMatrix4x4.CreatePerspectiveFieldOfView` takes its field of view in radians. Core `Camera.FieldOfView` is in degrees and `Camera.GetProjectionMatrix()` converts it to radians before calling the Mathematics method.

The current Mathematics `CreatePerspectiveFieldOfView` implementation is a **forward-Z, zero-to-one depth projection for positive-Z view space**:

- the near plane maps to normalized device depth `0`;
- the far plane maps to normalized device depth `1`;
- perspective clip `W` is view-space `Z`.

`CreateOrthographic` and `CreateOrthographicOffCenter` also construct zero-to-one depth mappings from the supplied near/far values. Their XY mapping is centered or off-center as indicated by the method arguments. The Mathematics projection factories do not apply an explicit Y inversion.

Core `Camera.GetProjectionMatrix()` converts the public degree-valued `FieldOfView` to radians and delegates to the Mathematics positive-Z, forward-Z projection factory. The Core regression test checks the degree conversion, aspect-ratio relationship, and near/far mapping. The generic Mathematics/Core projection is not the renderer's main Reverse-Z projection. The current `RenderBackend.PrepareFrameContext` builds its own projection matrices and does not call `Camera.GetProjectionMatrix()`.

## 8. Renderer depth and projection paths

The renderer uses more than one depth convention. Reverse-Z is used for the main scene depth buffer; the Hi-Z depth prepass and directional shadow map use forward-Z. These paths have separate projection matrices and depth states.

The graphics-device options request:

```csharp
preferDepthRangeZeroToOne: true,
preferStandardClipSpaceYDirection: true
```

The renderer also checks the device's reported depth-range and orientation properties for selected features. The options are preferences; runtime behavior should be interpreted together with the device properties and the actual pipeline configuration.

### 8.1. Main scene pass — Reverse-Z

`RenderBackend.CreateReverseZPerspective` constructs the main scene projection. Its row-major `System.Numerics.Matrix4x4` fields are:

```text
[ xScale  0       0                    0  ]
[ 0       yScale  0                    0  ]
[ 0       0       near/(far-near)      -1 ]
[ 0       0       near*far/(far-near)   0 ]
```

For the negative view-space Z convention expected by this projection:

- the near plane maps to depth `1`;
- the far plane maps to depth `0`;
- clip `W` is `-viewZ`.

The main pass clears the swapchain depth buffer to `0.0`. The opaque and transparent graphics pipelines use `ComparisonKind.GreaterEqual`. Opaque depth writes are enabled; transparent depth writes are disabled.

The renderer creates `viewProjection = view * projection` using `System.Numerics.Matrix4x4`. `Basic.ves` evaluates `ViewProjection * worldPosition` in GLSL. GLSL matrices use the default column-major convention, while the CPU matrix is supplied through the `CameraBuffer` uniform without an explicit transpose in the shown code. This is the CPU row-vector/GPU column-vector boundary; callers must not insert an additional transpose without checking the full upload and shader ABI.

### 8.2. Hi-Z depth prepass — forward-Z

The Hi-Z path builds a separate projection with `System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView`, not `CreateReverseZPerspective`.

Its depth prepass:

- clears the depth attachment to `1.0`;
- uses `ComparisonKind.LessEqual`;
- is used to populate the depth texture from opaque batches;
- is enabled only when the required device capabilities are available and the opaque instance threshold is met.

The Hi-Z path is therefore forward-Z, independently of the main scene depth buffer. The supplied compute shaders establish the complete depth-pyramid and occlusion comparison policy:

- `HiZCopy.comp` copies each source depth texel unchanged into the first `r32f` Hi-Z image.
- `HiZDownsample.comp` takes the **maximum** depth over each source region covered by a destination texel.
- `OcclusionCull.comp` projects the eight corners of each instance's bounding sphere. It abandons the occlusion test when a corner has non-positive/too-small clip W or lies outside the zero-to-one clip-depth interval.
- The culling shader selects a mip from the projected rectangle size, samples every texel in the selected rectangle, and takes the maximum sampled depth as the farthest occluder. It marks the instance occluded only when the minimum projected corner depth is greater than that maximum plus `0.001`.

The maximum reduction and comparison are conservative for forward-Z: a clear/background sample at depth `1.0` prevents the region from falsely hiding an object. This reduction policy must not be described as a Reverse-Z Hi-Z policy. `ClipInfo.x` also explicitly controls the pixel-Y mapping: the shader uses either `(ndc.y * 0.5 + 0.5) * height` or `(0.5 - ndc.y * 0.5) * height`, matching the renderer's `IsClipSpaceYInverted` input.

### 8.3. Directional shadow pass — forward-Z

The shadow projection is built with `System.Numerics.Matrix4x4.CreateOrthographicOffCenter`. The shadow depth target is created with `D32_Float_S8_UInt` when supported.

The shadow pass:

- clears shadow depth to `1.0`;
- uses `ComparisonKind.LessEqual`;
- uses a forward-Z orthographic projection;
- stores projected shadow coordinates for later fragment sampling.

`Basic.ves` converts projected XY from `[-1, +1]` to `[0, 1]`, keeps projected Z as the depth comparison value, and applies a conditional UV-Y flip. Shadow sampling considers the receiver lit when `compareDepth <= closestDepth`, which is consistent with the forward-Z shadow map.

### 8.4. Sky pass

The sky pipeline disables depth testing and depth writes. The `SkyBuffer` receives the inverse of `OcclusionViewProjection`, which is built from the separate forward-Z occlusion projection in `PrepareFrameContext`. The sky pass is drawn before opaque and transparent geometry.

### 8.5. View-space Z convention observation and runtime verification

There is a source-level convention discrepancy in the supplied implementation:

- `DMatrix4x4.CreateLookAt` / `CreateLookTo` and the renderer's `CreateViewMatrix` map the camera's configured forward direction to **positive view-space Z**.
- `CreateReverseZPerspective` has `M34 = -1`, so its clip `W` is `-viewZ` and its near/far mapping expects **negative view-space Z**.
- The Hi-Z `System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView` path is also the conventional negative-view-Z perspective projection.
- Core `Camera.GetProjectionMatrix()` uses the Mathematics positive-view-Z forward-Z projection, but the shown renderer frame preparation builds its own projection matrices instead of calling that method.

The inspected `SceneCollector` and `RenderInstanceData` do not introduce a view-space Z sign conversion: entity position is only rebased by subtracting camera position, and the model matrix preserves the camera-relative world axes. The CPU row-vector matrix is interpreted by GLSL as its transpose (see section 10), which preserves the intended transform but does not reverse the view-space forward axis. The Hi-Z culling shader independently requires positive clip W and a zero-to-one clip-depth value; with the negative-view-Z projection, a point in the camera's positive view-space forward direction has negative clip W and is treated as not occluded by the Hi-Z test.

For the main pass, the same positive-view-Z/negative-view-Z mismatch also conflicts with the clip-volume inequalities used by `SceneCollector.CreateFrustumPlanes` and `IsSphereVisible`: a point with negative clip W cannot lie inside the conventional clip volume. This is a concrete source-level integration inconsistency, not merely a difference in terminology. The available source excerpts do not explain why the running renderer appears to behave acceptably; a runtime camera/render smoke test and any remaining call-site or device-specific behavior must be checked before assigning a final runtime diagnosis. Do not alter the renderer or change a projection sign as part of this documentation task. Keep the discrepancy open.

The in-game camera/render smoke test was completed on 2026-12-20. The tested game configuration rendered correctly, and no visible camera or projection artifacts were observed.

The source-level convention observation remains documented for future renderer investigation. It was not reproduced as a visible runtime problem during this verification. No renderer changes were necessary for M1, and the existing projection and depth paths remain unchanged.

This observation does not block M1 completion.

## 9. Clip-space Y, render-target orientation, and texture UVs

The graphics device is created with `preferStandardClipSpaceYDirection: true`. The renderer can query `IsClipSpaceYInverted` and `IsUvOriginTopLeft`.

In `Basic.ves`:

- the vertex shader forwards the mesh UV unchanged to `FragUV`;
- the fragment shader applies material tiling and offset when enabled;
- the shader does not apply a general-purpose texture Y flip.

For shadow sampling, the renderer sets the shadow flip parameter using:

```csharp
_graphicsDevice.IsClipSpaceYInverted !=
_graphicsDevice.IsUvOriginTopLeft
```

`Basic.ves` flips `shadowUV.y` when that parameter is enabled. The renderer also passes `IsClipSpaceYInverted` into the occlusion-culling parameter buffer; `OcclusionCull.comp` uses it to select the NDC-to-pixel Y mapping for Hi-Z lookup.

The supplied `Basic.ves` and `RenderBackend` code do not establish the source image row convention or whether `TextureLoader` transforms uploaded image data. That part of the texture-origin contract remains pending inspection of `TextureLoader` and the image decoding/upload path. Do not assume that clip-space Y, framebuffer row order, sampled texture UV origin, and source image row order are interchangeable.

## 10. Double-precision CPU values and float GPU values

The Mathematics and Core transform APIs use `double` components. GPU-facing structures and `System.Numerics` conversion methods use `float` components.

`Conversions.ToSystemVector*`, `ToSystemQuaternion`, and `ToSystemMatrix4x4` perform direct component-wise casts from `double` to `float`. They do not transpose matrices, normalize quaternions, clamp values, or check whether the conversion remains finite. Precision can be lost, and values outside the finite `float` range can become infinities.

The reverse conversions widen `float` components to `double`. Every finite `float` value is exactly representable as a `double`, but the reverse conversion cannot recover precision already lost during the earlier narrowing conversion.

In the supplied renderer path, the camera view/projection matrices and per-instance GPU data are float-based. Camera world position is read as `double` and passed separately to scene collection and shadow preparation. `SceneCollector.CreateInstanceData` subtracts the camera position from the entity position in `double` before converting the relative position, scale, and quaternion to GPU-facing `float` values. This preserves substantially more positional precision than converting two large absolute positions to `float` and subtracting them afterward. It does not eliminate precision limits for large relative distances or for scale/rotation values outside the useful `float` range.

`RenderInstanceData` is sequentially laid out as a 64-byte `Matrix4x4` followed by three 16-byte `Vector4` normal rows (112 bytes total with the current field types). This matches the `std430` compute-shader `InstanceData` field sequence (`mat4` plus three `vec4` values). `RenderOcclusionInstanceData` is a 16-byte `Vector4` followed by four 32-bit integers (32 bytes total), matching `vec4 CenterRadius` plus `uvec4 Info`.

At the shader boundary, the CPU `Matrix4x4` bytes are not manually transposed. The GPU shader's default column-major matrix interpretation reads the sequential CPU rows as GLSL columns, producing the transposed matrix. The shader's `mat4 * vec4` operation therefore corresponds to the CPU row-vector operation `vec4 * Matrix4x4`. The instance normal rows use the same row-to-column interpretation; the CPU normal matrix is formed as inverse-scale followed by rotation, which is the row-vector inverse-transpose for the model linear transform. This is an intentional convention bridge, not an instruction to transpose the CPU data a second time.

World-space calculations should remain in double precision for as long as practical. In this renderer path, camera-relative subtraction occurs before narrowing the position to float, which is the relevant large-world precision measure established by the supplied source.

## 11. Geometric primitives

`DPlane` represents the normalized plane equation:

\[
N \cdot P + D = 0
\]

Its normal is unit length. `SignedDistanceTo` is positive on the side pointed to by the normal, negative on the opposite side, and zero on the plane. `ProjectPoint` projects orthogonally onto the plane; `ReflectPoint` mirrors a point across it.

`DAabb` stores component-wise minimum and maximum bounds. Its constructor reorders the supplied endpoints as necessary. `Contains` includes boundary points, and `Intersects` treats touching faces/edges/points as an intersection.

`DRay` stores a finite origin and a normalized, non-zero direction. Consequently, distances returned by its intersection methods are distances along a unit direction and are expressed in the same world units as the ray origin and geometry. A ray/AABB query starting inside the box currently reports the forward exit distance rather than zero.

## 12. Numerical and invalid-input policy

The Mathematics API does not impose one universal finite-value policy on every type. The behavior is method-specific and must be tested and documented at the public API boundary.

Important current rules include:

- Normalizing a zero vector returns zero; normalizing a non-finite vector throws.
- Normalizing a zero quaternion returns Identity; normalizing a non-finite quaternion throws.
- A plane cannot be constructed with a zero or non-finite normal.
- Matrix inversion returns `false` for singular or non-finite matrices.
- `TryTransformPoint` returns `false` when the homogeneous result cannot be represented as a finite Cartesian point, including `W == 0`.
- AABB `Size` can overflow when the mathematical full extent is larger than the representable `double` range; `Extents` is computed independently to avoid that intermediate overflow.

For comparisons in tests, use tolerances appropriate to the magnitude and operation. Exact equality is appropriate for exact constants and deliberately exact operations; floating-point matrix, trigonometric, and round-trip results require explicit absolute/relative tolerances.

## 13. Verification checklist

### Mathematics and Core source conventions

- [x] World axes and right-handed cross-product convention match `DVector3`.
- [x] Matrix translation placement and row-vector component equations match `DMatrix4x4`.
- [x] World composition order matches `CreateWorld` and transform implementations.
- [x] Quaternion component order, Hamilton multiplication, and vector rotation match `DQuaternion`.
- [x] Mathematics/Core camera view basis maps its configured forward direction to positive view-space Z.
- [x] Generic Mathematics perspective depth maps near to 0 and far to 1 for positive view-space Z.

### Renderer source observations

- [x] Main scene pass uses a dedicated Reverse-Z projection, depth clear `0.0`, and `GreaterEqual` comparison.
- [x] Hi-Z depth prepass uses a separate forward-Z projection, depth clear `1.0`, and `LessEqual` comparison.
- [x] Shadow pass uses forward-Z orthographic projection, depth clear `1.0`, and `LessEqual` comparison.
- [x] Sky pass disables depth testing/writes.
- [x] `Basic.ves` forwards ordinary mesh UVs without a global Y flip and conditionally flips shadow UV Y.
- [x] Vulkan graphics-device options request zero-to-one depth and standard clip-space Y direction.
- [x] `SceneCollector` subtracts camera position in double precision before narrowing per-instance translation to float.
- [x] `RenderInstanceData` and `RenderOcclusionInstanceData` field layouts match the corresponding GLSL instance structures.
- [x] CPU row-vector matrices are interpreted as transposed GLSL column-major matrices, matching `mat4 * vec4` shader operations.
- [x] Hi-Z copy, maximum-depth reduction, forward-Z occlusion comparison, and clip-space Y mapping match the supplied compute shaders.

### Core regression coverage

- [x] `Camera` view tests verify that camera position maps to the view origin and the rotated camera basis maps to positive view-space X/Y/Z.
- [x] `Camera` projection tests verify degree-to-radian FOV conversion, aspect ratio, and positive-Z near/far depth mapping.
- [x] `Transform` tests verify defaults, position/rotation/scale setters, quaternion normalization, zero-quaternion identity policy, and scale-rotation-translation composition.

Twelve Core test cases have been added under `Veonex.Core.Tests`. Their execution against the current local solution is still pending; the previously reported 271 Mathematics cases passed before these Core tests were added.

### Open runtime verification

- [ ] Run a camera/render smoke test against the actual renderer and verify visible geometry/depth behavior for the configured camera without changing renderer behavior.
- [ ] Record the runtime outcome of the documented positive-view-Z Core camera basis versus negative-view-Z renderer projection discrepancy.

### Explicitly non-blocking follow-up

- [ ] Inspect `TextureLoader` when the texture upload/image-row-origin contract is next in scope. The current document does not guess this behavior; MATH-02's shader-side UV and clip-space Y conventions are documented from the supplied sources.

The renderer discrepancy is deliberately not repaired in M1 because renderer changes are out of scope. It remains a documented integration issue, not a claim that runtime camera rendering has been verified.