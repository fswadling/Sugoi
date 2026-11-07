# Tasks: Game Clock and Availability Windows

**Input**: Design documents from `/specs/104-clock-availability/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/, quickstart.md

**Tests**: included. The plan and the project's engineering practice require headless coverage for the
clock, cue ops, trigger gating, actor presence, persistence and back-compatibility; the device
walkthrough covers the pieces that need a window. (The narrative-only N-V principle is not engaged.)

**Organization**: tasks are grouped by user story so each can be implemented, tested and delivered
independently.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task in the same group)
- **[Story]**: which user story the task belongs to
- Every task names the file it changes

## Path Conventions

Single project at the repository root: `world/`, `state/`, `editor/`, `screen/`, `test/`, `docs/`.

---

## Phase 1: Setup

**Purpose**: Make the new module part of the build.

- [x] T001 Create `world/Clock.fs` with its module declaration and add it to `Sugoi.fsproj` after `world/Dialogue.fs` and before `world/Actor.fs`

**Checkpoint**: the file exists and is listed in the project; its implementation follows in
Foundational.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The clock and the availability predicate that every user story reads.

**⚠️ CRITICAL**: no user story begins until this phase builds and its tests pass.

- [x] T002 Implement `world/Clock.fs` with `Period`, `Weekday`, `[<Struct>] Clock`, `start`, `advance`, `weekday`, `reached`, `periods`, `weekdays`, `periodName`, `weekdayName`, `Availability`, and `allows`
- [x] T003 Add `mutable Clock : Clock.Clock` to `state/GameplayState.fs`, initialized to `Clock.start` in `create`
- [x] T004 Create `test/ClockTests.fs` and add it to `test/Sugoi.Tests.fsproj`; cover start, period advance, evening rollover, derived weekday (day 1/7/8), `reached`, `allows` for `Always`/matching and non-matching `Only`/empty sets, `GameplayState.create` initialization, and a zone switch/clear leaving the clock unchanged (the last two can live in `test/GameplayStateTests.fs`; they run after T003)
- [x] T005 Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the Foundational checkpoint

**Checkpoint**: the clock and the availability predicate are usable by every story; the rest of the
foundation is green.

---

## Phase 3: User Story 1 — Advance the school day (Priority: P1) 🎯 MVP

**Goal**: an action advances the narrative clock one period; evening rolls to the next day and the
derived weekday follows.

**Independent Test**: four `AdvancePeriod` ops from day 1 morning reach day 2 morning, Tuesday; no
undo step is recorded.

### Implementation

- [x] T006 [US1] Add `AdvancePeriod` to `world/Cue.fs` and update the module header to describe it as a no-progress leaf
- [x] T007 [US1] Add the `AdvancePeriod` case to `state/CueEngine.advance` (advance the clock, return `Fin`)
- [x] T008 [US1] Update `editor/CueTree.fs` for `AdvancePeriod`: `executing`, `children`, `label`, `kindName`, `kinds` (a `"Time"` group) and `defaultOfKind`

### Tests

- [x] T009 [US1] Add `AdvancePeriod` cases to `test/CueTests.fs` (one period, evening rollover, 0 history steps, and `PlayTime` unchanged) and add the op to `test/TestSupport.fs`'s `describe`
- [x] T010 [US1] Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the US1 checkpoint

**Checkpoint**: the clock advances and rolls over from cues; US1 is independently testable.

---

## Phase 4: User Story 2 — Make a story beat happen at the right time (Priority: P1)

**Goal**: a cue blocks until a period (any day) or a period on a named day or later.

**Independent Test**: a lunch wait holds at morning and resumes at lunch; an `AwaitClock (2, Afternoon)` holds through day 2 morning and resumes at day 2 afternoon; an already-matching wait completes in the same advance; a skipped period is not observed.

### Implementation

- [x] T011 [US2] Add `AwaitPeriod`/`AwaitPeriodState` and `AwaitClock`/`AwaitClockState` to `world/Cue.fs`
- [x] T012 [US2] Add the four cases to `state/CueEngine.advance` with the contract's blocking and already-satisfied rules; `AwaitClock` with a day below 1 is a reported no-op in both the authored and in-flight forms
- [x] T013 [US2] Update `editor/CueTree.fs` for the four cases: `executing`, `children`, `label`, `kindName`, `kinds`, `defaultOfKind`, plus the period combo for `AwaitPeriod` and a day integer bounded to `1..1_000_000` + period combo for `AwaitClock` in `drawEditor`

### Tests

- [x] T014 [P] [US2] Add wait cases to `test/CueTests.fs`: block/resume, already-satisfied, day-or-later, exact period, skipped period, a loop containing an already-current `AwaitPeriod`, a day below 1 reporting a no-op, and 0 history steps
- [x] T015 [P] [US2] Add `test/CuePanelTests.fs` cases for the time labels, kind names, defaults, `executing`, `children`, and one `SetCue` step per time-control edit (the day widget's lower bound is verified in the walkthrough, not headlessly)
- [x] T016 [US2] Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the US2 checkpoint

**Checkpoint**: a thread can wait on narrative time; US1 and US2 both work independently.

---

## Phase 5: User Story 3 — Offer an interaction only at the right time (Priority: P1)

**Goal**: an interaction trigger prompts and fires only inside its weekday × period window.

**Independent Test**: a Monday/Morning interactable trigger prompts and fires on Monday morning and does neither on Monday lunch or Tuesday morning; a non-interactable trigger fires on the rising edge when its window opens while the player is inside, and resets when it closes.

### Implementation

- [x] T017 [US3] Add `Availability : Clock.Availability` to `TriggerState` in `world/Entity.fs`; set `Clock.Always` in `world/Zone.fs`'s `defaultTrigger` and in `world/Project.fs`'s `ofTriggerDto` (so the US3 checkpoint compiles)
- [x] T018 [US3] Make `world/Systems.fs`'s `updateTriggers` take the clock and add `Clock.allows clock trigger.State.Availability` to its guard; pass `state.Clock` from `screen/GameplayScreen.fs`
- [x] T019 [US3] Add the private shared availability control to `editor/Inspector.fs` and use it in the trigger section, committing through `Selection.updateTriggerRef`; turning "Always available" off starts with every period and weekday checked, a full restriction is stored as `Always`, and a loaded full restriction is displayed as always available

### Tests

- [x] T020 [P] [US3] Update every `TriggerState` literal in `test/` with `Availability = Clock.Always` (`EntityTests`, `ZoneTests`, `ScenarioTests`, `ScenarioForkTests`, `ProjectTests`, `SpawningTests`, `SelectionTests`, `CuePanelTests`)
- [x] T021 [P] [US3] Create `test/AvailabilityTests.fs` and add it to `test/Sugoi.Tests.fsproj`; cover trigger tracking/prompt/fire in and out of window, the rising edge when a window opens, the reset when it closes, an already-fired trigger cue continuing after its window closes, and the existing nearest-interactable rule still choosing among multiple in-window triggers
- [x] T022 [P] [US3] Update `test/SystemsTests.fs` call sites for the clock-aware `updateTriggers` and any trigger literals there
- [x] T023 [US3] Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the US3 checkpoint

**Checkpoint**: trigger availability works and is authored; US3 is independently testable.

---

## Phase 6: User Story 4 — Put a character in different places at different times (Priority: P2)

**Goal**: an actor placement outside its window is not drawn/posed, has no collision body, and is not
addressable; an unavailable player behaves as if no player is bound.

**Independent Test**: two placements of the same actor with disjoint windows; only the in-window one has a body and resolves by name; the body swaps on the boundary; the player systems no-op when the player is scheduled out and resume when she returns.

### Implementation

- [x] T024 [US4] Add `Availability : Clock.Availability` to `ActorState` in `world/Entity.fs`; default it to `Clock.Always` in `editor/Spawning.fs`, `state/CueEngine.fs`'s `addActor`, `world/Project.fs`'s `ofActorDto`, and `test/TestSupport.fs`'s `actor` (so the US4 checkpoint compiles)
- [x] T025 [US4] Add `Zone.setActorAvailability` to `world/Zone.fs`; add `ActorAvailabilitySet` to `state/Command.fs` with `placeOf`, apply and undo; add `Selection.updateActorAvailabilityRef` in `editor/Selection.fs`
- [x] T026 [US4] Add `Systems.playerPresent` to `world/Systems.fs` and use it in `playerInput`, `cameraFollow`, `animate`, and the player-position read in `updateTriggers`; pass `state.Clock` from `screen/GameplayScreen.fs`
- [x] T027 [US4] Add `Systems.reconcileActorPresence` to `world/Systems.fs`; call it at the top of the play block before `Physics.step` in `screen/GameplayScreen.fs`; guard `syncActors` with `Physics.isAdded`
- [x] T028 [US4] Filter `GameplayScreen.simulateActors` and `renderScene` by availability while playing; edit mode draws every placement
- [x] T029 [US4] Filter `CueEngine.tryActorIn` and `tryLiveZone` by availability in `state/CueEngine.fs`, so an absent actor is not addressable and an in-flight blend/move stops
- [x] T030 [US4] Add the actor availability control to `editor/Inspector.fs`, committing through `Selection.updateActorAvailabilityRef`

### Tests

- [x] T031 [P] [US4] Update every `ActorState` literal in `test/` (`TestSupport`, `SystemsTests`, `ZoneTests`, `EntityTests`, `ScenarioTests`, `ScenarioForkTests`, `SpawningTests`, `SelectionTests`, `CueTests`, `ActorPhysicsTests`, `GameplayStateTests`, `ProjectTests`, `CuePanelTests`)
- [x] T032 [P] [US4] Add actor presence/resolution/player no-op cases to `test/AvailabilityTests.fs` and `test/PlayerTests.fs`, and update the player-system call sites in `PlayerTests`: body add/remove, no name resolution out of window, in-flight move stops, player input/camera no-op and resume, default `Always`
- [x] T033 [US4] Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the US4 checkpoint

**Checkpoint**: scheduled actor placements and the scheduled-out player behave as specified; US4 is independently testable.

---

## Phase 7: User Story 5 — Author and persist availability (Priority: P2)

**Goal**: availability survives scenario capture/fork and the project file, and old projects load as
always available.

**Independent Test**: set windows on an actor and a trigger; undo/redo; register and fork a scenario; save and reload; load a pre-feature manifest and confirm every window is `Always`.

### Implementation

- [x] T034 [US5] Add `Availability : Clock.Availability option` to `ActorDto` and `TriggerDto` in `world/Project.fs`; write `Some` in both `to*Dto` and switch the temporary `Clock.Always` defaults from T017/T024 to `defaultArg ... Clock.Always` in both `of*Dto`

### Tests

- [x] T035 [P] [US5] Add `test/ProjectTests.fs` cases for the actor/trigger availability round trip, the time-op cue round trip, and a legacy manifest without availability or the new cue cases
- [x] T036 [P] [US5] Add scenario capture/fork/clear availability cases to `test/ScenarioTests.fs` and `test/ScenarioForkTests.fs`
- [x] T037 [P] [US5] Add undo/redo cases for `ActorAvailabilitySet` and trigger availability to `test/AvailabilityTests.fs`/`test/SelectionTests.fs`
- [x] T038 [US5] Run `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`) for the US5 checkpoint

**Checkpoint**: authored windows persist and old projects remain loadable; US5 is independently testable.

---

## Phase 8: User Story 6 — See the current time (Priority: P3)

**Goal**: the editor shows the day, derived weekday and period, and can advance the clock by hand.

**Independent Test**: the Miscellaneous panel reads day 1, Monday, morning; the debug advance moves it four times to day 2, Tuesday, morning with no undo step.

### Implementation

- [x] T039 [US6] Add the day/weekday/period readout and the debug advance control to `editor/MiscPanel.fs` (the editor readout; `MiscPanel` is not submitted while playing)

### Validation

- [ ] T040 [US6] Run `dotnet build` and the edit-mode readout/debug steps of `quickstart.md`

**Checkpoint**: the clock is observable and drivable without play; US6 is independently testable.

---

## Phase 9: Polish & Cross-Cutting Concerns

**Purpose**: documentation, exhaustive-match sweep, full validation.

- [x] T041 [P] Update `docs/ARCHITECTURE.md` (gameplay state, entity availability, cue ops, systems order), `docs/ROADMAP.md`, and `docs/PROJECT_STRUCTURE.md` (the `world/Clock.fs` compile point)
- [x] T042 [P] Sweep exhaustive matches and record constructors across `world/`, `state/`, `editor/`, `screen/` and `test/` for the two new fields and five new cue cases; confirm the build has no incomplete-match warnings
- [x] T043 Run the full `dotnet build` (`Sugoi.fsproj`) and `dotnet test` (`test/Sugoi.Tests.fsproj`)
- [ ] T044 Run the full device walkthrough in `quickstart.md`, including visibility, collision, name resolution, the scheduled-out player, edit-mode trigger-volume visibility, the day control's 1..1,000,000 bound, and persistence
- [x] T045 Check the idle cue tick and `Clock.allows` stay allocation-free using the existing allocation-test pattern in `test/CueTests.fs`; add a targeted assertion if practical (run after T042, which may edit the same file)

**Checkpoint**: documentation matches the implementation and the feature passes the headless suite and the walkthrough.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: no dependencies.
- **Foundational (Phase 2)**: depends on T001; blocks every user story.
- **US1 (Phase 3)**: depends on Foundational.
- **US2 (Phase 4)**: depends on Foundational; shares `CueTree.fs` with US1, so run after US1 when working sequentially.
- **US3 (Phase 5)**: depends on Foundational; shares `Systems.fs`/`GameplayScreen.fs`/`Inspector.fs` with US4, so run before US4 when working sequentially.
- **US4 (Phase 6)**: depends on Foundational, US3's clock-aware `updateTriggers` call site, and the `test/AvailabilityTests.fs` file T032 extends; shares `Inspector.fs` with US3.
- **US5 (Phase 7)**: depends on US3 and US4's authored fields.
- **US6 (Phase 8)**: depends on Foundational; can follow any story.
- **Polish (Phase 9)**: depends on all desired stories.

### User Story Dependencies

- **US1**: independent after Foundational.
- **US2**: independent after Foundational; the cue control file is shared with US1.
- **US3**: independent after Foundational.
- **US4**: depends on US3 for the shared player/trigger position call site and for `test/AvailabilityTests.fs`, which T032 extends; the presence logic itself is independent.
- **US5**: depends on US3 and US4 for the fields it persists.
- **US6**: independent after Foundational.

### Within Each Story

- Create or extend the model/type first.
- Then the engine or runtime path.
- Then the editor surface.
- Then the tests.
- Run the story's build/test checkpoint before moving on.

### Parallel Opportunities

- T004 follows T003 for its `GameplayState` assertions; the pure Clock tests can be written after T002.
- US1 and US2 can be worked in parallel if `world/Cue.fs` and `editor/CueTree.fs` are serialized between them.
- Within US2, T014 and T015 touch different test files and can run in parallel.
- Within US3, T020–T022 touch different test files and can run in parallel after T017/T018.
- Within US4, T031 and T032 touch different test files and can run in parallel after T024–T030.
- Within US5, T035–T037 touch different test files and can run in parallel after T034.
- T041 and T042 can run in parallel in Polish.

---

## Parallel Example: User Story 3

```sh
# After T017 and T018, run the test sweeps together:
Task: "Update TriggerState literals in test/EntityTests.fs, test/ZoneTests.fs, test/ScenarioTests.fs, ..."
Task: "Create test/AvailabilityTests.fs with trigger-gating cases"
Task: "Update test/SystemsTests.fs call sites for the clock-aware updateTriggers"
```

---

## Implementation Strategy

### MVP First (User Story 1)

1. Complete Setup and Foundational.
2. Complete US1 (clock + `AdvancePeriod`).
3. **STOP and VALIDATE**: four advances reach day 2, Tuesday, with no undo step.
4. This is the smallest playable clock slice; it has no waiting or authoring yet.

### First Playable Authoring Set

US1 + US2 + US3 is the first set that lets a scene wait for a time and an interaction be offered only
in a window. That is the point to author the first Akane beat.

### Incremental Delivery

1. US1 → validate the advancing clock.
2. US2 → validate waits and skipped periods.
3. US3 → validate trigger windows.
4. US4 → validate scheduled placements and the scheduled-out player.
5. US5 → validate persistence and old projects.
6. US6 → validate the editor readout and debug advance.
7. Polish → docs, full suite, walkthrough.

---

## Notes

- [P] tasks touch different files and do not depend on an incomplete task in the same group.
- The constructor/signature sweeps are compile-driven: the compiler lists every site the new fields
  and signatures reach.
- Do not add prop or waypoint availability; do not persist the clock; do not link a trigger to an
  actor's presence.
- The device walkthrough is required for the visible half of actor presence and the editor controls;
  the headless suite cannot assert draw calls.
