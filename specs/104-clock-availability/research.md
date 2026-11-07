# Phase 0 — Research: Game Clock and Availability Windows

Decisions settled before design. Each is a choice with its rationale and the alternatives weighed.

## D1 — The clock: day + period stored, weekday derived

**Decision**: add `world/Clock.fs` with:

```fsharp
type Period = Morning | Lunch | Afternoon | Evening
type Weekday = Monday | Tuesday | Wednesday | Thursday | Friday | Saturday | Sunday

[<Struct>]
type Clock =
    { Day : int
      Period : Period }

let start = { Day = 1; Period = Morning }

let advance clock =
    match clock.Period with
    | Morning -> { clock with Period = Lunch }
    | Lunch -> { clock with Period = Afternoon }
    | Afternoon -> { clock with Period = Evening }
    | Evening -> { Day = clock.Day + 1; Period = Morning }

let weekday clock =
    match (clock.Day - 1) % 7 with
    | 0 -> Monday
    | 1 -> Tuesday
    | 2 -> Wednesday
    | 3 -> Thursday
    | 4 -> Friday
    | 5 -> Saturday
    | _ -> Sunday
```

`GameplayState` holds one `mutable Clock : Clock.Clock`, initialized to `Clock.start`. The clock is
not authored, persisted, captured by a scenario, or on the undo history.

**Rationale**: the day number is the source of truth and the weekday is a pure function of it, so
there is no second field to keep in sync. A struct keeps the hot-path reads copy-free. Four periods
match the school day the game needs; adding a fifth is an edit to `advance`, `periods` and the
Inspector's checkboxes. A constant `start` makes day 1 a Monday; if a later story starts mid-week,
the offset is a one-line change in `weekday` (or a start constant), still not a stored field.

**Alternatives considered**: a `[<Struct>]` clock with a stored `Weekday` (a second field that can
disagree with the day); a full calendar (`DateOnly`/month/day) (more than the game uses, and the
weekday derivation would still be the same); a string period (loses exhaustive matching and the
Inspector's typed list); auto-advancing time from `PlayTime` (the spec makes actions consume periods,
not wall-clock time).

## D2 — Time ops: one advance, two waits

**Decision**: append three cue cases:

```fsharp
| AdvancePeriod
| AwaitPeriod of period: Period
| AwaitPeriodState of period: Period
| AwaitClock of day: int * period: Period
| AwaitClockState of day: int * period: Period
```

- `AdvancePeriod` performs `state.Clock <- Clock.advance state.Clock` and returns `Fin`. It is a
  no-progress leaf, the `AddAdvent` shape.
- `AwaitPeriod p` returns `Fin` when `clock.Period = p`; otherwise it becomes
  `AwaitPeriodState p`, which returns `Fin` on the first tick the period matches and `ValueNone`
  before that.
- `AwaitClock (d, p)` returns `Fin` when `Clock.reached d p clock` (the exact period on day `d` or
  later); otherwise it becomes `AwaitClockState (d, p)`, the blocking form.
- A condition already true when reached completes immediately (the `Await` rule).
- A skipped period is not observed: because `AdvancePeriod` does not block, a sequence of advances
  consumes in one tick and a wait for the skipped period does not fire.
- A wait in a loop (`AwaitPeriod Lunch` every iteration) is satisfied at the first tick and the body
  must move the clock off that period; the cutscene's `AdvancePeriod` does, so the next iteration
  waits for the next day's lunch.
- The editor's `AwaitClock` day control is bounded to `1..1_000_000`, so a scheduled beat cannot target
  day 0 and accidentally behave as "any day". A day below 1 arriving from a project file is a
  reported no-op, not an "any day" target.

**Rationale**: the two forms answer the two questions the game asks. `AwaitPeriod` is the
loop-friendly "the clock is at this period" question; `AwaitClock` is the one-off "this period on
this day or later" question. Exact period for `AwaitClock` prevents a lunch scene from playing at
evening when the player skipped lunch; it waits for the next lunch instead. The two `…State` cases
follow the `Await`/`AwaitState` convention so the panel can show the in-flight op and the cue tree can
lock it. No new control-flow form is needed; sequences, parallels and loops compose with the waits.

**Alternatives considered**: one `AwaitClock` with an optional day (a `voption` field is awkward to
author and to serialize); `AwaitClock` with "at or after" ordering (would play scheduled scenes at
the wrong time of day); making `AdvancePeriod` block for one tick so intermediate periods are
observable (breaks the no-progress-leaf convention and makes a sleep action take many frames); a
`SetClock` op (not needed; the debug control covers authoring, and a story that wants to skip time
can advance repeatedly).

## D3 — Availability: one predicate, independent actor and trigger windows

**Decision**: add to `Clock.fs`:

```fsharp
type Availability =
    | Always
    | Only of days: Set<Weekday> * periods: Set<Period>

let allows clock availability =
    match availability with
    | Always -> true
    | Only (days, periods) ->
        days.Contains (weekday clock) && periods.Contains clock.Period
```

