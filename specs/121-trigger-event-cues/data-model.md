# Data Model: Trigger Event Cues

**Feature**: `121-trigger-event-cues` · **Date**: 2026-12-28

No new source module or subsystem. All authored values remain in `world/Entity.fs` and travel
through the existing `TriggerSet` command, zone capture/restore, scenario capture/fork and project
codec.

## Authored model

### TriggerCues

Location: `world/Entity.fs` (after `Cue.fs`, beside `TriggerState`).

```fsharp
[<Struct>]
type TriggerCues =
    { Enter : Cue.Cue
      Exit : Cue.Cue
      Interact : Cue.Cue }

let noTriggerCues : TriggerCues =
    { Enter = Cue.Fin
      Exit = Cue.Fin
      Interact = Cue.Fin }
```

- **Empty cue**: `Fin` is the canonical no-op cue for every event. No `option`/`voption` wrapper
  and no separate "authored" flag.
- **Trigger event selector**: `TriggerEvent = Enter | Exit | Interact` and pure helpers
  `cueForEvent` / `withEventCue` select/replace one event cue without duplicating three record
  updates at editor/MCP call sites.
- **Derived interactability**: `isTriggerInteractable` is true exactly when
  `Cues.Interact <> Fin`. An empty interact cue means prompt tracking, E-key interaction and
  interact cue firing are unavailable; enter/exit cues are unaffected.

### TriggerState

Location: `world/Entity.fs`; replaces the old `Interactable : bool` and `Cue : Cue.Cue` fields.

```fsharp
[<Struct>]
type TriggerState =
    { Base : Entity
      Radius : float32
      Height : float32
      Prompt : string
      Cues : TriggerCues }
```

- `Base` carries name, transform, enabled/visible/selectable/draggable flags as before.
- `Radius`/`Height` remain the cylinder shape; `Prompt` is authored text shown only while the
  trigger is the tracked nearest interactable trigger (empty prompt shows nothing).
- New triggers are created by `Zone.defaultTrigger` (`world/Zone.fs`) with `Radius = 1.0`,
  `Height = 2.0`, `Prompt = ""`, `Cues = noTriggerCues`.
- `Trigger` remains `{ State : TriggerState; mutable Triggered : bool }`, where `Triggered` is
  runtime occupancy only.
- **Invariants**:
  - `Cues` is always present and all three fields are valid authored cues (including `Fin`).
  - Interactability is derived, never stored; no authoring path writes a separate flag.
  - Occupancy is never in `TriggerState` and never captured by `Zone.captureTrigger`,
    `ScenarioZone.capture`, project serialization or undo payloads.

### TriggerDto / TriggerCuesDto

Location: `world/Project.fs`.

```fsharp
[<SymbolicExpansion>]
type TriggerCuesDto =
    { Enter : Cue.Cue
      Exit : Cue.Cue
      Interact : Cue.Cue }

[<SymbolicExpansion>]
type TriggerDto =
    { Base : EntityDto
      Radius : float32
      Height : float32
      Prompt : string
      Cues : TriggerCuesDto }
```

- `toTriggerDto` / `ofTriggerDto` map directly; removed `Interactable` and single `Cue` fields are
  not read or written.
- **Version**: bump `projectVersion = 4` for the incompatible trigger DTO shape. The specification
  states there are no legacy projects and no compatibility/migration path is required; update the
  repository's `project.manifest` version line to `4` (it contains `Triggers []`, so only the
  version changes). Files carrying the old v3 trigger shape are rejected as unsupported.
- Scenario contents and zone restore carry `TriggerState` directly (`ScenarioZone.capture`,
  `Zone.captureZone`/`occupyZoneWith`, `Command.TriggerCreate/TriggerDelete/TriggerSet`), so all
  three cues follow unchanged.

## Runtime model

### Trigger occupancy and observed player

Location: `world/Entity.fs` (`Trigger.Triggered`) and `world/Zone.fs` (`Zone` runtime fields).

- **Occupancy (`Trigger.Triggered`)**: true iff the trigger was enabled and contained the live
  designated player on the previous play update. Recomputed in place by
  `Systems.updateTriggers`; never authored or persisted.
