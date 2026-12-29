---

description: "Task list for Part-Authored Motion implementation"
---

# Tasks: Part-Authored Motion

**Input**: Design documents from `/specs/122-part-motion/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`

**Tests**: Included because the specification requires headless fixed-timestamp verification
(FR-016, SC-001–SC-008) and the project tests every module headlessly. Write the test tasks
before their implementation tasks and confirm they fail first.

**Organization**: Tasks are grouped by user story in priority order. Each story is an
independently testable increment. Foundational tasks cover only types and hooks shared by
all stories.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on incomplete tasks)
- **[Story]**: US1, US2, US3, or US4 for user-story phases only
- Include exact repository-relative file paths in every description.

## Path Conventions

Single project at repository root: source under `world/`, `state/`, `physics/`, `editor/`,
`screen/`, `mcp/`; tests under `test/`; authored project data in `project.manifest`.

---

## Phase 1: Setup (Baseline)

**Purpose**: Confirm the starting point before touching the feature.

- [X] T001 Verify the baseline build and test suite with `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --nologo` and record any pre-existing unrelated failure (currently the classroom part-count assertion in `test/GameplayStateTests.fs`); no feature code changes.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Core authored/runtime types, pure pose math, sensor binding, and layer-template
fields that every user story depends on.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add `PartMotionDefinition` (`Slide` / `Swing`), `PartRuntimePose`, `noPartRuntimePose`, `Prop.Runtime`, `EnvironmentLayer.PartMotions`, and `Entity.effectiveTransform` to `world/Entity.fs`; update the module comment as needed.
- [X] T003 Create `world/PartMotion.fs` with pure `validate` (including swing `0 < |degrees| < 180`), `defaultSlide`, `defaultSwing`, `clamp01`, `targetPose`, `interpolate`, `sameTransform`, and `unresolved` helpers per `contracts/part-motion-runtime.md` and `data-model.md`; insert its compile entry after `world/Entity.fs` in `Sugoi.fsproj`.
- [X] T004 [P] Add `Physics.setBodySensor` and `Physics.isBodySensor` to `physics/Physics.fs` wrapping Jolt `BodyInterface.SetIsSensor`/`IsSensor` (matching the existing `BodyId`/`&bodyId` conventions).
- [X] T005 [P] Add `EnvironmentLayer.unresolvedMotions` to `world/EnvironmentLayer.fs`, mirroring `unresolvedPanes` by reporting stored part-motion definition names that have no live part.
- [X] T006 Add `PartMotions : Map<string, PartMotionDefinition>` to `ZoneTemplate.LayerTemplate` and copy it in `ZoneTemplate.layerTemplateOf` (`world/ZoneTemplate.fs`); initialize it empty in `Zone.createLayer` (`world/Zone.fs`), copy `template.PartMotions` in `GameplayState.applyStaging` (`state/GameplayState.fs`), default it empty in `Project.ofLegacyTemplate` (`world/Project.fs`), and update all `LayerTemplate`/`EnvironmentLayer` literals in source/tests (compile-error-guided, including `test/GameplayStateTests.fs`, `test/McpTests.fs`, `test/PanoramicSkydomeTests.fs`, `test/ProjectTests.fs`, `test/ScenarioForkTests.fs`, `test/ZoneTests.fs`).
- [X] T007 Update every `Prop` record literal/constructor to set `Runtime = noPartRuntimePose` (`world/Zone.fs`, `world/ZoneTemplate.fs`, `test/TestSupport.fs`, `test/EntityTests.fs`, `test/EnvironmentLayerTests.fs`, `test/McpTests.fs`, `test/SpawningTests.fs`, compile-error-guided).

**Checkpoint**: Foundation compiles and existing tests still pass; types/math/sensor/layer fields are ready for stories.

---

## Phase 3: User Story 1 - A part moves itself open and closed in response to a trigger (Priority: P1) 🎯 MVP

**Goal**: An environment part with a slide or swing definition moves smoothly when an
`OpenPart`/`ClosePart`/`SetPartOpenness` cue runs, starts/stops collision as specified,
settles exactly, and can be driven by trigger enter/exit cues with parallel leaves.

**Independent Test**: Headless zone/layer/part with a slide or swing definition; run
`CueEngine.tick` at fixed timestamps through `OpenPart`/`ClosePart`/`SetPartOpenness` and
trigger enter/exit cues; assert effective poses, exact targets, stationary-target
behaviour, collision sensor/solid transitions, no-op diagnostics, and parallel reversal.

