---
description: "Task list for layer proximity streaming"
---

# Tasks: Layer proximity streaming

**Input**: Design documents from `/specs/118-layer-proximity-streaming/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — the specification's independent tests, success criteria (SC-001–SC-010), plan testing strategy and `research.md` D8 require headless test coverage. Existing suite files are extended; no new test module is added.

**Organization**: Tasks are grouped by user story. Foundational tasks establish the streaming types, JSON-only bounds metadata, pure proximity math, runtime wanted state and DTO v3. US1 delivers the authored mode controls; US2 delivers proximity streaming; US3 preserves Manual behaviour and readouts; US4 preserves authoring/persistence.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3, US4)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `physics/`, `render/`, `audio/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `test/`.
- Streaming value types and runtime fields live in `world/Entity.fs`; bounds metadata in `core/Gltf.fs`, `world/EnvironmentAsset.fs` and `world/Assets.fs`; pure helpers in `world/EnvironmentLayer.fs`; live lifecycle/update in `world/Zone.fs`; orchestration in `state/GameplayState.fs`; persistence in `world/Project.fs`; editor in `editor/`; MCP in `mcp/Tools.fs`; update hook in `screen/GameplayScreen.fs`.
- Canonical contracts: `specs/118-layer-proximity-streaming/contracts/layer-model.md`, `residency-streaming.md`, `editor.md`, `staging-persistence.md`; entities in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.
- No new module or `Sugoi.fsproj` compile-order entry is expected.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project builds and requires no new dependencies, shaders or native code.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is with no new package references, modules, shaders or native code; run the baseline build/test command from `quickstart.md`, record pre-existing unrelated failures, and confirm `assets/environments/` fixtures are present.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add the streaming data model, JSON-only bounds metadata, pure proximity helpers, runtime wanted state and project DTO so every user story builds on the same core.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 In `world/Entity.fs`, replace `LayerSettings.Loaded : bool` with `LayerStreaming` (`Manual of Loaded : bool | Proximity of LayerProximity`), add `[<Struct>] LayerProximity`, `defaultLayerProximity`, update `defaultLayerSettings` to `Streaming = Manual true`, and add runtime-only `mutable Wanted : bool` and `mutable ProximityDwellSeconds : float32` fields to `EnvironmentLayer` per `data-model.md` and `contracts/layer-model.md`; update comments/defaults and remove the old `Loaded` field.
- [X] T003 [P] In `core/Gltf.fs`, add `loadBounds : string -> Bounds` that reads only the glTF JSON scene graph (node TRS accumulation, scene node meshes, `POSITION` accessor min/max, `Gltf.transformBounds` union, unreferenced meshes ignored, instanced nodes counted per reference, validation/failures) per `research.md` D2 and `contracts/layer-model.md`; keep `Gltf.load` unchanged.
- [X] T004 [P] In `world/EnvironmentAsset.fs`, add `LocalBounds : Gltf.Bounds option` to `EnvironmentAsset` metadata; in `world/Assets.fs` compute environment metadata bounds in `scan` via `Gltf.loadBounds`, record invalid bounds as `Residency = Failed reason` with `LocalBounds = None`, pass `None` for props, and update `metadataOnly`/scan call sites per `contracts/layer-model.md` and `contracts/staging-persistence.md`.
- [X] T005 [P] In `world/EnvironmentLayer.fs`, add pure helpers `validateProximity`, `initialWanted`, `worldBounds`, `distanceSquaredToBounds`, and `stepProximity`; update `stateLabel` (`Manual false` → `Unloaded (disabled)`, `Proximity` not wanted → `Unloaded (proximity)`, otherwise state), `unloadedCount` (count `not Wanted`) and `zoneStatus` (skip `not Wanted` layers, failures only for wanted) per `contracts/layer-model.md`; keep helpers device-free and allocation-free.
- [X] T006 In `world/Zone.fs`, replace every `Settings.Loaded`/reconcile decision with runtime `Wanted`; normalize `Wanted`/dwell from `initialWanted` on `createLayer`, install/occupy/replace/reset paths; gate explicit requests on `Wanted`; update `setLayerSettings` to sync Manual `Wanted`, reset dwell on mode change, bump `LayersRevision` on `Streaming` changes and preserve visibility/collision side effects; add no proximity update loop yet per `contracts/residency-streaming.md` and `data-model.md`.
- [X] T007 [P] In `state/GameplayState.fs`, replace `Settings.Loaded` filters with `Wanted` in `requestZoneLayers`, `refreshPinned`, `addLayerInternal`, `applyStaging` and `replaceZones`; use `EnvironmentLayer.initialWanted` for incoming staging/layer normalization and keep request/pin loops allocation-free per `contracts/residency-streaming.md`; do not add the per-frame update or zone-switch evaluation yet.
- [X] T008 [P] In `world/Project.fs`, replace `LayerSettingsDto.Loaded` with `LayerStreamingDto`/`LayerProximityDto`, map to/from `LayerSettings`, validate proximity values on decode, bump `projectVersion` to 3, accept only versions 1 (legacy template) or 3, and remove legacy `Loaded` decode paths per `contracts/staging-persistence.md` and `data-model.md`.
- [X] T009 [P] Update compile-time `Settings.Loaded` references in `editor/Selection.fs`, `editor/Outliner.fs`, `editor/Spawning.fs`, `state/Undo.fs` and `mcp/Tools.fs` to the new `Streaming`/`Wanted` model (mechanical equivalents; full validation/readout/MCP JSON behavior follows in US1–US3), and update `state/Command.fs`/`state/Undo.fs` only if type changes require it. Do not edit `editor/Inspector.fs` here (T013 owns its UI migration).
- [X] T010 [P] Update compile-time fixtures and existing tests for the new types: `test/TestSupport.fs` (`LocalBounds`, layer runtime fields), `test/EntityTests.fs`, `test/ZoneTests.fs`, `test/GameplayStateTests.fs`, `test/SelectionTests.fs`, `test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/McpTests.fs`, `test/ViewportTests.fs`, `test/EnvironmentBatchTests.fs` — replace `Loaded` usages with `Manual true/false`/`Wanted`, update project DTO expectations/version 3, remove obsolete legacy `Loaded` assertions, and add `LocalBounds`/runtime field initializers to literals.

