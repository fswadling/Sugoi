---
description: "Task list for trigger event cues"
---

# Tasks: Trigger Event Cues

**Input**: Design documents from `/specs/121-trigger-event-cues/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — the specification's independent tests, success criteria (SC-001–SC-008), plan testing strategy and quickstart require headless coverage. Existing test files are extended; no new test module is added.

**Organization**: Tasks are grouped by user story. Foundational tasks add the `TriggerCues` model, runtime/editor/persistence/automation compile migrations and adapted test fixtures so the tree builds; US1 delivers the distinct enter/exit runtime behaviour and occupancy reset boundaries; US2 adds and verifies the three-editor authoring surface and persistence/automation; US3 covers derived interactability and interaction/prompt behaviour. The per-event editor implementation and derived-interactability runtime integration live in the foundational compile migration because F# compiles all modules together; story phases own the remaining behaviour, tests and delivery.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on an incomplete task)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

Single project layout at the repository root:

- `world/`: authored/domain types and runtime systems (`world/Entity.fs`, `world/Zone.fs`, `world/Systems.fs`, `world/Project.fs`).
- `state/`: gameplay/editor state (`state/EditorState.fs`, `state/GameplayState.fs`); `Command.fs`/`Undo.fs` carry the whole `TriggerState` unchanged.
- `editor/`: inline trigger cue editors and Inspector (`editor/CueEditor.fs`, `editor/Inspector.fs`); `editor/Selection.fs` reuses `updateTriggerRef`.
- `screen/`: `screen/GameplayScreen.fs` play chain and play/edit transition.
- `mcp/`: `mcp/Wire.fs`, `mcp/Tools.fs` editor automation tools.
- `docs/`: `docs/ARCHITECTURE.md`, `docs/MCP.md`.
- `test/`: existing headless xUnit suites; `project.manifest` carries the repository project version.
- Canonical contracts: `specs/121-trigger-event-cues/contracts/trigger-events.md`, `editor-authoring.md`, `persistence-and-mcp.md`; entities in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.
- No new source module or `Sugoi.fsproj` compile-order entry is expected.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project builds and needs no new dependencies.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build/test as-is, no new NuGet packages/native libraries are required, and record any pre-existing unrelated test failures; inspect `world/Entity.fs`, `world/Zone.fs`, `world/Systems.fs`, `world/Project.fs`, `state/EditorState.fs`, `editor/CueEditor.fs`, `editor/Inspector.fs`, `mcp/Wire.fs`, `mcp/Tools.fs` against `plan.md` before editing.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Replace the single trigger cue/interactable flag with `TriggerCues` and migrate every compiled consumer and existing fixture so the application builds before story-specific runtime and authoring work.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 In `world/Entity.fs`, add the `[<Struct>] TriggerCues` record (`Enter`, `Exit`, `Interact : Cue.Cue`), `noTriggerCues`, `TriggerEvent = Enter | Exit | Interact`, `cueForEvent`/`withEventCue` helpers and `isTriggerInteractable` (true iff `Cues.Interact` is not `Fin`); replace `TriggerState.Interactable` and `TriggerState.Cue` with `Cues : TriggerCues`; update the trigger comments and invariant notes per `data-model.md` and `contracts/trigger-events.md`.
- [X] T003 In `world/Zone.fs`, add the runtime-only `mutable TriggerPlayer : Handle voption` field to `Zone` (initialise `ValueNone` in `Zone.create` and clear in `Zone.occupyZoneWith`), update `defaultTrigger` to `Radius = 1.0f`, `Height = 2.0f`, `Prompt = ""`, `Cues = noTriggerCues`, and update comments; keep `captureTrigger`/`occupyTrigger`/`setTrigger` carrying the whole state unchanged. Depends T002.
- [X] T004 [P] In `world/Project.fs`, add `[<SymbolicExpansion>] TriggerCuesDto` (`Enter`, `Exit`, `Interact : Cue.Cue`), replace `TriggerDto`'s `Interactable`/`Cue` fields with `Prompt : string` and `Cues : TriggerCuesDto`, implement `toTriggerDto`/`ofTriggerDto` mappings, bump `projectVersion = 4`, and update comments per `contracts/persistence-and-mcp.md` and `research.md` D6; update the version line in `project.manifest` from `3` to `4` (it has `[Triggers []]`). Depends T002.
- [X] T005 In `world/Systems.fs`, add a no-allocation `forkCue` helper that skips `Fin` and otherwise forks beside the running cue; replace `forkTriggerCue` with `forkTriggerInteractCue` reading `Cues.Interact`; update `updateTriggers` to fork `Cues.Enter` on the rising edge and derive interactable tracking from `isTriggerInteractable`; update the renamed call site in `screen/GameplayScreen.fs` so the tree compiles, and keep the slot-map scan allocation-free; leave real-departure `Exit`, player-change reset and `resetTriggers` to US1 per `contracts/trigger-events.md`. Depends T002.
- [X] T006 [P] In `state/EditorState.fs`, add `[<Struct>] TriggerCueEdit` (selection, two text buffers/paths/editing flags), replace the single trigger-cue transient fields with `TriggerCueRef : EntityRef option` and `TriggerCueEdits : TriggerCueEdit array` (length 3, indexed by `TriggerEvent`), initialise the array/buffers in `create`, and update comments per `contracts/editor-authoring.md`. Depends T002.
- [X] T007 In `editor/CueEditor.fs` and `editor/Inspector.fs`, generalise the inline trigger editor to draw one event cue at a time from `trigger.State.Cues` using `cueForEvent`/`withEventCue`, reset all three `TriggerCueEdit` entries when `TriggerCueRef` changes, use distinct id prefixes (`triggerenter`, `triggerexit`, `triggerinteract`), and commit `{ t with Cues = withEventCue event cue t.Cues }` via `Selection.updateTriggerRef`; in `Inspector.fs` remove the `Interactable` checkbox and draw three stacked labelled editors (`On enter`, `On exit`, `On interact`) while keeping Radius/Height/Prompt/Enabled. Depends T006.
- [X] T008 [P] In `mcp/Wire.fs` and `mcp/Tools.fs`, replace `triggerJson`'s `interactable`/`cue` fields with a `cues { enter, exit, interact }` object; add required `event` selector parsing (`enter`/`exit`/`interact`) to trigger `get_cue` and `set_trigger_cue`; remove `interactable` from `set_trigger`; update `containsExecutingCue` to check all three cues; and update tool definitions, descriptions and cue-reference text per `contracts/persistence-and-mcp.md`. Depends T002, T004.
- [X] T009 [P] Update existing trigger/editor fixtures and compile-time references for the new `TriggerState.Cues` and per-event editor/DTO/MCP shapes while preserving adapted baseline expectations in `test/EntityTests.fs`, `test/ZoneTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/SpawningTests.fs`, `test/SelectionTests.fs`, `test/GameplayStateTests.fs` and `test/SystemsTests.fs`; map old single-cue/interactable expectations to `Cues.Enter`/`Cues.Interact` and derived interactability. Depends T002–T008.
- [X] T010 [P] Update `test/CuePanelTests.fs`, `test/ProjectTests.fs` and `test/McpTests.fs` fixtures/assertions for the new per-event editor state, `TriggerCuesDto`/`TriggerDto` shape, project version `4` and MCP event-selector/`cues` JSON shape; preserve existing coverage and adjust old `interactable` tool arguments/fields per `contracts/persistence-and-mcp.md`. Depends T002–T008.
- [X] T011 Run `dotnet build Sugoi.fsproj` and `dotnet test test/Sugoi.Tests.fsproj`; fix compile/shape mismatches until the adapted baseline is green (exit/reset/authoring/automation tests are added in the story phases). Depends T009, T010.

**Checkpoint**: Foundation ready — the application compiles with `TriggerCues`, existing behaviour is preserved through the new cue shape (entry/interact cue model, derived interactability), and existing test fixtures build and pass.

---

## Phase 3: User Story 1 - A trigger runs distinct cues on entry and exit (Priority: P1) 🎯 MVP

**Goal**: An enabled trigger fires its enter cue on entry and its exit cue once on a real departure, with occupancy cleared silently on disable, no-player, player-designation, play-stop and zone-switch boundaries; each event cue forks beside the running cue without disturbing it.

**Independent Test**: Give a trigger distinct enter and exit cues, step `updateTriggers` over outside/inside/staying/outside/re-entering states, and assert the correct cue forks on each edge, never in between, with disabled/no-player/designation/stop/zone-switch boundaries producing no exit cue and a fresh entry on re-entry — headless.

### Implementation for User Story 1

- [X] T012 [US1] In `world/Systems.fs`, complete the runtime semantics: add `resetTriggers (zone: Zone.Zone)` (clear every live `Triggered` flag and sync `TriggerPlayer = zone.Player`, no cues); detect `zone.Player <> zone.TriggerPlayer` at the start of `updateTriggers` so changed/lost designations clear occupancy silently (no exit for the old designation; a new live player inside counts as fresh entry); fire `Cues.Exit` only on real departure (`wasOccupied`, live player, trigger still enabled, player outside); keep disabled/no-player silent and preserve the single allocation-free slot scan per `contracts/trigger-events.md` and `research.md` D2/D3. Depends T003, T005.
- [X] T013 [US1] In `screen/GameplayScreen.fs`, capture `wasEditing = state.Editing` before `Editor.update`; when `state.Editing` changes, call `Systems.resetTriggers` on the active zone and set `state.InteractableTrigger <- ValueNone` so stopping play fires no exit and starting/resuming with the player inside is a fresh entry; update the E-key path to call `Systems.forkTriggerInteractCue`; keep `promptText` logic unchanged per `contracts/trigger-events.md`. Depends T012.
- [X] T014 [US1] In `state/GameplayState.fs`, update `swapZone` to call `Systems.resetTriggers` for the outgoing and incoming zones and clear `state.InteractableTrigger <- ValueNone`; verify `replaceZones` and zone restore paths leave triggers unoccupied with fresh semantics per `contracts/trigger-events.md` and `data-model.md`. Depends T003, T012.
- [X] T015 [P] [US1] Extend `test/SystemsTests.fs` with headless cases for US1: distinct enter/exit cues fire on their edges; stationary suppression and re-entry; fork-beside-running preserves progress; empty `Fin` enter/exit cues no-op; disabled trigger, no live player and disable-then-re-enable inside behaviour; `resetTriggers` and play-boundary semantics; player designation change clears silently and a new inside player fires enter; rapid re-entry forks without cancelling; overlapping non-interactable triggers changing state in the same update both fork independently (FR-006/SC-004); no event cue fires while editing and `Triggered` occupancy is runtime-only; allocation-free update assertion. Depends T012.
- [X] T016 [P] [US1] Extend `test/GameplayStateTests.fs` (and `test/ScenarioTests.fs` where trigger occupancy is inspected) to assert zone switch resets outgoing/incoming trigger occupancy and `InteractableTrigger` without firing exit cues and leaves fresh entry semantics. Depends T014.
- [X] T017 [US1] Run the US1 headless suites in `test/SystemsTests.fs`, `test/GameplayStateTests.fs` and `test/ScenarioTests.fs`, plus the US1 enter/exit/session boundary scenarios in `specs/121-trigger-event-cues/quickstart.md`; fix failures without weakening assertions. Depends T013–T016.

**Checkpoint**: User Story 1 is independently functional — triggers run distinct enter and exit cues on their edges, with silent clearing at all specified boundaries and cue forking preserved.

---

## Phase 4: User Story 2 - Author all three event cues on a trigger (Priority: P1)

**Goal**: The trigger Inspector shows three stacked, independent cue editors; each accepted edit is one undoable `TriggerSet`; all three cues persist through save/reopen, scenarios, duplication/delete and undo; the automation interface reads/writes each event individually.

**Independent Test**: Select a trigger, author distinct nodes in each event cue through the shared control, and assert each edit changes only its own cue as exactly one undo step; switch trigger and event and assert selections/text do not leak; verify save/reopen, scenario capture/fork/restage, duplicate/delete/undo and MCP per-event calls.

### Tests and verification for User Story 2

- [X] T018 [P] [US2] Extend `test/CuePanelTests.fs` for per-event authoring: reset all three event states on trigger change and leave same-trigger state intact; independent selection/text buffers per event and from the screen Cue panel; edits to enter/exit/interact each record one `TriggerSet` leaving the other cues unchanged; undo/redo restores the edited event; clearing to `Fin` affects only that event. Exercises the editor implementation from T006/T007. Depends T007.
- [X] T019 [P] [US2] Extend `test/ProjectTests.fs`, `test/ScenarioTests.fs` and `test/ScenarioForkTests.fs` for `TriggerCuesDto`: distinct enter/exit/interact round-trip through project save/reopen and scenario capture/fork/restage; all-`Fin` triggers round-trip; trigger duplication/delete/zone restore/undo preserve all cues; restored/captured triggers carry no occupancy state and start unoccupied; `projectVersion` is `4` with no legacy migration per `contracts/persistence-and-mcp.md`. Depends T004.
- [X] T020 [P] [US2] Extend `test/McpTests.fs` for automation: `triggerJson` carries `cues.enter/exit/interact` and no `interactable`/single `cue`; `get_cue` and `set_trigger_cue` require a valid `event`, missing/invalid values fail loudly naming accepted values, only the selected event changes in one undo step, identical cue is a no-op; `set_trigger` no longer takes `interactable` and preserves cues; `containsExecutingCue` rejects a run-state form in any of the three cues; screen-cue `get_cue {}` and `set_cue` paths remain unchanged. Depends T008.
- [X] T021 [US2] Run the US2 headless suites in `test/CuePanelTests.fs`, `test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs` and `test/McpTests.fs`, plus the authoring/persistence/automation checks in `specs/121-trigger-event-cues/quickstart.md`; fix failures without weakening assertions. Depends T018–T020.

**Checkpoint**: User Story 2 is independently functional — all three event cues are authorable and isolated in the editor, persist through every authored/scenario path, and are individually readable/writable through automation.

---

## Phase 5: User Story 3 - An interact cue makes a trigger interactable (Priority: P2)

**Goal**: A trigger is interactable exactly when its interact cue is non-empty; the nearest such trigger is tracked for prompt display and E-key interaction, while empty-interact triggers never prompt/interact but still fire enter/exit; overlapping triggers stay independent.

**Independent Test**: Place triggers with enter/exit/interact cues and with an empty interact cue; enter, press/hold E, leave and overlap triggers, asserting prompt/tracking, one-per-press interact firing, derived interactability and independent enter/exit edges — headless.

### Tests and verification for User Story 3

- [X] T022 [P] [US3] Extend `test/SystemsTests.fs` and `test/EntityTests.fs` for US3: `isTriggerInteractable` is derived only from a non-`Fin` interact cue; non-empty interact cue tracks/prompts and fires once per E press (held key does not repeat); empty interact cue is never tracked or prompted and fires no interact cue while enter/exit still fire; overlapping interactables use nearest distance and independent occupancy; leaving one while another still tracks fires only the left trigger's exit and keeps the tracking prompt correct; stale refs/`Fin` fork nothing. Depends T005, T012, T013.
- [X] T023 [US3] Run the US3 headless suites in `test/SystemsTests.fs`, `test/EntityTests.fs` and prompt-related tests as needed, plus the interaction/prompt/overlap scenarios in `specs/121-trigger-event-cues/quickstart.md`; fix failures without weakening assertions. Depends T022.

**Checkpoint**: All user stories are independently functional with derived interactability and prompt/interaction behaviour preserved.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, stale-reference cleanup, performance/quickstart validation.

- [X] T024 [P] Update `docs/ARCHITECTURE.md` (trigger event cues, derived interactability, occupancy/reset, no separate interactable flag) and `docs/MCP.md` (trigger `cues` JSON, required `event` selector for `get_cue`/`set_trigger_cue`, `set_trigger` without `interactable`, no legacy compatibility) per `contracts/trigger-events.md`, `contracts/editor-authoring.md` and `contracts/persistence-and-mcp.md`. Depends T007, T020, T022.
- [X] T025 Verify no stale references to `TriggerState.Interactable`, `TriggerState.Cue`, the old single-cue `TriggerDto` fields or `triggerJson.interactable` remain in `world/`, `state/`, `editor/`, `screen/`, `mcp/`, `docs/`, `test/` (including `world/Entity.fs`, `world/Project.fs`, `mcp/Wire.fs`, `mcp/Tools.fs`); run `dotnet build Sugoi.fsproj` and fix any compile leftovers. Depends T021, T023, T024.
- [X] T026 Run the full `dotnet test test/Sugoi.Tests.fsproj` suite and the headless/performance checks in `specs/121-trigger-event-cues/quickstart.md`; confirm SC-001–SC-008, allocation-free trigger updates and no unrelated regressions (record pre-existing failures from T001 if any). Depends T025.
- [ ] T027 Run the manual editor/play/automation validation in `specs/121-trigger-event-cues/quickstart.md` (authoring isolation, play edges, interactable prompt/E, session/zone boundaries, save/reopen/scenario fork, MCP per-event calls, overlapping non-interactable triggers, edit-mode passivity, and the target-platform frame-rate check) against `Sugoi.fsproj` and record any issues. Depends T026.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; can start immediately.
- **Foundational (Phase 2, T002–T011)**: Depends on Setup and BLOCKS all user stories. Because F# compiles all modules together, T002–T010 include the mechanical consumer migrations (runtime, editor, persistence and automation) required for a clean build.
- **US1 (Phase 3, T012–T017)**: Depends on Foundational; adds real-departure exit, designation/play/zone reset behaviour and runtime tests.
- **US2 (Phase 4, T018–T021)**: Depends on Foundational (especially T004, T006–T008, T010); extends editor/persistence/automation tests. Can run in parallel with US1 once foundational is complete.
- **US3 (Phase 5, T022–T023)**: Depends on Foundational and US1's runtime helpers; verifies derived interactability and interaction/prompt behaviour.
- **Polish (Phase 6, T024–T027)**: Depends on all desired stories.

### User Story Dependencies

- **US1 (P1)**: Can start after Foundational; no dependency on US2/US3. Independent test: distinct enter/exit events and reset boundaries headless.
- **US2 (P1)**: Can start after Foundational; independent test: editor per-event isolation, undo, persistence and automation.
- **US3 (P2)**: Can start after Foundational and US1 runtime helpers; independent test: derived interactability/prompt/E-key behaviour.

### Within Each User Story

- US1: T012 (`world/Systems.fs`) before T013 (`screen/GameplayScreen.fs`) and T014 (`state/GameplayState.fs`); tests T015/T016 after implementation; run T017 after tests.
- US2: T018/T019/T020 are independent test suites with dependencies on T007/T004/T008; T021 after all US2 tests.
- US3: T022 after T005/T012/T013; T023 after T022.
- Polish: T024 docs after story implementations; T025 after docs + stories; T026/T027 final.

### Parallel Opportunities

- **Foundational**: T004 and T006 can run in parallel after T002; T005 and T008 can run in parallel where their files differ (T008 after T004); T007 follows T006; T009 and T010 can run in parallel once T002–T008 are in place.
- **US1**: T015 and T016 (different test files) can run in parallel after T012–T014.
- **US2**: T018 (`CuePanelTests`), T019 (`ProjectTests`/`Scenario*`), T020 (`McpTests`) can run in parallel after their respective dependencies.
- **Polish**: T024 can run alongside final verification preparation; T025–T027 are sequential.

---

## Parallel Example: Foundational

```text
# After T002 (Entity model) lands:
Task: "Add TriggerCuesDto/TriggerDto conversion in world/Project.fs (T004)"
Task: "Add per-event TriggerCueEdit state in state/EditorState.fs (T006)"
Task: "Update updateTriggers/fork helpers in world/Systems.fs (T005)"
```

```text
# After T002–T008 compile migrations land:
Task: "Update world/state/trigger/editor fixtures in test files (T009)"
Task: "Update CuePanel/Project/Mcp test fixtures (T010)"
```

## Parallel Example: User Story 2

```text
# After T007/T004/T008:
Task: "Extend test/CuePanelTests.fs per-event editor cases (T018)"
Task: "Extend test/ProjectTests.fs, test/ScenarioTests.fs, test/ScenarioForkTests.fs (T019)"
Task: "Extend test/McpTests.fs event selector/cues cases (T020)"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 Setup (T001).
2. Complete Phase 2 Foundational (T002–T011) — required for the new model and a compiling tree.
3. Complete Phase 3 US1 (T012–T017) — enter/exit event cues and reset boundaries.
4. **STOP and VALIDATE**: Run `SystemsTests`/`GameplayStateTests` and quickstart US1 scenarios independently.
5. Deliver the MVP (runtime triggers with distinct enter and exit cues).