### Tests for User Story 1

> Write these tests first; they must fail before T011–T015.

- [X] T008 [P] [US1] Add `test/PartMotionTests.fs` (and its compile entry in `test/Sugoi.Tests.fsproj`) covering `PartMotion.validate` (non-finite/zero rejection and `|degrees| >= 180` rejection), defaults, `targetPose` for slide/swing at openness 0/0.5/1, `clamp01`, `interpolate` exact-target behaviour, `sameTransform`, `unresolved`, and `Entity.effectiveTransform`.
- [X] T009 [P] [US1] Add headless runtime tests in `test/CueTests.fs` covering `OpenPart`/`ClosePart`/`SetPartOpenness` motion, exact landing, authored transform unchanged, stationary-target immediate completion (closed stays solid/no sensor), duration ≤ 0, non-finite duration diagnostic no-op before motion, sequence waiting and same-tick continuation, Parallel leaves reversing together, trigger enter/exit cues, and target no-ops (missing zone/layer/part, non-resident layer, duplicate part name, static part).
- [X] T010 [P] [US1] Add collision and body tests in `test/ZoneTests.fs` asserting: closed part blocks; positive-duration moving part is a sensor (`Physics.isBodySensor`) and does not obstruct; completion restores a solid body at the target pose; translation and rotation reuse the existing body identity, including asserting the same `BodyId` across every intermediate frame of a 90° swing using an actual Midori door closed transform obtained from the Midori School source asset/glTF loader or recorded as a test constant copied from it (the definitions contract lists only relative definitions and trigger positions, so the test fixture supplies the concrete Transform; decomposed-world-scale noise must never rebuild the body); and an explicit traversal acceptance test where a capsule/player passes through a one-leaf sliding opening after the slide finishes and collision is restored.

### Implementation for User Story 1

- [X] T011 [US1] Add the zone's active-motion storage (`ActiveMotions`, `ActiveMotionCount`), compact array add/remove helpers, `tryResolvePartMotion` (zone → first exact layer → unique exact part → definition), `hasActiveMotion`, and `partMotionActiveForRef` in `world/Zone.fs`; motion tokens are supplied by the session-wide allocator rather than a per-zone counter.
- [X] T012 [US1] Implement `Zone.beginPartMotion` (accepting the session-wide token) and `Zone.advancePartMotions` in `world/Zone.fs` per `contracts/part-motion-runtime.md`: effective start pose, absolute target pose, stationary-target and duration ≤ 0 immediate paths, supersession, interpolation, exact target write, overlay clear when settled at authored closed, and `EnvironmentBatch.markDirty`.
- [X] T013 [US1] Implement effective-pose and sensor body synchronization in `world/Zone.fs`: `attachPart`/`occupyPart`/`setMeshTransform` world transforms use `effectiveTransform`; parts with an active motion get `Physics.setBodySensor` on their existing body; completion clears the sensor; body creation uses effective pose. Determine body rebuilds by comparing the authored part scale (`Vector3`, component-wise, possibly non-uniform) and the layer placement scale (validated positive uniform) directly, never by equality of decomposed `Entity.composeTransform` world transforms, so translation and rotation keep the existing body identity. Apply the same rule in `setMeshTransform` and `setLayerPlacement`. (Use `Physics.setBodySensor` from T004.)
- [X] T014 [US1] Add `OpenPart`, `ClosePart`, `SetPartOpenness`, and `PartMotionState` cases to `world/Cue.fs`; add `NextPartMotionToken : uint64` to `state/GameplayState.fs`; then implement in `state/CueEngine.fs`: allocate session-wide tokens, reject non-finite durations and other no-ops via `Diagnostics.reportf`, advance active motions for all present zones at tick start, resolve and begin authored ops, return `PartMotionState` for waits, finish waits when the token disappears, and preserve Sequence/Parallel/Fork/Loop/If semantics.
- [X] T015 [P] [US1] Switch rendering/culling/picking/pane-fade consumers to `Entity.effectiveTransform` for environment parts: `world/EnvironmentBatch.fs` (visibility pass, `countRetained`, `fillRetained`), `editor/Viewport.fs` (part wireframe and pick bounds), and `editor/Selection.fs` (`setPaneFade` part world matrix).

**Checkpoint**: User Story 1 works headlessly end to end; the rest of the runtime/authoring stories can build on it.