**Checkpoint**: Foundation ready — streaming types, bounds metadata, pure helpers, wanted lifecycle and v3 DTO are in place; all existing layers behave as `Manual` layers with the same effective loaded state.

---

## Phase 3: User Story 1 - Choose a layer's streaming mode (Priority: P1) 🎯 MVP

**Goal**: Replace the layer `Loaded` checkbox with authored `Manual`/`Proximity` streaming modes: mode selection, Manual boolean, proximity thresholds, validation, defaults and undo/redo work in the Inspector and persist as authored settings.

**Independent Test**: On a zone with layers, switch modes via the editor model, verify carried payloads/defaults, rejected invalid proximity edits, and undo/redo of each change without running the proximity streaming pass.

### Tests for User Story 1

- [X] T011 [P] [US1] Extend `test/EnvironmentLayerTests.fs` for mode defaults/validation: `defaultLayerSettings` is `Manual true`, `defaultLayerProximity` is `8/12/2`, `validateProximity` accepts finite valid values and rejects negative, non-finite, and unload < load with field-named reasons, and `initialWanted` returns true/false per mode/Manual value.
- [X] T012 [P] [US1] Extend `test/SelectionTests.fs` for mode switching: selecting `Manual` and `Proximity` commits one `LayerSettingsSet` step; destination defaults are deterministic (`Manual true`, default proximity); undo/redo restores the prior variant/payload; invalid proximity settings are refused with a diagnostic and no state/history change.

### Implementation for User Story 1

- [X] T013 [US1] In `editor/Inspector.fs`, replace the `Loaded` checkbox with a `Streaming` combo (`Manual`/`Proximity`) using the existing combo scaffold; show the `Loaded` checkbox for `Manual`, `Load distance`/`Unload distance`/`Dwell seconds` fields for `Proximity`, commit changes through `Selection.setLayerSettings` on selection/deactivation per `contracts/editor.md`; use `EnvironmentLayer.stateLabel` for the state line (also completes the Inspector compile migration required by T009).
- [X] T014 [US1] In `editor/Selection.fs`, add `EnvironmentLayer.validateProximity` refusal in `setLayerSettings` (report diagnostic, leave prior settings and history unchanged) and ensure one-step undo semantics per `contracts/editor.md`.
- [X] T015 [US1] Run the US1 headless build/tests (`EnvironmentLayerTests`, `SelectionTests`) and validate the mode/validation scenarios in `specs/118-layer-proximity-streaming/quickstart.md` §US1/SC-001; fix failures without weakening assertions. Depends T011–T014.

