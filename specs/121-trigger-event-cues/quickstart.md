# Quickstart: Trigger Event Cues

**Feature**: `121-trigger-event-cues` · **Date**: 2026-12-28

This is the validation/run guide for the feature. Exact code shapes are in
[data-model.md](./data-model.md) and [contracts/](./contracts/); implementation details and task
ordering belong to `tasks.md`.

## Prerequisites

- .NET 10 SDK (`net10.0`) and the repository native libraries (see `README.md`).
- Run commands from the repository root (`/home/fswadling/Repos/Sugoi`).
- Headless tests need no GPU, window or asset files beyond the existing test fixtures.

## Build and automated checks

```bash
dotnet build
dotnet test test/Sugoi.Tests.fsproj
```

Focused run while developing:

```bash
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~SystemsTests|FullyQualifiedName~CuePanelTests|FullyQualifiedName~ProjectTests|FullyQualifiedName~McpTests|FullyQualifiedName~ZoneTests|FullyQualifiedName~ScenarioTests"
```

Expected headless coverage:

- **Trigger runtime (`SystemsTests`)** (US1, US3, FR-002–FR-006, FR-010–FR-011):
  - Enter cue fires once on entry, does not re-fire while stationary, fires again on re-entry.
  - Exit cue fires once on real departure, not while stationary outside, not on disable, not with
    no live player, not when the player designation changes, and not after `resetTriggers`.
  - Distinct enter/exit cues fork the correct cue; empty `Fin` cues fork nothing; a running cue's
    progress is preserved.
  - Interact cue fires once per E press only for the nearest trigger with a non-`Fin` interact cue;
    entering alone does not fire it; a trigger whose interact cue is `Fin` is never tracked,
    prompt-free and never fires an interact cue.
  - Disabling/re-enabling while inside yields no exit on disable and a fresh entry on re-enable.
  - Player designation change, play stop/resume and zone switch clear occupancy without firing
    exit; a fresh start with a player inside fires enter once.
  - Overlapping non-interactable triggers changing state in the same update both fork their cues
    independently without suppression.
  - No event cue fires while editing, and `Triggered` occupancy is never captured as authored state.
  - Trigger evaluation allocates nothing per update (existing `TestSupport` allocation pattern).
- **Editor state and undo (`CuePanelTests`, `SelectionTests`, `SpawningTests`, `ZoneTests`)** (US2,
  FR-003, FR-007–FR-009):
  - `resetTriggerEditor` resets all three event states on trigger change and leaves them alone for
    the same trigger; per-event selections/buffers are independent; screen Cue panel state stays
    separate.
  - Editing one event cue commits exactly one `TriggerSet`; the other two cues are unchanged;
    undo/redo restores the edited cue; no-op edits record nothing.
  - Trigger duplication/delete/undo copies all three cues; `Triggered` stays runtime-only.
- **Persistence and scenarios (`ProjectTests`, `ScenarioTests`, `ScenarioForkTests`,
  `GameplayStateTests`)** (FR-009):
  - Save/reopen round-trips three distinct event cues and an all-`Fin` trigger; scenario
    capture/fork/restage and zone delete/restore preserve cues; `TriggerDto` carries `Cues` with
    no `Interactable`/single `Cue` and no occupancy; restored triggers start unoccupied;
    `projectVersion` is `4` with no legacy migration.
- **Automation (`McpTests`)** (FR-012):
  - `triggerJson` exposes `cues.enter/exit/interact`; `get_cue` and `set_trigger_cue` require an
    `event` selector for trigger refs; missing/invalid event errors name accepted values; only the
    selected event changes, one undo step, identical cue is a no-op; `set_trigger` no longer takes
    `interactable` and preserves cues; run-state cue rejection checks all three cues; screen-cue
    `get_cue {}`/`set_cue` operations remain unchanged.

## Manual validation in the editor and play

Start the application from the repository root (`dotnet run`) and use the `start` zone.

### Authoring (US2)