`ActorState` and `TriggerState` each carry one `Availability`. `Always` is the default. An empty
`Only` set matches never. The two windows are independent: a trigger is not suppressed because its
actor is absent; the author keeps them aligned. Conflicts between matching windows are the author's.

**Rationale**: `Always` is a distinct case rather than "both sets full", so an empty restriction has
one meaning (never) and does not silently become "any". A set of weekdays and a set of periods maps
directly to the Inspector's checkboxes and to the manifest, and `Set.Contains` allocates nothing. The
predicate is shared by triggers, actors and (through `Clock.allows`) the presence reconcile, so there
is one definition of the timetable.

**Alternatives considered**: empty sets meaning "any" (makes an accidentally empty restriction
available everywhere, the opposite of fail-loudly); a bitmask (`uint8` days × periods) (cheaper but
far less legible in the manifest and the editor, and the trigger/actor counts are small); a
`Requires : Set<string>` advent list plus clock-derived advents (reuses the milestone set but adds a
second source of time truth and a string-typed gate); making a trigger inherit an actor's window (the
spec chose independent windows; a link would duplicate or override the author's data).

## D4 — The actor is a placement: filter, do not move

**Decision**: an actor entity represents a **placement**. A character at different places or times is
several actor entities with disjoint windows. Out of window, a placement is:

- not drawn or posed while playing (edit mode draws every placement and trigger volume);
- without a collision body;
- not resolved by cue ops that address actors by name.

Presence is reconciled by a direct slot loop in `Systems.reconcileActorPresence`, called at the top
of the play block before `Physics.step`. It adds a body when the placement becomes present and removes
it when absent, and changes nothing otherwise. On re-add, the body is placed at the actor's current
transform. `syncActors` skips a body that is not in the world. `CueEngine.tryActorIn` and
`tryLiveZone` filter by `Clock.allows`, so an unavailable actor is not addressable and an in-flight
blend/move stops when her window closes.

**Rationale**: the engine owns actors per zone and has no cross-zone move; a "routine" that
teleported an actor between places would have to remove and re-add her, losing her renderer and body
state and invalidating refs. Two placements with disjoint windows avoids that entirely: the zone's
actor map already holds the placement, and presence is a filter. The physics body has to be detached
because an invisible collider would block the player; the render and resolver filters are one-line
checks. A presence change is applied on the next play tick, which is before the next physics step, so
there is no frame with an out-of-window collider in the simulation.

**Alternatives considered**: cross-zone actor movement (no such op, and it invalidates the actor's
handle and derived resources); despawning and respawning per window (loses runtime state and churns
the slot map); leaving the body but making the actor invisible (the player collides with an invisible
wall); content-swap cues per window (moves the routine into cue authoring and re-forks content, which
the project has ruled out).

## D5 — The player is not special-cased

**Decision**: keep `Systems.isPlayerLive` as the structural "a live actor is designated" check used
by the editor and the existing tests. Add `playerPresent clock zone` = `isPlayerLive` plus
`Clock.allows` on the player's availability. `playerInput`, `cameraFollow`, `animate` and the player
position read in `updateTriggers` use `playerPresent`; when it is false they do nothing, exactly as
when no player is bound. The designation is not cleared.

**Rationale**: the spec says an unavailable player is absent like any other actor, and the author is
responsible for not scheduling her out. Reusing the standalone systems' existing "not live → no-op"
path gives that behaviour with no new state. Keeping `isPlayerLive` structural preserves the editor's
anchor availability, which is an edit-mode question and must not follow the clock.

**Alternatives considered**: changing `isPlayerLive` to take a clock (would ripple into the editor's
anchor checks and change the meaning of every existing test); clearing `zone.Player` when she is
unavailable (a runtime write to a designation the author owns, and a restore problem when she
returns); refusing or reporting the state (the user explicitly rejected enforcement/reporting).

## D6 — Persistence: optional fields, no version bump

**Decision**: add `Availability : Clock.Availability option` to `ActorDto` and `TriggerDto`. Writers
store `Some`; readers use `defaultArg ... Clock.Always`. No project version bump. The `of*Dto`
constructors set `Clock.Always` as soon as the state field lands (with the trigger/actor work), and
T034 switches them to `defaultArg` when the optional DTO field is added; otherwise the US3/US4
checkpoints would not compile. The cue ops ride the whole `Cue` field. `ScenarioZone.capture` already
captures the whole `ActorState`/`TriggerState`, so register/fork/clear carries availability for free.

**Rationale**: the existing `ActorPhysicsDto option` proves Prime's symbolic serializer can add an
optional field to an existing record while old files keep decoding. `Availability` is a union of a
case with `Set<Weekday>`/`Set<Period>` fields; the cue already round-trips `Set<Dialogue.Ending>`, so
the serializer handles sets. An additive optional field and new cue cases are backward-compatible;
a project written by this feature will not load in an older build, which is the normal forward rule.