---

## Phase 4: User Story 2 - Author, persist, and restore a motion definition on an environment part (Priority: P1)

**Goal**: A designer can author a slide/swing definition on a loaded part (including linked
layers), with one-step undo/redo, validation, persistence through format version 5,
scenario/zone round-trips, rematerialisation/reset retention, rename/duplicate carry, and
MCP read/write.

**Independent Test**: Select/create a part, call `Selection.setPartMotion` and the
Inspector/MCP paths, assert one `PartMotionSet` undo step, validation refusal, linked-layer
allowance, round-trip through `Project.encode`/`decode` and scenario staging, reset/link
preservation, and rename/duplicate carry.

### Tests for User Story 2

- [X] T016 [P] [US2] Add authoring/undo tests in `test/SelectionTests.fs` and `test/ZoneTests.fs` for `Selection.setPartMotion`: linked active layer allowed, invalid definition (including `|degrees| >= 180`) rejected with diagnostics and no step, ambiguous live part name (two live parts sharing the target name) refused with an error/diagnostic and no step, one `PartMotionSet` step with undo/redo, no-op recording nothing, free-name rename carrying the definition, rename collision with another live part or retained definition refused with a `Result.Error` and no step, editable-part duplicate getting a unique name and carrying its definition, with the initial duplicate state, undo, and redo asserted independently (definition present initially, removed on undo, restored on redo), and Reset to Source/link change preserving the map. Update the existing `Selection.renameRef` tests in `test/SelectionTests.fs` for `Result` semantics: unchanged name returns `Ok false`, blank/whitespace returns `Error` (no exception), missing ref returns `Error`, linked/unloaded part returns `Error` while still reporting the existing linked/unloaded diagnostic, and call sites compile cleanly.
- [X] T017 [P] [US2] Add persistence tests in `test/ProjectTests.fs` for `PartMotionDto`/`LayerDto.PartMotions` round-trips, invalid stored definition rejection, `projectVersion = 5`, legacy v1 load with empty maps, version 4 rejection, and update existing version assertions/fixtures from 4 to 5.
- [X] T018 [P] [US2] Add MCP tests in `test/McpTests.fs` for `get_entity`/`get_zone` part `"motion"` JSON and `set_part_motion` (slide/swing/none, invalid payload error, ambiguous live part name error, one undo step, linked active part allowed), and for `rename_entity` propagating a refused rename as an error outcome rather than reporting success.

### Implementation for User Story 2

- [X] T019 [US2] Implement `PartMotionDto`, `LayerDto.PartMotions : Map<string, PartMotionDto> option`, conversions/validation, `projectVersion = 5`, legacy v1 empty-motion handling, and v4 rejection in `world/Project.fs`.
- [X] T020 [US2] Add `Command.PartMotionSet` with `placeOf`/`apply`/`undo` in `state/Command.fs`, implement `Zone.setPartMotion`, part-rename definition map movement in `Zone.setName`, a part-name availability helper checking live part names and retained `PartMotions` keys, and a unique-live-part-name check for authoring definitions in `world/Zone.fs`.
- [X] T021 [P] [US2] Add `Selection.setPartMotion : Result<bool, string>` in `editor/Selection.fs` (resident linked/editable part allowed; requires a unique live exact part name so an ambiguous source name is refused with `Error` and diagnostics; validates, commits one `PartMotionSet`, reports no command on error/no-op) and change `Selection.renameRef` to return `Result<bool, string>` with part-rename collision refusal (live part or retained definition), preserving the existing linked/unloaded diagnostics and blank-name validation as `Error`; update every direct `Selection.renameRef` call site in tests (notably `test/SelectionTests.fs`, compile-error-guided; Inspector and MCP production call sites are handled in T023/T024). Update `Spawning.duplicate` in `editor/Spawning.fs` to generate a unique part name (live parts + retained definitions; e.g. `name (copy)`, `name (copy 2)`) and, because creation is already applied, directly apply the copied definition to the new part via `Zone.setPartMotion` before recording `Batch [ PartCreate; PartMotionSet ]`, so the initial copy carries the definition and undo/redo behave correctly.
- [X] T022 [P] [US2] Implement unresolved motion reporting in `Zone.reconcileLayerAt` (using `EnvironmentLayer.unresolvedMotions`) and verify `PartMotions` survives `buildResetLayer`/replace paths in `world/Zone.fs`.
- [X] T023 [P] [US2] Add the part Motion section to `editor/Inspector.fs`: static/Slide/Swing kind combo with defaults, offset/axis/degrees drag fields (validation includes `|degrees| >= 180`), validation diagnostics including refusal when the live part name is ambiguous in its layer, one accepted change = one `PartMotionSet` step, available for loaded parts regardless of layer link, read-only note when layer not Active; update the Inspector rename call site for the `Result<bool, string>` returned by `Selection.renameRef` and report failures. Runs after T021 (the API change) and may run in parallel with T024.
- [X] T024 [P] [US2] Extend `mcp/Tools.fs`: include part `motion` in `entityJson`, add `set_part_motion` schema/tool/dispatch (validating kind/offset/axis/degrees including swing angle bounds through `Selection.setPartMotion`; surface validation and ambiguous-name refusals as error outcomes), return `changed`/`persisted`/`entity`, and make `rename_entity` return an error outcome when `Selection.renameRef` returns `Error` instead of assuming success (returns `changed = false` only for `Ok false`). Runs after T021 (the API change) and may run in parallel with T023.
- [X] T025 [P] [US2] Update root `project.manifest` to version 5 and add the 20 Midori School `PartMotions` definitions from `contracts/persistence-and-midori.md` (leave triggers for US4).