**Checkpoint**: User Story 1 is independently functional and testable — designers can author both streaming modes and thresholds; invalid values are refused; mode edits undo/redo cleanly; foundational tests compile and pass.

---

## Phase 4: User Story 2 - Stream layers as the player explores (Priority: P1)

**Goal**: As the player moves in the active zone, Proximity layers become wanted near their world AABB, load asynchronously, and detach/unpin after leaving the unload margin and dwell; re-entry restores from cache in one frame; no frame or zone wait is introduced.

**Independent Test**: Place Proximity layers at distinct locations in a zone with a bound player; move the player through them and verify request/pin/residency/geometry/collision/picking transitions, hysteresis, dwell, late-load suppression, editing/no-player fallback and zero-allocation steady state without manual toggles.

### Tests for User Story 2

- [X] T016 [P] [US2] Extend `test/GltfTests.fs` for `Gltf.loadBounds`: translated/rotated/scaled node geometry, instanced nodes counted per node, unreferenced meshes ignored, union coverage, and loud failures for missing/invalid `POSITION` min/max, node matrix, cycles, non-triangle primitives and assets with no rendered geometry.
- [X] T017 [P] [US2] Extend `test/EnvironmentLayerTests.fs` for proximity math: `worldBounds` includes asset node transforms/orientation and layer placement; `distanceSquaredToBounds` for inside/face/corner/far and 3D vertical separation; `stepProximity` truth table including load margin, unload margin, dwell reset/re-entry, dwell expiry and `DwellSeconds = 0`.
- [X] T018 [P] [US2] Extend `test/GameplayStateTests.fs` for per-frame proximity loading: out-of-range Proximity layer requests nothing, wants nothing and has no residency; entering `LoadDistance` requests asynchronously; resident layer attaches exactly once; leaving past `UnloadDistance` stays wanted until dwell expires then detaches and unpins without eager release; cached re-entry restores in one reconcile/frame; evicted re-entry loads asynchronously; leaving while loading suppresses late appearance and re-entry before completion does not duplicate/stuck; boundary oscillation within the band causes zero churn.
- [X] T019 [P] [US2] Extend `test/GameplayStateTests.fs` for streaming context and failures: editing mode and play-with-no-player treat Proximity layers as wanted; inactive zones produce zero proximity requests/streaming; switching to a zone evaluates its streaming before request; unknown source or `LocalBounds = None` Proximity layer becomes wanted to surface `Failed`/unknown-source reporting without a request; 17-layer mixed-mode steady-state update + refreshPinned + reconcile allocates zero bytes over 600 frames with one wanted flip bumping `LayersRevision` once.
- [X] T020 [P] [US2] Extend `test/EnvironmentBatchTests.fs` and `test/ViewportTests.fs` for proximity-unloaded layers: out-of-range/unloaded layer contributes zero rendering/picking/culling/part counts and markers; restore on re-entry keeps sibling layers and other entities unchanged.

### Implementation for User Story 2

- [X] T021 [US2] In `world/Zone.fs`, implement `updateStreaming (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (dt: float32) (zone: Zone) : unit`: indexed allocation-free loop over layers, derive Manual static values and Proximity via source `LocalBounds` + `worldBounds` + `distanceSquaredToBounds` + `stepProximity`; editing/no-player returns wanted true; unknown source/`None` bounds returns wanted true for failure surfacing; write runtime fields only when changed; bump `LayersRevision` once on wanted flips; zero dwell for non-Proximity per `contracts/residency-streaming.md` and `research.md` D3.
- [X] T022 [US2] In `state/GameplayState.fs`, add `updateLayerStreaming (shared) (state) (dt)` resolving active zone, `not state.Editing`, and alive `zone.Player` actor position; call `Zone.updateStreaming`; evaluate streaming for the incoming zone in `swapZone` and for the active zone in `reconcileZoneLayers` before request/pin/reconcile per `contracts/residency-streaming.md`.
- [X] T023 [US2] In `screen/GameplayScreen.fs`, call `GameplayState.updateLayerStreaming shared &state frame.Dt` after `Editor.update` and before `GameplayState.refreshPinned`, `Assets.pump` and `Zone.reconcileLayers` so wanted changes affect the same frame's pins/reconcile per `data-model.md`.
- [X] T024 [US2] Run the US2 headless suites (`GltfTests`, `EnvironmentLayerTests`, `GameplayStateTests`, `ZoneTests`, `EnvironmentBatchTests`, `ViewportTests`) and validate `quickstart.md` §US2; fix failures without weakening assertions. Depends T016–T023.