**Alternatives considered**: a non-optional DTO field (old files would fail to decode); mirroring
`Availability` into arrays in a DTO (unnecessary; Prime handles sets and the union directly); a
version bump (unneeded for additive data and would force a migration).

## D7 — Editor surfaces: Inspector checkboxes, CueTree time controls, MiscPanel readout

**Decision**:

- A private `availabilityControls` helper in `Inspector.fs` draws an "Always available" toggle and,
  when scheduled, a period row and a weekday row of checkboxes. Turning the toggle off starts with
  every box checked; a full restriction is stored as `Always`, and a loaded full restriction is
  displayed as always available. It returns the next value; the caller
  compares and commits. Trigger edits use `Selection.updateTriggerRef`; actor edits use a new
  `Selection.updateActorAvailabilityRef` and a new `ActorAvailabilitySet` command.
- `CueTree.drawEditor` gains a period combo and a day integer bounded to `1..1_000_000` for the time
  ops. The authored form is committed through `withAt`, one `SetCue` step; `CueEditor` needs no
  change.
- `MiscPanel` shows day, derived weekday and period, plus a debug advance button that writes the
  clock in place with no undo step. It is submitted only while editing; there is no play-mode HUD.

**Rationale**: the Inspector is already the home of a selected entity's authored fields, and the cue
control is already the home of a selected op's numbers and combos. Reusing both avoids a new panel.
`updateActorAvailabilityRef` mirrors `updateActorPhysicsRef` exactly, so an availability edit is one
undo step and an unchanged value records nothing. The `MiscPanel` is the existing home for game-wide
runtime tuning and is only submitted while editing, which matches the spec's editor readout.

**Alternatives considered**: a dedicated availability panel (a new surface for two fields); editing
the time ops through `CueEditor`'s text fields (a period is not a string and a day is an integer);
a modal schedule editor (far more UI than two checkbox rows).

## D8 — Hot path: direct loops, no per-frame allocation

**Decision**: `reconcileActorPresence` is a direct `Slots` scan, not `IteriAlive` with a closure.
`updateTriggers` adds one `Clock.allows` call to its existing direct scan. `simulateActors` and
`renderScene` add one predicate to their existing loops. `Clock.allows` is a `Set.Contains` over
sets of at most seven and four values and allocates nothing. Presence flips a body only when
`present <> Physics.isAdded`, so an idle tick does no body work.

**Rationale**: the constitution's GC-pressure rule is a hard constraint on the play path. The
existing trigger and actor loops are the only places that need the predicate, and they already
iterate the slots directly. A `Set.Contains` on a small persistent set is a few comparisons and no
allocation; the alternative bitmask is not worth the legibility cost at this scale.

**Alternatives considered**: an `IteriAlive` closure (allocates per call); a per-actor cached
`Present` flag (a second source of truth that must be invalidated on every clock change); a bitmask
(faster but opaque in the manifest and the Inspector).

## D9 — Testing: headless semantics plus a device walkthrough

**Decision**: headless tests cover the clock, the ops, trigger gating, presence reconcile, cue
resolution, the player no-op, defaults, scenario capture and persistence. A device walkthrough covers
the parts that need a GPU: that an out-of-window actor is not drawn, that the Inspector's checkbox
rows work, that the cue time controls commit, and that the `MiscPanel` readout/debug advance updates.
Rendering is not asserted by a headless test; the headless tests assert presence and resolution, and
the walkthrough asserts the visible result.

**Rationale**: the engine's effects (clock, body attachment, resolution, trigger tracking) are
device-free and can be asserted exactly. Draw calls need a window and the project has no image
harness, so the visual half follows the existing editor walkthrough convention. The constructor and
signature sweep is compile-driven; the compiler lists every affected test literal and call site.

**Alternatives considered**: a fake renderer to count draws (new test-only infrastructure and it
would not prove the real pipeline); asserting `simulateActors` by inspecting renderer state after a
device-less call (the renderer path is not device-free); relying only on the walkthrough (loses the
exact headless coverage of the logic).

## D10 — Compile order: `world/Clock.fs` before `Actor.fs` and `Cue.fs`

**Decision**: insert `world/Clock.fs` after `world/Dialogue.fs` and before `world/Actor.fs` in
`Sugoi.fsproj`. `Clock` has no project dependencies beyond F# core. `ActorState` (in `Actor.fs`) and
`Cue` (later) both need `Clock.Availability`/`Period`; `Entity.fs` and `Systems.fs` follow; the state
and editor layers follow those.

**Rationale**: F# compiles in list order. `Dialogue.fs` is the last pure authored vocabulary before
the actor modules, so `Clock.fs` sits beside it. No cycle is introduced: `Clock` names no actor, cue,
zone or device.

**Alternatives considered**: putting the types in `Entity.fs` (too late for `Actor.fs` and `Cue.fs`);
putting them in `core/` (they are game vocabulary, not engine technology); duplicating `Period` in
`Cue.fs` (a type mismatch).
