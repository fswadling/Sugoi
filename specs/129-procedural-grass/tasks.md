# Tasks: Procedural grass rendering

**Input**: Design documents from `/specs/129-procedural-grass/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/`,
`quickstart.md`

**Tests**: Included because the plan and quickstart define required automated coverage; each
story phase includes the tests that prove its acceptance scenarios.

**Organization**: Tasks are grouped by user story so each story can be implemented, validated and
delivered independently after the shared foundation. The renderer must pass an early performance
checkpoint (T030) before editor/appearance completion.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (`US1`, `US2`, `US3`, `US4`)
- Every task names exact repository file paths.

## Path Conventions

This is a single F# application: source modules live under `core/`, `render/`, `world/`, `state/`,
`editor/`, `screen/`, `mcp/`, `shaders/` and `native/`; tests live under `test/`. Feature artifacts
live under `specs/129-procedural-grass/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Establish the benchmark protocol and the minimal Phase 2 compile foundation.

- [X] T001 Update `Sugoi.fsproj` compile order to insert `core/Grass.fs` after `core/SplatMap.fs` and before `core/Surface.fs`; update every existing `LayeredSurface` construction site (including `editor/SurfaceEditor.fs`, `world/Project.fs` DTO conversions, `core/Surface.fs` helpers and all test/fixture constructors) to carry `Grass = None` so Phase 2 compiles at its checkpoint. Do not add `render/Grass.fs` or `world/GrassBatch.fs` yet.
- [X] T002 [P] Update `test/Sugoi.Tests.fsproj` and create `test/GrassTests.fs` with disposable grass/wind/patch/lattice fixtures in `test/TestSupport.fs` and `test/fixtures/` per `specs/129-procedural-grass/quickstart.md`. `test/GrassBatchTests.fs` is added with the grass batch implementation (T027).
- [X] T003 [P] Finalize the reference benchmark configuration and early-checkpoint protocol in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md`: record the reference system (Arch Linux, Intel Core i5-1235U, NVIDIA GeForce MX550 2 GB driver 620.85.02; integrated Intel Iris Xe/Mesa 26.3.2 as fallback), Release build command, 1920 × 1080/VSync-off/frame-limit-off conditions, fixed 10 s warm-up + 60 s camera path/orientation, frame-time measurement, and separate cold first-enable generation latency (to the initial visible eligible patch set)/memory/draw-count metrics.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Core grass/wind model and validation, deterministic bounded patch planner, format-12
persistence, zone wind storage/undo, paint consumer/requirement integration and shared helpers.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete and compiles.

### Core model, validation and bounded patch planner

- [X] T004 Implement `core/Grass.fs`: `GrassBinding` (`Constant`/`Painted`), `GrassColourMode`, `GrassEffect` (including `Enabled`, defaults, all six settings, `MaxSlopeDegrees`, tint/custom), `WindSettings` defaults/ranges, `GrassQuality` enum/table, ranges/units constants, patch limits/budgets (`SpatialCellMetres = 8`, `GrassDirectoryBudgetBytes = 16 MiB` per placement/submesh, `DirectoryFailure = LimitExceeded | AllocationFailed | BudgetBlocked`, `MaxTrianglesPerPatch = 2048`, `MaxRootsPerPatch = 32768`, `GrassZonePatchBudgetBytes = 128 MiB`, `GrassGlobalPatchBudgetBytes = 256 MiB`, `MaxPatchesBuiltPerFrame = 2`, `MaxRootsBuiltPerFrame = 32768`, `MaxInteractivePatchesBuiltPerFrame = 32`, `MaxInteractiveRootsBuiltPerFrame = 1048576`, 2 B/root `PriorityLookup` = `floor(priority*65535)` with inclusive threshold bucket), validation (finite/range/declared-channel/colour/max-slope), binding evaluation `zero + w*(full-zero)` (descending/equal, missing-map zero endpoint), and deterministic/hash helpers.
- [X] T005 Implement the deterministic bounded patch planner in `core/Grass.fs`: non-degenerate triangle filtering and world-area computation; **clip triangles to an 8 × 8 × 8 m placement-relative local XYZ grid before allocation** (local cell extents `SpatialCellMetres / scaleAxis`; triangulate clipped pieces with source barycentric/UV mapping and cell-bounded descriptors; half-open exclusive cell ownership `[min,max)` per axis so boundary-coplanar pieces belong to one cell only with conserved area/candidate count; vertical stacking separated by cellZ; paint projection stays local XZ); world-area × candidateDensity candidate allocation (source maximum effect density clamped to 400, stored on the directory and used to scale selection thresholds) with fractional carry preserving world density under scale; per-cell patch directory bounded by `MaxTrianglesPerPatch`/`MaxRootsPerPatch`, retaining the full `ClippedTriangles` array indexed by segments for lazy generation/post-eviction regeneration, with pre-allocation `GrassDirectoryBudgetBytes` estimate including clipped triangles/descriptors/segments and `DirectoryFailure` classification (permanent `LimitExceeded`/`AllocationFailed` vs temporary `BudgetBlocked`);  normalised `U_triangle` hash and `priority = frac((j + U_triangle)/n)` with decorrelated spatial sampling; retained compact CPU `PriorityLookup` (`uint16` floor-rounded, inclusive threshold bucket) and GPU root/descriptor structures; priority sorting and prefix binary search; desired-resident-set ranking/admission; interactive-brush and shared-edit-activation priority and progressive brush-distance/distance ordering; unpainted/zero-density skip evaluation; draw-time upward/slope eligibility (60°/61° tolerance); resting-direction/LOD/wind math helpers; translation/rigid-rotation root reuse vs scale/geometry rebuild.
- [X] T006 Update `core/Surface.fs`: add `Grass : GrassEffect option` to `LayeredSurface`; validate grass through `core/Grass.fs`; allow a layered surface with configured grass and no texture/declaration, or with only constant Roughness/Metallic scalar bindings, as valid layered content; preserve existing declaration/texture/scalar validation, `rewriteTexture` and technique behaviour.
- [X] T007 Update `core/ShaderLibrary.fs`: reject switching a definition that has `Grass Some` to a non-layered surface in `tryEdit` with an actionable "remove grass" definition/setting diagnostic; ensure definition validation, duplication, renames, previews and texture-reference validation preserve grass settings.
- [X] T008 Update `core/Surface.fs`/`core/ShaderLibrary.fs` helpers (and `editor/Selection.fs` where definition edits are committed) to support the undoable Remove operation: clearing `Grass` releases cached consumers and, when the layered surface has no remaining texture layers, declarations or scalar bindings, converts the expression to the equivalent `Imported` or `Texture` surface while preserving stored paint/retained roles. A surface with only constant Roughness/Metallic bindings remains a valid layered surface after removal.