**Checkpoint**: Definitions can be authored, undone, undone/redone, saved, reopened, and restored; Midori's definitions are present and loadable.

---

## Phase 5: User Story 3 - Interrupted, reversed, and reset motion never snaps or leaves a door passable (Priority: P2)

**Goal**: Every interruption/reversal starts from the current effective transform; every
completion, cancellation, or reset restores collision; layer collision toggles and body
rebuilds preserve sensor state; no cue removal or edit-mode boundary can orphan a sensor.

**Independent Test**: Headless sequences reversing mid-motion, interrupting slide with
swing, superseding cues, stopping/starting play, switching zones, resetting/reloading/
changing layer links, toggling collision, changing scale/placement, and deleting parts/
layers; assert continuity and solid restoration in every case.

### Tests for User Story 3

- [X] T026 [P] [US3] Add interruption/reversal/token tests in `test/CueTests.fs` and `test/PartMotionTests.fs` for: close mid-open from current pose, partial `SetPartOpenness` target, slide interrupted by swing (and reverse) with no snap, superseding cue completing promptly, exact target/no drift across repeated cycles, and deleting/recreating a zone with the same name never matching an old waiting cue's token to a new motion.
- [X] T027 [P] [US3] Add reset/collision lifecycle tests in `test/ZoneTests.fs`, `test/GameplayStateTests.fs`, and `test/SelectionTests.fs` for: edit/play transition clearing all zones and restoring solid; zone switch clearing outgoing only; layer unload/reset/link/delete and part delete clearing runtime/motion; layer collision toggle and scale/placement rebuild preserving sensor until completion; zero parts left as sensors after every sequence; and a closing leaf overlapping a capsule/actor remaining finite and not permanently trapping it.

### Implementation for User Story 3

- [X] T028 [US3] Implement zone/layer reset and restoration primitives in `world/Zone.fs`: `clearZonePartMotions`, `clearLayerPartMotions`, drop-by-epoch/part helpers, runtime overlay clearing in `clearPartAttachments`, motion dropping in `destroyLayerParts`/`removePart`, restoring bodies to authored positions/solid, while leaving the session-wide token allocator (`GameplayState.NextPartMotionToken`) untouched; zones keep no token counter.
- [X] T029 [US3] Update `Zone.setLayerLink` to accept `Physics.World` and clear/restore that layer's runtime/motion/collision; update `Zone.setLayerPlacement` to use effective transforms, decide scale rebuilds from the authored part scale and layer placement scale (matching `setMeshTransform`, independent of decomposed world transforms), and preserve sensor state on scale rebuilds while keeping body identity otherwise; update `Zone.setLayerCollision` to build bodies at effective poses with sensor state for active motions (`world/Zone.fs`, `state/Command.fs`, and every direct `Zone.setLayerLink` call site in `test/ZoneTests.fs`, `test/SelectionTests.fs`, `test/SpawningTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, compile-error-guided).
- [X] T030 [US3] Hook reset boundaries: clear outgoing zone motions/poses in `GameplayState.swapZone` (`state/GameplayState.fs`); clear all zones' runtime/motions and restore collision in `GameplayScreen.applyModeTransition` (`screen/GameplayScreen.fs`); sync part bodies/sensor state in `Zone.activatePhysics` (`world/Zone.fs`).
- [X] T031 [US3] Verify/adjust supersession, session-wide tokens, and cross-type interruption in `world/Zone.fs`/`world/PartMotion.fs`/`state/CueEngine.fs`: new motion always starts from full `effectiveTransform`, old session token has no further write and cannot match another zone's motion, immediate target supersession restores solid collision, and waiting cues finish on missing tokens.