**Checkpoint**: User Story 2 is independently functional and testable — Proximity layers stream around the bound player with hysteresis/dwell, async loading, cached restore, lazy eviction, active-zone scope and zero-allocation steady state.

---

## Phase 5: User Story 3 - Preserve pinned and manual behaviour (Priority: P2)

**Goal**: Manual keeps feature-117 semantics, shared sources and over-budget wanted sets stay protected, readouts distinguish Manual disabled vs Proximity unloaded, selection/edit/MCP gates use wanted state, and editing/no-player/active-zone scope behaves predictably.

**Independent Test**: Combine Manual and Proximity layers sharing sources; verify residency/protection, readout labels/status counts, part-edit gates and selection cleanup, MCP JSON/refusals, hidden/collision independence, and over-budget protection.

### Tests for User Story 3

- [X] T025 [P] [US3] Extend `test/EnvironmentLayerTests.fs` for readouts/status: `stateLabel` truth table for `Manual false` (`Unloaded (disabled)`), `Proximity not Wanted` (`Unloaded (proximity)`), Manual/proximity-wanted states (`Resident`, `Unloaded`, `Loading`, `Failed: reason`, `Incompatible: reason`); `unloadedCount` counts not-wanted layers; `zoneStatus` skips non-wanted layers, reports failures only for wanted layers and Ready for all-non-wanted.
- [X] T026 [P] [US3] Extend `test/GameplayStateTests.fs` and `test/ZoneTests.fs` for mixed modes: Manual true/false semantics and hidden/collision independence; shared source used by Manual/wanted Proximity stays protected across 20 transitions and unload of one keeps the others; over-budget wanted set stays protected without cap/ranking; `Zone.setLayerSettings` syncs Wanted and bumps revision only on Streaming changes.
- [X] T027 [P] [US3] Extend `test/SelectionTests.fs` for gates/undo: part edit/delete/duplicate refuse non-wanted layers with diagnostic, allow Proximity layers in edit mode, drop stale part selection when layer loses `Wanted`, keep layer selection; reset preserves streaming settings; layer-level edits on non-wanted layers still commit.
- [X] T028 [P] [US3] Extend `test/McpTests.fs` for MCP parity: layer JSON exposes `streaming` (`Manual`/`Proximity`), `loaded` runtime bool, `proximity` object or null; part edit tools refuse non-wanted layers with consistent messages; existing linked/layer tests remain green.

### Implementation for User Story 3

- [X] T029 [US3] Finalize `editor/Selection.fs`, `state/Undo.fs`, `editor/Spawning.fs` and `editor/Outliner.fs` gates/readouts: use `layer.Wanted` for part-edit/duplicate/stale-selection decisions and Outliner part-row disabling; keep layer row selection/Hide/Show/Del available; use `EnvironmentLayer.stateLabel` for layer labels per `contracts/editor.md`.
- [X] T030 [US3] Finalize `mcp/Tools.fs` layer JSON (`streaming`, `loaded` = runtime `Wanted`, `proximity` object/null) and part-edit refusal using `Wanted`; no new MCP tool/argument schema per `contracts/editor.md`.
- [X] T031 [US3] In `editor/Inspector.fs`, finalize readouts: environment suffix uses `Zone.unloadedLayerCount` (all not-wanted layers), state line uses `stateLabel`, failure rows unchanged, and mode/proximity controls match `contracts/editor.md`; verify switching/no-op validation behavior.
- [X] T032 [US3] Run the US3 headless suites (`EnvironmentLayerTests`, `GameplayStateTests`, `ZoneTests`, `SelectionTests`, `McpTests`, `EnvironmentBatchTests`, `ViewportTests`) and validate `quickstart.md` §US3/SC-005/SC-009/SC-010; fix failures without weakening assertions. Depends T025–T031.

**Checkpoint**: User Story 3 is independently functional and testable — Manual compatibility, shared-source/over-budget protection, distinct readouts, selection gates and MCP parity all hold.

---

## Phase 6: User Story 4 - Keep streaming settings through authoring and reuse (Priority: P3)

