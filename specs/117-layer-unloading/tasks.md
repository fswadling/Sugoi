# Tasks: Environment layer unloading

**Input**: Design documents from `/specs/117-layer-unloading/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — the specification's Independent Tests and measurable Success Criteria (SC-001–SC-012), plus the plan's headless/allocation assertions and `research.md` D7, require test tasks. Existing suite files are extended; no new test module is added.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing. Foundational tasks establish the `Loaded` setting, unloaded-layer reconciliation, request/pin filtering and pure readout helpers. US1 delivers the MVP manual unload flow; US2 adds the distinct readouts/status, hidden-vs-unloaded separation and part-edit gates; US3 adds staging/persistence preservation and legacy default.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `physics/`, `render/`, `audio/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `test/`.
- Layer settings/types live in `world/Entity.fs`; pure layer helpers in `world/EnvironmentLayer.fs`; live lifecycle/reconcile in `world/Zone.fs`; residency/pin orchestration in `state/GameplayState.fs`; persistence in `world/Project.fs`; editor in `editor/`; MCP in `mcp/Tools.fs`.
- Canonical contracts: `specs/117-layer-unloading/contracts/layer-model.md`, `residency-status.md`, `editor.md`, `staging-persistence.md`; entities in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.
- No new module or `Sugoi.fsproj` compile-order entry is expected.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project builds and requires no new dependencies, shaders or native code.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is with no new package references, modules, shaders or native code; run the baseline `dotnet build` and `dotnet test test/Sugoi.Tests.fsproj`, recording any pre-existing unrelated failures (e.g. character-asset IQM/morph differences noted in `docs/ENVIRONMENT_LAYERS_REVIEW.md`); confirm `assets/environments/` fixtures used by manual checks are present.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add the `Loaded` setting, pure readout helpers, unloaded-layer reconciliation, and request/pin filtering so every user story builds on a consistent core.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 In `world/Entity.fs`, add `Loaded : bool` to `[<Struct>] LayerSettings` (after `Locked`, with the intent comment) and update `defaultLayerSettings` to `{ Visible = true; Collision = true; Locked = false; Loaded = true }` per `contracts/layer-model.md`; leave `LayerState` and `EnvironmentLayer` unchanged.
- [X] T003 [P] In `world/EnvironmentLayer.fs`, add `stateLabel : EnvironmentLayer -> string` returning `"Unloaded (disabled)"` when `Settings.Loaded = false` and otherwise `Resident`/`Unloaded`/`Loading`/`Failed: reason`/`Incompatible: reason`; change `zoneStatus` to skip every layer with `Settings.Loaded = false` in all branches (failures, loading, unloaded, readiness); add `unloadedCount : EnvironmentLayer array -> int -> int` counting live not-loaded layers; keep helpers pure and allocation-free per `contracts/layer-model.md`. Depends T002.
- [X] T004 In `world/Zone.fs`, implement the unloaded-layer reconciliation branch at the top of `reconcileLayerAt` (if `not layer.Settings.Loaded`: tear down `Active` via `destroyLayerParts` + `EnvironmentBatch.reset`, set any non-`Unloaded` state to `Unloaded`, return with no request/diagnostic, retaining parts/`SourceRevision`); add `unloadedLayerCount : Zone -> int`; bump `LayersRevision` in `setLayerSettings` when `old.Settings.Loaded <> settings.Loaded`; gate the explicit `Assets.requestEnvironment` calls in `installLayerWith`, `occupyZoneWith` and `replaceLayerWith` on `Settings.Loaded`; leave existing loaded-layer reconcile behaviour unchanged per `contracts/residency-status.md`. Depends T002, T003.
- [X] T005 [P] In `state/GameplayState.fs`, filter request/pin composition on `Settings.Loaded`: `requestZoneLayers` requests only loaded layers; `refreshPinned` builds the distinct active-zone pin set from loaded layers only; `addLayerInternal` pins the active zone's loaded sources plus the incoming layer only when loaded; `applyStaging` pins only loaded incoming active-zone templates; `replaceZones` pins only loaded layers of the incoming active zone. Leave `referencedSources`/`releaseUnreferenced` unchanged, and keep loops allocation-free per `contracts/residency-status.md`. Depends T002.
- [X] T006 Run the existing layer-related regression suites (`dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~EnvironmentLayer|FullyQualifiedName~GameplayState|FullyQualifiedName~ZoneTests|FullyQualifiedName~SelectionTests|FullyQualifiedName~ProjectTests|FullyQualifiedName~EnvironmentBatch"`) against the default-loaded foundational changes; fix any compile/regression issues without weakening assertions. Depends T002–T005.