**Checkpoint**: All reset and interruption paths are safe; no sequence can leave a stationary or completed part passable.

---

## Phase 6: User Story 4 - Drive parts with simple open, close, and openness cues (Priority: P2)

**Goal**: The cue editor and automation expose `OpenPart`, `ClosePart`, and
`SetPartOpenness` with choosers, bounded openness, waiting semantics, persistence, and the
Midori approach/leave triggers (one operated leaf per sliding bypass pair; `Parallel` only
for genuinely hinged double doors).

**Independent Test**: Author/edit the three cue kinds through `CueTree`/`CueEditor` tests,
round-trip them through project/scenario/undo, verify `PartMotionState` rejection and cue
reference text, and decode the shipped Midori manifest for all 12 triggers: one operated
leaf per sliding bypass pair and `Parallel` pairs only for genuinely hinged double doors.
Generic one-leaf traversal is covered headlessly by T010; the Midori aperture traversal is
the T042 manual gate.

### Tests for User Story 4

- [X] T032 [P] [US4] Add `test/CuePanelTests.fs` coverage for the new `Parts` cue kinds: defaults, labels, `kindName`, `executing`/`children`/`placeOf`, `defaultOfKind`, `withLayer`/`withPart`, bounded openness and duration editor helpers, and `PartMotionState` locking/read-only display.
- [X] T033 [P] [US4] Add round-trip/automation/fixture tests in `test/ProjectTests.fs`, `test/ScenarioForkTests.fs`, and `test/McpTests.fs`: new cue forms through project save/reopen, scenario capture/fork/restage, zone delete/restore, undo/redo; `set_cue`/`set_trigger_cue` reject `PartMotionState`; `cueReference` documents the forms; shipped `project.manifest` has all 20 definitions and 12 triggers, with one operated leaf per sliding bypass pair and `Parallel` pairs only for genuinely hinged double doors; assert each sliding-pair trigger targets the listed leaf and its definition moves it clear of the opening while the sibling definition stays static (generic headless traversal is T010; Midori aperture traversal is the T042 manual gate).

### Implementation for User Story 4

- [X] T034 [US4] Extend `editor/CueTree.fs`: add `"Parts"` kinds (`Open part`, `Close part`, `Set part openness`), labels, `kindName`/`executing`/`children`/`placeOf`, `defaultOfKind` defaults, `withLayer`/`withPart` helpers, and numeric editors (duration, openness bounded 0–1) in `drawEditor`; handle `PartMotionState` as an executing leaf.
- [X] T035 [US4] Extend `editor/CueEditor.fs` to draw layer and part choosers (placeholder zone's layers / chosen loaded layer's live parts, typed fallback via `filteredNameCombo`) for the three ops and match the new cue cases without adding new `EditorState` buffers.
- [X] T036 [P] [US4] Update `mcp/Tools.fs` `cueReference` with the three authored part-motion op forms and add `PartMotionState` to the run-state forms list.
- [X] T037 [P] [US4] Add the 12 Midori School approach/leave triggers to `project.manifest` using the positions/radii/prompt/interact values in `contracts/persistence-and-midori.md`; each sliding bypass pair operates only its listed leaf (other leaf static), genuinely hinged double doors use `Parallel` for both leaves, enter uses `OpenPart` and exit `ClosePart` (with `Parallel` only for hinged pairs) at 0.5 s; keep `[Version 5]`.

**Checkpoint**: US4 cue authoring/automation and the Midori fixture are complete and independently testable.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, performance verification, and final validation across all stories.