**Goal**: Streaming modes and proximity settings survive project save/reopen, scenario capture/fork/restage, reset-to-source, zone delete/undo and undo/redo; runtime wanted/dwell never persist; project format 3 rejects legacy `Loaded` content.

**Independent Test**: Author a zone with 17 mixed-mode layers and non-default proximity values; encode/decode project and scenario contents, fork/restage, reset, delete/undo and compare exact modes/settings and restored runtime state.

### Tests for User Story 4

- [X] T033 [P] [US4] Extend `test/ProjectTests.fs` for v3 persistence: round-trip Manual true/false and multiple non-default Proximity payloads; validate decoded proximity values and fail loudly on invalid values; scenario `encodeContents`/`tryDecodeContents` round-trip; remove legacy `Loaded` migration assertions and update version-3 expectations.
- [X] T034 [P] [US4] Extend `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/ZoneTests.fs` and `test/GameplayStateTests.fs` for staging/reuse: capture/fork/restage/reset-to-source/zone-delete-undo preserve mode and payload exactly once with no duplicate layers; runtime `Wanted`/dwell are not serialized and are re-normalized on install/occupy/replace; inactive staged zones are not requested until active.

### Implementation for User Story 4

- [X] T035 [US4] Finalize staging/restore normalization in `state/GameplayState.fs` (`applyStaging`/`replaceZones` use `initialWanted` for pinning and runtime init) and `world/Zone.fs` (`installLayerWith`/`occupyZoneWith`/`replaceLayerWith`/`buildResetLayer` normalize `Wanted`/dwell and preserve `Settings.Streaming`), confirm `world/Project.fs` DTO v3/conversions handle all variants and no runtime fields are stored per `contracts/staging-persistence.md`.
- [X] T036 [US4] Run the US4 headless suites (`ProjectTests`, `ScenarioTests`, `ScenarioForkTests`, `ZoneTests`, `GameplayStateTests`) and validate `quickstart.md` §US4/SC-006; fix failures without weakening assertions. Depends T033–T035.

**Checkpoint**: User Story 4 is independently functional and testable — streaming authoring survives all save/reuse/undo paths with exact modes/settings and normalized runtime state.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Update project documentation and run the full validation pass.

- [X] T037 [P] Update `docs/ARCHITECTURE.md` and `docs/EDITOR_DESIGN.md` references to layer settings/readouts from `Loaded` to the `Manual`/`Proximity` streaming modes and proximity bounds/readout behaviour.
- [X] T038 Run the full build and test suite from `quickstart.md` (`DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --logger "console;verbosity=minimal"`), confirm zero remaining `Settings.Loaded`/`Loaded : bool` references in `world/`, `state/`, `editor/`, `mcp/` and `test/`, and run the manual editor checks in `quickstart.md`; report any pre-existing unrelated failures separately.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — start immediately.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories. T002 must precede T003–T010; T003–T005 are parallel after T002; T006 depends T002/T005; T007 depends T002/T005/T006; T008 depends T002; T009/T010 depend T002–T008; T013 (Inspector migration) waits for T002–T010.
- **User Story 1 (Phase 3)**: Depends on Foundational (T002–T010) and Inspector migration (T013); delivers mode authoring UI/validation.
- **User Story 2 (Phase 4)**: Depends on Foundational + US1 compile state; adds proximity update/runtime streaming and its tests.
- **User Story 3 (Phase 5)**: Depends on US1/US2 runtime wanted behavior; adds mixed-mode compatibility/readouts/gates.
- **User Story 4 (Phase 6)**: Depends on Foundational DTO/staging changes and US1 mode model; can overlap with US2/US3 test work after foundation, but final validation after all.
- **Polish (Phase 7)**: Depends on all desired stories.

### User Story Dependencies

- **US1 (P1)**: First deliverable; no dependency on proximity streaming behaviour.
- **US2 (P1)**: Depends on US1's mode model/editor setup and foundational bounds/helpers.
- **US3 (P2)**: Depends on US2's runtime `Wanted`/proximity loop for readouts/gates; can prepare tests earlier against the model.
- **US4 (P3)**: Depends on DTO/staging foundation and mode model; preserves all modes.

### Parallel Opportunities