### Persistence and zone wind state

- [X] T009 Update `world/Project.fs`: manifest format **12** (`projectVersion = 12`), `GrassBindingDto`/`GrassColourModeDto`/`GrassDto` on `LayeredSurfaceDto`, `WindDto` optional on `StagingDto`, raw symbolic validation for new fields/ranges/channels, DTO conversion/load/save, damage/reload handling, and format-11 rejection.
- [X] T010 Update `project.manifest` and format-12 fixtures/tests data across `test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/McpTests.fs`, `test/PaintPersistenceTests.fs`, `test/TestSupport.fs` to version 12 with default/absent grass and wind.
- [X] T011 Update `world/ZoneTemplate.fs`, `world/Zone.fs` (`Zone.Wind`, `ZoneContents.Wind`, defaults, capture/restore) and `world/ScenarioZone.fs` (capture staging, semantic equality) to carry `WindSettings`; update staging creation paths in `state/GameplayState.fs`/`state/ScenarioFork.fs` as needed for the new field.
- [X] T012 Update `state/Command.fs` and `state/Undo.fs`: add zone-level `SetWind of ZoneId * Previous * Next`, apply/undo, place resolution and preflight/state-level handling (no history entry on rejected edits; preserve all other commands).

### Paint, role and binding integration

- [X] T013 Update `world/PaintRoles.fs`: add `GrassSetting of slot * setting * zero * full` to `ChannelConsumer`; include all configured grass `Painted` settings (PBR and cel, enabled or disabled) in consumer enumeration and target channel summaries while preserving Spec 128 role validation/lifecycle; removing grass releases grass consumers.
- [X] T014 Update `world/PaintTarget.fs`: expose configured grass consumers/settings/endpoints and colours in slot/target summaries so Inspector/PaintTool can display them; reject invalid grass-bearing target role states through existing target rules.
- [X] T015 Update `world/PaintRequirements.fs`: collect `(LayeredKey, PaintKey)` binding pairs for grass-bearing slices including map-less slices (empty paint key, shared zero sampler/neutral arrays) and both PBR/cel, keep grass requirements invalidated by library/residency/paint changes, and never treat damaged paint as recovered/zero coverage.
- [X] T016 Update `world/SurfaceResolver.fs`: provide grass eligibility lookup from resolved slices/definitions (configured + enabled, non-diagnostic, opaque, paint not damaged), preserving `LayeredKey`/`PaintKey` for layered surfaces that use base/texture techniques, and suppress grass for diagnostic/damaged/ineligible slices.
- [X] T017 Update `world/PaintStore.fs`, `render/SurfaceBinding.fs` and `world/EnvironmentBatch.fs`: ensure layered bindings are built for grass pairs even without a paint map (zero splat, neutral layer arrays, PBR/cel), extract/reuse complete layered sampler assembly for imported bases between ground and grass draws, and preserve existing paint upload/eviction/preflight and ground rendering behaviour.

### Foundational tests

- [X] T018 [P] Add foundational `test/GrassTests.fs` tests: defaults/ranges/units, constant/painted binding validation and evaluation (descending/equal/missing-map zero endpoint/undeclared channel), colour/max-slope/wind/quality validation, patch directory/root determinism across generation order/reloads, placement-relative 8 m local XYZ grid clipping (a 100 × 100 m two-triangle plane yields bounded cell patches; a vertically authored local XY plane rotated horizontally stays bounded; vertically stacked platforms separated along any local axis occupy different cells and never share a patch; paint projection stays local XZ; translating/moving a plane or rigidly rotating it keeps the root pattern unchanged in local space; uniform/non-uniform scale preserves world-space density with deterministic regeneration), directory size estimate/limit including retained `ClippedTriangles`/descriptors/segments with permanent vs budget-blocked failure classification, boundary ownership of coplanar planes (local Y = 0/8/−8 conserve clipped area and candidate count), and post-eviction regeneration from retained directory clipped triangles producing byte-identical roots without geometry rescan/re-clipping, world-area density at 0/100/400 across two-large-triangle, thousands-small-regular, irregular and mixed-size surfaces plus partial paint coverage (total density and spatial distribution), priority normalisation/decorrelation, retained CPU `PriorityLookup` floor-rounded with inclusive threshold bucket never undercounting, slope 60/61/upward/vertical/underside/degenerate, transform attachment, priority sorting/prefix, desired-resident-set ranking/admission, eviction ordering, interactive brush/shared-activation ordering and unpainted skip predicates.
- [X] T019 [P] Extend `test/SurfaceTests.fs` and `test/ShaderLibraryTests.fs` for grass field validation, constant-only layered content, configured-disabled preservation, surface-switch rejection ("remove grass"), constant-scalar-only layered validity, Remove conversion of grass-only layered surfaces to imported/texture and paint preservation, definition previews/duplication/rename and error context.
- [X] T020 [P] Extend `test/PaintRolesTests.fs` and `test/PaintTargetTests.fs` for grass consumers (PBR/cel, enabled/disabled), grass-only channel paintable, consumer/endpoint summaries, role agreement, grass-consumed channel role conversions/Blend-budget validation and incompatible-assignment rejection across live and registered uses, and existing role lifecycle unchanged.
- [X] T021 [P] Extend `test/ProjectTests.fs` for format-12 grass/wind DTO round-trip, raw unknown/duplicate/out-of-range/non-finite field rejection, format-11 rejection and version-12 damage/reload handling.
- [X] T022 [P] Extend `test/ZoneTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs` and `test/SelectionTests.fs` for `WindSettings` defaults/validation, staging capture/equality/fork, `SetWind` apply/undo/redo and rejected wind edits adding zero history.
- [X] T023 [P] Extend `test/PaintStoreTests.fs` and `test/PaintPersistenceTests.fs` for map-less grass layered bindings (PBR/cel zero splat/neutral arrays), missing-map zero endpoints, damaged paint suppression without zero reinterpretation and format-12 paint round-trip.

