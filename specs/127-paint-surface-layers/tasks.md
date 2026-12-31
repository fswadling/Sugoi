# Tasks: Paint surface layers with splat maps

**Input**: Design documents from `/specs/127-paint-surface-layers/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`

**Tests**: Included because the plan and quickstart define required automated coverage; each story
phase includes the tests that prove its acceptance scenarios.

**Organization**: Tasks are grouped by user story so each story can be implemented, validated and
delivered independently after the shared foundation.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (`US1`, `US2`, `US3`)
- Every task names exact repository file paths.

## Path Conventions

This is a single F# application: source modules live under `core/`, `render/`, `world/`, `state/`,
`editor/`, `screen/`, `mcp/`, `shaders/` and `native/`; tests live under `test/`. Feature artifacts
live under `specs/127-paint-surface-layers/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Register the new modules/tests in the explicit F# compile order and prepare fixtures.

- [X] T001 [P] Add compile-order entries for `core/SplatMap.fs` (after `core/Gltf.fs`, before `core/Surface.fs`), `world/PaintStore.fs` (after `world/ProjectTextures.fs`), `world/PaintTarget.fs` (after `world/SurfaceResolver.fs`), `editor/PaintTool.fs` (after `editor/Viewport.fs`, before `editor/Inspector.fs`) in `Sugoi.fsproj`, and add `test/SplatMapTests.fs`, `test/PaintStoreTests.fs`, `test/PaintTargetTests.fs`, `test/PaintToolTests.fs` to `test/Sugoi.Tests.fsproj`.
- [X] T002 [P] Create disposable paint fixtures and helpers under `test/fixtures/paint/` and `test/TestSupport.fs` (opaque two-slot courtyard, rotated 20 × 10 m field, non-uniformly scaled copy, editable/linked layer parts, zero-extent geometry, project texture resources with optional maps, malformed/missing/corrupt `paint/<hash>.splat` files) per `specs/127-paint-surface-layers/quickstart.md`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Pure splat model, layered authored/persisted model, ownership storage, target resolution,
GPU blob/binding infrastructure, rendering primitives and undo/state scaffolding shared by all stories.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Core model and persistence

- [X] T003 Implement `core/SplatMap.fs`: `PaintChannel`, reference-equality `Map` (origin/extent/width/height/RGBA8 weights), semantic paint equality (mapping metadata + payload identity/bytes with reference-equality fast path) for scenario staging/fork comparisons, `Reference`, `Paint` (`Painted`/`Damaged`), `PartPaint`, `SampleChange`, `PaintChange`, weight invariants (sum ≤ 255), payload encode/decode/hash (SHA-256 raw RGBA8), `Map`/`Reference` metadata validation and `PartPaint` key validation.
- [X] T004 Implement in `core/SplatMap.fs`: local-XZ-extents/physical-scale/density footprint planning from mesh-local bounds independently of rotation and translation (default 32/m, min 1/axis, 4096 longest cap with proportional reduction, zero-extent refusal), smoothstep hardness falloff, exact segment-distance brush influence evaluated from the full transformed local-XZ basis in world space (handles non-orthogonal axes), proportional replacement/erase computed fully in floating point before quantizing the resulting channel weights together while preserving `sum ≤ 255` and monotonicity, max-influence stroke accumulation, and `PaintChange` apply/reverse/patch helpers.
- [X] T005 Extend `core/Surface.fs`: `LayeredTexture`, `LayeredBase` (`ImportedBase`/`ProjectBase`), four-slot `LayeredSurface`, `Expression.Layered`, layered validation (1–4 enabled, base/tile/resource checks, no window wrapping, actor exclusion), `StaticLayeredPbr`/`StaticLayeredCel` techniques, path/helpers, and `ResolvedEntry.LayeredKey`/`PaintKey` fields with `emptyResolved`.
- [X] T006 Update `core/ShaderLibrary.fs`: layered definition reference validation against `TextureLibrary`, `techniquesForComposition`/`requiredPrograms` for layered definitions, texture-use discovery/rewrite for base and every enabled layer, and actor/default validation against layered definitions.
- [X] T007 Update `world/Project.fs`: format 10 DTOs (`LayeredTextureDto`, `LayeredBaseDto`, `LayeredSurfaceDto`, `ExpressionDto.Layered`, `PaintRefDto`, `PartPaintDto`, `PropDto.Paint`, `LayerSettingsDto.PartPaints`), validate the raw symbolic (`Symbol`) channel structure before typed conversion (reject duplicate, unknown and fifth channel fields), `projectVersion = 10`, conversions and structural validation, paint reference hashing, blob-aware `load`/`saveTo`/`persist*`/`pollExternal*` with injectable paint loader and startup damage diagnostics, and `sameSnapshot` using semantic paint equality for paint-bearing scenario values.
- [X] T008 Update the bundled `project.manifest` to format 10 and update compile-critical project/MCP/test call sites and fixtures for the new format/paint fields (`project.manifest`, `test/ProjectTests.fs`, `test/PanoramicSkydomeTests.fs`, `test/FrameStatsTests.fs`, `test/GameplayStateTests.fs`, `test/ShaderPanelTests.fs`, `test/McpTests.fs`, `mcp/Tools.fs`).

### Ownership, target resolution and paint store

- [X] T009 [P] Add `PropState.Paint : SplatMap.Paint option` in `world/Entity.fs` and `LayerSettings.PartPaints : SplatMap.PartPaint array`; add part-paint validation and key lookup/upsert/remove/rename helpers in `world/EnvironmentLayer.fs` mirroring `PartSurfaces` rules, enforcing that environment-part `PropState.Paint` stays `None` and only `PartPaints` is authoritative for parts.
- [X] T010 [P] Implement `world/PaintStore.fs` blob layer: fixed `paint/<hash>.splat` path validation, atomic temp-file write, read/length/SHA-256/metadata validation, `Damaged` reasons, on-demand re-read/validate for Retry Load, and helpers used by `world/Project.fs` and registration preflight.
- [X] T011 Implement `world/PaintTarget.fs`: target identity/opaque key (zone instance + prop ref or layer id + part key), ambiguous-part detection (same name and submesh range in one layer) that refuses a unique target key with an actionable diagnostic, mesh-local bounds and physical axis scales from effective transform, layered slot/channel summaries (union channels, per-slot texture/presence), ray-triangle target hit with brush-centre occlusion comparison against other visible opaque environment parts/props at sampled cursor positions only (hidden target or occluded centre = miss; interpolated brush centres are not tested so a fast stroke can bridge a thin occluder; footprint may extend beneath neighbouring geometry on the selected target), and paint get/set ownership helpers for props and layer part entries.
- [X] T012 Implement `world/PaintStore.fs` runtime layer: per-`PaintKey` RGBA8 linear no-mip GPU paint texture + clamp sampler, full and dirty-rectangle uploads returning `Result`/diagnostic, cancellation/failed-stroke GPU restore from the stroke-start map (or invalidation forcing a full upload before the next frame), binding view, layered binding view built from `ShaderLibrary`, `ProjectTextures.BindingView` and prepared four-slice `TextureType2DArray` layer arrays (resampled to common role dimensions with one array-wide selected format, cached by ordered source resources/role/dimensions/format, transactional replacement keeping prior bindings until replacements succeed and rolling back on failure, released when unreferenced and at shutdown), unavailable/damaged diagnostics, and release/prune helpers for removed `PaintKey`s and shutdown.
- [X] T013 Update `world/SurfaceResolver.fs`: layered slice resolution (no map → existing imported/project base technique; painted map → `StaticLayeredPbr`/`StaticLayeredCel` with `LayeredKey`, `PaintKey` and `Data0 = (OriginX, OriginZ, ExtentX, ExtentZ)`; damaged → `StaticDiagnostic`), layered eligibility validation with opaque-static error messages, and pass target paint/key through prop/part slice resolvers.

### Rendering primitives

- [X] T014 Add `shaders/layered.vert`, `shaders/layered-pbr.frag`, `shaders/layered-cel.frag` and `shaders/common/layered-material.glsl` per `specs/127-paint-surface-layers/contracts/rendering.md` (splat weights, four-slice layer-array sampling, base/layer material blending, aligned normals, defaults, opaque output, imported/project UVs, imported base tangent-frame convention matching `shaders/common/static-material.glsl`, 11/7 sampler layout), compile the three SPIR-V binaries with `glslc -Ishaders`, and add their `CopyShaders` entries in `Sugoi.fsproj`.
- [X] T015 Update `render/Texture.fs` and `render/Gpu.fs`: raw RGBA8 paint texture + clamp sampler helper, four-slice `TextureType2DArray` creation/upload/pixel-preparation helpers (common dimensions, deterministic resampling, one array-wide selected format from the role matrix: albedo/emissive BC7 sRGB or RGBA8 sRGB, roughness/metallic BC7 linear or RGBA8 linear, normal BC5 linear only if all contributors eligible else RGBA8 linear; shared-format neutral placeholders), copy-region upload support for dirty paint rectangles, layered opaque pipeline triplets (`LayeredPbrOpaque`/`LayeredCelOpaque`), shader loading and release in `destroy` (depends on T014 shader binaries for runtime checks).
- [X] T016 Update `render/SurfaceBinding.fs`: layered sampler counts (11 PBR / 7 cel), sampler order/binding including the five four-slice layer arrays, 272-byte layered uniform push, reusable binding array, `staticPipeline` layered cases, and diagnostic fallback selection.
- [X] T017 Update `world/EnvironmentBatch.fs`: add `LayeredKey`/`PaintKey` to `DrawGroup` and the lookup key across register/count/fill paths; add layered draw path using the paint/layered binding views (including four-slice layer arrays) and per-instance map data; treat layered entries in the transparent path as diagnostic and preserve existing groups.
- [X] T018 Update `world/Zone.fs`: paint get/set/apply-change helpers for props and layer part entries (ignoring/clearing part `PropState.Paint`), paint-step apply/reverse operations consumed by `state/Command.fs`/`state/Undo.fs`, first-map slice refresh/batch dirty, removed/changed paint-key reporting for store cleanup, part rename/delete/duplicate/layer reload/reset retention, and prop/part scenario capture and staging wiring.

### State, editor foundation and lifecycle

- [X] T019 Update `state/Command.fs` and `state/Undo.fs`: add `PropPaintSet`/`PartPaintSet` zone command definitions, `placeOf`, `Command` apply/undo dispatch through `Zone` paint-step operations, history validation/selection preservation, and preserve registration (`SetScenario`) undo separation.
- [X] T048 Update `state/Undo.fs` and library-edit dispatch: prepare fallible layer-array replacements before applying library/shader/texture history operations (undo/redo), returning `HistoryRefused` on failure so history stacks, accepted shader/texture libraries, existing GPU bindings and the persisted project remain unchanged; share the preflight with shared edits and accepted external reloads.
- [X] T020 [P] Update `state/EditorState.fs` with transient paint mode, brush settings (radius/strength/hardness/channel/erase), per-target density drafts, active stroke/preview state and helper resets; add bracket keys for the in-viewport radius shortcut to `core/Input.fs`.
- [X] T021 [P] Add `PaintStore` ownership/reconciliation to `state/GameplayState.fs`, install/open it with project/texture snapshots in `screen/ScreenManager.fs`, and release it before `Assets.release`/device teardown in `Shell.fs`.
- [X] T022 Update `screen/GameplayScreen.fs`: sync live paint targets into `PaintStore` before the scene pass, pass the paint/layered binding views to `EnvironmentBatch.render`, and keep paint-map/texture updates visible by the next displayed frame.

### Foundational tests

- [X] T023 [P] Add pure tests for map layout/density from local XZ extents and physical scale (rotation/translation independence, non-uniform scale)/cap, weight invariants, float replacement/erase quantization/channel order, weak strokes and monotonicity (non-decreasing strength never reduces coverage), semantic paint equality with reference fast path in `test/SplatMapTests.fs`, full-basis falloff/segment continuity including rotated part inside non-uniformly scaled layer, accumulation, patch apply/undo/redo, payload hashing/validation.
- [X] T024 [P] Extend `test/SurfaceTests.fs`, `test/ShaderLibraryTests.fs`, and `test/ProjectTests.fs` for layered expressions/validation/techniques/required programs/texture rewrite/format 10 DTO round-trip/paint references/blob-aware loading/damage/unsupported versions, and negative manifest tests for duplicate, unknown and fifth channel fields rejected before typed conversion.
- [X] T025 [P] Add target tests (keys, bounds/scales, ambiguous-part refusal with diagnostic, occlusion/hidden-target miss, channel union, slot summaries, ray hits, ownership helpers, part `PropState.Paint = None` invariant) in `test/PaintTargetTests.fs` and blob/Retry Load re-read/GPU-binding/layer-array preparation-resampling/role-matrix sRGB-vs-linear format selection/mixed-format normal-map array format selection/source-set cache reuse across tile and lighting changes/transactional rebuild rollback/cancelled-stroke GPU restoration/dirty-upload/failed-upload rollback/release-and-prune/diagnostic tests in `test/PaintStoreTests.fs`.
- [X] T026 [P] Extend `test/EnvironmentLayerTests.fs` and `test/EnvironmentBatchTests.fs` for layered resolver zero-coverage base equivalence within a painted map, painted entries, eligibility rejection, group-key separation and diagnostic fallback.
- [X] T027 [P] Update layered reference/eligibility validation and texture-use integration in `editor/Selection.fs`, `world/ShaderUses.fs` and `mcp/Tools.fs` so shared-edit, registration and MCP paths agree with the editor on layered definitions and base/layer texture references.

**Checkpoint**: Foundation ready — model, format 10 persistence, ownership storage, target resolution,
GPU binding/rendering scaffold and paint commands compile and are testable before story work begins.

---

## Phase 3: User Story 1 - Paint grass over imported paving (Priority: P1) 🎯 MVP

**Goal**: An author creates/uses a layered shader with an imported base, assigns Grass to Red, selects
one opaque environment part, paints/erases with a resizable/soft brush in the viewport, cancels and
undoes strokes, and sees unpainted areas and neighbouring parts unchanged.

**Independent Test**: Use two instances of the same opaque courtyard with distinct stone/brick slots;
paint only the first, resize radius, erase a patch, cancel a stroke, undo/redo the last completed
stroke, and verify isolation and zero-coverage base appearance.

### Implementation for User Story 1

- [X] T028 [P] [US1] Add layered surface authoring controls in `editor/SurfaceEditor.fs` and navigation in `editor/ShaderPanel.fs`: create/convert to Layered, choose an Imported or project-texture base with tile/Open in Textures, configure the four named channels (resource/tile/disabled/Open in Textures), guard clearing the last enabled channel, and switch back to unlayered Imported/Texture forms.
- [X] T029 [P] [US1] Implement `editor/PaintTool.fs` core: paint-mode target/channel/brush/density controls, target footprint/dimensions preview, local hit/ray clipping with sampled-position brush-centre occlusion and hidden-target misses (interpolated brush centres are not occlusion-tested; footprint may extend beneath neighbouring geometry on the selected target), ambiguous-target refusal with its diagnostic, full transformed local-XZ basis brush distance, segment maximum-influence painting with float-then-quantize weight updates, draft map creation/update and active-stroke state exposed to interaction guards, stroke complete/cancel (release commits any accumulated effective stroke regardless of final cursor position; a miss or occluded hit only clears the interpolation anchor; explicit cancel/failure discards and restores the GPU paint texture from the pre-stroke map), one-step `PropPaintSet`/`PartPaintSet` commits, Reset Paint (`PaintSet`), target/map diagnostics, upload/apply failure restoring the stroke-start state and reporting the failure, and honouring locked settings for an active stroke.
- [X] T030 [US1] Add the Inspector Paint section and effective layered stack/Reset Paint control (with Retry Load enabled only for damaged paint) in `editor/Inspector.fs`, paint-mode toggle and paint-mode gating of selection/gizmo in `editor/Editor.fs`, and Escape/selection-change/leaving-paint-mode stroke cancellation, `[`/`]` radius shortcut handling and brush/preview state wiring in `editor/Editor.fs`.
- [X] T049 Update core active-stroke interaction guarding in `editor/PaintTool.fs`, `editor/Editor.fs`, `editor/Selection.fs` and `world/Zone.fs`: expose active-stroke state; refuse undo/redo; cancel the stroke before delete/duplicate, layer/scenario reset or any operation that could capture, replace or invalidate the target or its owning layer/settings, so an active draft never enters another command's captured state; cancel on selection/mode change.
- [X] T031 [P] [US1] Draw the outer footprint and full-strength core at the visible hit point in the editor overlay from `editor/PaintTool.fs`/`screen/GameplayScreen.fs` (using `editor/Viewport.fs` circle/ray helpers and `DebugDraw`), keep previews/misses/unchanged strokes free of history/writes, and publish paint changes by the next displayed frame.
- [X] T032 [P] [US1] Complete the imported-base layered rendering/preview integration: verify/align imported base maps/UVs/factors, preserve the existing imported tangent-frame convention from `shaders/common/static-material.glsl` (including mirrored UVs), zero-coverage base technique and zero-coverage equivalence within a painted map in `world/SurfaceResolver.fs`, `world/EnvironmentBatch.fs`, `render/SurfaceBinding.fs`, `render/Gpu.fs`, `shaders/layered.vert`, `shaders/layered-pbr.frag`, `shaders/layered-cel.frag`, and ensure a selected part's map publishes without touching neighbours.
- [X] T033 [P] [US1] Add User Story 1 tests for imported-base layered painting, radius/hardness footprint, erase/undo/redo, cancel/miss/occlusion/hidden-target/zero-strength/unchanged/failed-upload rollback no-history behaviour, cancellation restoring GPU texture contents after visible draft frames, core active-stroke protection (undo/redo refused, delete/duplicate and other capturing/invalidating editor operations cancel first so the draft never enters another command, selection/mode change cancels), weak-stroke monotonicity, first-map creation/undo/redo, target isolation, local footprint scaling, ambiguous-part painting refusal with diagnostic, release-outside-target committing accumulated changes, rotated part inside non-uniformly scaled layer footprint, mirrored-UV imported-normal visual equivalence before the first stroke/after painting/after erasing all, Reset Paint/erase-all lifecycle, SC-001/SC-005 checks, SC-003/SC-004 measurements (20 × 10 → 640 × 320 rotated/translated; 2 m hard-brush diameter at two densities and non-uniform scale; 30/60 fps equivalence; hold/retrace 50%; 75%/87.5% repeated strokes; erase retrace halves once) and SC-008 Phase 3 checks (seam isolation; ambiguous refusal and brush-centre sampled-position occlusion including the accepted fast-stroke limitation, per spec Edge Cases) in `test/PaintToolTests.fs`, `test/SplatMapTests.fs`, `test/EnvironmentBatchTests.fs` and `test/ProjectTests.fs`.

**Checkpoint**: User Story 1 is functional as the MVP: imported-base layered material, viewport brush,
preview, erase/cancel/undo and Reset Paint work on one selected part, with core active-stroke
interaction protection in place before US1 tests pass.

---

## Phase 4: User Story 2 - Compose and reuse four paint layers (Priority: P2)

**Goal**: An author composes a project-texture base with four fixed channels, reuses the shared
definition across placements, changes layer textures/tiles/lighting without changing weights, and
sees correct shared-map/per-slot proportional replacement and opaque layered rendering.

**Independent Test**: Start with a project-texture base and four distinct textures; paint each and an
overlap, clear/restore a channel, change lighting, inspect a second placement and verify per-slot
channel behaviour/warnings.

### Implementation for User Story 2

- [X] T034 [P] [US2] Complete layered definition editing in `editor/SurfaceEditor.fs` and `editor/ShaderPanel.fs`: project-texture base, four-channel resource/tile rows with live tile preview and one-step shared edit/undo, shared-scope vs placement-scope labels, and `Open in Textures` navigation for every base/layer resource.
- [X] T035 [P] [US2] Update `editor/TexturePanel.fs`, `editor/Selection.fs` and `world/ShaderUses.fs` so every layered base/layer reference is listed in `Used by`, rewritten on resource rename, protected from deletion, validated on shared definition edits, and replacement/removal preserves stored channel weights (dormant/re-enabled reuse); shared texture/definition edits rebuild affected layer arrays transactionally (rollback with diagnostic on failure, prior bindings stay live).
- [X] T036 [US2] Update `world/PaintTarget.fs`, `editor/PaintTool.fs` and `editor/Inspector.fs` for shared-map multi-slot targets: union channel picker, per-slot texture/"does not use channel" listing, proportional-replacement warning, Alpha channel as the fourth weight with opaque output, and target selection/eligibility context for mixed and unlayered slots.
- [X] T037 [P] [US2] Complete/verify layered material blending in `shaders/common/layered-material.glsl`, `shaders/layered-pbr.frag`, `shaders/layered-cel.frag`, `render/SurfaceBinding.fs` and `world/EnvironmentBatch.fs`: project base and four-slice layer-array sampling with one array-wide selected role-matrix format (albedo/emissive BC7 sRGB or RGBA8 sRGB; roughness/metallic BC7 linear or RGBA8 linear; mixed normal-map eligibility falls back to shared RGBA8 linear), four layer normal decode modes derived from the layer array format with omitted maps disabled while the base material's normal decode mode derives from its own base 2D texture format and remains independent of the layer array format, aligned normal/emission/roughness/metallic blending, omitted-map defaults, cel ignoring roughness/metallic, imported base tangent-frame/zero-coverage equivalence (including mirrored UVs) and per-slot shared-map interpretation.
- [X] T038 [P] [US2] Add User Story 2 tests for four-channel composition/overlap/channel order, equal shares and undo, channel clear/restore/dormancy, shared definition texture/tile/lighting updates and second-placement independence, shared-map mixed-slot proportional replacement/warnings, unlayered slot unaffected, opaque Alpha output, layer-array preparation/resampling, role-matrix sRGB/linear format selection, mixed-format normal-map array test (BC5-eligible plus alpha-bearing normal map → shared RGBA8 linear), base-vs-layer normal decoding mismatches in both directions (BC5 base + RGBA8 layer array; RGBA8 base + BC5 layer array) keeping base decoding independent, source-set cache reuse across tile/lighting/shader-name changes, transactional array rebuild rollback, and 11/7 sampler binding, blending/normal/default/cel conventions including imported-base tangent-frame/mirrored-UV equivalence and cel contribution rules, SC-002/SC-003/SC-004 numeric assertions and SC-008 Phase 4 checks (shared-map mixed-slot proportional replacement/warnings, unlayered slots) in `test/SurfaceTests.fs`, `test/EnvironmentBatchTests.fs`, `test/PaintToolTests.fs`, `test/ShaderLibraryTests.fs`, `test/TextureLibraryTests.fs` and `test/ProjectTests.fs`.

**Checkpoint**: User Story 2 is functional: all four channels, project-texture bases, shared
definitions, mixed-slot maps and PBR/cel layered appearance work independently of US1/US3 specifics.

---

## Phase 5: User Story 3 - Keep paint attached and save it safely (Priority: P3)

**Goal**: Paint follows transforms, duplicates, layer reloads and zone round trips; scenario
registration captures/restores paint with safe payload persistence; registration undo is separate
from paint undo; damaged/missing paint is diagnostic, blocked from registration and recoverable.

**Independent Test**: Register a painted prop and environment part, transform/duplicate, repaint the
copy, switch zones, save a second scenario, reopen both and compare; exercise duplicate/rename/delete,
layer reload, Reset Paint, damaged payload restore/discard and registration redo/undo.

### Implementation for User Story 3

- [X] T039 [P] [US3] Complete placement paint ownership in `editor/Spawning.fs`, `world/Zone.fs`, `world/EnvironmentLayer.fs` and `editor/Selection.fs`: duplicate copies prop/part paint to new keys (cancelling any active stroke first), part rename moves paint keys, deleted parts remove unique entries (undo restores) and release removed paint keys, ambiguous twins retain entries on delete while remaining unpaintable, transforms keep mapping, and linked/editable layer reload/reset/hide/zone round trips reattach entries by key.
- [X] T040 [P] [US3] Implement scenario persistence/recovery in `editor/ScenarioPanel.fs`, `state/GameplayState.fs`, `state/ScenarioFork.fs`, `world/Project.fs`, `world/PaintStore.fs`, `state/Undo.fs` and `mcp/Tools.fs`: capture paint in staging using semantic paint equality so a pixel-identical restored map does not restage or replace identities, complete Phase 5 scenario/MCP active-stroke integration (refuse registration while a stroke is active on editor/MCP paths; cancel the stroke before any MCP/editor operation such as `setLayerSettings` or scenario fork/reset that could capture, replace or invalidate the target or its owning layer/settings), block registration on damaged paint with target/reason, atomically pre-write payload blobs before `SetScenario` (a failed multi-map write may leave already-written content-addressed blobs unreferenced while the previous manifest, referenced payloads, live state and history stay intact), preserve registration vs paint undo separation, restore registered values on reopen, reject external-reload candidates with damaged paint, add explicit Retry Load (re-read and validate the referenced payload on demand, restore appearance, clear the diagnostic, preserve current history and unregistered work, without filesystem watchers), and allow payload restoration, Retry Load or Reset Paint to unblock registration.
- [X] T041 [P] [US3] Complete damaged-paint diagnostics/recovery presentation and paint refusal in `editor/Inspector.fs`, `editor/PaintTool.fs`, `world/SurfaceResolver.fs` and `world/Zone.fs`: retain `Damaged` references, show target/reason, render diagnostic fallback, refuse painting until repaired/reset, keep Reset Paint available whenever stored paint exists regardless of current shader eligibility, offer Retry Load only for damaged paint (healthy paint disables it; unpainted disables both), list unresolved stored environment `LayerSettings.PartPaints` entries (orphaned parts, ambiguous twins) in the environment layer Inspector with the same Reset Paint/Retry Load availability by stored identity even without a selectable live part while painting still requires a unique live visible target, release/prune the removed map's GPU binding on Reset Paint, and ensure undo of Reset restores the damaged diagnostic when damage remains.
- [X] T042 [P] [US3] Wire startup/teardown and report loaded paint diagnostics in `screen/ScreenManager.fs`, `screen/GameplayScreen.fs`, `state/GameplayState.fs`, `world/Project.fs` and `Shell.fs`: open/resolve project paint, report damaged references on open, suspend external polling at source (`GameplayScreen` polling, `GameplayState` texture reconciliation, `Project` validation/persistence tracking) for the whole active stroke and resume against the latest external file after commit/cancel, transactionally refresh affected layer arrays on library/project/external-reload acceptance (rollback keeping existing bindings on failure), clear/refresh paint bindings, release/prune paint-store entries for removed targets/zones, and release all paint store handles before asset/device teardown.
- [X] T043 [P] [US3] Add User Story 3 tests for blob atomic write/read/corruption/missing/invalid-metadata, registration capture/undo/redo separation, paint → register → repaint → undo → fork preserving staging identities/no unnecessary restage (semantic paint equality with reference fast path), active-stroke protection on editor/MCP paths (undo/redo/registration refused, polling suspended and resumed against latest file after cancel/commit, stroke cancelled before delete/duplicate, MCP `setLayerSettings`, layer/scenario reset or fork so an active draft is never captured by another command), multiple external edits during a stroke, registration failure injection on the second of several payload writes leaving unreferenced blobs with previous manifest/referenced payloads/live state/history intact, duplicate/transform/layer reload/zone ownership, Reset Paint and damaged-paint refusal, explicit Retry Load restoring appearance/diagnostic while preserving current history and unregistered work (no watchers), Reset Paint/Retry Load availability table (healthy → Reset only, damaged → both, unpainted → neither) on targets and unresolved stored environment part entries from the Inspector (orphaned/ambiguous parts by stored identity), external reload preservation, transactional layer-array rebuild rollback across edit/undo/external reload, failed undo/redo preserving both history stacks, accepted shader/texture libraries, existing GPU bindings and persisted project, source asset/image checksums, part-storage invariant, paint GPU release/prune lifecycle, and MCP/editor registration validation agreement with SC-006/SC-007 checks covered in `test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/PaintStoreTests.fs`, `test/PaintTargetTests.fs`, `test/GameplayStateTests.fs` and `test/McpTests.fs`.

**Checkpoint**: User Story 3 is functional: paint ownership survives editing/registration/reopening and
damaged paint is diagnosable, recoverable and never silently lost or wrongly registered.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Cross-cutting review, build/shader verification and end-to-end acceptance.

- [X] T044 [P] Review new/edited hot paths for per-frame allocations, fallback style and flat guard-first conventions; remove any unintended allocation or just-in-case path (`core/SplatMap.fs`, `world/PaintStore.fs`, `render/SurfaceBinding.fs`, `world/EnvironmentBatch.fs`, `editor/PaintTool.fs`).
- [X] T045 [P] Compile `shaders/layered.vert`, `shaders/layered-pbr.frag` and `shaders/layered-cel.frag` to a temporary directory, compare with checked-in `.spv` binaries, verify `CopyShaders` entries and the 11/7 layer-array sampler layout/imported tangent convention, and run `git diff --check` (`shaders/`, `Sugoi.fsproj`).
- [X] T046 [P] Update project structure/render notes for the new modules and layered shaders (`docs/PROJECT_STRUCTURE.md`, `docs/RENDERING_NOTES.md`) and verify no source asset/project-image/residency-accounting changes.
- [X] T047 Run `dotnet build Sugoi.fsproj -nologo`, `dotnet build test/Sugoi.Tests.fsproj -nologo`, the full `dotnet test test/Sugoi.Tests.fsproj --nologo --no-build` suite, and the `specs/127-paint-surface-layers/quickstart.md` acceptance checklist for SC-001–SC-008.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies. T001 and T002 are `[P]` (project files vs fixtures).
- **Foundational (Phase 2)**: Depends on Setup. T003–T006 build the core model (T004 depends on T003,
  T005 on T003, T006 on T005). T009/T010 depend on T003 and are `[P]`; T007 depends on
  T003/T005/T009/T010; T008 depends on T007. T011 depends on T009/T003/T005; T013 depends on T005/T011;
  T014 (shaders) depends on T005; T015 (GPU/Texture) depends on T005/T014; T016 depends
  T005/T014/T015; T012 depends on T010/T006/T015; T017 depends T012/T013/T016. T018 (Zone paint
  operations) depends T009/T011/T013; T019 (Command definitions and Undo dispatch) depends
  T003/T009/T018; T048 (library-history array preflight) depends T012/T019. T020/T021 are `[P]`
  after T003/T007/T012; T022 depends T012/T017/T021. Foundational tests T023–T027 depend on their
  implementation prerequisites and are `[P]` once those land.
- **User Stories (Phase 3+)**: All depend on Phase 2. T028/T029 are `[P]`; T030 depends T029; T049
  (core active-stroke guard) depends T029/T030; T031 depends T022/T029; T032 depends T013–T017;
  T033 is `[P]` after US1 implementation including T049. US2 T034 depends T028; T035 is `[P]` with
  T034 after T006/T013/T027; T036 depends T010/T029/T030; T037 depends T014–T017/T032; T038 is
  `[P]` after US2 implementation. US3 T039/T040 are `[P]` after T018/T019/T007/T011/T049 (T040's
  tests exercise T039 ownership and complete scenario/MCP active-stroke integration); T041/T042 are
  `[P]` after T040; T043 is `[P]` after US3 implementation.
- **Polish (Phase 6)**: T044–T046 are `[P]` after all selected stories; T047 runs last.

### User Story Dependencies

- **US1 (P1)**: Starts after Phase 2. Delivers the MVP imported-base paint workflow.
- **US2 (P2)**: Starts after Phase 2 and uses US1's SurfaceEditor/PaintTool/Inspector scaffolding
  (T028/T029/T030); independently testable with project base/four-layer/shared-slot scenarios.
- **US3 (P3)**: Starts after Phase 2 and integrates with US1/US2 paint commands, rendering and tool
  state; ownership changes are partly independent but scenario/damage tests use the earlier slices.

### Parallel Opportunities

- Setup: T001 and T002.
- Foundational: T009/T010, T020/T021, and test tasks T023–T027.
- US1: T028/T029, T031/T032, T033.
- US2: T034/T035, T037, T038.
- US3: T039/T040, T041/T042, T043.
- Polish: T044/T045/T046.

### Parallel Example: User Story 1

```bash
Task: "T028 Layer surface authoring controls in editor/SurfaceEditor.fs and editor/ShaderPanel.fs"
Task: "T029 Paint tool core in editor/PaintTool.fs"
```

### Parallel Example: Foundational

```bash
Task: "T009 PropState.Paint and LayerSettings.PartPaints in world/Entity.fs and world/EnvironmentLayer.fs"
Task: "T010 PaintStore blob persistence in world/PaintStore.fs"
Task: "T014 Layered shaders and SPIR-V binaries in shaders/ and Sugoi.fsproj"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup.
2. Complete Phase 2: Foundational (CRITICAL — blocks all stories).
3. Complete Phase 3: User Story 1.
4. **STOP and VALIDATE**: Run T033 and the SC-001/SC-003/SC-008 (Phase 3 portion) checks from `quickstart.md`.
5. Demo the imported-base layered painting workflow with preview/cancel/undo/reset.