1. Spawn or select a trigger. The Inspector shows Radius, Height, Prompt, Enabled and three
   stacked cue sections: **On enter**, **On exit**, **On interact**. There is no Interactable
   checkbox.
2. Author a visible/audible action in **On enter** and a different action in **On exit** (for
   example a `Print` or `Exposit` in one and a distinct `Print` in the other). Confirm editing one
   tree does not change the other two and that undo/redo steps are one per accepted edit.
3. Clear **On interact** to `Fin`; confirm the trigger is not interactable. Author any non-`Fin`
   interact cue (and a prompt); confirm it becomes interactable. Switch selection between two
   triggers and between the three cues; confirm no node selection or typed text leaks.
4. With play stopped, edit the trigger's cues and observe that no cue runs or fires and trigger
   occupancy does not change; save/capture the scenario and confirm only the three cues are stored
   (no occupancy state). Start play and confirm the authored cues act from the fresh play session.

### Play edges (US1)

1. Place an actor in the zone, designate it as the player, and place a trigger around a doorway.
   Enter play (Backtick). Walk the player into the trigger: the enter cue runs once; stand still and
   confirm no repeat; walk out: the exit cue runs once; walk back in: enter runs again.
2. Give the trigger an empty enter cue and a non-empty exit cue; confirm entering is silent and
   leaving runs the exit cue. Give it distinct enter/exit cues and confirm the right cue runs on
   each edge.
3. While the player stands inside, disable the trigger from a cue/editor state and move out/re-enable
   around the player: no exit fires on disable; re-enabling with the player still inside runs the
   enter cue once; disabling while outside and moving through fires nothing.
4. Overlap two non-interactable triggers with distinct enter/exit cues and have the player enter
   and leave both in the same update: both triggers fire their own cues independently, with no
   suppression between them.

### Interaction and prompt (US3)

1. With a non-`Fin` interact cue and prompt, enter the trigger: prompt appears, the interact cue
   does not fire on entry. Press E: interact cue runs once; hold E across frames: no repeat.
   Leave: prompt disappears and the exit cue (if authored) fires once.
2. Clear the interact cue to `Fin` (with an enter cue authored): enter/press E/leave; no prompt, no
   interact cue, enter/exit cues still fire on their edges.
3. Overlap two interactable triggers; confirm the nearest prompt wins, E runs only the nearer
   interact cue, and each trigger's enter/exit still tracks independently.

### Session and zone boundaries

1. Stand inside a triggered volume and stop play (Backtick): no exit cue fires. Resume play while
   still inside: the enter cue fires once as a fresh entry. Move the player out while editing and
   resume: no exit cue is fired for the stop.
2. With a trigger containing the player, switch active zone (or use a cue `SetZone`): no exit cue
   fires for the outgoing zone. Return to the zone with the player inside: enter fires fresh.
3. Change the player designation (disable/enable the player via a cue or editor) while triggers
   contain the old player: no exit cue fires for the old designation; a new player inside fires
   enter as a fresh entry.

### Persistence, undo and automation

1. Save/reopen the project; capture, fork and restage a scenario containing the trigger; duplicate
   it; delete and undo; confirm all three cues survive exactly.
2. Using the editor automation interface, read `get_cue` for a trigger with `event` set to
   `enter`, `exit`, and `interact`; set one with `set_trigger_cue` and confirm only that event
   changes as one undo step. Check `set_trigger` edits radius/height/prompt without altering cues
   and that omitted/invalid event values fail with a clear message. Confirm the screen-cue
   operations (`get_cue` with no arguments, `set_cue`) behave unchanged.

### Performance and regression check (FR-010, SC-007)

1. Run the headless allocation assertion (`test/SystemsTests.fs`) and confirm repeated trigger
   updates perform no per-frame allocation churn.
2. On the target platform, run a representative route with triggers active and record the frame
   rate: confirm the project's 60 FPS target is maintained with no measurable regression versus
   the same scene/route before the feature (or record the measured result for the target environment).