**Checkpoint**: Foundation ready — `Loaded` exists with default true, unloaded-layer reconcile/request/pin/status core is in place, and existing behaviour is unchanged for loaded layers.

---

## Phase 3: User Story 1 - Park a layer as unloaded (Priority: P1) 🎯 MVP

**Goal**: A designer unchecks `Loaded` in the Inspector to tear down a layer's geometry/collision/picking/resources while it keeps its zone entry, placement, settings and parts; re-checking restores it (from cache within one frame, or asynchronously); the toggle is undoable, refused while locked and safe for shared sources.

**Independent Test**: On a zone with two resident layers, uncheck `Loaded` on one: its geometry/collision/picking disappear, it leaves the pin set and is not requested, the other layer and all other entities are unchanged; re-check `Loaded`: geometry/collision return with placement/settings/parts intact and no reload under budget; lock refuses; undo/redo restores; a shared source stays loaded for the other layer.

### Tests for User Story 1

- [X] T007 [P] [US1] Extend `test/GameplayStateTests.fs` for US1 using `room`/`twin` fixtures: toggle an active resident layer to `{ defaultLayerSettings with Loaded = false }` via `Zone.setLayerSettings` + `Zone.reconcileLayers` — assert `State = Unloaded`, parts count retained, no part `Physics`, `BodyToEntity` empty, batch dirty, other layers unchanged; assert the source is omitted from `PinnedIds`/`PinnedSources` when no loaded layer references it, remains resident under budget, and re-enabling + reconcile reattaches with no request (`Assets.Pool` stays absent, SC-010); force eviction while disabled, then re-enable and complete the load — assert restoration with placement/settings/collision and no duplicate parts/bodies; with two layers sharing a source, unload one and assert the other stays `Active` and the source stays pinned/resident through 20 zone switches with zero evictions/reloads (SC-007), then unload the last loaded user, assert it is unpinned and still resident under budget, and force `ResidentBytes` over `EnvironmentBudgetBytes` + `evictOverBudget` to assert eviction before an async re-enable reload.
- [X] T008 [P] [US1] Extend `test/ZoneTests.fs` for US1: `createLayer` defaults `Loaded = true`; direct `Zone.reconcileLayers` unloaded-layer teardown cuts parts/bodies and re-enable restores linked and editable layers preserving ids/order/placement/settings/parts; an editable layer's local edits/deletions/duplicates survive unload + source eviction + re-enable; `Zone.unloadedLayerCount` counts disabled layers; `Zone.setLayerSettings` bumps `LayersRevision` when `Loaded` changes and not when other settings change; orientation/visibility/collision/lock settings survive unloading and re-loading.
- [X] T009 [P] [US1] Extend `test/EnvironmentBatchTests.fs` and `test/ViewportTests.fs` for US1: an unloaded layer contributes zero `PartEligible`/`PartRetained`/`PartCulled`/`PartDrawCalls`/instances/triangles while its loaded sibling keeps its counts; hiding a loaded layer still excludes it while remaining resident and restores on show; re-enabling an unloaded layer restores batch counts/instances on the next gather; `reset`/dirty behaviour unchanged; `Viewport.pick` and marker/culling reads skip an unloaded layer and include it again on re-enable while other visible layers remain pickable/marked.
- [X] T010 [P] [US1] Extend `test/SelectionTests.fs` for US1: on a locked layer, `Selection.setLayerSettings` with a `Loaded` change is refused with the "locked" diagnostic and records no history step; unlocking (`Locked = false`, other fields unchanged including `Loaded`) still commits; a `Loaded` toggle (locked-free layer) records exactly one `LayerSettingsSet` step; undo and redo restore `Loaded` and, after reconcile, the torn-down/attached state without changing other settings.

