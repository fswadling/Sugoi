# Phase 0 Research: Per-material backface culling

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md)

The spec leaves the data path, pipeline states, mirrored-instance handling, batching impact and
school rollout procedure to design. Each decision below records what is chosen, why, and what was
rejected. All decisions trace to the clarified FRs and SCs in `spec.md`.

## D1 — `doubleSided` parsing is strict and optional

- **Decision**: Add `DoubleSided : bool` to `Gltf.Material`. The optional JSON property
  `doubleSided` defaults to `false` when absent. When present, only the JSON boolean literals
  `true` and `false` are accepted (check `JsonValueKind.True` / `JsonValueKind.False`; do not rely
  on `GetBoolean()` alone, whose error would not name the asset or material). Any other JSON type
  fails with a diagnostic naming the glTF path, material index, material name and raw value:
  `gltf: '<path>': material <index> ('<name>') has invalid doubleSided '<raw>'`. The existing
  `AssetLoad` path turns that into that asset's `LoadFailed`, so neighbouring assets continue to
  load.
- **Rationale**: FR-002 and the clarifications require the entire asset load to fail loudly and
  identify the asset and material; valid neighbours remain usable. This mirrors the existing
  `alphaMode` failure style in `core/Gltf.fs`.
- **Alternatives considered**: Coercing strings/numbers to bool (silently accepts malformed
  data); falling back to `false` per material (violates FR-002 and the Fail Loudly principle);
  validating later in `Assets.resolveMaterial` (loses the material index/name context that the
  parser already has and risks partial GPU acquisition).

## D2 — Runtime material carries the resolved sidedness

- **Decision**: Add `DoubleSided : bool` to `Texture.Material` and add the parameter to
  `Texture.makeMaterial`. `world/Assets.fs` passes `m.DoubleSided` from the parsed glTF material;
  `Texture.defaultMaterial` passes `false`, so an unassigned material and the loader's fallback
  material are single-sided. Actor materials pass `false` too; actor rendering keeps its own cel
  and outline pipelines and is unchanged. Update the two test-side record literals
  (`test/TestSupport.fs`, `test/TextureCompressionTests.fs`).
- **Rationale**: FR-001 requires the default and unassigned material to show only the front. The
  material travels with `LoadedSubmesh.Material`, so the renderer never needs to re-resolve the
  source glTF material array after load. No extra lookup table or per-draw glTF access is added.
- **Alternatives considered**: Keeping sidedness only on `Gltf.Material` and storing a material
  index on `LoadedSubmesh` (more indirection and keeps parsed model data alive for rendering);
  deriving sidedness from the alpha mode (explicitly rejected by the spec: opacity and sidedness
  are independent).

## D3 — Six static pipeline variants, selected per draw group

- **Decision**: Extend `Gpu.createStaticPipelineWith` with a `cullMode` parameter and build the
  static pipeline set from one compiled vertex/fragment shader pair:

  | Material | Placement | Pipeline cull mode |
  |---|---|---|
  | `DoubleSided = true` | any | `None` (existing behaviour) |
  | `DoubleSided = false` | normal (`det >= 0`) | `Back` |
  | `DoubleSided = false` | mirrored (`det < 0`) | `Front` |

  The same three states exist for opaque/cutout (`depthWrite = true`, no blending) and blended
  (`depthWrite = false`, source-over blending) draws. Expose them as a struct
  `Gpu.StaticPipelineSet` (two `CullPipelines` groups: opaque and blend) on the `Gpu` context;
  `Gpu.destroy` releases all six pipelines.

  `FrontFace` stays `CounterClockwise`, matching glTF's counter-clockwise front-face convention
  and the existing static pipeline declaration. The first visual validation uses a quad facing
  the camera; if that quad is culled, the SDL_gpu viewport/projection winding convention is
  inverted and `FrontFace` in `createStaticPipelineWith` is flipped in one place (and the
  Back/Front assignments rechecked against the quad). No shader changes are required:
  `shaders/static.frag` already reads the material factors and produces the same shading for
  every variant.
- **Rationale**: FR-001, FR-004 and FR-009 require hardware backface rejection while preserving
  opaque, cutout and blended appearance and lighting. Cull mode is fixed-function pipeline state;
  selecting a pipeline per draw group keeps shader branching out of the fragment stage and lets
  the rasterizer reject back faces before fragment shading. Pushing the shared `viewProj`
  uniform once per block remains valid because SDL_gpu pushes are command-buffer scoped.
- **Alternatives considered**: A `gl_FrontFacing` discard in the fragment shader (still runs
  vertex/fragment work and does not produce hardware backface rejection; the spec explicitly
  requires actual rejected faces); per-material pipelines (unbounded growth and more startup
  state); a single no-cull pipeline with flipped normals (would not hide back faces at all).

