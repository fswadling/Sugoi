# Phase 1 — Data Model: Game Clock and Availability Windows

## Clock vocabulary

### `Period`

```fsharp
type Period =
    | Morning
    | Lunch
    | Afternoon
    | Evening
```

The closed school-day vocabulary. Ordered by the `advance` transition, not by declaration alone.
Names are shown in the cue labels and the Inspector (`Clock.periodName`), and the editor's list is
`Clock.periods`.

### `Weekday`

```fsharp
type Weekday =
    | Monday
    | Tuesday
    | Wednesday
    | Thursday
    | Friday
    | Saturday
    | Sunday
```

Derived, never stored. The Inspector's list is `Clock.weekdays`.

### `Clock`

```fsharp
[<Struct>]
type Clock =
    { Day : int
      Period : Period }
```

Validation:

- `Day` is a whole number starting at 1.
- An `AwaitClock` target is a day from 1 upward; the editor's day control is bounded to
  `1..1_000_000`.
- `Period` is one of the four cases.
- The weekday is a pure read: `(Day - 1) % 7`, day 1 = Monday, day 7 = Sunday, day 8 = Monday.

Transitions:

```text
Morning --advance--> Lunch
Lunch --advance--> Afternoon
Afternoon --advance--> Evening
Evening --advance--> (Day + 1, Morning)
```

The clock is runtime-only. It is not in `Project`, not in `ScenarioContents`, not captured by a zone,
and not a `Command` payload. Zone and scenario operations leave it unchanged.

### `Availability`

```fsharp
type Availability =
    | Always
    | Only of days: Set<Weekday> * periods: Set<Period>
```

Validation:

- `Always` matches every clock.
- `Only (days, periods)` matches only when `days` contains the derived weekday **and** `periods`
  contains the current period.
- An empty `days` or `periods` in `Only` matches never.
- A full `Only` (every weekday and period) is equivalent to `Always`; the Inspector displays it as
  always available and normalizes an editor edit to `Always`.
- Actor and trigger availability are independent; no link is stored.

Derivation:

```fsharp
let allows (clock: Clock) (availability: Availability) : bool
```

This is the one predicate used by the trigger scan, the actor presence reconcile, cue resolution and
the player systems.

## Authored state changes

### `ActorState` (`world/Entity.fs`)

```fsharp
[<Struct>]
type ActorState =
    { Base : Entity
      AssetId : string
      ShowCollider : bool
      Physics : ActorPhysics
      Availability : Clock.Availability }   // new
```

- A new actor defaults to `Always` (`Spawning.spawnActor`, `CueEngine.addActor`, `TestSupport.actor`).
- A placement is present when `Base.Enabled && allows clock availability`; `Base.Enabled` is the author's
  kill-switch for the placement, as it is a trigger's story gate.
- A loaded actor DTO with no availability defaults to `Always`.
- Availability does not affect the renderer, the asset binding, the physics mode or the transform.
- An actor outside availability is a placement that is currently absent: not drawn/posed while
  playing, no collision body, not resolved by cue ops. Its runtime state (renderer, animation,
  physics attachment record) is retained.

### `TriggerState` (`world/Entity.fs`)

```fsharp
[<Struct>]
type TriggerState =
    { Base : Entity
      Radius : float32
      Height : float32
      Interactable : bool
      Prompt : string
      Cue : Cue.Cue
      Availability : Clock.Availability }   // new
```

- A new trigger defaults to `Always` (`Zone.defaultTrigger`).
- An out-of-window trigger is not tracked, not prompted and not fired. `Base.Enabled` remains the
  story gate; `Availability` is the timetable. Both must allow.
- The runtime `Triggered` flag is not authored and is reset by the trigger scan when the trigger is
  disabled, out of window, or the player is outside.

### `GameplayState`

```fsharp
mutable Clock : Clock.Clock
```

Initialized to `Clock.start` in `create`. Lives beside `PlayTime`; `PlayTime` remains wall-clock play
time for waits/fades/animation, and the clock is narrative time.

## Cue vocabulary

```fsharp
| AdvancePeriod
| AwaitPeriod of period: Period
| AwaitPeriodState of period: Period
| AwaitClock of day: int * period: Period
| AwaitClockState of day: int * period: Period
```

Semantics:

