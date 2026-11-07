# Implementation Plan: Game Clock and Availability Windows

**Branch**: `104-clock-availability` | **Date**: 2026-11-06 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/104-clock-availability/spec.md`

## Summary

Add a narrative clock to the gameplay state — a day number, one of four periods, and a weekday
derived from the day number — plus three cue ops: `AdvancePeriod`, `AwaitPeriod` (any day), and
`AwaitClock` (a period on a named day or later). Add one authored `Availability` value,
`Always | Only(days, periods)`, to actor placements and triggers.

Runtime gating is then a predicate applied in four places: the trigger system (track/prompt/fire),
actor presence (draw/pose, collision body, cue resolution), player systems (an unavailable player is
no more live than a disabled one), and the editor readout (day, weekday, period, debug advance).
Actor availability turns an actor entity into a **placement**: one character may have several
placements with disjoint windows, and only the matching ones are present. Availability is persisted
through the project file with optional DTO fields, so old projects load as always available; the
clock itself is runtime-only.

## Technical Context

**Language/Version**: F# on .NET 10 (`net10.0`)

**Primary Dependencies**: none new. `Prime` (`Set`, `OSet`, `FDeque`) for the authored values and the
manifest, SDL3/ImGui for the editor surfaces, Jolt for attaching and detaching collision bodies.

**Storage**: `project.manifest` — Prime symbolic-expression text (s-syntax). `ActorDto` and
`TriggerDto` gain a `Clock.Availability option`; `None` decodes as `Always`. The clock is not stored.
The cue ops ride the cue union and serialize through the existing `Cue` field.

**Testing**: xUnit headless tests for the clock, cue ops, trigger gating, presence reconcile, cue
resolution, defaulting and persistence; a device walkthrough for rendering, the Inspector controls,
the cue time controls and the editor readout.

**Target Platform**: Linux desktop (SDL3 + ImGui)

**Project Type**: single-project desktop game with an in-engine editor

**Performance Goals**: an idle play tick allocates 0 bytes; the trigger scan and actor presence
reconcile are direct slot loops with no closures; `Clock.allows` is a `Set.Contains` on small sets
and allocates nothing; presence only adds or removes a body when it actually changes; no new
per-frame pass beyond the existing trigger and actor loops.

**Constraints**:
- The clock is runtime gameplay state only. It is not authored, persisted, captured by a scenario,
  or placed on the undo history, and no zone or scenario operation resets it.
- Day 1 is Monday. The weekday is derived from the day number and is never stored.
- `AdvancePeriod` is a no-progress leaf. `AwaitPeriod` matches the period on any day;
  `AwaitClock` matches the exact period on the named day or a later day. A skipped period is not
  observed.
- `Availability` is `Always | Only(days, periods)`; an empty set in `Only` matches never.
- Actor availability and trigger availability are independent; the engine does not link them.
- An actor is a placement. Availability filters drawing, collision and name resolution; it does not
  move an actor between zones.
- The player is not special-cased: an unavailable player is absent, so player systems no-op.
- The clock readout is the editor's `MiscPanel` surface; a play-mode HUD is out of scope.
- Props and waypoints gain no availability.
- Conflicts between windows and scenes are the author's responsibility; the engine adds no
  arbitration or warning.
- There is no new screen, panel, asset type, or persisted clock.

**Scale/Scope**: one new module (`world/Clock.fs`), three cue ops (two with in-flight state cases),
two authored state fields, two optional DTO fields, one zone command, four runtime filters, two editor
surfaces (`Inspector`, `CueTree`) plus the `MiscPanel` readout, and tests. Existing hot-path loops are
extended, not duplicated.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Check | Result |
|-----------|-------|--------|
| I. Minimalism | One clock module carrying time and availability; three cue ops; one actor command; existing trigger/actor loops and editor panels reused. No new screen, panel, or parallel state store. | PASS |
| II. Fail Loudly | No silent default is introduced for runtime state. Old manifests defaulting to `Always` is the expected compatibility path and is tested. An unavailable player is the authored timetable, not an error. | PASS |
| III. Spec-First | `specs/104-clock-availability/spec.md` is ratified as Draft before code. | PASS |
| IV. Data-Oriented Architecture | `Period` and `Weekday` are closed unions; `Clock` and the availability-bearing states are records; availability is an immutable value; there is no inheritance or object graph. | PASS |
| V. Minimise GC Pressure | `Clock` is a struct; `Availability` is a reference value read, not rebuilt, per frame; trigger and actor scans are direct slot loops; presence flips a body only on change; no per-frame allocation is added to an idle tick. | PASS |
| N-III. Closed Vocabulary | The three cue ops (five constructors) are added in the one shared place (`world/Cue.fs`) and every exhaustive match is updated; the compiler enumerates the work. | PASS |
| N-V. Testing is the Authoring Tool | Not engaged — the narrative subsystem is untouched. | PASS |

No violations. The deliberate complexities are recorded in Complexity Tracking.

**Post-Phase 1 re-check**: PASS. The design adds one module and no dependency; the clock is a value on
the gameplay state; availability is carried by existing authored records; the runtime work is filters
on loops that already run; the editor work reuses the Inspector and the shared cue control.

## Project Structure

### Documentation (this feature)

```text
specs/104-clock-availability/
├── plan.md                       # This file
├── research.md                   # Phase 0 output
├── data-model.md                 # Phase 1 output
├── quickstart.md                 # Phase 1 output
├── contracts/
│   └── clock-availability.md     # Phase 1 output — clock, cue grammar, availability, persistence
├── checklists/
│   └── requirements.md           # Specification quality checklist (already written)
└── tasks.md                      # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
world/
├── Clock.fs                 # NEW: Period, Weekday, Clock, weekday derivation, Availability, allows,
│                            #   names/lists for the editor. Compiled after Dialogue.fs, before Actor.fs.
├── Entity.fs                # CHANGED: ActorState and TriggerState gain `Availability`.
├── Cue.fs                   # CHANGED: AdvancePeriod, AwaitPeriod/AwaitPeriodState,
│                            #   AwaitClock/AwaitClockState.
├── Zone.fs                  # CHANGED: defaultTrigger uses Always; `setActorAvailability`.
├── Systems.fs               # CHANGED: `playerPresent`, clock-aware `updateTriggers`,
│                            #   `reconcileActorPresence`, `syncActors` body guard.
├── Project.fs               # CHANGED: optional Availability on ActorDto/TriggerDto and conversions.
└── ScenarioZone.fs          # UNCHANGED: captures whole ActorState/TriggerState, so availability rides.