## D4 — Facing follows the final world matrix determinant

- **Decision**: For each placed instance compute the final world matrix exactly as
  `EnvironmentBatch.fillEntity` does: `world = model * r.OrientationMatrix * layerPlacement`.
  Classify an instance of a single-sided material as mirrored when
  `world.GetDeterminant() < 0.0f`; otherwise (including determinant `0`) it is normal. A
  double-sided material is always the unclassified/no-cull group.
  - Mirrored parent and mirrored child cancel naturally because their product has a positive
    determinant.
  - A collapsed placement (determinant `0`) is classified normal; all its triangles are
    degenerate and produce no fragments, and its classification never alters any other instance.
  - The normal matrix already uses the inverse-transpose of the world matrix, so shading normals
    follow the placed geometry.
- **Rationale**: FR-003 and the clarified edge cases require the authored front to survive parent
  and instance transforms, mirroring, cancellation and collapsed instances. The determinant sign
  is the invariant measure of orientation reversal and requires no transform-sign bookkeeping.
- **Alternatives considered**: Tracking transform mirror flags per hierarchy level (breaks under
  arbitrary rotations and composed placements, and misses the layer placement composition);
  ignoring mirroring (violates FR-003/SC-001); flipping normals only (does not change triangle
  winding, so the rasterizer would still cull the wrong side).

## D5 — The batch splits single-sided groups by facing class, preserving instancing

- **Decision**: Extend the existing `EnvironmentBatch` registry from one entry per submesh
  identity to one entry per `(vertex buffer identity, facing class)`:

  - Add a struct group record `DrawGroup = { Submesh : LoadedSubmesh; Mirrored : bool }` and store
    `Registry : ResizeArray<DrawGroup>`.
  - Change `Lookup` to `Dictionary<struct (nativeint * bool), int>` keyed by
    `(sub.Mesh.VertexBuffer, mirrored)`.
  - `registerMap` registers the normal group for every submesh and, for single-sided materials,
    also the mirrored group. Double-sided materials register only the normal group.
  - `slotFor` takes the facing class; `countRetained` and `fillEntity` compute the world matrix
    and facing class for each retained object/submesh and use the matching slot.
  - `Counts`, `Starts`, `Cursor`, `planOffsets`, `DrawCalls` and `InstanceCount` keep their
    shape; empty facing groups contribute no draw.
  - `TransparentInstance.Slot` now names the facing group. Transparent sorting remains the same
    back-to-front stable insertion sort; consecutive equal-slot runs are drawn in sorted order.
  - `render` and `renderTransparent` take `Gpu.StaticPipelineSet`, select the opaque or blend
    membership and cull state from each group's material and `Mirrored` flag, and bind a pipeline
    only when it changes. The shared `viewProj` push stays once per call.
- **Rationale**: FR-004/FR-005 and the allocation/instancing constraints. Instances sharing a
  mesh and material still batch into one draw per facing class; a double-sided material or a
  single-sided material used in only one orientation keeps the existing draw count. Grouping by
  the pair keeps normal and mirrored instances of the same submesh from being mixed under one
  pipeline, which fixed-function culling cannot handle. Splitting a transparent material's
  instances into two slots does not change back-to-front order: each run is still drawn at its
  sorted position. Steady-state rendering adds no allocations; the extra matrix/determinant
  work happens only on the content-dirty gather path.
- **Alternatives considered**: Separate instance buffers per facing class (duplicates buffer
  capacity, staging and upload bookkeeping for no benefit); sorting/partitioning each slot's
  instances in place and issuing two draws from one registry entry (more complex per-frame
  partitioning and transparent-run bookkeeping); per-instance shader or geometry flipping
  (cannot change primitive winding in the vertex stage, and fragment-level rejection is not
  real hardware culling).

## D6 — Submitted triangles stay literal; rejection is proven separately

- **Decision**: Keep `EnvironmentBatch.SubmittedTriangles` and
  `FrameStats.SubmittedTriangles` counting every retained triangle submitted to the renderer,
  including triangles from single-sided materials. Do not add a runtime “rejected faces” counter.
  Validation distinguishes the two concerns:
  1. A controlled view of a single-sided panel from behind must contribute zero visible samples,
     while the double-sided control panel remains visible.
  2. Matched pre/post frame times and draw/instance counts are compared for the library, gym and
     courtyard over three warmed runs each, reporting median and p95 for both configurations.
  3. The audit CSV's candidate triangle counts remain an upper bound on eligible geometry, not a
     predicted saving.
- **Rationale**: FR-009 and SC-004 explicitly reject a material flag alone as evidence of savings
  and accept neutral frame-time results. Backface rejection happens in the GPU rasterizer after
  vertex submission, so the CPU cannot know the exact rejected face count for each view without
  adding GPU query machinery. Keeping the counter literal avoids conflating submitted geometry
  with rasterizer work.