**Checkpoint**: Foundation ready — model, format-12 persistence, wind state/undo, paint
consumer/requirements integration and pure bounded patch planning compile and can be tested
before rendering and story work begins.

---

## Phase 3: User Story 1 - Paint a meadow on an imported surface (Priority: P1) 🎯 MVP

**Goal**: An author enables grass on a shared surface (directly on imported/project ground without
an unwanted declaration), paints density on an Independent channel with zero at zero coverage,
erases a path, and can disable/remove/re-enable without losing the surface or paint.

**Independent Test**: Use two placements of a sloped textured model with one layered PBR shader and
no project textures; enable constant positive density directly on a plain imported shader, bind
density to an Independent channel with zero at zero coverage, paint one placement, erase a path,
undo/redo, disable/re-enable and verify remove preserves paint.

### Implementation for User Story 1

- [X] T024 [US1] Update `render/Gpu.fs`: add `GrassPipelineSet` (`GrassPbr`, `GrassCel`) and creation in `create` — vertex uniform 1/storage 1/sampler 1, fragment uniform 2/samplers 11 or 7, blade-template vertex buffer slot 0 + 16-byte root instance slot 1, triangle list, opaque double-sided cull-none depth test/write pipeline; release shaders/pipelines cleanly on failure.
- [X] T025 [US1] Implement `render/Grass.fs` and add it to `Sugoi.fsproj` after `render/InstanceBuffer.fs`: shared blade template vertex/index buffers, triangle-descriptor and root-record GPU buffer create/upload/release helpers for per-patch buffers, grass vertex/fragment uniform packing for bindings/density/settings/map footprint/model/normal matrix, patch instance-range draw helper reusing `InstanceBuffer`-style bindings, and no per-draw allocations.
- [X] T026 [US1] Add `shaders/common/grass.glsl`, add the shared ground-albedo helper to `shaders/common/layered-material.glsl` (without changing existing ground output), implement basic `shaders/grass.vert` (root/triangle lookup, local/world position, UV/splat/metric derivation, constant/painted binding evaluation from paint coverage, upward/slope eligibility, resting vertical/slope orientation, tapered blade expansion), and minimal `shaders/grass-pbr.frag`/`shaders/grass-cel.frag` output (Surface ground albedo at root plus a simple root/tip gradient; full colour modes and stylised lighting are added in US3), compile all new shaders with `glslc -Ishaders` and update `shaders/*.spv`.
- [X] T027 [US1] Implement `world/GrassBatch.fs` and add it to `Sugoi.fsproj` after `world/EnvironmentBatch.fs`, plus create/register `test/GrassBatchTests.fs` in `test/Sugoi.Tests.fsproj`: per-zone placement-relative 8 m local XYZ spatial-cell patch-directory and bounded resident-patch cache; deterministic local 3D-cell clipping/patch-directory build with translation/rigid-rotation root reuse and scale/geometry rebuild; retained directory `ClippedTriangles` for lazy generation/re-admission, pre-allocation directory byte estimate (including clipped triangles/descriptors/segments) and `GrassDirectoryBudgetBytes` failure classification (permanent `LimitExceeded`/`AllocationFailed`: one diagnostic, no per-frame retry until geometry/scale/grass-definition/placement/zone change or explicit retry; temporary `BudgetBlocked`: auto-retry when sufficient zone/global budget becomes available without per-frame allocation attempts); half-open exclusive cell ownership preventing boundary duplicates; retain compact floor-rounded CPU `PriorityLookup` with inclusive threshold bucket per resident patch and account it in budgets; lazy relevance generation within quality range/frustum with background build/root caps; unpainted/zero-density patch skip; explicit zone/global budget accounting (GPU buffers + priority lookup + directory metadata); desired-resident-set ranking/admission and deterministic eviction with zero stationary over-budget churn; interactive brush/dirty-region and shared-edit-activation priority with interactive caps and deterministic progressive completion; allocation/upload failure skip with diagnostic and retry; resident bytes/eviction/build counters; skip disabled/hidden/ineligible/damaged; next-frame updates for resident and brush-affected patches; reusable staging without steady-state allocations.
- [X] T028 [US1] Update `world/Zone.fs` to own/release the bounded `GrassBatch`, expose gather/release alongside the static batch, and update `screen/GameplayScreen.fs` to sync/gather/upload/draw grass in the scene pass after opaque environment/actors and before transparent geometry, passing layered bindings, paint sampler/splat, view projection, light, camera and the active paint stroke/brush dirty region for interactive patch priority.
- [X] T029 [US1] Implement benchmark mode in new `state/Benchmark.fs` (add after `state/GameplayState.fs` in `Sugoi.fsproj`), wire `--benchmark-early`/`--benchmark-final` in `Shell.fs`: disable the 60 FPS software frame limiter, set 1920 × 1080 reference conditions, drive the fixed 10 s warm-up + 60 s camera traversal, capture per-frame times and grass metrics, and write a repeatable report; early preset uses fixed High-equivalent grass parameters and representative patch frustum/range culling without wind/LOD/prefix/quality-UI dependencies, final preset selects the full feature set; cold first-enable latency is measured to the initial visible eligible patch set. Add `test/BenchmarkTests.fs` to `test/Sugoi.Tests.fsproj`.
- [X] T030 [US1] **Early performance checkpoint (before editor/appearance completion)**: with the basic US1 renderer and benchmark mode operational, run `--benchmark-early` using the reference protocol in `specs/129-procedural-grass/quickstart.md` (Release build, 100 × 100 m, 400 blades/m², fixed High-equivalent parameters, representative culling, fixed camera path) and measure patch-directory/build latency, cold first-enable generation latency to the initial visible eligible patch set, resident memory/evictions, draw counts and frame time (including per-vertex root evaluation cost). Record results and decision in `docs/RENDERING_NOTES.md`; if CPU patch building or vertex work dominates, implement the documented compute-generated per-blade/indirect-draw fallback or tune patch caps before continuing and retest. Reserve full visual/performance acceptance for final `--benchmark-final` T056.
- [X] T031 [US1] Update `editor/SurfaceEditor.fs`: implement distinct Enable/Disable/Remove grass operations — direct atomic Enable on plain imported/project shared surfaces creates a layered base (`ImportedBase` or `ProjectBase`) with `Grass.defaultEffect` and **no added channel declarations** (do not reuse `initialLayered`'s implicit Red); Disable preserves settings/paint; Remove releases consumers, preserves paint/retained roles, converts a grass-only layered surface back to `Imported`/`Texture` in one undoable edit, and does not leave invalid layered surfaces. Add density/max-slope controls with units/ranges/undo/preview and switch-guard messaging ("remove grass").
- [X] T032 [US1] Update `editor/PaintTool.fs`, `editor/Inspector.fs` and `state/EditorState.fs`: expose the active stroke target/brush dirty region (local-XZ bounds) to the gameplay/render sync for interactive grass patch priority; make grass-consumed channels selectable/paintable via the existing consumer summary, show grass consumer/endpoints for the density channel, and preserve existing brush/erase/stroke/undo/Reset Paint/Retry Load behaviour.

### Tests for User Story 1

- [X] T033 [P] [US1] Extend `test/GrassTests.fs`, `test/PaintToolTests.fs`, `test/PaintStoreTests.fs` and new `test/BenchmarkTests.fs` for constant and painted density growth, zero-at-zero Independent channel painting/erase/undo/redo, unrelated paint preservation, direct Enable adding no declaration, Disable preserving settings/surface/paint, Remove releasing consumers/converting grass-only layered/preserving paint/undo/scalar-only validity, next-frame paint binding updates, zero density producing no roots, and benchmark argv/preset/camera-path/timing/report math.
- [X] T034 [P] [US1] Extend `test/GrassBatchTests.fs`, `test/EnvironmentBatchTests.fs` and `test/ShaderPanelTests.fs` for lazy relevant patch generation over placement-relative 8 m local XYZ cells (large two-triangle plane, vertically authored rotated local XY plane and vertically stacked platforms yield bounded/separate cell patches; translation/rigid rotation reuse local roots; scale/geometry rebuild), directory-cap pre-estimate including clipped triangles/descriptors/segments, permanent failure single-diagnostic/no-per-frame-retry/retry-on-change, temporary `BudgetBlocked` automatic recovery when another zone unloads or budget frees, boundary-coplanar planes (local Y = 0/8/−8) conserved area/candidates, retained `ClippedTriangles` regeneration after patch eviction with byte-identical roots/no geometry rescan, retained CPU `PriorityLookup` floor-rounded inclusive-bucket prefix matching/exact vertex rejection, unpainted/zero-density skip, budget enforcement/desired-set deterministic admission and stationary over-budget zero-churn, interactive painting into an entirely uncached/unpainted brush area and shared edits activating previously skipped grass (constant density 0 → 400) with next-frame feedback and deterministic progressive completion for oversized strokes/activations, allocation-failure skip with retry, background/interactive generation caps, roots identical after eviction/reload, grass draw selection only on grass-bearing slices, hidden/disabled/damaged/ineligible no-grass, zone release, multi-slot bare submeshes, basic visibility/culling, plain imported/project Enable/Remove SurfaceEditor flow, and unchanged ground rendering.

**Checkpoint**: User Story 1 is functional and independently testable — bounded meadow patches
paint, erase, undo/redo, enable/disable/remove and pass the early performance checkpoint.

---

## Phase 4: User Story 2 - Shape a field using existing paint (Priority: P1)

**Goal**: Authors paint short/tall/curvy/varied regions within one meadow using independent
endpoints, share a channel with ground textures, and grow grass only on faces using the grass
shader.

**Independent Test**: Paint density and height separately on one surface, then on another bind
density to a Blend channel shared with a meadow texture and paint a competing dirt texture; check
multi-slot grass eligibility.

### Implementation for User Story 2

- [X] T035 [US2] Extend `editor/SurfaceEditor.fs` with the remaining numeric grass settings (height, width, curvature, variation, wind response) as Constant/Painted rows with units, ranges, channel pickers, zero/full endpoint fields and descending/equal ranges, preserving one-undo-step edits and validation diagnostics.
- [X] T036 [US2] Update `editor/Inspector.fs` and `editor/PaintTool.fs` to display all grass consumers/settings/endpoints and Blend-decrease warnings, offer only consumed channels (including grass-only channels), keep Independent target coverage for grass channels, and preserve role/eraser/stroke behaviour.
- [X] T037 [US2] Integrate and verify the US2 shared-channel cases through `world/SurfaceResolver.fs`, `world/PaintRequirements.fs`, `world/PaintStore.fs` and `world/GrassBatch.fs`, fixing any gaps left by foundational T015–T017: grass and texture components share a Blend channel through raw coverage without changing texture mix for Independent height, multiple settings consume one channel independently, missing maps use zero endpoints, map-less/base/texture techniques still supply grass bindings, damaged paint suppresses grass and never becomes zero, and only submeshes whose effective shader enables grass draw blades.
- [X] T038 [US2] Update `shaders/grass.vert` (and helpers in `shaders/common/grass.glsl`) to evaluate height, width, curvature and variation bindings independently per root, apply tapered blade dimensions/curvature/variation without moving roots, and recompile `shaders/grass.vert.spv`/fragment binaries as needed.

### Tests for User Story 2

- [X] T039 [P] [US2] Extend `test/GrassTests.fs`, `test/SurfaceTests.fs`, `test/PaintTargetTests.fs` and `test/PaintToolTests.fs` for height 0.10–0.70 at 50% → 0.40, descending/equal endpoints, density+height same channel, missing-map zero endpoints, multiple settings one channel, grass/texture Blend sharing, Independent height leaving texture mix unchanged, repeatable variation shape/orientation/local-grouping differences with variation=0 leaving nominal dimensions/orientation, multi-slot grass-only eligibility, and consumer/endpoint/Blend warning display state.
- [X] T040 [P] [US2] Extend `test/GrassBatchTests.fs`, `test/PaintStoreTests.fs` and `test/PaintPersistenceTests.fs` for map-less/base-texture grass bindings, shared channel root evaluation, per-submesh grass filter, damaged map recovery (Retry Load/Reset Paint), stable root positions when height/width/curvature/variation change, and unpainted/paint-dependent patch skip.

**Checkpoint**: User Story 2 is functional and independently testable — painted endpoints, shared
channels, texture-blended ground and multi-slot material filtering all work through the existing
paint rules.

---

## Phase 5: User Story 3 - Art-direct colour, lighting and wind (Priority: P2)

**Goal**: Grass follows ground colour/tint/custom modes, is lit coherently with root/tip and
backlight response, and sways under zone-wide gusts with per-shader wind response.

**Independent Test**: Use adjacent slope patches with distinct colours, switch colour modes,
change ground textures, vary wind response and zone wind, and confirm colour/lighting/gusts across
patches and between zones.

### Implementation for User Story 3

- [X] T041 [US3] Extend `editor/SurfaceEditor.fs`: add `GrassColourMode` selector and tint/custom colour pickers with validation/persistence and mode-switch value retention; ensure colour edits use the shared definition undo/preview path.
- [X] T042 [US3] Extend `shaders/common/grass.glsl`, `shaders/grass-pbr.frag` and `shaders/grass-cel.frag` beyond T026's minimal output: implement Surface/Tinted/Custom colour using the shared ground albedo helper, darker roots/lighter tips, soft stylised lighting informed by the root surface normal (no per-blade random flashes), warm backlight response, coherent response on PBR and cel ground including imported material factors; keep ground shader output unchanged; compile/check in SPIR-V.
- [X] T043 [US3] Add zone wind uniforms to `render/Grass.fs` and the world-space gust model to `shaders/grass.vert` (`shaders/common/grass.glsl`): direction/speed/strength/wind time, broad travelling gusts with reversal/speed phase, smaller local movement and subtle tip flutter, root-anchored displacement scaled by zone strength and per-root wind response, zero strength/response still, shared gusts across exposures; recompile binaries.
- [X] T044 [US3] Update `editor/Inspector.fs`, `editor/Selection.fs`, `state/EditorState.fs` and `screen/GameplayScreen.fs`: add zone Wind controls (direction 0–360°, speed m/s, strength 0–100%) with live preview/commit via `SetWind`, validation/undo/redo; advance runtime `WindTime` by frame `Dt` in both editing/playback; pass zone wind/time to grass rendering so accepted changes update next frame.

### Tests for User Story 3

- [X] T045 [P] [US3] Extend `test/GrassTests.fs` and `test/SurfaceTests.fs` for colour mode evaluation/tint/custom across imported-base, project-base and texture-blended layered ground including imported material factors and one-frame ground-colour following, colour validation, resting slope lean (40° >0° and <20°), root/tip/lighting/backlight parameters, wind direction reversal/speed phase/strength zero/response zero/root anchoring/world-shared gusts, and `WindSettings` ranges/defaults.
- [X] T046 [P] [US3] Extend `test/SelectionTests.fs`, `test/ZoneTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/PaintToolTests.fs`, `test/GameplayStateTests.fs` and `test/ShaderPanelTests.fs` for Wind Inspector edit/preview/undo/rejected state, wind persistence/staging/fork, painted wind-response zero stopping motion, editor/playback wind-time agreement, colour editor commits and unchanged ground rendering.

**Checkpoint**: User Story 3 is functional and independently testable — colour modes, stylised
lighting, backlight and zone wind gusts behave across shaders, placements and zones.

---

## Phase 6: User Story 4 - Keep the meadow stable through editing and playback (Priority: P2)

**Goal**: Dense grass stays practical and predictable across camera distance, quality levels,
hidden/unloaded/restored layers, shared edits, undo/redo, reload and playback.

**Independent Test**: Follow a repeatable camera route through a field and back, cycle quality,
hide/unload/restore layers, edit shared settings, publish invalid edits, register/reopen and repeat
the route in playback.

### Implementation for User Story 4

- [X] T047 [US4] Implement distance/quality LOD in `core/Grass.fs`, `render/Grass.fs`, `shaders/common/grass.glsl` and `shaders/grass.vert`: quality table/uniforms, continuous per-root distance factor, selection threshold with quality/distance, width compensation, far height shrink and ground-colour fade, no distance bands, recompile/check binaries.
- [X] T048 [US4] Update `world/GrassBatch.fs`: expanded-bounds placement-relative spatial-cell patch frustum culling (max height/curvature/wind extent, tips entering from outside frame, always cull regardless of editor debug toggle), translation/rigid-rotation cache reuse vs scale/geometry rebuild, sorted-priority prefix binary search using the retained CPU floor-rounded `PriorityLookup` with inclusive threshold bucket (vertex shader exact rejection), conservative nearest-distance prefix, reusable CPU/GPU staging with no steady-state allocations, camera-movement root stability, and refine desired-resident-set admission/eviction/generation-cap behaviour for large meadows with deterministic victim selection and stationary zero-churn guarantees.
- [X] T049 [US4] Update `world/GrassBatch.fs` and `world/Zone.fs`: release directories/patches on placement removal, unloaded/inactive layer, asset eviction, grass disable/remove and zone release; hidden/disabled skip without detached grass; re-enable/reload rebuilds deterministic roots/paint; preserve authored distribution across restore/streaming/duplication and patch eviction/reload.
- [X] T050 [US4] Add runtime `GrassQuality` (default High) to `state/GameplayState.fs`, expose the Low/Medium/High/Ultra combo in `editor/MiscPanel.fs` as a direct runtime write, and pass quality through `screen/GameplayScreen.fs` so all zones/shaders update next frame and cycling back restores roots/paint/settings.
- [X] T051 [US4] Harden `world/ShaderUses.fs`, `state/Undo.fs`, `editor/Selection.fs`, `world/Project.fs` and `mcp/Tools.fs` grass/wind validation: shared edits/assignments/undo/redo/external reload validate grass settings with actionable diagnostics; invalid edits/reloads preserve scene/paint/history/files; registration/playback/streaming/duplication preserve grass/wind/paint; MCP and editor agree.

### Tests for User Story 4

- [X] T052 [P] [US4] Extend `test/GrassTests.fs` and `test/GrassBatchTests.fs` for quality monotonicity, continuous distance thinning/no bands, retained-root positions across quality/distance changes, width compensation/far fade, expanded placement-relative spatial-cell patch culling including tips outside frame, floor-rounded priority lookup inclusive-bucket prefix never excluding selected roots and vertex-shader exact rejection, translation/rigid-rotation root-pattern stability and scale world-density regeneration, lifecycle release/restore/hidden/unloaded/removed, patch budgets/desired-set eviction/allocation-failure/generation caps, stationary-camera over-budget zero generation/eviction churn, interactive brush/shared-activation priority/progressive completion, and zero steady-state managed allocations asserted with `GC.GetAllocatedBytesForCurrentThread` around steady-state gather/upload/draw.
- [X] T053 [P] [US4] Extend `test/SelectionTests.fs`, `test/ZoneTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs`, `test/ProjectTests.fs`, `test/ShaderPanelTests.fs` and `test/EnvironmentBatchTests.fs` for quality cycling, undo/redo/duplicate/registration/round-trip/playback stability, external-reload rejection, invalid shared edits preserving state/history, grass role-conversion/Blend-budget and incompatible-assignment validation across live/registered uses, colour-mode changes across imported/project/blended ground updating within one frame, streaming preservation and existing non-grass rendering unchanged.

**Checkpoint**: User Story 4 is functional and independently testable — distance/quality detail,
culling, bounded patch residency, lifecycle, shared edits and playback are stable and the reference
meadow remains practical.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, fixed shader binaries, performance recording and end-to-end acceptance.

- [X] T054 [P] Update `docs/PROJECT_STRUCTURE.md` (new `core/Grass.fs`, `render/Grass.fs`, `world/GrassBatch.fs`, `state/Benchmark.fs`, compile order, format 12, placement-relative spatial-cell residency/budgets/priority lookup) and `docs/RENDERING_NOTES.md` (grass local-grid patch planner/lazy residency/eviction/pipelines/uniforms/LOD/wind/benchmark mode/early-checkpoint and final-benchmark notes).
- [X] T055 Run `glslc -Ishaders` comparison for all new and existing layered/grass shader binaries in `shaders/*.spv`, `dotnet build Sugoi.fsproj` and `test/Sugoi.Tests.fsproj`, and `dotnet test test/Sugoi.Tests.fsproj --no-build`; fix failures and verify the steady-state grass gather/upload/draw allocation assertion (0 managed bytes per `GC.GetAllocatedBytesForCurrentThread` measurement) in `test/GrassBatchTests.fs`.
- [X] T056 Execute the `specs/129-procedural-grass/quickstart.md` SC-001–SC-006 editor acceptance walkthrough (including enable/disable/remove, placement-relative spatial-cell patch eviction/reload, quality cycling, uncached-area painting) and the final SC-005 benchmark using `--benchmark-final` with the pre-established Reference benchmark configuration; record final frame-time/resident-memory/draw-count/cold-initial-visible-patch-set-results in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md`. SC-005 must be met (≥95% frames within 16.67 ms); if not, implement the compute-generated/indirect-draw fallback or further tuning and retest until the target passes — a recorded fallback decision alone does not satisfy acceptance.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup; **blocks all user stories** and must compile/test
  at its checkpoint.
- **User Story 1 (Phase 3)**: Depends on Foundational; establishes the renderer and must pass the
  early performance checkpoint (T030) **before** editor/appearance completion.
- **User Story 2 (Phase 4)**: Depends on US1 (and T030 checkpoint gate).
- **User Story 3 (Phase 5)**: Depends on US1 (and T030); can run in parallel with US2 with
  `SurfaceEditor.fs` coordination.
- **User Story 4 (Phase 6)**: Depends on US1–US3; extends LOD/quality/culling/validation across all
  features.
- **Polish (Phase 7)**: Depends on all stories complete; T055 build/test precedes T056 final
  acceptance/recorded benchmark.

### User Story Dependencies

- **US1 (P1)**: After Foundational; no dependency on US2–US4. T030 gates further editor/appearance
  work.
- **US2 (P1)**: After US1; independently testable.
- **US3 (P2)**: After US1; wind state/undo is foundational, gusts/colour/lighting are story-local.
- **US4 (P2)**: After US1–US3; extends LOD/lifecycle/validation and bounded patch cache tuning.

### Within Each User Story

- Tests are written against acceptance scenarios and should fail before the corresponding
  implementation is complete.
- Core/model changes precede rendering/UI wiring; story checkpoints are independently testable.
- Recompile/check `shaders/*.spv` whenever a shader source changes.

### Parallel Opportunities

- Setup T002–T003 are independent; T001 updates compile order/construction sites.
- Foundational tests T018–T023 are parallel across disjoint test files; core T004–T008, persistence
  T009–T012 and paint integration T013–T017 touch disjoint modules and can run in parallel after
  shared `core/Grass.fs` helpers exist.
- US1 tests T033–T034, US2 T039–T040, US3 T045–T046, US4 T052–T053 are parallel within each story.
- Documentation T054 is independent.

---

## Parallel Example: User Story 1

```bash
# Tests and rendering infrastructure can be developed in parallel once the foundation exists:
Task: "Add US1 GrassTests/PaintTool/PaintStore coverage in test/GrassTests.fs, test/PaintToolTests.fs, test/PaintStoreTests.fs"
Task: "Add US1 GrassBatch/EnvironmentBatch/ShaderPanel coverage in test/GrassBatchTests.fs, test/EnvironmentBatchTests.fs, test/ShaderPanelTests.fs"
```

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (Setup) and Phase 2 (Foundational; compiles at checkpoint).
2. Complete Phase 3 (US1): pipelines, shaders, bounded `GrassBatch`, draw path, benchmark mode
   and **early performance checkpoint T030**, then Enable/Disable/Remove controls and paint integration.
3. **STOP and VALIDATE**: Run US1 acceptance scenarios and the early benchmark; confirm bounded
   memory/eviction behavior and decide whether the compute fallback/tuning is needed.
4. Deliver the MVP meadow workflow.

### Incremental Delivery

1. Setup + Foundational → core model, bounded patch planner, format 12, wind state, paint
   consumers/requirements.
2. US1 + early performance checkpoint → paint a meadow on imported ground with bounded patches.
3. US2 → shape fields with endpoints, shared channels and multi-slot filtering.
4. US3 → colour modes, stylised lighting/backlight and zone wind gusts.
5. US4 → distance/quality LOD, patch culling/residency stability, shared edits/reload/playback.
6. Polish → docs, shader binaries, final benchmark and full acceptance walkthrough.

## Notes

- [P] tasks use different files and no incomplete dependencies.
- Every story phase ends with a checkpoint that can be validated without later stories.
- Keep changes minimal and flat/guard-first per `AGENTS.md`; do not add a parallel paint, role or
  texture system; grass reuses existing layered bindings and paint maps.
- Grass memory is always bounded by explicit lazy patch budgets/eviction; never allocate a full
  maximum-density lattice for an entire surface.
- Shader binaries must match freshly compiled sources; update checked-in `.spv` files in the same
  task as the GLSL change.

---

## Phase 8: Convergence

- [X] T057 Implement distinct `--benchmark-early` and `--benchmark-final` preset behaviour in `state/Benchmark.fs` and `Shell.fs`: early uses fixed High-equivalent grass parameters and representative patch frustum/range culling without wind/LOD/prefix/quality-UI dependencies; final runs the complete feature set; add preset tests per T029/plan benchmark decision (partial)
- [X] T058 Fix cold first-enable benchmark measurement to explicitly enable grass from a cold patch cache and stop at the first frame where the initial visible, eligible patch set for the opening camera is resident/populated; cover the completion predicate in `test/BenchmarkTests.fs` per T029/SC-005/rendering contract (partial)
- [X] T059 Refresh resident patch `Transform` and expanded world bounds in `world/GrassBatch.fs` when a placement translates or rigidly rotates while reusing directories and roots, so draw model matrices, culling and nearest-distance thresholds follow the moved ground; add translation/rotation rendering-bound tests per FR-002/T048 (partial)
- [X] T060 Remove per-frame allocations from `Zone.grassSources` and unsettled `GrassBatch.sync` (reuse source/candidate/desired-set storage and avoid per-frame arrays/hash sets), and extend the zero-allocation assertion to cover steady-state `Zone.gatherGrass` and `GrassBatch.draw` per T027/T048/T052 (partial)
- [X] T061 Make `BudgetBlocked` directory retry recover when zone/global budget becomes available even with unchanged zone inputs (include budget state in the sync snapshot or retry eligibility), and test cross-zone unload/budget release recovery per T027/rendering contract (partial)
- [X] T062 Account for the full directory GPU descriptor storage (`render/Grass.fs` 112-byte clipped-triangle descriptors plus descriptor/segment storage) in the directory estimate and zone/global budget accounting in `world/GrassBatch.fs`; add budget-accounting tests per T004/T005/T027/T048 (partial)
- [X] T063 Implement unpainted/zero-coverage patch skipping by detecting zero paint coverage/empty maps for painted density settings rather than only maximum-endpoint checks, with tests per T005/T027 (partial)
- [X] T064 Extend the named existing test suites (`PaintRolesTests`, `PaintTargetTests`, `ProjectTests`, `ZoneTests`, `ScenarioTests`, `ScenarioForkTests`, `SelectionTests`, `PaintStoreTests`, `EnvironmentBatchTests`, `ShaderPanelTests`, `McpTests`, `GameplayStateTests`) for the remaining specified grass/wind/format-12/remove/role/quality/undo acceptance cases per T019–T023, T034, T046, T053 (partial)
- [X] T065 Run the `specs/129-procedural-grass/quickstart.md` early performance checkpoint (`--benchmark-early`) with the reference configuration, record build/generation latency, cold first-enable latency, resident memory/evictions, draw counts and frame times in `docs/RENDERING_NOTES.md`, and adopt documented fallback/tuning if measurements justify it per T030/SC-005 (missing)
- [X] T066 Execute the full SC-001–SC-006 editor acceptance walkthrough (enable/disable/remove, placement-relative patch eviction/reload, uncached-area painting, quality cycling, playback stability) and the final `--benchmark-final` SC-005 run; record results and confirm >=95% frames within 16.67 ms in the quickstart and `docs/RENDERING_NOTES.md`, iterating with the fallback/tuning until it passes per T056/SC-005 (missing)

---

## Phase 9: Convergence

- [X] T067 Run the `specs/129-procedural-grass/quickstart.md` early performance checkpoint (`--benchmark-early`) with the Reference benchmark configuration on the development machine and record the measured patch-directory/build latency, cold first-enable latency to the initial visible eligible patch set, resident memory and evictions, draw counts and frame times together with the pass/fallback decision in `docs/RENDERING_NOTES.md` per T030/SC-005 (missing)
- [X] T068 Execute the SC-001–SC-006 editor acceptance walkthrough on the built engine (paint/erase a meadow on imported ground with one shared shader and channel, 0/50/100% variation coverage and 5% density accuracy, repeat-route root determinism plus visual review for floating roots/wind seams/distance bands, all three colour modes with ground-colour propagation, quality cycling, playback stability, undo/redo and project round-trip) and record per-criterion pass/fail evidence in `specs/129-procedural-grass/quickstart.md` per SC-001–SC-006/T056 (missing)
- [X] T069 Run the final `--benchmark-final` SC-005 acceptance benchmark over the deterministic 100 × 100 m / 400 blades/m² reference meadow with active wind at 1920 × 1080 High on the development GPU, record the actual hardware, camera route, quality settings, p95/average frame times, percentage of frames within 16.67 ms, resident memory, draw counts and cold first-enable latency in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md`, and iterate with the documented fallback/tuning until >=95% of measured frames meet the target per SC-005/T056 (missing)

---

## Phase 10: Convergence

- [X] T070 Run the `specs/129-procedural-grass/quickstart.md` early performance checkpoint (`--benchmark-early`) on the Release build with the Reference benchmark configuration and record frame times, the percentage within 16.67 ms, cold first-enable latency, directory and patch build latency, resident bytes/evictions, draw counts and peak resident patches together with the pass/fallback decision in `docs/RENDERING_NOTES.md`, adopting the documented compute-generated/indirect-draw fallback or tuning if CPU build or vertex work dominates per SC-005/T030 (missing)
- [X] T071 Execute the `specs/129-procedural-grass/quickstart.md` SC-001–SC-006 editor acceptance walkthrough on the built Release engine (meadow paint/erase on imported ground with one shared shader, 0/50/100% coverage and 5% density accuracy, grounded slope-blade lean, warm backlight, all three colour modes with one-frame ground-colour propagation, wind gusts/flutter/zero-strength stillness, Low/Medium/High/Ultra cycling, editor/playback agreement, hide/unload/reload, undo/redo and registered project round-trip, damaged-paint Retry Load/Reset Paint) including the visual review for floating roots, wind seams and abrupt distance bands, recording per-criterion pass/fail evidence in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md` per SC-001–SC-006/T056 (missing)
- [X] T072 Run the final `--benchmark-final` SC-005 acceptance benchmark on the reference GPU at 1920 × 1080 High over the deterministic 100 × 100 m / 400 blades/m² meadow with active wind, repeat the fixed route at Low/Medium/Ultra to confirm detail/range changes, record the hardware, camera route, quality settings, p95/average frame times, percentage of frames within 16.67 ms, resident bytes, draw counts and cold first-enable latency in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md`, and iterate with the documented fallback/tuning until >=95% of measured frames meet the target and the final run exits 0 per SC-005/T056 (missing)
- [X] T073 Extend `Benchmark.report` in `state/Benchmark.fs` (with coverage in `test/BenchmarkTests.fs`) to print the resolved grass quality level and the fixed camera route parameters (opening position/facing, eye height, traversal endpoints, warm-up and traversal durations) so `benchmark-<preset>.txt` carries the camera route, hardware and quality settings SC-005 requires for repeatability per SC-005 (partial)

---

## Phase 11: Convergence

- [X] T074 Execute and record the SC-001–SC-006 editor acceptance walkthrough on the built Release engine (lawn paint/erase on imported ground, 0/50/100% coverage and 5% density accuracy, ground-colour modes with one-frame propagation, warm backlight, wind gusts/flutter/zero-strength stillness, Low/Medium/High/Ultra cycling, playback/editor agreement, hide/unload/reload, undo/redo and registered-project round-trip) including the visual review for floating roots, wind seams, abrupt distance bands and blade look, recording per-criterion pass/fail evidence in `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md` per SC-001–SC-006/T056 (missing)
- [X] T075 Add a grass-quality selection to benchmark mode (`Benchmark.parseArgs`/`qualityOf`/`configOf` in `state/Benchmark.fs` and the preset wiring in `Shell.fs`, e.g. `--benchmark-quality low|medium|high|ultra`) and run/record the fixed reference route at Low, Medium and Ultra to confirm the quality levels change detail and range, writing the comparison into `specs/129-procedural-grass/quickstart.md` and `docs/RENDERING_NOTES.md` per SC-005 quickstart step 5/T072 (missing)
- [X] T076 Extend `Benchmark.report` in `state/Benchmark.fs` (with tests in `test/BenchmarkTests.fs`) to print the resolved grass quality level and the fixed camera route parameters (opening position/facing, eye height, traversal endpoints, warm-up and traversal durations) so `benchmark-<preset>.txt` itself records the camera route, hardware and quality settings SC-005 requires for repeatability per SC-005 (partial)
- [X] T077 Update `specs/129-procedural-grass/contracts/rendering.md` to describe the shipped blade template (3-row tapered strip, 6 vertices, 4 triangles, curved spine kept; 4-row and single-triangle variants measured in `docs/RENDERING_NOTES.md`) and the vertex-stage feature flags (paint sample only when bindings are painted, metric basis only when metric UVs are needed, CPU-precomputed slope cosine) replacing the `8-vertex template` wording per FR-002/plan: blade geometry decision (partial)
