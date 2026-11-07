# Quickstart — Game Clock and Availability Windows

## Prerequisites

- .NET 10 SDK.
- The native ImGui/SDL libraries built as the repository's README describes (needed for the device
  walkthrough; the headless tests do not need a window).
- The working directory at the repository root (`project.manifest` and `assets/` are relative).

## Build and test

```sh
dotnet build
dotnet test
```

The new headless suites are:

- `test/ClockTests.fs` — advance/rollover, derived weekday, `reached`, `allows`.
- `test/AvailabilityTests.fs` — trigger gating, actor presence, cue-resolution filter, player no-op,
  defaults, scenario capture.

Existing suites also gain coverage: `CueTests`, `CuePanelTests`, `ProjectTests`, `PlayerTests`,
`SystemsTests`, `ZoneTests`, `EntityTests`, `ScenarioTests`, `ScenarioForkTests`, `SpawningTests`,
`SelectionTests`.

## Headless validation

### 1. The clock advances and rolls over

Run four `AdvancePeriod` ops from `Clock.start`.

Expected: day 1 lunch, day 1 afternoon, day 1 evening, day 2 morning; the derived weekday is Monday
on day 1 and Tuesday on day 2. No undo step is recorded.

### 2. Waits block and resume

Build a cue with `AwaitPeriod Lunch`, tick it at morning, advance the clock to lunch, and tick again.

Expected: the cue holds `AwaitPeriodState Lunch` until the clock matches, then advances past the wait
on the first tick after the change. An already-lunch clock completes the wait in the same tick.

Build a cue with `AwaitClock (2, Afternoon)` and advance from day 1 morning through day 2 morning.

Expected: the cue does not complete until day 2 afternoon. At day 2 evening it does not complete
either; it waits for the next afternoon. A hand-authored `AwaitClock(0, ...)` reports a no-op and
performs nothing.

### 3. A trigger is gated by its window

Create an interactable trigger with `Only (days = [Monday], periods = [Morning])` and a clock at
day 1 morning.

Expected: it is the tracked interactable, shows its prompt and fires. Advance to lunch: it is not
tracked, shows no prompt and does not fire. Advance to Tuesday morning: still not tracked.

Repeat with a non-interactable trigger: it fires once on the rising edge while inside its window, and
does not fire outside it. Opening the window while the player is already inside fires once; closing
and reopening fires again. Start a trigger cue just before its window closes, advance past the
window, and confirm the already-fired cue continues.

### 4. An actor placement is gated by its window

Create two placements of the same actor asset and name, one at a morning-only position and one at an
afternoon-only position.

Expected: at morning, the morning placement is present (body added) and the afternoon one has no body;
`RemoveActor`/`Animate`/`MoveActor` address only the present one. At afternoon, the two swap. An
in-flight move on the morning placement stops when the window closes.

### 5. The player is not special-cased

Point the player designation at an actor whose window excludes the current time.

Expected: `playerInput`, `cameraFollow` and `animate` do nothing, exactly as when no player is bound.
Advancing into her window resumes control. No diagnostic is emitted; this is an authoring choice.

### 6. Persistence and compatibility

Set different windows on an actor and a trigger, save the project, reload it, and confirm the windows
survive. Register and fork a scenario containing them; confirm the windows travel.

Load a project file written before the feature (no `Availability` fields, no time cue cases).

Expected: it loads, every actor and trigger is `Always`, and the cue runs without the new cases.
A cue containing the new cases round-trips through the project file.

## Device walkthrough

1. Open the editor and find the **Miscellaneous** panel. Confirm it shows the day, derived weekday and
   period, starting at day 1, Monday, morning. This is the editor readout; the panel is not submitted
   while playing, and no play-mode HUD is part of this feature.
2. Press **Advance period** four times. Confirm the readout rolls through lunch, afternoon and
   evening, then day 2, Tuesday, morning, and that no undo step appears. Set the day and period directly
   with the **Day** drag and the **Period** combo and confirm the weekday follows the day number.
3. Select an actor. In the Inspector, confirm the availability control starts at **Always available**.
   Turn it off; check Monday and Morning only. Confirm one Ctrl+Z undoes the whole edit to the previous
   value and Ctrl+Y restores it.
4. Repeat for a trigger, and confirm its **Enabled** checkbox remains independent. Load or author a
   full `Only` (every period and weekday checked) and confirm the Inspector displays it as always
   available.
5. Select a cue and add **Advance period**, **Await period** and **Await clock**. Confirm the period
   combo and day field edit the selected op and each edit is one undo step; confirm the rows read
   `Advance period`, `Await period: Morning`, `Await day 2, Afternoon`; confirm the day field cannot
   go below 1.
6. Enter play mode with two scheduled actor placements. Confirm only the in-window placement is
   visible, the player does not collide with the other, and walking through the absent one's position
   is unobstructed.
7. Return to edit mode and confirm both placements are visible and selectable, and that the
   out-of-window trigger volume is still visible and selectable.
8. Schedule the player's actor out of the current window, enter play, and confirm input and the camera
   do nothing; advance into her window and confirm control resumes. This is expected, not an error.
9. Save, reload the project, and confirm the windows and time ops are unchanged. Register and fork
   a scenario containing them, then clear it, and confirm the availability travels and is dropped
   with the contents.

## Expected failures / not in scope

- A project that schedules the player out is accepted; the player simply has no control until she is
  available. This is deliberate.
- Two characters or interactions scheduled for the same time both run; the author decides whether
  that is intended. The engine does not warn or arbitrate.
- Props and waypoints have no windows and are unchanged.
- The clock is not saved; restarting the game starts at day 1 morning.
- The readout is the editor's Miscellaneous panel; a play-mode HUD is out of scope for this feature.