- **Alternatives considered**: Estimating rejected triangles per frame on the CPU by transforming
  each triangle and testing its facing (expensive per frame, approximate and easy to disagree
  with the rasterizer); adding GPU primitive-occlusion queries (not exposed by the current
  SDL_gpu binding and unnecessary for the required evidence); stopping the counter at
  single-sided draws (misleading label).

## D7 — School audit, author sign-off, and re-export workflow

- **Decision**: Treat `specs/119-material-backface-culling/material-audit.csv` as the baseline
  review input, reconciled against the current glTF files by asset and material **name** (and
  affected objects), because re-export can reorder indices. For each of the 122 initial
  candidates:
  1. Recheck the current geometry and uses: opaque, closed, consistently outward-facing.
  2. Inspect accessible views and record a disposition (`approve single-sided`, `keep
     double-sided`, or `defer/ambiguous`) together with the affected objects and any rejection
     reason in a decision record under this feature directory.
  3. The author signs off the approved set before any `.blend` or exported glTF changes.
  4. Only approved materials change in the maintained Blender sources. In Blender, the glTF
     exporter derives `doubleSided` from the material's `use_backface_culling`; set that flag on
     the approved materials, then re-export the eight school assets (Midori School, Midori Pool,
     Classroom, Infirmary, Art Room, School Restrooms, School Library, Gymnasium) using the same
     export settings.
  5. Re-run the verification pass to confirm every approved entry is `doubleSided: false`, every
     mixed-use and other review entry remains `doubleSided: true`, geometry/textures/placement/
     streaming are unchanged, and the scenario still loads after a fresh export and reload.
     Recheck material names/indices and affected objects after export; defer and report any
     outdated or ambiguous match rather than guessing.
- **Rationale**: FR-006, FR-007, FR-008 and the clarified sign-off/source-export answers. The 57
  mixed-use entries and 230 other review entries must stay double-sided, so a bulk material flip
  is forbidden.
- **Alternatives considered**: Patching the exported glTF JSON directly (rejected by the
  clarification: changes would be lost on the next export); setting every material single-sided
  (breaks glass, foliage, thin sheets and open surfaces); approving by audit row without checking
  current geometry (audit indices and material reuse can drift).

## D8 — Picking and collision remain independent of rendering culling

- **Decision**: Do not modify `world/Assets.fs` physics mesh creation, `editor/Viewport.fs`
  picking or `editor/Raycast.fs`. Sidedness affects only pipeline selection. Add regression checks
  that a ray/pick on a single-sided surface still hits it from both sides.
- **Rationale**: FR-005 and US2 acceptance scenario 3 require selection and collision to match
  previous behaviour. Those paths use geometry bounds/indices and Jolt mesh bodies, never
  render-time cull state; keeping them untouched is the smallest safe change.
- **Alternatives considered**: Filtering picks by face orientation (would change behaviour and
  break the requirement); rebuilding physics bodies without back faces (would change collision
  and is explicitly out of scope).

## D9 — Test strategy and validation seams

- **Decision**: Cover the new behaviour with focused tests in the existing test modules; no new
  production module and no new test project are introduced:
  - `test/GltfTests.fs`: omitted `doubleSided` is `false`; explicit `true`/`false` parse; non-
    boolean values (string, number, null) fail with the path, material index/name and raw value.
  - `test/AssetsTests.fs` / `test/AssetLoadTests.fs`: a malformed material fails only its asset
    with the identity in the diagnostic; a valid neighbour still loads; default/unassigned
    material is single-sided.
  - `test/TextureCompressionTests.fs` (material literal updates) and material resolution tests:
    `DoubleSided` flows from `Gltf.Material` through `Texture.makeMaterial` to `Texture.Material`.
  - `test/EnvironmentBatchTests.fs`: facing classification for normal, single-mirror,
    double-mirror cancellation and collapsed transforms; single-sided group split; double-sided
    single group; mirrored instance does not alter sibling facing or visibility; transparent
    ordering and draw counts preserved; steady-state allocation check still passes.
  - `test/TestSupport.fs`: add `DoubleSided = false` to the material fixture.
  - Visual and timing checks (pipeline winding, front/back visibility, pixel rejection, mirrored
    placements, layer unload/reload, school comparisons) live in [quickstart.md](./quickstart.md).
- **Rationale**: The parser, material plumbing, facing rule and batch grouping are headless and
  deterministic; GPU pipeline selection and visual rejection need the interactive SDL_gpu path.
  This keeps every spec requirement testable without adding a GPU test harness or speculative
  abstraction.
- **Alternatives considered**: GPU unit tests for pipeline culling (the test project is headless
  and has no SDL render device fixture); testing only visually (leaves parser/batch regressions
  uncatchable in CI).