### Incremental Delivery

1. Foundational → model/editor/automation compile and adapted baseline green.
2. Add US1 → validate enter/exit edges and boundary resets independently.
3. Add US2 → validate authoring isolation/undo/persistence/automation.
4. Add US3 → validate derived interactability/prompt/interaction.
5. Polish → docs, stale-reference cleanup, full suite and quickstart validation.

### Parallel Team Strategy

1. One developer completes Foundational model/compile migrations; after T002, T004/T006 and T008 can proceed in parallel on disjoint files.
2. After Foundational: Developer A owns US1 runtime/tests; Developer B owns US2 editor/persistence/MCP tests; Developer C can prepare US3 interaction tests; respect shared-file dependencies (`world/Systems.fs`, `test/SystemsTests.fs`) and re-run affected suites after merges.

---

## Notes

- `[P]` marks different-file tasks with no incomplete dependency; shared `world/Systems.fs` and `test/SystemsTests.fs` changes are sequential.
- Tests are included because the spec/quickstart/plan require headless verification of event edges, editor isolation, persistence, automation and performance.
- `projectVersion` bumps to `4` for the incompatible trigger DTO shape; update `project.manifest` and version assertions; no legacy trigger-cue compatibility is added.
- Do not add a separate interactable flag; `Fin` is the canonical empty cue and interactability is derived from `Cues.Interact`.
- Keep trigger updates allocation-free and do not add cue ops, door/environment animation, or new modules.
- Commit after each task or logical group; stop at checkpoints to validate each story independently.

---

## Phase 7: Convergence

- [ ] T028 Complete the interactive editor/play/automation validation in `specs/121-trigger-event-cues/quickstart.md` — authoring isolation, play edges, interactable prompt/E, session/zone boundaries, save/reopen/scenario fork, MCP per-event calls, overlapping non-interactable triggers, edit-mode passivity, and the target-platform frame-rate check — and record the results per T027, FR-001–FR-012, SC-001–SC-008 (partial)
- [X] T029 Add a headless test exercising the play/edit transition reset in `screen/GameplayScreen.fs` (`state.Editing` toggled through `GameplayScreen.update` or a testable helper): stopping play clears active-zone trigger occupancy without firing exit; starting/resuming play with the player inside fires enter once; `InteractableTrigger` clears per T015, FR-003, SC-003 (partial)
- [X] T030 Extend the zone delete/undo test in `test/GameplayStateTests.fs` to author distinct enter, exit and interact cues on a trigger and assert all three are restored unchanged while `Triggered` starts false per T019, FR-009, SC-006 (partial)
