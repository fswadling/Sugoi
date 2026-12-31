# Tasks: Generalised painted shader parameters

**Input**: Design documents from `/specs/128-paint-shader-parameters/`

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
live under `specs/128-paint-shader-parameters/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Register the new module/test in the explicit F# compile order and prepare fixtures.

- [X] T001 Update compile-order entries in `Sugoi.fsproj` for `world/PaintRoles.fs` (after `world/EnvironmentLayer.fs`, before `world/SurfaceResolver.fs`) and add `test/PaintRolesTests.fs` to `test/Sugoi.Tests.fsproj` after the existing paint target tests.
- [X] T002 [P] Extend the disposable paint fixture inventory and helpers in `test/TestSupport.fs`, `test/fixtures/paint/README.md` and existing paint test fixtures (layered declarations/bindings, mixed-role two-slot targets, no-texture layered PBR targets with/without active bindings, registered role references and format 11 fixtures) per `specs/128-paint-shader-parameters/quickstart.md`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Core role/binding model, persistence, target/consumer resolution, paint math, rendering
primitives, shared role-change validation/history and editor scaffold shared by all stories.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete. Role authoring must not
be exposed before shared role-change validation and retained-role ownership/history are in place
(T024–T026).

### Core model, validation and persistence

- [X] T003 Implement `core/SplatMap.fs`: `ChannelRole`, `ChannelRoles`, `Map.Roles`/`Reference.Roles`, default all-Blend roles, role-aware map/reference/payload validation, role-preserving equality/reference/hash/patch helpers, `createMapWithRoles`, and allocation-free mixed-role `applyPackedSample`/`applySample` with Independent target coverage and Blend budget quantization.
- [X] T004 Implement `core/Surface.fs`: `ChannelDeclaration`, effective declarations (explicit plus implicit texture Blend defaults), `ScalarEndpoint`, `ScalarBinding`, optional `Roughness`/`Metallic` on `LayeredSurface`, declaration label/role/texture validation, binding channel/range/OriginalMaterial validation, and shared helpers for setting metadata.
- [X] T005 Update `core/ShaderLibrary.fs`: validate layered declarations and scalar bindings in `validateDefinitionWith`, preserve/extend texture-use/rewrite/rename/required-program paths, and reject invalid declaration/binding edits with definition/setting context.
- [X] T006 Implement new `world/PaintRoles.fs`: resolve channel declarations/roles/consumers across target slots, report conflicting roles and texture-role violations with slot identities, build target channel/consumer summaries, validate maps against role vectors, resolve effective material membership (resident submesh material indices exclude inert overrides/unused whole assignments; unloaded targets expose conservative candidate slot/whole assignments and an unresolved-membership reason), and centralize dormant/role-change/retained-role checks from stored metadata (without requiring resident assets or geometry; return damaged/unavailable reasons when safety cannot be proven) for reuse by editor, MCP, undo and registration.
- [X] T007 Update `world/PaintTarget.fs`: extend `SlotSummary`/`PaintTarget` with channel labels, roles, textures, scalar settings/endpoints, consumer summaries and target role vectors; offer only channels with consumers, refuse role-conflicting/invalid targets, and preserve Spec 127 target/ray/ownership behavior.
- [X] T008 Update `world/Project.fs`: format 11 (`projectVersion = 11`) layered declaration/binding DTOs and paint-reference role DTOs, raw symbolic validation for new layered fields/channels/declarations, conversion/load/save/damage handling, and format 10 rejection.
- [X] T009 Update `project.manifest` and format-11 fixtures (`test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/McpTests.fs`, `test/PaintPersistenceTests.fs`, `test/TestSupport.fs` as needed) to format 11 and declaration/binding/roles fields.
- [X] T010 Update `world/EnvironmentLayer.fs`, `world/ScenarioZone.fs`, `world/Zone.fs`, `world/PaintRequirements.fs` and `screen/GameplayScreen.fs`: role-aware `PartPaint`/map validation, paint get/set preserving roles, semantic paint equality including roles, role metadata for live/registered paint, and collection/sync of no-map parameterized layered targets and zero-coverage bindings.

### Rendering and binding infrastructure

- [X] T011 Update `state/EditorState.fs`: add `PaintBrush.TargetCoverage` (default `1.0`) and captured role/target state on `PaintStrokeState`; keep brush defaults and transient state allocation-free and outside history/project persistence.
- [X] T012 Update `world/PaintStore.fs`: extend `LayeredBinding` with channel role vector and roughness/metallic binding vectors populated from the definition (inactive for cel), provide a shared zero-coverage splat sampler for empty `PaintKey`, preserve cached/transactional layer arrays and 1×1 neutral slices for no-texture definitions, add transactional preflight preparation of required non-empty paint-key textures from retained stored maps (staging/new creation without mutating live paint entries, verifying every required binding exists instead of silently skipping a missing paint binding, staging a replacement texture when a resident texture does not represent the proposed stored map — outdated contents such as a restored cancelled draft or dimension mismatch — promoting on commit, releasing replaced/staged resources on failure or swap, preserving eviction of only keys no longer required), and keep Spec 127 refresh/rollback behavior.
- [X] T013 Update `world/SurfaceResolver.fs` and `world/PaintRequirements.fs`: resolve layered PBR definitions with any active parameter binding to `StaticLayeredPbr` even without a paint map (empty paint key/zero sampler), keep the base-technique shortcut only when no active binding (or cel), collect required no-map binding pairs even when the target has no paint map or `Paint`/`PartPaint` entry (empty paint key/shared zero sampler), provide a side-effect-free proposed-state requirements collection over candidate shader/texture libraries and proposed assignment/layer changes (including newly introduced zero-coverage bindings and required retained paint targets/keys whose GPU paint texture is currently non-resident), and include the resolved slice, asset identity and residency of every alive prop and every active environment-layer part in the requirements fingerprint regardless of `PartPaints.Length` so adding/removing bindings on a never-painted layer invalidates cached requirements; preserve Spec 127 painted/damaged/base behavior.
- [X] T014 Update `render/SurfaceBinding.fs` and `world/EnvironmentBatch.fs`: append `uChannelRole`, `uRoughBinding` and `uMetalBinding` to the layered uniform push (320 bytes, offsets 0–271 unchanged), reuse a staging buffer, pass the new fields through layered draw/transparent paths, and leave sampler counts/layout unchanged.
- [X] T015 Update `shaders/common/layered-material.glsl`, `shaders/layered-pbr.frag` and `shaders/layered-cel.frag`: sample raw coverage, use only enabled texture Blend weights for base/texture sharing, evaluate PBR roughness/metallic bindings after texture blending and before lighting (including zero coverage without a map, OriginalMaterial, both directions, clamping), ignore bindings in cel, compile the three SPIR-V binaries with `glslc -Ishaders`, and update `shaders/*.spv`.

### Editor and paint foundation

- [X] T016 Update `editor/PaintTool.fs`: resolve target channel/consumer/role summaries, reject unconsumed/conflicting channels, capture role/target settings per stroke, implement mixed-role sample application and Independent target coverage, preserve map roles on drafts/existing maps, and preserve Spec 127 stroke, preview, undo/cancel, failure, Reset Paint/Retry Load and active-stroke guards.
- [X] T017 Update `editor/Inspector.fs` Paint section: list target channel labels/colour identities, roles, affected slots, textures, scalar settings and endpoint choices (displaying `OriginalMaterial`), show Blend decrease warnings, offer only consumed channels, show Independent target coverage, and preserve Reset Paint/Retry Load availability and diagnostics.
- [X] T018 [P] Extend `test/SplatMapTests.fs` for role vectors, mixed-role sample invariants/quantization, Independent target arithmetic (including 20%/80%→30%/60%), erasing, no-op/retrace, role-aware payload/reference/decode/patches/equality.
- [X] T019 [P] Extend `test/SurfaceTests.fs` and `test/ShaderLibraryTests.fs` for declarations/name uniqueness/texture-role rules, scalar bindings/endpoints/ranges/OriginalMaterial, missing references, legacy implicit defaults and validation diagnostics.
- [X] T020 [P] Add `test/PaintRolesTests.fs` and extend `test/PaintTargetTests.fs` for cross-slot role agreement/conflicts, consumer/label/setting summaries, unused-channel exclusion, dormant roles, map-role validation, and effective material membership (resident overrides covering every actual material slot leave the whole assignment inert; unloaded candidates disagreeing produce membership-unavailable).
- [X] T021 [P] Extend `test/PaintStoreTests.fs`, `test/EnvironmentBatchTests.fs` and `test/EnvironmentLayerTests.fs` for 320-byte binding vectors, zero-coverage splat binding, no-map layered technique selection/base shortcut, role/binding refresh, cel inactivity, no-texture neutral arrays, project-texture-base layered PBR with no added texture layer and existing cache/rollback behavior.
- [X] T022 [P] Extend `test/ProjectTests.fs` for format 11 DTO round-trip, raw duplicate/unknown/declaration-field validation, paint-reference roles, invalid-budget damage retention and unsupported format 10 rejection.
- [X] T023 [P] Extend `test/PaintToolTests.fs` foundational tests for target consumer/role refusal, captured target coverage/role state, mixed-role draft creation, no-op target/strength, first-map roles, no-map binding painting/undo/Reset, requirements cache invalidation when bindings are added/removed on a never-painted environment layer (empty-key pair emitted and refresh occurs) and preserved Spec 127 guards.

### Shared role-change validation, ownership and history

- [X] T024 Extend role-change validation/history tests in `test/PaintRolesTests.fs`, `test/SelectionTests.fs`, `test/ZoneTests.fs`, `test/GameplayStateTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs` and `test/McpTests.fs`: stored-metadata validation across live/registered/unloaded/inactive/damaged targets, material-membership known vs unknown regression (overrides covering every actual material slot; unresolved candidates reject with membership-unavailable), non-role edits allowed, shared-edit vs assignment retained-role ownership and command restore, **whole-environment-layer shader reassignment updating inheriting parts while explicit overrides stay unchanged, atomic rejection when any inheriting part becomes invalid, and one-step undo restore**, **proposed-state preflight requirements including newly introduced zero-coverage bindings, reassignment after GPU paint eviction (paint texture staged from retained map, missing binding failure, staging rollback), and cancellation immediately followed by reassignment (resident GPU texture holds the cancelled draft; preflight stages a replacement from the restored authored map and renders authored paint)**, undo/redo prior-role restore, and refused edits leaving state/history/files unchanged.
- [X] T025 Extend shared-edit, assignment and external-reload validation in `world/ShaderUses.fs`, `world/PaintRoles.fs`, `world/SurfaceResolver.fs`, `editor/Selection.fs`, `mcp/Tools.fs`, `state/GameplayState.fs` and `state/Undo.fs`: validate declarations/bindings, target role agreement and every affected live/registered map from stored metadata without requiring residency/geometry (unloaded layers, inactive zones, damaged references included); resolve effective material membership using the loaded submesh slice when resident and conservative slot/whole candidates when unavailable, rejecting role-changing edits when candidates disagree with target/channel/material-membership-unavailable reason; reject conflicting slot channel roles and texture-on-Independent roles naming both slots; for whole-environment-layer shader reassignment validate every inheriting part and reject the entire assignment atomically if any affected part becomes invalid; reject over-budget Independent→Blend edits atomically; reject role-changing edits when safety cannot otherwise be proven with target/channel/damaged/unavailable reason; keep label/binding non-role edits allowed; report definition/channel/setting and conflicting placement identities; compute proposed-state binding requirements (including newly introduced zero-coverage bindings and retained paint maps whose GPU paint texture was evicted or holds an outdated/cancelled draft) before commit for shared library edits, assignments (prop/part/whole-layer), external reload and undo/redo, staging missing or stale required paint textures from stored maps, verifying every required binding exists and matches the proposed map, and rolling back staged resources on failure; preserve accepted state/history/files on refusal.
- [X] T026 Update retained-role ownership and history in `state/Command.fs`, `state/Undo.fs`, `state/GameplayState.fs` and `world/Zone.fs`: shared definition edits update affected live and registered role metadata as one undoable library edit with prior roles captured; prop/part assignment commands (`PropSurfacesSet`, `LayerSettingsSet`/part assignments) capture and restore only the affected live target's role metadata and never mutate registered scenario paint; whole-environment-layer shader reassignment (`LayerSettingsSet`) resolves all inheriting parts and captures/restores every changed live part's role metadata in the same single undo step while explicit part overrides stay unchanged and registered scenario metadata stays untouched; keep registration capture, paint-stroke undo separation and Reset Paint/Retry Load semantics intact.

**Checkpoint**: Foundation ready — model, format 11 persistence, validation, shared role-change
validation/history, paint/editor scaffold and rendering binding primitives compile and can be tested
before story work begins.

---

## Phase 3: User Story 1 - Paint a shader setting directly on a material (Priority: P1) 🎯 MVP

**Goal**: An artist creates a texture-free layered shader with a named channel, paints
roughness/metallic on an imported material, and tunes endpoints/original-material and shared
constant binding — including with an empty texture library.

**Independent Test**: With an empty texture library create a no-texture layered PBR shader and
assign it to two stone props; paint a stripe on one, change the shared range/constant and compare
both, including OriginalMaterial zero changes, first stroke/undo/Reset Paint.

### Tests for User Story 1

- [X] T027 [P] [US1] Add User Story 1 acceptance tests in `test/SurfaceTests.fs`, `test/PaintStoreTests.fs`, `test/PaintToolTests.fs` and `test/SplatMapTests.fs`: **empty texture library** texture-free layered creation, no-texture imported-base layered PBR, **project-texture-base layered PBR with no added texture layer**, no-map binding evaluation (constant/explicit zero/OriginalMaterial), roughness/metallic 0/50/100 values, OriginalMaterial following texture mix, two settings on one channel with different endpoints, constant switch/restore, paint/erase/undo/Reset Paint and SC-001a/SC-001b.

### Implementation for User Story 1

- [X] T028 [US1] Update `editor/SurfaceEditor.fs` and `editor/ShaderPanel.fs`: remove the texture-resource dependency when converting an imported or texture surface to layered (`initialLayered` creates a texture-free layered surface with one default declared channel), and implement channel declaration label/role authoring (trimmed/case-insensitive uniqueness, texture must Blend, declared-unused controls, one-step edit/undo using foundational shared role-change validation and retained-role history, diagnostics).
- [X] T029 [US1] Implement roughness and metallic binding authoring controls in `editor/SurfaceEditor.fs` and wire them through `editor/ShaderPanel.fs`: Constant/Painted source, effective declared channel picker, zero OriginalMaterial/explicit, numeric full endpoint and range validation, PBR-only display with dormant cel retention, one-step shared edit/undo and diagnostic reporting.
- [X] T030 [US1] Complete/verify the US1 workflow across `editor/PaintTool.fs`, `editor/Inspector.fs`, `world/PaintStore.fs`, `world/PaintRequirements.fs` and `world/SurfaceResolver.fs`: ensure a single declared Independent channel with only roughness/metallic consumers is offered and painted, endpoints/OriginalMaterial are displayed before painting, no-map parameterized bindings use the zero sampler/layered technique on both imported-base and project-texture-base targets with no added texture layer, zero-texture arrays bind neutral values, initial assignment/first stroke/undo/Reset Paint show the bound overrides, adding/removing a binding on an unpainted target updates requirements/render without manual invalidation, and the editor's live preview agrees with normal scene playback on the same surface under identical lighting.

**Checkpoint**: User Story 1 is functional and independently testable as the no-texture painted PBR
MVP, including with no project textures.

---

## Phase 4: User Story 2 - Combine independent controls and texture blending (Priority: P1)

**Goal**: Authors combine Blend texture layers and Independent scalar controls on one four-channel
map, with independent full-range painting, proportional Blend replacement, dormant role retention
and rejected conflicting slots.

**Independent Test**: Use Red/Green texture Blend channels and Blue/Alpha Independent controls,
overlap them, paint toward a target, remove/restore channels, and verify slot role conflicts are
rejected.

### Tests for User Story 2

- [X] T031 [P] [US2] Add User Story 2 acceptance tests in `test/PaintRolesTests.fs`, `test/PaintTargetTests.fs`, `test/PaintToolTests.fs`, `test/PaintStoreTests.fs` and `test/SurfaceTests.fs`: four-channel 100% independence, 50% dirt/moss shares, 20%/80%→30%/60% target strokes, retrace/new-stroke behavior, no-op target history, dormant Blend/Independent behavior (reproducible removal/restoration sequence), conflicting slot rejection diagnostics, role conversion budget checks across live and registered placements and SC-002/SC-003 (foundational validation/history active).

### Implementation for User Story 2

- [X] T032 [US2] Update `editor/Inspector.fs` and `editor/PaintTool.fs` for mixed-role feedback: display all channel labels/roles/consumers/settings/endpoints and Blend-decrease warnings (including dormant Blend channels), exclude declared-but-unused channels from brush choices, and apply Independent target coverage/erase semantics; preserve Spec 127 target guards and recovery.
- [X] T033 [US2] Complete/verify the US2 mixed-channel authoring workflow across `editor/Inspector.fs`, `editor/PaintTool.fs`, `editor/Selection.fs` and `mcp/Tools.fs` using foundational assignment validation (T025): confirm conflict/over-budget/whole-layer rejection diagnostics and proposed-state preflight surface identically in editor and MCP, mixed-role brush choices and dormant-channel behavior work end-to-end, and SC-002/SC-003 are satisfied.

**Checkpoint**: User Stories 1 and 2 work together: all four channels can mix Blend texture and
Independent scalar values on one shared map with validated role semantics.

---

## Phase 5: User Story 3 - Reuse a shared shader without losing local paint (Priority: P2)

**Goal**: Shared labels/roles/bindings can be edited across live and registered uses without
moving samples, losing dormant roles or corrupting local/registered paint; undo/redo, assignment
ownership and external reload preserve accepted work, including unloaded/inactive/damaged targets.

**Independent Test**: Register a painted prop/part, edit shared labels/ranges/roles, paint a local
stripe, duplicate, undo/redo and reopen; verify registered samples/roles and live paint stay
separate, invalid shared edits are refused without changes, and unloaded/damaged targets are handled
without requiring residency.

### Tests for User Story 3

- [X] T034 [P] [US3] Add User Story 3 acceptance tests in `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/PaintPersistenceTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs` and `test/PaintToolTests.fs`: label rename/rebind undo with zero sample movement, shared range vs registered coverage, duplicate/cancel/undo isolation, invalid external reload preservation, Independent→Blend over-budget rejection reporting live and registered placements, successful conversion with unchanged bytes, format 11 open/reopen dormant roles, unloaded environment layers/inactive zones/damaged payload role-validation refusal and non-role edits still allowed, assignment vs shared vs whole-layer role ownership/command restore, unregistered duplicate independence before reopen and absence after reopen, editor preview vs normal scene playback equivalence under identical lighting, and SC-004/SC-005.

### Implementation for User Story 3

- [X] T035 [US3] Update registration and scenario persistence in `world/Project.fs`, `world/ScenarioZone.fs`, `state/ScenarioFork.fs`, `editor/ScenarioPanel.fs` and `mcp/Tools.fs`: capture retained roles in paint references, preserve dormant roles through registration/fork/reopen, compare semantic paint including roles, preserve live state during assignment changes, and retain damaged references without rescaling on invalid role budgets.
- [X] T036 [US3] Complete/verify US3 external reload, duplicate and reopen flows across `world/ShaderUses.fs`, `world/ScenarioZone.fs`, `state/GameplayState.fs`, `state/ScenarioFork.fs`, `editor/ScenarioPanel.fs`, `editor/Selection.fs` and `mcp/Tools.fs` using foundational validation/history: validate stored metadata on external reload and scenario reopen without residency (material membership rule included), preflight proposed-state binding requirements on reload/undo/redo including newly introduced zero-coverage bindings and retained non-resident or stale/cancelled-draft paint maps staged from stored maps, refuse invalid shared/role changes while preserving state/files, and confirm dormant roles and registered/live ownership round-trip.

**Checkpoint**: All three user stories are functional: shared shader edits, local/registered paint
ownership, dormant roles, history and format 11 persistence behave safely.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, performance review and end-to-end validation.

- [X] T037 [P] Update `docs/PROJECT_STRUCTURE.md` and `docs/RENDERING_NOTES.md` for `world/PaintRoles.fs`, format 11 declarations/bindings/retained roles, 320-byte layered uniforms, no-map parameterized bindings and rendering evaluation, requirements cache invalidation and material-membership validation.
- [X] T038 [P] Review hot paths in `core/SplatMap.fs`, `world/PaintRoles.fs`, `world/PaintStore.fs`, `world/PaintRequirements.fs`, `render/SurfaceBinding.fs`, `world/EnvironmentBatch.fs` and `editor/PaintTool.fs` for per-frame allocations, role-resolution/material-membership caching, proposed-state requirement collection reusing buffers without mutating live caches, staged paint-texture preparation/rollback and freshness checks for resident textures (cancelled-draft replacement) and eviction of only unneeded keys, zero-sampler/no-map requirement handling, requirements fingerprint coverage for active unpainted parts, uniform staging reuse and preserved Spec 127 residency/layer-array performance; fix regressions and add allocation/performance assertions where covered.
- [X] T039 [P] Compile `shaders/layered.vert`, `shaders/layered-pbr.frag` and `shaders/layered-cel.frag` to a temporary directory and compare against checked-in `.spv` binaries; verify `CopyShaders` entries, sampler counts, uniform offsets and `git diff --check`.
- [X] T040 Run `dotnet build Sugoi.fsproj -nologo`, `dotnet build test/Sugoi.Tests.fsproj -nologo`, the full `dotnet test test/Sugoi.Tests.fsproj --nologo --no-build` suite, and the `specs/128-paint-shader-parameters/quickstart.md` SC-001a/SC-001b–SC-005 automated/headless validation checklist; explicitly confirm the existing Spec 127 streaming, actor/glass/window and non-layered regression suites pass unchanged.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies. T002 is `[P]`; T001 runs first.
- **Foundational (Phase 2)**: Depends on Setup. T003 starts the core; T004 depends T003; T005
  depends T004; T006 depends T003/T004; T007 depends T006; T008 depends T003/T004; T009 depends
  T008; T010 depends T003/T006; T011 depends T003; T012 depends T004/T005/T003; T013 depends
  T007/T010/T012; T014 depends T012; T015 depends T014; T016 depends T007/T011/T003; T017 depends
  T007/T011/T016; tests T018–T023 depend on their implementation prerequisites. T024 tests role
  validation/history and shares `test/PaintRolesTests.fs`/`test/PaintToolTests.fs` with T020/T023,
  so it runs after T018–T023 rather than in parallel; T025 (shared-edit, assignment and reload
  validation) depends T006/T007/T008/T010/T012/T013; T026 (ownership/history) depends
  T008/T010/T024; T024 precedes T026 where they share expectations.
- **Shared role-change gates**: T024–T026 must complete before US1 exposes channel-role authoring;
  US2/US3 build on them rather than introducing role safety later. Assignment conflict/budget
  rejection and proposed-state preflight are foundational (T025); US2 only completes the
  mixed-channel authoring workflow.
- **User Stories (Phase 3+)**: All depend on Phase 2. T027 tests precede T028–T030; T031 tests
  precede T032/T033; T034 tests precede T035/T036.
- **Cross-story**: T033 (US2 workflow verification) reuses foundational assignment validation;
  T036 (US3 reload/reopen verification) follows T035 and the foundational validation/history tasks.
- **Polish (Phase 6)**: T037–T039 are `[P]` after all selected stories; T040 runs last.

### User Story Dependencies

- **US1 (P1)**: Starts after Phase 2; delivers texture-free no-texture layered PBR roughness/metallic
  MVP, including empty texture library, no-map binding evaluation and safe role declaration edits
  (foundational validation/history already complete).
- **US2 (P1)**: Starts after Phase 2; uses US1 declarations/bindings/brush foundation and adds mixed
  Blend/Independent target roles, output controls and conflict validation.
- **US3 (P2)**: Starts after Phase 2 and uses US1/US2 model; adds registration/reopen, dormant-role
  round-trip, external-reload preservation and scenario integration.

### Parallel Opportunities

- Setup: T002 is `[P]`; T001 runs first.
- Foundational: T008 and T011 after T003/T004; T012 after T003–T005; test tasks T018–T023 where
  file scopes are disjoint (after their implementation prerequisites); T024 after T018–T023 (shared
  test files prevent parallel execution).
- US1: T027 [P] tests; T028/T029 sequence on `SurfaceEditor.fs`/`ShaderPanel.fs`; T030 integrates
  afterwards.
- US2: T031 [P] tests; T032/T033 touch shared editor files and run sequentially.
- US3: T034 [P] tests; T035/T036 share scenario/world files and run sequentially.
- Polish: T037/T038/T039.

### Parallel Example: Foundational

```bash
Task: "T011 Add PaintBrush target coverage and stroke role state in state/EditorState.fs"
Task: "T012 Extend PaintStore layered bindings and zero sampler in world/PaintStore.fs"
Task: "T018 Extend SplatMap role vectors and mixed-role sample tests in test/SplatMapTests.fs"
```

### Parallel Example: User Story 1

```bash
Task: "T027 Add US1 roughness/metallic and no-map acceptance tests in test/SurfaceTests.fs, test/PaintStoreTests.fs and test/PaintToolTests.fs"
```

US1 has no other parallel pair: T027 precedes T028–T030, and T028 → T029 → T030 share
`editor/SurfaceEditor.fs`/`editor/ShaderPanel.fs` and run in sequence.

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 Setup.
2. Complete Phase 2 Foundational (critical — blocks all stories; includes shared role-change
   validation and retained-role history).
3. Complete Phase 3 User Story 1 (including texture-free layered creation with an empty texture
   library and no-map parameter evaluation).
4. **STOP and VALIDATE**: run T027/T030 and the SC-001a/SC-001b quickstart checks from `quickstart.md`.
5. Demo painted roughness/metallic on an imported material with no texture assets.

### Incremental Delivery

1. Setup + Foundational → role/binding model, format 11 persistence, zero-map render binding path,
   mixed paint math, shared role-change validation/history and editor scaffold compile and pass
   foundational tests.
2. Add US1 → texture-free painted PBR setting workflow → MVP.
3. Add US2 → four-channel Blend/Independent composition, target controls, dormant roles and conflict
   rejection → deliver and validate.
4. Add US3 → registration/reopen dormant roles, external reload preservation and scenario integration
   → deliver and validate.
5. Polish → docs, performance/allocation review, shader binary verification and full quickstart.

### Notes

- `[P]` means tasks can run concurrently only when files do not overlap; shared files
  (`world/Zone.fs`, `world/Project.fs`, `world/EnvironmentLayer.fs`, `world/SurfaceResolver.fs`,
  `world/PaintStore.fs`, `world/PaintRequirements.fs`, `world/ShaderUses.fs`, `state/Undo.fs`,
  `state/GameplayState.fs`, `editor/Selection.fs`, `editor/SurfaceEditor.fs`, `editor/PaintTool.fs`,
  `editor/Inspector.fs`, `mcp/Tools.fs`) require coordination.
- Keep existing Spec 127 imported/texture/window/cel/actor/transparent rendering, asset residency,
  dirty uploads, patch undo, active-stroke guards and recovery behavior intact.
- No migration from format 10; update bundled manifest and fixtures to format 11.
- Tests must be run after their implementation prerequisites; do not skip role-budget/rejection,
  unloaded/inactive/damaged target validation, material-membership and requirements-cache
  invalidation tests.