### Implementation for User Story 1

- [X] T011 [P] [US1] In `editor/Inspector.fs`, add the `Loaded` checkbox beside `Visible`/`Collision` inside the existing `beginDisabled(layer.Settings.Locked)` settings block in `drawLayer`; on change call `Selection.setLayerSettings shared &state layerId { layer.Settings with Loaded = loaded }`. Do not yet change state text/readout composition (US2). Depends T002.
- [X] T012 [P] [US1] In `editor/Selection.fs`, extend `setLayerSettings`'s `unlocking` check to include `&& settings.Loaded = layer.Settings.Loaded` so a locked layer refuses `Loaded` changes and unlock works; keep existing diagnostics unchanged. Depends T002.
- [X] T013 [US1] Run the US1 headless suites (`EnvironmentLayerTests`, `GameplayStateTests`, `ZoneTests`, `EnvironmentBatchTests`, `ViewportTests`, `SelectionTests`) and validate `specs/117-layer-unloading/quickstart.md` §US1/SC-001/SC-003/SC-010; fix failures without weakening assertions. Depends T007–T012.

**Checkpoint**: User Story 1 is fully functional and independently testable — a layer can be parked unloaded and restored from the editor with resources freed, cached restore snappy, lock respected and undo working.

---

## Phase 4: User Story 2 - Separate "unloaded" from "hidden" (Priority: P2)

**Goal**: The editor distinguishes `Unloaded (disabled)` from transient/unexpected `Unloaded`, ignores disabled layers in aggregate status and shows an unloaded-layer count; hidden layers stay loaded/resident; unloaded layers never render and late loads do not appear; part selection/edits require a loaded layer; Outliner part rows and MCP parity follow.

**Independent Test**: With hidden and unloaded layers, verify hiding a loaded layer leaves it resident and instantly showable; unchecking `Loaded` on a visible/hidden layer never renders or loads; the state line reads `Unloaded (disabled)` vs `Unloaded`; the zone line shows status plus ` (N unloaded)`; unloading while loading prevents late geometry; part selection drops and part edits are refused; MCP reports `loaded` and refuses unloaded part edits.

### Tests for User Story 2

- [X] T014 [P] [US2] Extend `test/EnvironmentLayerTests.fs` for US2: `stateLabel` truth table (disabled with each state → `"Unloaded (disabled)"`; enabled `Active → "Resident"`, `Unloaded`, `Loading`, `Failed: reason`, `Incompatible: reason`); `zoneStatus` with disabled layers is `Ready` for ready+disabled, `Loading` for loading+disabled, `Unloaded` for loaded-unloaded+disabled, `Failed` listing only loaded failed/incompatible layers while ignoring disabled failed ones, and `Ready` for all-disabled; `unloadedCount` returns the exact disabled count across mixed cases (including zero).
- [X] T015 [P] [US2] Extend `test/GameplayStateTests.fs` for US2: a hidden loaded layer remains `Active`/resident and `Ready`, and becomes renderable/visible again on show; toggling `Visible`/`Collision` on an unloaded layer does not request/load and preserves the values for re-enable; set a source to `Loading`, mark its layer unloaded, complete to `Resident` and reconcile — assert the layer stays `Unloaded`, parts remain unattached and no bodies exist, then re-enable and assert normal attach, repeating the unload-while-loading case 10 times with zero late appearances and normal re-enable (SC-008); an unloaded layer with an unknown/missing/failed source produces no request and no diagnostic until `Loaded = true`, when it reports `Failed` with one diagnostic, and marking a failed/incompatible layer unloaded clears it until re-enabled; status truth table through `Zone.environmentStatus`/`Zone.unloadedLayerCount` (loaded ready + disabled → Ready; loaded loading + disabled → Loading; loaded failed + disabled → Failed; all disabled → Ready); over 600 frames and 20 zone switches with disabled layers, no unloaded-layer load requests occur, and zone switch/cue/simulation receive no added wait/halt (SC-002).
- [X] T016 [P] [US2] Extend `test/SelectionTests.fs` for US2: selecting a part then toggling its editable layer to `Loaded = false` clears the part selection (commit path and after undo/redo), while `SelectedLayer` stays selected; `partEditAllowed`/`partEditAllowedQuiet` return false for a part of an unloaded layer and `renameRef`/`deleteRef`/`duplicateRef` refuse with an "unloaded" diagnostic and leave data unchanged; layer-level rename/placement/Visible/Collision/Lock changes on an unloaded (unlocked) layer still commit and survive re-enable while a locked layer refuses them; re-enabling restores edit permission.
- [X] T017 [P] [US2] Extend `test/McpTests.fs` for US2: layer JSON exposes `"loaded": true` by default and `false` after `Zone.setLayerSettings`; part edit tools (rename/delete/duplicate/set_transform) refuse a part whose layer is unloaded with an error mentioning the unloaded layer; existing linked/locked assertions remain green.