state/
├── GameplayState.fs         # CHANGED: `mutable Clock : Clock.Clock`; `Clock.start` in `create`.
├── CueEngine.fs             # CHANGED: the three ops; availability-aware `tryActorIn`/`tryLiveZone`;
│                            #   `addActor` defaults to Always.
├── Command.fs               # CHANGED: `ActorAvailabilitySet`; apply/undo/placeOf.
└── Undo.fs                  # UNCHANGED: the zone-level fallback carries the new command.

editor/
├── Selection.fs             # CHANGED: `updateActorAvailabilityRef`.
├── Inspector.fs             # CHANGED: a shared availability control for actors and triggers.
├── CueTree.fs               # CHANGED: time-op labels, kinds, defaults, executing/children,
│                            #   period combo and day control.
├── CueEditor.fs             # UNCHANGED: new ops have no text fields; the controls live in CueTree.
└── MiscPanel.fs             # CHANGED: clock readout and debug advance (editor-only readout).

screen/
└── GameplayScreen.fs        # CHANGED: pass the clock to play systems; reconcile presence;
                             #   filter draw/pose while playing.

Sugoi.fsproj                 # CHANGED: add world/Clock.fs in the compile order.

test/
├── ClockTests.fs            # NEW: advance/rollover, derived weekday, reached, allows.
├── AvailabilityTests.fs     # NEW: trigger gating, actor presence, player no-op, defaulting,
│                            #   scenario capture, cue-resolution filter.
├── CueTests.fs              # CHANGED: the three ops, waits, skipped period, 0-history.
├── CuePanelTests.fs         # CHANGED: labels, kinds, defaults, executing, time-control edits.
├── ProjectTests.fs          # CHANGED: availability and time-op round trips; old manifests.
├── TestSupport.fs           # CHANGED: actor default availability; `describe` time ops.
├── PlayerTests.fs           # CHANGED: player input/camera/animate take a clock.
├── SystemsTests.fs          # CHANGED: updateTriggers takes a clock.
└── *Tests.fs                # CHANGED: the record-constructor sweep for the two new fields.
```

**Structure Decision**: keep the existing single-project layout. The clock and the availability value
belong in a new `world/Clock.fs` because both the authored records (`Entity.fs`) and the cue
(`Cue.fs`) need them, and neither may depend on the gameplay state. The runtime filters belong in
`world/Systems.fs` and `state/CueEngine.fs`; the editor controls belong in the existing `Inspector`
and shared cue control; the clock readout belongs in the existing `MiscPanel`. No new screen or panel
is introduced.

## Phase 0: Outline & Research

Research questions extracted from the spec and the current code:

1. How to model the clock and derive the weekday without storing or persisting it.
2. What the three time ops do at each step, and how they compose with sequences, parallels, loops and
   skipped periods.
3. How to represent availability and apply it to the trigger scan without changing the prompt and
   rising-edge rules.
4. How to make an actor placement absent without a cross-zone move: render/pose, collision body and
   cue resolution.
5. How to treat an unavailable player without special-casing her in the standalone systems.
6. How to persist availability through the project file while old projects keep loading.
7. How to author availability in the Inspector and time ops in the shared cue control.
8. How to keep the per-frame checks allocation-free.
9. Where the new module sits in the compile order.
10. What can be asserted headlessly and what needs a device walkthrough.

Findings and decisions are in [research.md](./research.md).

## Phase 1: Design & Contracts

### Data model

The clock, the availability value, the two state fields, the cue ops, the runtime derivations and the
persistence mapping are in [data-model.md](./data-model.md).

### Interface surfaces

This feature has no external API. Its cue grammar, availability predicate, runtime rules and
persistence contract are in [contracts/clock-availability.md](./contracts/clock-availability.md):

- `Period`, `Weekday`, `Clock` and the weekday derivation.
- `Availability = Always | Only(days, periods)` and `allows`.
- `AdvancePeriod`, `AwaitPeriod`, `AwaitClock` semantics.
- Trigger gating, actor presence and player no-op rules.
- The Inspector and cue-control contract.
- The optional-DTO compatibility rule.

The only command addition is `ActorAvailabilitySet`, a zone-level before/after pair carried by the one
undo history; trigger edits reuse `TriggerSet`.

### Validation guide

Manual and automated validation steps are in [quickstart.md](./quickstart.md).

## Implementation Phases

### Phase A — Clock module and time ops

1. Add `world/Clock.fs` after `world/Dialogue.fs` and before `world/Actor.fs` in `Sugoi.fsproj`:
   - `Period = Morning | Lunch | Afternoon | Evening`
   - `Weekday = Monday | Tuesday | Wednesday | Thursday | Friday | Saturday | Sunday`
   - `[<Struct>] Clock = { Day : int; Period : Period }`
   - `start = { Day = 1; Period = Morning }`
   - `advance`: Morning→Lunch→Afternoon→Evening→Day+1/Morning
   - `weekday`: `Weekday.ofIndex (Day - 1)`, with day 1 Monday
   - `reached day period clock = clock.Day >= day && clock.Period = period`
   - `periods`, `weekdays`, `periodName`, `weekdayName` for the editor
   - `Availability = Always | Only of days: Set<Weekday> * periods: Set<Period>` and `allows`
2. Add `mutable Clock : Clock.Clock` to `GameplayState` and `Clock = Clock.start` to `create`.
3. Append the three cue ops (five constructors) to `world/Cue.fs`, after the existing cases so earlier
   cases keep their decode order:
   - `AdvancePeriod`
   - `AwaitPeriod of period: Period`, `AwaitPeriodState of period: Period`
   - `AwaitClock of day: int * period: Period`, `AwaitClockState of day: int * period: Period`
   Update the module header to say the two waits are the blocking forms and the advance is a
   no-progress leaf.
4. Add the cases to `state/CueEngine.advance` as specified in the contract. `AwaitClock` with a day
   below 1 is a reported no-op (the authored and in-flight forms), not an "any day" target.
5. Update `editor/CueTree.fs`:
   - `executing`: the two `…State` cases are true.
   - `children`: all five are leaves.
   - `label`: "Advance period", "Await period: <name>", "Await day <n>, <name>".
   - `kindName`: the same names.
   - `kinds`: a `"Time"` group with "Advance period", "Await period", "Await clock".
   - `defaultOfKind`: `AdvancePeriod`, `AwaitPeriod Morning`, `AwaitClock(1, Morning)`.
   - `drawEditor`: a period combo for `AwaitPeriod`/`AwaitPeriodState`; a day integer bounded to
     `1..1_000_000` (a `dragDay` beside `dragIntValue`, or a bounded parameter on it) and a period
     combo for `AwaitClock`/`AwaitClockState`. Commit the authored form (`AwaitPeriod p`,
     `AwaitClock(d, p)`) through `withAt`, one `SetCue` step.
6. Add the clock readout and debug advance to `editor/MiscPanel.fs`: day, derived weekday, period, and
   a button that advances the clock in place with no undo step. `MiscPanel` is submitted only while
   editing, so this is the editor readout; no play-mode HUD is added.
7. No `Project.fs` code change for the time ops; the cue serializes whole. Persistence coverage is a
   test in Phase E.

### Phase B — Availability model, defaults and persistence

1. Add `Availability : Clock.Availability` to `ActorState` in `world/Entity.fs` and to `TriggerState`
   in the same file.
2. `world/Zone.fs`:
   - `defaultTrigger` uses `Clock.Always`.
   - Add `setActorAvailability zone ref availability` — a direct state write, no body rebuild.
3. `editor/Spawning.fs` and `state/CueEngine.addActor` construct new actors with `Clock.Always`.
   `test/TestSupport.actor` does the same. Every record literal in the test suite is updated by the
   compiler.
4. `state/Command.fs`: add
   `ActorAvailabilitySet of ZoneId : string * Ref : EntityRef * Before : Clock.Availability * After : Clock.Availability`
   with `placeOf`, `apply` (via `Zone.setActorAvailability`) and `undo`. The state-level `Undo`
   fallback carries it like any other zone-level command; no `Undo.fs` change is expected.
5. `editor/Selection.fs`: add `updateActorAvailabilityRef`, mirroring `updateActorPhysicsRef`, which
   reads the before value, computes the after, and commits one `ActorAvailabilitySet` step.
6. `world/Project.fs`: the `ofTriggerDto`/`ofActorDto` constructors set `Availability = Clock.Always`
   as soon as `TriggerState`/`ActorState` gain the field (with US3/US4), so those checkpoints compile.
   Add `Availability : Clock.Availability option` to `ActorDto` and `TriggerDto`; write `Some` in both
   `to*Dto`, and switch the `of*Dto` readers to `defaultArg ... Clock.Always`. No project version bump.
7. `editor/Inspector.fs`: add a private shared availability control used by the actor and trigger
   sections. It draws an "Always available" toggle and, when scheduled, a period row and a weekday
   row of checkboxes. Turning the toggle off starts with every period and weekday checked, so the
   thing stays available until the author narrows it; a restriction with every box checked is stored
   as `Always`, and a loaded full restriction is displayed as always available. Triggers commit through
   `Selection.updateTriggerRef`; actors through
   `Selection.updateActorAvailabilityRef`. An empty restriction is allowed and means never.

### Phase C — Runtime gating

1. `world/Systems.fs`:
   - Add `playerPresent clock zone` — the existing `isPlayerLive` structural check plus
     `Clock.allows` on the player's availability. Keep `isPlayerLive` unchanged for the editor and
     existing tests.
   - `updateTriggers` takes the clock and adds `Clock.allows clock trigger.State.Availability` to the
     existing guard. The `_ -> trigger.Triggered <- false` branch already resets out-of-window
     triggers, so a window opening while the player is inside fires as a rising edge.
   - `playerInput`, `cameraFollow` and `animate` take the clock and use `playerPresent`; an
     unavailable player therefore behaves exactly as when no player is bound.
   - Add `reconcileActorPresence clock world zone`: a direct slot loop that adds an actor's body when
     she becomes present and removes it when she becomes absent, changing nothing otherwise. On
     re-add, ensure the body is at the actor's current transform.
   - `syncActors` skips an actor whose body is not added, so a detached body is never read.
2. `state/CueEngine.fs`:
   - `tryActorIn` returns `None` for an actor outside her availability, so every actor-addressed op
     treats her as absent.
   - `tryLiveZone` (the handle-based resolver for in-flight blends and moves) also returns `ValueNone`
     when the actor is outside her availability, so a running blend/move stops when her window closes.
3. `screen/GameplayScreen.fs`:
   - At the top of the play block, call `reconcileActorPresence state.Clock state.Physics zone` before
     `playerInput`/`Physics.step`, so an out-of-window body is gone before the step.
   - Pass `state.Clock` to `updateTriggers`, `playerInput`, `cameraFollow` and `animate`.
   - `simulateActors` takes the clock and skips out-of-window actors **while playing** only.
   - `renderScene` skips out-of-window actors while playing; edit mode draws every placement. The
     editor never consults availability for placement or trigger-volume visibility, so out-of-window
     trigger volumes remain visible and selectable.
   - The cue tick remains last. A clock change is therefore seen by the next frame's presence and
     trigger checks, which is the specified one-frame delay.
4. `state/ScenarioFork.fs`/`world/ScenarioZone.fs` need no code change: the whole `ActorState`/
   `TriggerState` is captured, forked and restored.

### Phase D — Editor surfaces

1. `editor/Inspector.fs`: the shared availability control described in Phase B.
2. `editor/CueTree.fs`: the time-op controls described in Phase A.
3. `editor/MiscPanel.fs`: the clock readout and debug advance (the editor readout; the panel is not
   submitted while playing).
4. `editor/CueEditor.fs`: no change expected; the new ops fall through to the generic (empty) text
   fields, and the time controls live in `CueTree`.

### Phase E — Tests, docs and walkthrough

1. `test/ClockTests.fs`:
   - start is day 1, morning, Monday;
   - four advances reach day 2, morning, Tuesday;
   - day 7 is Sunday, day 8 is Monday;
   - `reached` matches the exact period on the day or later, and not an earlier/later period;
   - `allows` for `Always`, matching and non-matching `Only`, and empty sets;
   - advancing the clock leaves `PlayTime` unchanged.
2. `test/AvailabilityTests.fs`:
   - trigger: out-of-window is not tracked/prompted/fired; in-window is; an auto trigger fires when
     the window opens while inside and resets when it closes;
   - a trigger cue already forked into the run continues when its window closes;
   - actor: `reconcileActorPresence` adds/removes the body on a window change; an out-of-window actor
     is not resolved by `RemoveActor`/`Animate`/`MoveActor`; an in-flight move stops when the window
     closes; the player systems no-op when the player is unavailable;
   - default: a new actor/trigger is `Always`; a loaded pre-feature DTO is `Always`;
   - scenario capture/fork carries the value, and clearing a scenario drops it with the contents;
   - edit mode keeps an out-of-window trigger volume visible and selectable (walkthrough).
3. `test/CueTests.fs`: the three ops, the two waits' blocking/resume/already-satisfied behaviour, the
   skipped-period rule, the exact-period rule, a loop containing an already-current `AwaitPeriod`, a
   day below 1 reporting a no-op, and 0 history steps.
4. `test/CuePanelTests.fs`: labels, kind names, defaults, `executing`, `children`, and one `SetCue`
   step per time-control edit. The day control's widget bound is verified in the device walkthrough,
   not headlessly.
5. `test/ProjectTests.fs`: actor/trigger availability round trip; `AwaitPeriod`/`AwaitClock` round
   trip; an old manifest (without availability and without the new cue cases) loads.
6. Update `TestSupport.describe` and the existing constructor/signature call sites (`actor`,
   `PlayerTests`, `SystemsTests`, `ZoneTests`, `EntityTests`, `ScenarioTests`, `ScenarioForkTests`,
   `SpawningTests`, `SelectionTests`).
7. `dotnet build` and `dotnet test`.
8. Update `docs/ARCHITECTURE.md` (state, entities, cue ops, systems order), `docs/ROADMAP.md`, and
   `docs/PROJECT_STRUCTURE.md` (the new `world/Clock.fs` compile point).
9. Run the device walkthrough in [quickstart.md](./quickstart.md).

## Dependencies and Ordering

- Phase A creates `Clock.fs`; everything else depends on it.
- Phase B depends on A for `Clock.Availability` and the defaults.
- Phase C depends on A and B; the trigger/actor filters read the authored fields and the clock.
- Phase D depends on A and B; the Inspector control needs the availability value and the cue control
  needs `Period`/`Weekday` names.
- Phase E follows the implementation it tests and documents. Clock/cue tests can be written alongside
  A; availability and presence tests alongside B/C; editor tests alongside D.
- No phase changes the scenario library or the project version.

## Complexity Tracking

No Constitution Check violations. Three deliberate complexities are accepted:

| Complexity | Why Needed | Simpler Alternative Rejected Because |
|------------|------------|--------------------------------------|
| A presence reconcile that attaches/detaches actor bodies as the clock moves | An actor is owned by a zone and there is no cross-zone move; a scheduled placement must be absent without being spawned/despawned, and an invisible collider would block the player | Content-swap cues that remove and re-add actors per window push the routine into cue authoring, re-fork content the project has said it will not re-fork, and lose the actor's runtime state |
| A separate `ActorAvailabilitySet` command and `updateActorAvailabilityRef` | Availability is a single actor field; a before/after pair keeps undo exact without rebuilding the renderer or body | Reusing `ActorCreate`/`ActorDelete` rebuilds the actor and loses runtime state; a general `ActorSet` would need to re-handle the physics attachment that `ActorPhysicsSet` already owns |
| `playerPresent` beside `isPlayerLive` | Play systems must treat an unavailable player as absent, while the editor's anchor checks must keep treating a designated actor as the player regardless of the clock | Changing `isPlayerLive` would make editor anchor availability follow the clock, and would change the meaning of every existing test |