- Phase 2: T003, T004, T005, T008 can run in parallel after T002; T007 can follow T005/T006; T009 and T010 can run in parallel once source types/DTO exist.
- US1: T011 and T012 tests can be authored in parallel; T013/T014 are separate files.
- US2: T016–T020 tests are independent by file/test file; T021 (Zone), T022 (GameplayState), T023 (GameplayScreen) have a small dependency chain T021 → T022 → T023.
- US3: T025–T028 tests can run in parallel; T029/T030/T031 implementation tasks touch different files and can run in parallel.
- US4: T033/T034 tests can run in parallel; T035 touches staging paths after DTO/foundation.
- Polish: T037 docs can run alongside final T038 validation.

---

## Parallel Example: User Story 2

```text
# After foundational T002–T010:
T016 GltfTests loadBounds tests in test/GltfTests.fs
T017 EnvironmentLayerTests proximity math in test/EnvironmentLayerTests.fs
T018/T019 GameplayStateTests streaming in test/GameplayStateTests.fs
T020 EnvironmentBatch/Viewport tests in test/EnvironmentBatchTests.fs / test/ViewportTests.fs
```

## Parallel Example: User Story 3

```text
T029 editor gates in editor/Selection.fs, editor/Outliner.fs, editor/Spawning.fs, state/Undo.fs
T030 MCP readout/refusal in mcp/Tools.fs
T031 Inspector readout/count in editor/Inspector.fs
```

---

## Implementation Strategy

### MVP First (User Story 1)

1. Complete Phase 1 Setup.
2. Complete Phase 2 Foundational and the US1 Inspector/Selection migration (T002–T014) so the project compiles and layer modes/validation work.
3. **STOP and VALIDATE**: run US1 tests/quickstart §US1; this proves the authored model and editor controls.

### Incremental Delivery

1. Setup + Foundational + US1 → layers can be authored as Manual/Proximity with validation and undo.
2. Add US2 → Proximity layers stream around the active player with bounds/AABB, hysteresis/dwell and async loading.
3. Add US3 → Manual compatibility, shared-source/over-budget protection, readouts and selection/MCP gates.
4. Add US4 → full save/scenario/fork/restage/reset/delete/undo preservation with project v3.
5. Polish docs and full validation.

### Notes

- `[P]` tasks are independent files or independent test sections; same-file edits must be sequenced.
- All tasks must keep steady-state layer iteration allocation-free; use `assertAllocatesNothing` in existing allocation tests.
- No new module/compile-order entry is required; keep existing domain-cluster order.
- Do not add movement gating, collision proxies, trigger/cue layer ops, neighbour prefetch or legacy `Loaded` migration.

---

## Phase 8: Convergence

- [X] T039 Evaluate Proximity wanted state freshly when an active zone is activated or a Proximity layer is installed/staged into an active zone, so a stale or initial `Wanted = true` outside the unload margin cannot trigger an out-of-range request or attachment during the dwell period; add tests covering zone switch and active install/staging with non-zero default dwell per FR-013/SC-009/contract: residency-streaming (partial)
- [X] T040 Add proximity-specific headless coverage in `test/GameplayStateTests.fs` for leaving a Proximity region while its source is loading (late geometry suppressed), re-entering before completion (no duplicate/stuck parts), and re-entry after cache eviction (async load/restore with no stale or duplicate parts); fix any failures per FR-010/SC-004/T018 (partial)
- [X] T041 Add coverage in `test/SelectionTests.fs` that an editable Proximity layer in editing mode allows part edits and that `Selection.resetLayer` preserves the Proximity mode/payload, and verify restore keeps sibling entities unchanged in proximity unloaded/restored scenarios per T020/T027/FR-009/FR-015 (partial)
- [X] T042 Make `EnvironmentLayer.worldBounds` allocation-free (return `Gltf.Bounds voption` or equivalent) and update its tests/call sites per T005/FR-016 (partial)

---

## Phase 9: Convergence

- [X] T043 Drop a selected part when the per-frame proximity streaming update clears its owning layer's `Wanted` bit, keeping `SelectedLayer` intact (e.g. drop stale part selection in `GameplayState.updateLayerStreaming` or after it in `screen/GameplayScreen.fs`), and add a test that moves the player out of range and observes the part selection clear while the layer remains selected per FR-009/contract: editor selection gates (partial)
- [X] T044 Validate `Gltf.loadBounds`'s final union bounds with `Gltf.boundsValid` and reject non-finite node TRS/overflowing transforms so degenerate sources fail loudly instead of returning non-finite `LocalBounds`; add `test/GltfTests.fs` coverage for invalid transforms and overflow per FR-006/SC-007/contract: layer-model source bounds metadata (partial)