### Implementation for User Story 2

- [X] T018 [P] [US2] In `editor/Inspector.fs`, replace `drawLayer`'s inline state match with `EnvironmentLayer.stateLabel layer`; in `drawEnvironment`, compute `let unloaded = Zone.unloadedLayerCount zone` and append ` (N unloaded)` (when `N > 0`) to each status first line (Ready/Loading/Unloaded/Failed), keeping failure rows unchanged. Depends T003, T011.
- [X] T019 [P] [US2] In `editor/Outliner.fs`, use `EnvironmentLayer.stateLabel layer` for the layer row state text (note: the shared label includes failure reasons, so Outliner rows now show `Failed: <reason>`/`Incompatible: <reason>` where they previously showed only `Failed`/`Incompatible` — intentional wording consistency with the Inspector); render the layer's part rows inside `beginDisabled(not layer.Settings.Loaded)` so they cannot be selected/edited while unloaded, keeping the layer row selectable and Hide/Show/Del controls as before; zone markers keep using `Zone.environmentStatus` (disabled layers do not affect them). Depends T003, T004.
- [X] T020 [P] [US2] In `editor/Selection.fs`, extend `partEditAllowed`/`partEditAllowedQuiet` to require `layer.Settings.Loaded` (after the linked and locked checks; diagnostic `"part edit refused: layer '<name>' is unloaded; load it first"`), and extend `dropStalePartSelection` to drop a `Part` selection whose owning layer (`Zone.tryLayerForPart`) has `Settings.Loaded = false` while preserving layer selection. Depends T012.
- [X] T021 [P] [US2] In `state/Undo.fs`, extend `dropStaleSelections` to drop a `Part` selection whose owning layer is intentionally unloaded (`Zone.tryLayerForPart` → `Settings.Loaded = false`), matching Selection; keep layer selection. No new command shape.
- [X] T022 [P] [US2] In `mcp/Tools.fs`, add `"loaded", jbool layer.Settings.Loaded` to `layerJson`; add an unloaded-layer refusal to `partEditRefusal` after the linked/locked checks (message consistent with `editor/Selection.fs`); no new tool or schema changes.
- [X] T023 [US2] Run the US2 headless suites (`EnvironmentLayerTests`, `GameplayStateTests`, `SelectionTests`, `McpTests`, `EnvironmentBatchTests`, `ViewportTests`) and validate `specs/117-layer-unloading/quickstart.md` §US2/SC-002/SC-008/SC-009/SC-011/SC-012; fix failures without weakening assertions. Depends T014–T022.

**Checkpoint**: User Story 2 is fully functional and independently testable — intent is clearly read out, hidden and unloaded are separate, late loads are suppressed not attached, and part editing requires a loaded layer (editor and MCP).

---

## Phase 5: User Story 3 - Keep the choice through authoring and reuse (Priority: P3)

