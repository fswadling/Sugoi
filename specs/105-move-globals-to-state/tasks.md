---
description: "Task list for Move Module Globals into Owned State"
---

# Tasks: Move Module Globals into Owned State

**Input**: Design documents from `/specs/105-move-globals-to-state/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/state-ownership.md, quickstart.md

**Tests**: Tests are OPTIONAL and are included here only where the specification requires adapting/adding existing tests (`ProjectTests`, `GameplayStateTests`) for store and per-state isolation. Behaviour is otherwise unchanged, so no TDD-first behavioural suite is prescribed beyond the existing headless suites and the checkpoint builds. No source-scanning test is added (clarification); the ownership rule is verified by a one-time audit (T034).

**Organization**: Tasks are grouped by user story (US1 P1, US2 P2, US3 P3, US4 P3) so each story is independently completable and testable.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: Which user story this task belongs to (US1, US2, US3, US4)
- Setup, foundational and polish tasks carry no story label
- Exact file paths are included in every description

## Path Conventions

- Single F# project at the repository root: sources in `core/`, `physics/`, `render/`, `audio/`, `world/`,
  `state/`, `editor/`, `screen/`, plus `Shell.fs`/`Program.fs`; tests in `test/`; docs in `docs/`;
  the compile list is `Sugoi.fsproj`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the baseline and the compile-order insertion point before editing.

- [X] T001 Confirm the baseline in `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj`: `dotnet build` is warning-free and `dotnet test` is green before any edit.
- [X] T002 Confirm in `Sugoi.fsproj` and `state/EditorState.fs` that `world/Project.fs`, `render/Gpu.fs`, `render/Texture.fs`, `render/DebugOverlay.fs` compile before the states that will reference them, that `state/CueView.fs` can be inserted immediately before `state/EditorState.fs` with no cycle, and that `state/SharedState.fs` needs no change (FR-010).

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: None. Each story phase is independently landable; US2 and US3 do not depend on US1, and US1's only shared prerequisite (`state/CueView.fs`) is created inside its own phase.

**Checkpoint**: Foundation ready — proceed to US1 (or any story phase).

---

## Phase 3: User Story 1 - Gameplay screen and editor state owns its caches (Priority: P1) 🎯 MVP

**Goal**: Move the pinned-environment cache, the Inspector readout/scheduled caches and the Cue tree row cache off module scope onto `GameplayState`/`EditorState`, with the `Row` type and cache moved to `state/CueView.fs`.

**Independent Test**: Build and run the existing `CueTests`, `CuePanelTests` and `MusicCueTests`; construct two `GameplayState`/`EditorState` values and confirm their caches are distinct; confirm no module-level mutable remains in `editor/Inspector.fs`, `editor/CueTree.fs` or `screen/GameplayScreen.fs`.

### Implementation for User Story 1

- [X] T003 [P] [US1] Create new module `state/CueView.fs`: move the `[<Struct>]` `Row` record verbatim from `editor/CueTree.fs`; add `type Cache = Dictionary<string, Cue * Row list>` and `createCache () : Cache`; `open System.Collections.Generic` and `open Cue`.
- [X] T004 [US1] Insert `<Compile Include="state/CueView.fs" />` immediately before `state/EditorState.fs` in `Sugoi.fsproj` (depends on T003).
- [X] T005 [P] [US1] In `state/GameplayState.fs`, add `mutable PinnedEnvironment : string voption` to `GameplayState` and initialise it to `ValueNone` in `create`.
- [X] T006 [US1] In `screen/GameplayScreen.fs`, delete the module-level `lastPinned` and read/write `state.PinnedEnvironment` in `update` (depends on T005).
- [X] T007 [US1] In `editor/CueTree.fs`, delete the `Row` definition and `rowsCache`; `open CueView`; make private `rowsFor` and public `drawTree` take a `CueView.Cache` parameter and read/write it (depends on T003, T004).
- [X] T008 [US1] In `editor/CueEditor.fs`, pass `state.Editor.CueRows` to `CueTree.drawTree` in `drawCue` (both Cue panel and trigger inline editor go through it) (depends on T007, T009).
- [X] T009 [US1] In `state/EditorState.fs`, add `mutable TransformCache : Transform voption`, `mutable TransformText : string * string * string`, `mutable ScheduledRef : EntityRef option`, and `CueRows : CueView.Cache`; initialise them in `create` (`ValueNone`, `("", "", "")`, `None`, `CueView.createCache ()`) (depends on T004).
- [X] T010 [US1] In `editor/Inspector.fs`, delete the module-level `transformCache`, `transformText` and `scheduledRef`; make `transformLines` read/write `state.Editor`'s transform fields; change `drawAvailability` to take the current marker and return the next marker (avoid capturing a byref in its local commit closure) and have both call sites write the marker back to `state.Editor` (depends on T009).
- [X] T011 [US1] Checkpoint in `Sugoi.fsproj`, `test/CueTests.fs`, `test/CuePanelTests.fs`, `test/MusicCueTests.fs` and `test/GameplayStateTests.fs`: build and run the cue suites; confirm the panels compile and behave as before; add a focused headless assertion that two `GameplayState.create`/`EditorState.create` values have distinct `CueRows`, transform/scheduled state, `PinnedEnvironment` and `Project` store; confirm no module-level mutable remains in the US1 files.

**Checkpoint**: User Story 1 is complete — the gameplay/editor caches are owned by state and the existing cue panels still pass.

---

## Phase 4: User Story 2 - Project persistence and watch state belongs to the gameplay state (Priority: P2)

**Goal**: Move the six `Project.fs` persistence/watch fields into a reference-typed `Project.Store` on `GameplayState.Project`, passed explicitly to the project functions.

**Independent Test**: Run `ProjectTests` with explicit stores; confirm write-on-change, retry interval, own-write recognition, external reload, damaged/deleted-file handling and two-store isolation all behave as before.

### Implementation for User Story 2

- [X] T012 [P] [US2] In `world/Project.fs`, add `type Store` (mutable `LastWritten`, `LastAttempted`, `LastText`, `Accumulator`, `WriteFailed`, `RetryAccumulator`) and `createStore ()` (same initial `Registry` reference for `LastWritten`/`LastAttempted`); delete the six module-level mutables; change `load`, `persist`, `persistFrame` and `pollExternal` to take the `Store`; leave `loadFrom`, `saveTo`, `pollEnabled` and the encode/decode functions unchanged.
- [X] T013 [US2] In `state/GameplayState.fs`, add `Project : Project.Store` and initialise it with `Project.createStore ()` in `create` (depends on T012).
- [X] T014 [US2] In `screen/ScreenManager.fs`, make `init` call `Project.load gameplay.Project` to seed `gameplay.Scenarios` (depends on T013).
- [X] T015 [US2] In `screen/GameplayScreen.fs`, pass `state.Project` to `Project.persistFrame` and `Project.pollExternal` in `update` (depends on T013).
- [X] T016 [US2] In `test/ProjectTests.fs`, construct a local `Project.Store` per watch/persist test and pass it to `load`/`persist`/`persistFrame`/`pollExternal`; keep `loadFrom`/`saveTo`/`pollEnabled` calls unchanged; add a focused assertion that two stores do not affect each other and that a copied `GameplayState` shares its store reference (depends on T012).
- [X] T017 [US2] Checkpoint in `Sugoi.fsproj` and `test/ProjectTests.fs`: build and run the project tests; confirm the persistence, retry, reload and isolation behaviours are unchanged.

**Checkpoint**: User Story 2 is complete — the project watch state lives on `GameplayState.Project` and its tests pass.

---

## Phase 5: User Story 3 - Engine-level overlay and load-timing state is owned (Priority: P3)

**Goal**: Move the debug overlay cache to `ScreenManager.Overlay`, move GPU/texture timing to a per-load `LoadTiming` on the asset cursor, and make the native image preload an explicit startup call.

**Independent Test**: Build and run the existing suite; run the overlay walkthrough; run an asset load with `FFS_LOAD_TIMING=1` and confirm a fresh per-load timing line with no carry-over; start the app and decode an image with the native preload initialised.

### Implementation for User Story 3

- [X] T018 [P] [US3] In `render/DebugOverlay.fs`, replace the seven module-level mutables with `type State` (mutable `Escalated`, `CachedFps`, `FpsLine`, `CachedErrors`, `ErrorLine`, `CachedReports`, `ReportRows`), `createState () : State`, and `draw (state: State) (fps: float)` mutating the state's fields.
- [X] T019 [US3] In `screen/ScreenManager.fs`, add `Overlay : DebugOverlay.State` to `ScreenManager` and initialise it with `DebugOverlay.createState ()` in `init` (depends on T018).
- [X] T020 [US3] In `Shell.fs`, call `DebugOverlay.draw manager.Overlay fps` in the frame loop (depends on T019).
- [X] T021 [P] [US3] In `render/Gpu.fs`, add `createUploadStats ()`; remove the module-level `stats`, `resetUploadStats` and `uploadStats`; add `Stats : UploadStats option` to `UploadBatch`; add a `UploadStats option` parameter to `beginUpload`, `createBuffer`, `uploadBufferOnce` and `createStorageBuffer`; make `beginUpload` store `Stats = stats`, `createStorageBuffer` thread its stats into `createBuffer`/`uploadBufferOnce`, and `reserve`/`write`/`submit`/`releaseStaging` update `batch.Stats` when `Some` and do no timing work otherwise.
- [X] T022 [P] [US3] In `render/Texture.fs`, add `createLoadStats ()`; remove the module-level `stats`, `resetLoadStats` and `loadStats`; add a `TextureLoadStats option` parameter to `createFromDecoded`; replace `preloadImageDep` with `initNative : unit -> unit` and remove `do preloadImageDep.Value` from `decode`.
- [X] T023 [P] [US3] In `render/StaticMesh.fs`, pass `batch.Stats` to the two `createBuffer` calls (the batch is already threaded through the function) (depends on T021).
- [X] T024 [P] [US3] In `render/Mesh.fs`, add a `Gpu.UploadStats option` parameter to `create` and pass it to the two `createBuffer` calls and the two `uploadBufferOnce` calls; the caller in `world/Assets.fs` is changed in T028 (depends on T021).
- [X] T025 [P] [US3] In `render/Skydome.fs`, pass `None` for the new stats parameter of `createBuffer` and `beginUpload` (depends on T021).
- [X] T026 [P] [US3] In `render/Ui.fs`, pass `None` for the new stats parameter of the two `createBuffer` calls (depends on T021).
- [X] T027 [P] [US3] In `render/InstanceBuffer.fs`, pass `None` for the new stats parameter of `createBuffer` in `ensure` (depends on T021).
- [X] T028 [US3] In `world/Assets.fs`, add `type LoadTiming = { Upload : Gpu.UploadStats; Texture : Texture.TextureLoadStats }` and `Timing : LoadTiming` on `PendingUpload`; construct a fresh timing in `newCursor`; pass `Some timing.Upload` into the cursor's `beginUpload`; thread the texture stats through `materialFor`/`resolveMaterial`/`acquireTexture` to `Texture.createFromDecoded`; pass `None` on the eager `loadTexture`/`loadActorAsset`/`Mesh.create`/`Gpu.createStorageBuffer` paths; make `printLoad` take and read `cursor.Timing`; update `buildSync` and `pump` to pass it (depends on T021, T022, T024).
- [X] T029 [US3] In `Shell.fs`, call `Texture.initNative ()` once before `ScreenManager.init` (depends on T022).
- [X] T030 [US3] Checkpoint in `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj`: build and run the suite; confirm no module-level GPU/texture stats or preload lazy remains and the timing code compiles; the per-load timing line itself is validated on the device in T036.

**Checkpoint**: User Story 3 is complete — overlay, timing and preload are owned/initialised explicitly.

---

## Phase 6: User Story 4 - The exception and the boundary are documented (Priority: P3)

**Goal**: Record the ownership rule and the `Diagnostics` exception in code/docs, and finish with the one-time source audit.

### Implementation for User Story 4

- [X] T031 [P] [US4] In `core/Diagnostics.fs`, update the module header to state explicitly that the tally is the one deliberate process-global mutable sink, exempt from the state-ownership rule.
- [X] T032 [P] [US4] In `docs/ARCHITECTURE.md`, update §State management to state that module-level mutable state is owned by `GameplayState`/`EditorState`/`ScreenManager` (or the asset loader's per-load cursor), with `Diagnostics` as the documented exception.
- [X] T033 [P] [US4] In `docs/PROJECT_STRUCTURE.md`, add `state/CueView.fs` to the state layout/list and update the one-line descriptions for `EditorState.fs`, `GameplayState.fs`, `Project.fs`, `DebugOverlay.fs` and `Gpu.fs`/`Texture.fs` as needed.
- [X] T034 [US4] Run the one-time source audit from `specs/105-move-globals-to-state/quickstart.md` over `core/`, `physics/`, `render/`, `audio/`, `world/`, `state/`, `editor/`, `screen/`, `Shell.fs` and `Program.fs`; confirm the only module-level mutable state is `core/Diagnostics.fs`, `state/SharedState.fs` is unchanged, and the only new module is `state/CueView.fs` (record the result; no new test).

**Checkpoint**: User Story 4 is complete — code, docs and audit agree on the rule and the exception.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Final validation and cleanup across all stories.

- [X] T035 Run the full `dotnet build` on `Sugoi.fsproj` and `dotnet test` on `test/Sugoi.Tests.fsproj`; confirm warning-free and green with no device opened.
- [ ] T036 Run the manual/device validation scenarios in `specs/105-move-globals-to-state/quickstart.md` (Inspector readout, availability marker, cue panels, debug overlay, persistence, `FFS_LOAD_TIMING=1` per-load line, image preload).
- [X] T037 Review `world/Project.fs`, `render/Gpu.fs`, `render/Texture.fs`, `world/Assets.fs`, `state/EditorState.fs`, `state/GameplayState.fs` and `screen/ScreenManager.fs` for stale comments/APIs (old module-global names, `resetUploadStats`/`uploadStats`/`resetLoadStats`/`loadStats`, `rowsCache`) and remove them.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — start immediately.
- **Foundational (Phase 2)**: No blocking work; each story is independently landable.
- **User Stories (Phases 3–6)**: Proceed in priority order (US1 → US2 → US3 → US4). US2 and US3 are logically independent of US1, but their tasks share `state/GameplayState.fs`, `screen/GameplayScreen.fs`, `screen/ScreenManager.fs` and `Shell.fs`; run stories sequentially (or coordinate so no two edits touch a shared file concurrently) rather than editing those files in parallel.
- **Polish (Phase 7)**: Depends on all desired stories being complete.

### User Story Dependencies

- **US1 (P1)**: Self-contained; `state/CueView.fs` + fsproj line are its only prerequisites and are inside the phase.
- **US2 (P2)**: Independent of US1; changes `world/Project.fs`, `state/GameplayState.fs`, `screen/ScreenManager.fs`, `screen/GameplayScreen.fs`, `test/ProjectTests.fs`.
- **US3 (P3)**: Independent of US1/US2 logically; touches `render/*`, `world/Assets.fs`, `screen/ScreenManager.fs`, `Shell.fs`. Its `ScreenManager` and `Shell` edits must be sequenced after US2's `ScreenManager` edit and US1/US2's Shell/GameplayScreen edits (same files, no parallel edits).
- **US4 (P3)**: Documentation/audit only; depends on the code phases for the final audit (T034).

### Within Each User Story

- State types before their readers (`CueView` → `EditorState` → `Inspector`/`CueTree`/`CueEditor`; `Project.Store` → `GameplayState` → `ScreenManager`/`GameplayScreen`/tests; `DebugOverlay.State` → `ScreenManager` → `Shell`; `Gpu`/`Texture` timing → render callers → `Assets`).
- Compile-clean checkpoints (T011, T017, T030) before moving to the next story.

### Parallel Opportunities

- T003 (new `state/CueView.fs`) and T005 (`state/GameplayState.fs`) can run in parallel (different files).
- T018 (`render/DebugOverlay.fs`), T021 (`render/Gpu.fs`) and T022 (`render/Texture.fs`) can start in parallel (different files) once their story begins.
- After T021, T023, T024, T025, T026, T027 touch separate render files and can run in parallel.
- T031, T032 and T033 are three independent doc/header edits and can run in parallel.
- T035 (build/test) and T036 (manual validation) are sequential; T037 after both.
- Cross-story parallel runs are safe only when file sets are disjoint; the shared files `state/GameplayState.fs`, `screen/GameplayScreen.fs`, `screen/ScreenManager.fs` and `Shell.fs` must be edited by one story at a time.

---

## Parallel Example: User Story 1

```bash
# Independent file edits that can start together:
Task: "Create state/CueView.fs with Row and Cache"
Task: "Add mutable PinnedEnvironment to state/GameplayState.fs"
```

## Parallel Example: User Story 3

```bash
# Independent after T021/T022:
Task: "T023 Update render/StaticMesh.fs to use batch.Stats"
Task: "T024 Update render/Mesh.fs to take a stats option"
Task: "T025 Update render/Skydome.fs to pass None"
Task: "T026 Update render/Ui.fs to pass None"
Task: "T027 Update render/InstanceBuffer.fs to pass None"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (baseline and compile-order confirmation).
2. Complete Phase 3 (US1): add `state/CueView.fs` + fsproj line, move the gameplay/editor caches.
3. **STOP and VALIDATE**: build/test the cue suites, confirm caches are state-owned and the panels behave as before.
4. Continue to US2, US3, US4 incrementally.

### Incremental Delivery

1. US1 → validates state-owned screen/editor caches.
2. US2 → validates the project store and unchanged persistence semantics.
3. US3 → validates engine overlay state, per-load timing and explicit preload.
4. US4 → documents the rule and completes the one-time audit.
5. Each story compiles and passes its checkpoint before the next.

---

## Notes

- `[P]` tasks touch different files and have no incomplete dependency; tasks sharing `state/GameplayState.fs`, `screen/ScreenManager.fs`, `screen/GameplayScreen.fs` or `Shell.fs` are deliberately sequenced.
- No new source-scanning test; use the one-time audit command in `quickstart.md`.
- `Diagnostics` is intentionally untouched beyond its header comment.
- Do not add tests beyond adapting `ProjectTests`, the store-isolation assertion and the US1 per-state isolation check; existing behaviour is covered by the green suite and quickstart walkthrough.
