# Contract — Game Clock and Availability Windows

This feature has no external API. The contract below is the cue grammar, the availability predicate,
the runtime rules, the editor surfaces and the persistence shape that the implementation and tests
must satisfy.

## 1. Clock grammar

```fsharp
type Period = Morning | Lunch | Afternoon | Evening
type Weekday = Monday | Tuesday | Wednesday | Thursday | Friday | Saturday | Sunday

[<Struct>]
type Clock = { Day : int; Period : Period }
```

Required derivations:

```text
start          = { Day = 1; Period = Morning }
advance        = Morning -> Lunch -> Afternoon -> Evening -> (Day + 1, Morning)
weekday        = (Day - 1) % 7, with 0 = Monday, 6 = Sunday
```

`Day` is whole and starts at 1. The weekday is not stored. The clock is runtime gameplay state: not
authored, not persisted, not captured by a scenario, not on the undo history, and not reset by any
zone or scenario operation.

## 2. Availability predicate

```fsharp
type Availability =
    | Always
    | Only of days: Set<Weekday> * periods: Set<Period>

allows clock Always = true
allows clock (Only (days, periods)) =
    days.Contains (weekday clock) && periods.Contains clock.Period
```

- `Always` matches every time.
- `Only` requires both sets to contain the current weekday and period.
- An empty set in `Only` matches never.
- Actor and trigger availability are independent. The engine does not link, inherit, warn or
  arbitrate.

## 3. Cue grammar and runtime

```fsharp
| AdvancePeriod
| AwaitPeriod of period: Period
| AwaitPeriodState of period: Period
| AwaitClock of day: int * period: Period
| AwaitClockState of day: int * period: Period
```

| Op | Effect | In-flight form |
|----|--------|----------------|
| `AdvancePeriod` | `clock := advance clock`; completes immediately | none (no-progress leaf) |
| `AwaitPeriod p` | blocks until `clock.Period = p` | `AwaitPeriodState p` |
| `AwaitClock (d, p)` | blocks until `clock.Day >= d && clock.Period = p` | `AwaitClockState (d, p)` |

Rules:

1. A wait whose condition already holds completes in the same advance.
2. A wait resumes on the first play tick after its condition holds.
3. A skipped period is not observed. A sequence of advances in one tick does not fire a wait for the
   intermediate period.
4. `AwaitPeriod` is the loop-friendly form. In a loop, the body must move the clock off the period
   before the next iteration; otherwise the next iteration is satisfied immediately.
5. `AwaitClock` uses the exact period on the named day or a later day. It does not fire at a later
   period of the same day.
6. The waits use the narrative clock, not `PlayTime`. `Wait`, fades and animation keep using
   `PlayTime`.
7. The `…State` cases are the runtime forms; the authored form is what the editor shows and writes.
8. The editor's `AwaitClock` day field is bounded to `1..1_000_000`, so a scheduled beat cannot target
day 0 and accidentally behave as "any day". A day below 1 arriving from a project file is an
authoring error: the op reports and performs nothing.

## 4. Trigger rules

A trigger is available when `Base.Enabled && allows clock trigger.Availability`.

When unavailable:

- it is not tracked as the current interaction and shows no prompt;
- an interactable trigger does not fire;
- a non-interactable trigger does not fire.

When a window opens while the player is inside:

- a non-interactable trigger fires once on the rising edge;
- an interactable trigger shows its prompt.

When a window closes while the player is inside:

- the prompt disappears;
- the inside state resets, so reopening the window fires again.

A trigger cue that has already fired continues if the window closes; availability gates new firings
only. The existing nearest-interactable rule still chooses among multiple available triggers; the
engine does not arbitrate overlaps.

## 5. Actor placement rules

An actor entity is a placement. It is present when `Base.Enabled && allows clock availability`:
`Base.Enabled` is the author's kill-switch and the window is the timetable. A disabled placement is absent
exactly as one outside its window.

When unavailable:

- not drawn and not posed while playing;
- no collision body;
- not resolved by a cue op that addresses actors by name in that place;
- an in-flight blend/move that resolves her by handle stops (its resolver returns no live zone).

When present:

- drawn and posed;
- has a collision body at her current transform;
- resolvable by name.

Edit mode ignores availability for visibility and selection: every actor placement is visible and
editable, and every trigger volume remains visible and selectable. Only play filters.

The player is not special-cased. If the player's placement is unavailable, player input and camera
follow do nothing, exactly as when the player has been disabled. The engine does not enforce,
exempt or report it.

Presence changes are reconciled at the top of the play block, before the physics step. A change made
by the cue tick at the end of a frame is therefore visible to the next frame's systems.

## 6. Editor contract

### Actor and trigger Inspector

- An "Always available" control. When off, a period row and a weekday row of checkboxes.
- Turning the control off starts with every period and weekday checked, so the thing stays available
  until the author narrows it; a restriction with every box checked is stored as `Always`.
- A loaded or hand-authored full restriction is displayed as always available; editor edits normalize
  it to `Always`.
- Checking/unchecking a box commits one availability edit.
- A trigger edit is one `TriggerSet` step; an actor edit is one `ActorAvailabilitySet` step.
- An unchanged value records nothing.
- An empty restriction is allowed and means never.
- The trigger's `Enabled` checkbox remains the separate story gate.

### Cue control

- A "Time" kind group: "Advance period", "Await period", "Await clock".
- `AwaitPeriod` edits a period combo.
- `AwaitClock` edits a day integer bounded to `1..1_000_000` and a period combo.
- `AdvancePeriod` has no fields.
- Each accepted edit is one `SetCue` step.
- Row labels: `Advance period`, `Await period: <name>`, `Await day <n>, <name>`.
- The `…State` cases show as their authored op and are read-only while executing.

### Miscellaneous panel

- Day and period **selector widgets** (the day bounded to `1..1_000_000`) plus the derived weekday read beside
  the day, so the author can jump straight to a beat.
- A debug advance control that steps the clock one period.
- Every write is in place, with no undo step.
- The panel is submitted only while editing; there is no play-mode HUD in this feature.

## 7. Persistence contract

- `ActorDto` and `TriggerDto` carry `Availability : Clock.Availability option`.
- Writers store `Some`; readers use `defaultArg ... Clock.Always`.
- No project version bump.
- A project written before the feature loads with every actor and trigger always available.
- A project written by the feature is not expected to load in an older build.
- The clock is not persisted.
- Scenario capture/fork/clear/delete carry availability because they carry the whole authored state.

## 8. Non-goals

- Prop and waypoint availability.
- Clock save/load or New Game reset.
- A routine/scheduler system or cross-zone actor movement.
- Linking a trigger to an actor's presence.
- Arbitrating overlapping windows or scenes.
- Calendar dates, holidays, or a weekday not derived from the day number.
- A play-mode clock HUD.