**Goal**: The authored `Loaded` value survives project save/reopen, scenario capture/fork/restage, layer reset and zone delete/undo; unloaded layers install unloaded and are not requested; existing projects default every layer to loaded; aggregate status/count remains correct for mixed zones.

**Independent Test**: Create a zone with loaded and unloaded layers; save/reopen, fork, restage, reset a layer to source, delete/undo the zone; assert loaded states and settings match exactly once; decode legacy v1/v2 data and assert all layers are loaded; assert a mixed zone reports Ready with the exact unloaded count.

### Tests for User Story 3

- [X] T024 [P] [US3] Extend `test/ProjectTests.fs` for US3: round-trip layers with `Loaded = false` and `Loaded = true` through `Project.encode`/`decode`/`tryDecodeContents`, including a 17-layer zone mixing loaded and unloaded layers preserving every state exactly once (SC-004); assert the encoded text carries `Loaded`; decode a legacy v2 layer-settings shape lacking `Loaded` (local legacy DTO or s-syntax fixture) and assert `Loaded = true`; v1 legacy template migration still defaults `Loaded = true`; unsupported project version still fails.
- [X] T025 [P] [US3] Extend `test/ScenarioTests.fs` and `test/ScenarioForkTests.fs` for US3: capture staging preserves `Loaded` on linked/editable layers using a 17-layer mixed loaded/unloaded zone; fork into absent and present zones installs loaded/unloaded states, with unloaded layers `Unloaded` and never requested/pinned; restaging identical staging leaves no duplicates; zone delete with an unloaded layer and undo restores `Loaded = false` without request/pin (FR-010, SC-004).
- [X] T026 [P] [US3] Extend `test/ZoneTests.fs` for US3: `captureZone`/`occupyZone` preserve `Loaded` false/true with layer order/ids/epochs/parts/settings; `buildResetLayer`/`resetLayerToSource` on a resident-source editable unloaded layer preserve `Loaded` and other settings (and undo restores); `Zone.environmentStatus`/`Zone.unloadedLayerCount` for one ready loaded layer plus unloaded layers is `EnvironmentReady` with the exact count (US3 scenario 6; helper truth tables are owned by T014/T015).
- [X] T027 [P] [US3] Extend `test/GameplayStateTests.fs` for US3: staging/fork/restage (`applyStaging`, `presentZone`, `stageZone`, `replaceZones`) and `addLayerInternal` request/pin only loaded layers — a disabled layer's source is not requested or pinned on install/stage/replace; applying identical staging leaves no duplicates (shared-source pinning and zone-switch cases are owned by T007 and T015).

### Implementation for User Story 3

- [X] T028 [US3] In `world/Project.fs`, add `Loaded : bool option` to `LayerSettingsDto`; `toLayerSettingsDto` writes `Loaded = Some s.Loaded`; `ofLayerSettingsDto` sets `Loaded = defaultArg s.Loaded true`; keep `projectVersion = 2`, `ofProject` accepting versions 1 and 2, and `ofLegacyTemplate` using `defaultLayerSettings` (`Loaded = true`) per `contracts/staging-persistence.md`.
- [X] T029 [P] [US3] Audit staging/lifecycle copy paths for `Loaded` preservation and make minimal fixes if needed: `world/ZoneTemplate.fs` (`layerTemplateOf`), `world/ScenarioZone.fs` (`captureStaging`), `state/GameplayState.fs` (`applyStaging`, `replaceZones`), `world/Zone.fs` (`installLayerWith`, `occupyZoneWith`, `buildResetLayer`, `captureZone`/`occupyZone`), `state/ScenarioFork.fs`; confirm `Settings` copies carry `Loaded`, staged unloaded layers are not requested/pinned, and restaging identical staging creates no duplicate layers. Depends T004, T005.
- [X] T030 [US3] Run the US3 headless suites (`ProjectTests`, `ScenarioTests`, `ScenarioForkTests`, `ZoneTests`, `GameplayStateTests`) and validate `specs/117-layer-unloading/quickstart.md` §US3/SC-004/SC-005; fix failures without weakening assertions. Depends T024–T029.