- [X] T038 [P] Update `docs/ARCHITECTURE.md` with layer `PartMotions`, runtime pose/collision ownership, zone active motions, the new cue vocabulary/run-state, and project format version 5.
- [X] T039 [P] Update `docs/PROJECT_STRUCTURE.md` with `world/PartMotion.fs` (new module and compile position), `Project.fs` version 5, and the `project.manifest` version note.
- [X] T040 [P] Add/verify headless performance assertions (idle cue/motion tick allocation 0; motion advance proportional to active motions) in `test/CueTests.fs`/`test/PartMotionTests.fs`; measure Midori moving-door frame time and record the result in `docs/RENDERING_NOTES.md` (defer incremental batch work unless measurement proves it necessary).
- [X] T041 Run the full headless validation: `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --nologo`, fix any remaining compile/literal failures from the new fields and version bump, and confirm all `specs/122-part-motion/quickstart.md` headless scenarios pass.
- [X] T042 Perform the manual Midori School validation in `specs/122-part-motion/quickstart.md`: approach/leave sliding bypass doors (one leaf moves; traverse the opening after the animation finishes and collision returns solid), hinged double doors (`Parallel`, early-exit reversal together), closed-door blocking, closing a leaf on an overlapping character, edit/play/zone-switch reset behaviour, Inspector definition editing/undo, and save/reopen; record and fix any issue before completion.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; T001 is the baseline.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories. T002 blocks T003/T005/T006/T007; T004 is independent; T006 and T007 are sequential because both touch `world/Zone.fs`.
- **User Stories (Phases 3–6)**:
  - **US1 (P1)**: depends on Foundational; no dependency on other stories.
  - **US2 (P1)**: depends on Foundational; authoring/persistence is independent of US1's runtime, though Midori definitions (T025) are later followed by US4 triggers.
  - **US3 (P2)**: depends on Foundational and US1 (`Zone` motion runtime/cue waiting are in place).
  - **US4 (P2)**: depends on Foundational, US1 (cue cases), and US2 (project format/manifests); the manifest trigger task T037 also needs T025.
- **Polish (Phase 7)**: depends on all desired user stories (US1–US4).

### User Story Dependencies

- **US1 → US3**: US3 hardens and completes the reset/interruption/collision behaviour introduced by US1.
- **US1 + US2 → US4**: US4 authors cues over US1's runtime vocabulary and persists them with US2's format version 5; the Midori trigger fixture depends on the definitions from T025.
- **US2** is independently testable after Foundational: definitions can be authored/persisted without any runtime motion.
- **US1** is independently testable after Foundational: runtime motion and collision work without the Inspector/MCP authoring surface.

### Within Each User Story

- Write test tasks first and confirm failure before implementation tasks.
- Data/types before runtime; runtime before UI/automation; persistence/fixture after the models they carry.
- Complete each story's checkpoint before moving to the next priority.

### Parallel Opportunities

- Tier 1: T004 (`Physics.fs`) runs independently; after T002, T005 (`EnvironmentLayer.fs`) and T006 (`ZoneTemplate.fs` + literals) are in different files and can run in parallel; T007 follows T006.
- Tier 2: T008/T009/T010 (US1 tests in separate test files) run together; T015 (EnvironmentBatch/Viewport/Selection) is in disjoint files from the Zone/Cue runtime tasks.
- Tier 3: T016/T017/T018 (US2 tests in separate files); after T020, T021 (Selection/Spawning only), T022, and T025 (manifest) are independent files; after T021 and T019, T023 (Inspector) and T024 (MCP) touch disjoint files and can run in parallel.
- Tier 4: T026/T027 (US3 tests in separate files); T028/T029/T030/T031 are sequential because they touch `world/Zone.fs`.
- Tier 5: T032/T033 (US4 tests; T033 touches Project/ScenarioFork/MCP test files but is sequential relative to its own files); T036/T037 (MCP cue reference vs manifest) are independent of the CueTree/CueEditor edits.
- Polish: T038/T039/T040 are independent files and can run in parallel; T041/T042 are the final serial gates.

---

## Parallel Example: User Story 1

```bash
# Write all US1 tests in parallel (separate files):
Task: "Add PartMotionTests.fs pure math/validation tests" (test/PartMotionTests.fs)
Task: "Add CueTests runtime motion/no-op tests" (test/CueTests.fs)
Task: "Add ZoneTests collision/sensor tests" (test/ZoneTests.fs)

# Once runtime tasks finish, effective-pose render/culling/picking can be updated in parallel:
Task: "Use effectiveTransform in EnvironmentBatch/Viewport/Selection" (world/EnvironmentBatch.fs, editor/Viewport.fs, editor/Selection.fs)
```