- **Observed player (`Zone.TriggerPlayer : Handle voption`)**: runtime-only record of the last
  player designation seen by the trigger system. Used to detect a designation change without
  touching every `zone.Player <-` writer. Not part of `ZoneContents`, staging, scenarios or
  project files. Initialised to `ValueNone` in `Zone.create` and `Zone.occupyZoneWith`.

### State transitions

For each live trigger during a play update, with `P` = live designated player position or none:

| Prior occupancy | Condition | New occupancy | Cues |
|---|---|---|---|
| any | trigger disabled, or `P` is none | false | none (clear silently) |
| any | player designation changed (`zone.Player` differs from observed) | false before evaluation; then normal evaluation for the new player | no exit for previous player; new live player inside counts as fresh entry |
| false | enabled and cylinder contains `P` | true | fork `Cues.Enter` beside running cue (skips `Fin`) |
| true | enabled and cylinder still contains `P` | true | none (remaining inside is not an entry) |
| true | enabled, live player `P` is outside cylinder | false | fork `Cues.Exit` beside running cue (skips `Fin`) |

**Interaction tracking** (per update):
- `closest` is set to `ValueNone` before scanning.
- Only enabled triggers containing `P` with `Cues.Interact <> Fin` are candidates; the nearest by
  distance to the cylinder centre wins, exactly as spec 029.
- The interact-key path resolves `closest` and forks `Cues.Interact` once per press; a missing,
  stale or `Fin` interact cue forks nothing.

### Reset boundaries

- **`Systems.resetTriggers zone`**: sets every live trigger's `Triggered <- false` and sets
  `zone.TriggerPlayer <- zone.Player`; emits no cues.
- **Play/edit transition (`GameplayScreen.update`)**: captures `wasEditing` before
  `Editor.update`; when `state.Editing` changes (stopping or starting/resuming play), calls
  `resetTriggers` on the active zone and sets `state.InteractableTrigger <- ValueNone`. Starting or
  resuming with the player inside therefore evaluates as a fresh entry and may fire `Enter`; no
  exit is fired for the stop.
- **Zone switch (`GameplayState.swapZone`)**: resets both the outgoing and incoming zones and
  clears `state.InteractableTrigger <- ValueNone`. The outgoing zone fires no exit; the incoming
  active zone starts fresh.
- **Zone restore/staging (`Zone.occupyZoneWith`/`replaceZones`)**: triggers are occupied with
  `Triggered = false`; `TriggerPlayer` is cleared; `replaceZones` already clears
  `InteractableTrigger`.
- **Player designation change**: detected inside `updateTriggers` by comparing `zone.Player` with
  `zone.TriggerPlayer`; no exit cue for the old player, occupancy starts false for the new
  evaluation, and a new live player already inside a trigger counts as a fresh entry.
- **Disable/re-enable**: disabling clears occupancy silently; re-enabling while the player is still
  inside produces a fresh entry (`Enter` fires if authored), matching existing spec-029
  re-detection.

### Interact cue and prompt

- `InteractableTrigger` (gameplay screen runtime) remains the tracked nearest interactable ref;
  now populated only for triggers whose `Cues.Interact` is non-empty.
- `GameplayScreen.promptText` reads the tracked trigger's `Prompt`; an empty prompt still renders
  nothing. Clearing/changing the interact cue in the editor updates interactability and prompt
  tracking without touching enter/exit behaviour.
- `Interact` never fires on entry; only on an E-key press while tracked, once per press.
- No event cue runs or fires in edit mode; trigger occupancy is runtime-only and is never included
  in captures, saves or undo steps.

## Validation and errors

- No new validation is required for cue values: any authored `Cue` (including `Fin`) is valid for
  each event, and the existing cue-tree authoring rules (no run-state forms) continue to apply.
- The editor automation interface validates its event selector against `enter`, `exit`, `interact`
  and fails loudly with a message naming the accepted values for any other/missing selector.
- `isTriggerInteractable` treats any non-`Fin` interact cue as interactable; an empty `Fin` cue is
  never an error.