**Checkpoint**: User Story 3 is fully functional and independently testable — `Loaded` round-trips through every authored path and legacy data defaults to loaded.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Confirm steady-state performance, full regression and manual validation across all stories.

- [X] T031 Extend/verify the SC-006 allocation assertion for mixed loaded/unloaded layers in `test/GameplayStateTests.fs` and `test/EnvironmentBatchTests.fs`: warm up a 17-layer zone (some loaded, some unloaded), then assert `assertAllocatesNothing` over `Zone.reconcileLayers`, `GameplayState.refreshPinned` (unchanged revision) and batch gather, and assert zero load requests occur for unloaded layers over the 600 frames; fix any allocation while keeping the zero-byte assertion. Depends T013, T023, T030.
- [X] T032 Run the complete build/test suite per `specs/117-layer-unloading/quickstart.md` §Prerequisites/headless validation map (`dotnet build`, `dotnet test test/Sugoi.Tests.fsproj`), verify SC-001–SC-012 and no regressions in existing suites (`GameplayStateTests`, `ZoneTests`, `EnvironmentLayerTests`, `EnvironmentBatchTests`, `SelectionTests`, `ProjectTests`, `ScenarioTests`, `ScenarioForkTests`, `McpTests`, `ViewportTests`, `SpawningTests`, `AssetsTests`, `AssetLoadTests`); fix failures without weakening assertions. Depends T031.
- [X] T033 Validate the manual quickstart `specs/117-layer-unloading/quickstart.md` §Manual editor checks (uncheck/re-check `Loaded`, `Unloaded (disabled)` state, `Environment: Ready (N unloaded)`, lock/undo, part selection clear and disabled part rows, save/reopen/fork/reset, shared-source room switch); if GUI launch is unavailable in the session, record that and rely on the equivalent headless assertions. Depends T032.
  - GUI launch was unavailable in this headless session; the equivalent headless assertions (T024–T032) were run instead. All of T033's checks are covered by `EnvironmentLayerTests`, `GameplayStateTests`, `ZoneTests`, `SelectionTests`, `McpTests`, `EnvironmentBatchTests`, `ProjectTests`, `ScenarioTests`, and `ScenarioForkTests`.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — start immediately.
- **Foundational (Phase 2)**: Depends on Setup — BLOCKS all user stories.
- **User Stories (Phases 3–5)**: All depend on Foundational completion.
  - US1 (P1) is the MVP; US2 (P2) and US3 (P3) can start after Foundational, but sequential priority order is recommended (same test/source files are extended).
- **Polish (Phase 6)**: Depends on all desired user stories being complete.

### User Story Dependencies

- **User Story 1 (P1)**: starts after Foundational (T002–T006) — no dependency on other stories.
- **User Story 2 (P2)**: starts after Foundational; its Selection edit builds on US1's T012 and its Inspector edit builds on US1's T011 (same files), and its tests build on the foundational helpers T003/T004.
- **User Story 3 (P3)**: starts after Foundational; its staging audit builds on T004/T005; otherwise independent of US1/US2 except sharing test files (`ZoneTests`, `GameplayStateTests`).

### Within Each User Story

- Write the listed test tasks first and confirm they fail before implementing.
- Foundational implementation (T002–T005) before story work; run T006 regression check.
- Core lifecycle/residency tasks (US1) before editor wiring (T011–T012); run the story's validation task at its checkpoint.
- Each story ends with its headless validation task (T013, T023, T030) and a clear checkpoint.

### Parallel Opportunities

- Foundational: T003 (`world/EnvironmentLayer.fs`) and T005 (`state/GameplayState.fs`) can run in parallel after T002; T004 (`world/Zone.fs`) depends on T003.
- US1: T007–T010 tests can run in parallel; T011 (`editor/Inspector.fs`) and T012 (`editor/Selection.fs`) can run in parallel.
- US2: T014–T017 tests can run in parallel; T018–T022 implementation tasks touch distinct files (`Inspector`, `Outliner`, `Selection`, `Undo`, `mcp/Tools`) and can run in parallel after US1's file changes.
- US3: T024–T027 tests can run in parallel; T028 (`world/Project.fs`) and T029 (staging audit) touch different files and can run in parallel.
- Polish: T031–T033 are sequential (allocation test, full suite, manual validation).