### Incremental Delivery

1. Setup + Foundational → model, format 10 persistence, ownership/rendering foundation compiles and
   foundational tests pass.
2. Add US1 → imported-base paint workflow, brush preview, erase/cancel/undo, Reset Paint → MVP.
3. Add US2 → project-texture base, four-channel composition/shared definitions/mixed-slot semantics
   and PBR/cel blending → deliver and validate.
4. Add US3 → ownership across edits/reloads, registration/blob persistence, undo separation and
   damaged-paint recovery → deliver and validate.
5. Polish → allocation/style review, shader/build verification, docs and full quickstart acceptance.

### Notes

- `[P]` means tasks can run concurrently only when files do not overlap; shared files
  (`world/Zone.fs`, `world/Project.fs`, `world/EnvironmentBatch.fs`, `editor/PaintTool.fs`,
  `editor/Inspector.fs`, `state/GameplayState.fs`, `screen/GameplayScreen.fs`) require coordination.
- Keep existing imported/window/cel/actor/transparent rendering and asset residency/accounting intact.
- No migration from format 9 beyond updating the bundled manifest and fixtures; reject older versions.
- Tests must be run after their implementation prerequisites; do not skip the payload damage and
  registration-undo separation tests.

---

## Phase 7: Convergence

- [X] T050 Cancel any active paint stroke at the start of `PaintTool.resetStoredPartPaint` and `PaintTool.retryStoredPartPaint` before reading or mutating stored paint, and add regression coverage for stored-part recovery during an active stroke per FR-013/FR-016 and the `contracts/editing.md` active-stroke policy (partial)
- [ ] T051 Execute and record the interactive editor acceptance checklist for SC-001–SC-008 from `specs/127-paint-surface-layers/quickstart.md` on an SDL3 GPU-capable desktop, capturing screenshots, measured dimensions/diameters, coverage percentages, history/write deltas, diagnostics and source asset checksums per T047 (partial)