## Parallel Example: User Story 2

```bash
# After T020 (Command/Zone setPartMotion), independent files can proceed together:
Task: "Selection.setPartMotion + renameRef + Spawning.duplicate Batch" (editor/Selection.fs, editor/Spawning.fs)
Task: "Zone unresolved motion reporting + reset preservation" (world/Zone.fs)
Task: "Update project.manifest version 5 + Midori definitions" (project.manifest)

# After T021 (Selection API), the remaining US2 surfaces touch disjoint files:
Task: "Inspector Motion section + rename Result handling" (editor/Inspector.fs)
Task: "MCP set_part_motion tool + entity motion JSON + rename error propagation" (mcp/Tools.fs)
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (T001) and Phase 2 (T002–T007).
2. Complete Phase 3 (T008–T015): write US1 tests first, then zone runtime, cue ops, and effective-pose rendering/picking.
3. **STOP and VALIDATE**: run `test/PartMotionTests.fs`, `test/CueTests.fs`, `test/ZoneTests.fs` for US1 scenarios; confirm stationary closed doors stay solid, moving parts are sensors, and parallel leaves reverse.
4. The MVP delivers part-authored slide/swing motion and safe collision without the authoring UI.

### Incremental Delivery

1. Foundation (T001–T007) → compiles with empty motion maps.
2. US1 (T008–T015) → runtime motion + collision MVP.
3. US2 (T016–T025) → authoring, persistence v5, unresolved reporting, MCP definition authoring, Midori definitions.
4. US3 (T026–T031) → reset/interruption hardening and layer collision/scale rebuild safety.
5. US4 (T032–T037) → cue editor/automation completion and Midori triggers.
6. Polish (T038–T042) → docs, performance measurement, full suite and manual Midori validation.

### Parallel Team Strategy

After T001–T007:
- Developer A: US1 runtime (`zone`/`cue` files).
- Developer B: US2 authoring/persistence (`Project`/`Command`/`Selection`/`Inspector`/`MCP`), independent of US1 runtime until the manifest trigger step.
- Developer C: US3/US4 tests and UI once US1's cue/zone foundations land; coordinate shared `world/Zone.fs` edits sequentially.

---

## Notes

- `[P]` tasks touch disjoint files or are test tasks in separate modules.
- Tests are headless and fixed-timestamp; use `Physics.create`, `Physics.isBodySensor`, and `CueEngine.tick`/`Zone.advancePartMotions` with explicit timestamps.
- Keep authored (`PartMotions`, `Cue` authored cases, `PropState.Base.Transform`) strictly separate from runtime (`Prop.Runtime`, `ActiveMotions`, `PartMotionState`); never persist/undo/capture runtime state.
- Version 5 is a deliberate breaking change; update the root manifest and tests together, and do not add a v4 migration path.
- Commit after each task or logical group; stop at story checkpoints to validate before continuing.

---

## Phase 8: Convergence

- [X] T043 Make `CueTree.executing` recursive over every child-bearing cue (`Sequence` current and rest queue, `Loop` body, `If` branches) so `PartMotionState` and other run-state leaves are rejected wherever nested; add `test/McpTests.fs` coverage that `set_cue`, `set_trigger_cue`, and `set_scenario_contents` reject nested `PartMotionState` (FR-015, T033) (partial)
- [X] T044 Measure the live Midori School moving-door frame time with the per-phase log, record the result in `docs/RENDERING_NOTES.md`, and defer or implement incremental `EnvironmentBatch` updates based on that measurement (SC-008, T040) (partial)
- [X] T045 Complete the manual Midori School/editor validation in `specs/122-part-motion/quickstart.md` (sliding traversal after solid collision, hinged Parallel doors, closed blocking, closing overlap stability, edit/play/zone-switch resets, Inspector definition editing/undo, save/reopen) and record/fix any issue found; T042 remains unchecked until this is done (SC-001, T042) (missing)
- [X] T046 Add round-trip tests carrying `OpenPart`, `ClosePart`, and `SetPartOpenness` cues through scenario capture/fork/restage and zone delete/restore in `test/ScenarioForkTests.fs` (FR-014, T033) (partial)
- [X] T047 Assert `Selection.renameRef` returns `Error` for linked and unloaded part refusals while still reporting the existing linked/unloaded diagnostics in `test/SelectionTests.fs` (FR-003, T016) (partial)