---

## Parallel Example: User Story 1

```bash
# Tests (fail first, then implement):
Task: "US1 lifecycle/residency tests in test/GameplayStateTests.fs"
Task: "US1 direct Zone lifecycle tests in test/ZoneTests.fs"
Task: "US1 batch exclusion tests in test/EnvironmentBatchTests.fs"
Task: "US1 lock/undo toggle tests in test/SelectionTests.fs"

# Editor implementation (different files):
Task: "Add Loaded checkbox in editor/Inspector.fs"
Task: "Include Loaded in lock/unlock check in editor/Selection.fs"
```

## Parallel Example: User Story 2

```bash
# Tests:
Task: "US2 label/status/count tests in test/EnvironmentLayerTests.fs"
Task: "US2 hidden/late-load/status tests in test/GameplayStateTests.fs"
Task: "US2 selection/edit gate tests in test/SelectionTests.fs"
Task: "US2 MCP loaded/refusal tests in test/McpTests.fs"

# Implementation (different files):
Task: "Shared state label and unloaded count in editor/Inspector.fs"
Task: "Shared state label and disabled part rows in editor/Outliner.fs"
Task: "Part gates and stale part selection in editor/Selection.fs"
Task: "Stale part selection cleanup in state/Undo.fs"
Task: "MCP loaded field and refusal in mcp/Tools.fs"
```

## Parallel Example: User Story 3

```bash
# Tests:
Task: "US3 round-trip and legacy default in test/ProjectTests.fs"
Task: "US3 capture/fork/restage/delete-undo in test/ScenarioTests.fs and test/ScenarioForkTests.fs"
Task: "US3 capture/occupy/reset/status in test/ZoneTests.fs"
Task: "US3 staging/pin filtering in test/GameplayStateTests.fs"

# Implementation:
Task: "DTO option and migration default in world/Project.fs"
Task: "Staging/lifecycle preservation audit in world/ZoneTemplate.fs, world/ScenarioZone.fs, state/GameplayState.fs, world/Zone.fs, state/ScenarioFork.fs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup (T001).
2. Complete Phase 2: Foundational (T002–T006) — blocks all stories.
3. Complete Phase 3: US1 (T007–T013).
4. **STOP and VALIDATE**: US1 headless suites and quickstart §US1/SC-001/SC-003; the authored toggle works end-to-end for one/many layers.
5. Demo if ready.

### Incremental Delivery

1. Setup + Foundational → core setting/reconcile/pin/status helpers ready.
2. US1 → manual unload/reload with undo/lock → validate independently (MVP).
3. US2 → readouts, hidden-vs-unloaded separation, late-load suppression, part gates and MCP parity → validate independently.
4. US3 → staging/persistence/fork/reset/legacy default → validate independently.
5. Polish → allocation/regression/manual validation.

### Parallel Team Strategy

With multiple developers: complete Setup + Foundational together; then US1 is the priority flow; once its shared-file edits land, US2 and US3 test suites/implementation can proceed in parallel across their disjoint files, keeping same-file edits sequenced (Selection/Inspector from US1 before US2).

---

## Notes

- `[P]` tasks touch different files and have no incomplete dependencies.
- `[Story]` labels map tasks to US1/US2/US3 for traceability; Setup/Foundational/Polish carry no story label.
- Tests are headless xUnit over existing `TestSupport` fixtures; UI surfaces are validated via `specs/117-layer-unloading/quickstart.md` manual checks.
- `Zone.setLayerSettings` changes the setting and bumps `LayersRevision`; tests apply `Zone.reconcileLayers`/`GameplayState.reconcileZoneLayers` to observe teardown/attach, matching `screen/GameplayScreen.fs`.
- No new files/modules/compile-order entries; `world/Assets.fs` and `world/AssetLoad.fs` are untouched.
- Commit after each task or logical group; stop at each story checkpoint to validate independently.