| Value | Result |
|-------|--------|
| `AdvancePeriod` | advances the clock one period and is `Fin` |
| `AwaitPeriod p` | `Fin` if the current period is `p`; otherwise `AwaitPeriodState p` |
| `AwaitPeriodState p` | `Fin` on the first tick the current period is `p`; otherwise `ValueNone` |
| `AwaitClock (d, p)` | `Fin` if `Day >= d && Period = p`; otherwise `AwaitClockState (d, p)` |
| `AwaitClockState (d, p)` | `Fin` on the first tick `Day >= d && Period = p`; otherwise `ValueNone` |

Rules:

- The advance is a no-progress leaf; a sequence carries past it in the same tick.
- A wait that already holds completes in the same advance.
- A skipped period is not observed.
- A wait in a loop is satisfied at the first tick if the clock is already at the period; the body
  must move the clock off it before the next iteration.
- The two `…State` cases are the in-flight forms shown by the cue tree; they are not authored.
- The editor's `AwaitClock` day control is bounded to `1..1_000_000`, so it cannot produce day 0. A
  day below 1 arriving from a project file is a reported no-op.

## Persistence mapping

### Project DTOs

```fsharp
[<SymbolicExpansion>]
type ActorDto =
    { Base : EntityDto
      AssetId : string
      ShowCollider : bool
      Physics : ActorPhysicsDto option
      Availability : Clock.Availability option }   // new, optional for compatibility

[<SymbolicExpansion>]
type TriggerDto =
    { Base : EntityDto
      Radius : float32
      Height : float32
      Interactable : bool
      Prompt : string
      Cue : Cue.Cue
      Availability : Clock.Availability option }   // new, optional for compatibility
```

- `toActorDto`/`toTriggerDto` write `Some availability`.
- `ofActorDto`/`ofTriggerDto` read `defaultArg availability Clock.Always`.
- No project version bump: an additive optional field and additive cue cases keep old manifests
  loading. A new manifest is not expected to load in an older build.
- `Availability` is carried directly: Prime's symbolic serializer handles the union and its
  `Set<Weekday>`/`Set<Period>` fields, as the cue already does for `Set<Dialogue.Ending>`.
- The clock is not in the DTO tree.

### Scenario capture

`ScenarioZone.captureActors` and `captureTrigger` record the whole `ActorState`/`TriggerState`, so
availability rides registration, fork, clear and zone delete with no extra field. The scenario
capacity pre-check counts every placement, including one that is currently out of window.

## Command and undo

```fsharp
| ActorAvailabilitySet of
    ZoneId : string *
    Ref : EntityRef *
    Before : Clock.Availability *
    After : Clock.Availability
```

- Zone-level: `Command.placeOf` names the zone, so `Undo`'s zone-level fallback carries it.
- `apply` and `undo` call `Zone.setActorAvailability`, a direct state write with no body rebuild.
- Trigger availability edits reuse `TriggerSet` (the whole `TriggerState` before/after).
- An unchanged value records no step.

## Derived runtime state (not persisted)

| Derived value | Derived from | Used by |
|---------------|--------------|---------|
| weekday | `Clock.Day` | `Availability`, the editor readout |
| presence | `Clock.allows` on the actor's availability | draw/pose, body attach/detach, cue resolution |
| trigger availability | `Clock.allows` on the trigger's availability | tracking, prompt, firing |
| player presence | `isPlayerLive` plus `Clock.allows` | player input, camera follow, animation, trigger position |

## Invariants

1. The weekday always equals `(Day - 1) % 7` mapped from Monday; no operation stores or desyncs it.
2. `AdvancePeriod` is the only cue op that changes the clock; the debug control is the only other writer.
3. A clock change is seen by trigger and actor presence checks on the next play tick.
4. An actor's availability never changes her authored transform, asset, renderer or physics mode.
5. An out-of-window actor has no body in the world; re-entry attaches a body at her current transform.
6. An out-of-window trigger has no prompt and does not fire; an already-fired trigger cue continues.
7. `Enabled` and `Availability` are independent; both must allow an interaction.
8. Props and waypoints have no availability.
9. The clock is not on the undo history, in a scenario, or in the project file.
10. Edit mode never filters actor placements or trigger volumes; filtering is a play-mode rule.
11. The clock readout is the editor's `MiscPanel`; there is no play-mode HUD in this feature.
12. A full `Only` is displayed as always available; editor edits normalize it to `Always`.
