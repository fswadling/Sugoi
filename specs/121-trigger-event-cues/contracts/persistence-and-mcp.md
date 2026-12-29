# Contract: Persistence and editor automation

**Feature**: `121-trigger-event-cues`

## Project and scenario persistence

`world/Project.fs` replaces the old trigger DTO fields in place:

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

- `toTriggerDto` / `ofTriggerDto` map `TriggerState` directly (`Cues` ↔ `CuesDto`); the former
  `Interactable` and single `Cue` fields are gone.
- `projectVersion` bumps to `4` for the incompatible trigger DTO shape; update the repository
  `project.manifest` version line to `4` (it has `[Triggers []]`, so only the version changes).
  Per the clarification there are no legacy projects and no compatibility/migration path is
  required; old v3 trigger-bearing files are rejected as unsupported (decode fails loudly).
- No optional-field stripping or legacy fallback is added for trigger cues.
- Scenario capture/fork/restage, zone delete/restore, trigger duplication, undo/redo and
  `Project.encode`/`decode` carry `TriggerState.Cues` automatically through existing record-based
  capture and DTO conversion paths. No new command or scenario field is needed.

## Editor automation tools (`mcp/Tools.fs`, `mcp/Wire.fs`, `docs/MCP.md`)

### `triggerJson`

Replace `interactable` and `cue` with one `cues` object:

```json
{
  "ref": "trigger:0:0:0",
  "kind": "trigger",
  "name": "Area",
  "radius": 1.0,
  "height": 2.0,
  "prompt": "",
  "cues": {
    "enter": "Fin",
    "exit": "Fin",
    "interact": "Fin"
  }
}
```

Each cue string is the existing authored-cue s-syntax encoding (`Project.encodeCue`).

### Event selector

The trigger cue read/write tools accept a required `event` string with one of the exact values:

- `"enter"`
- `"exit"`
- `"interact"`

A missing or unknown event selector returns a structured tool failure whose message names the
accepted values; it must not silently default to another event.

### `get_cue`

| Arguments | Behaviour |
|---|---|
| `{}` | Unchanged: read the screen cue and return `{ cue, executing }` |
| `{ zone, ref, event }` | Read one event cue of a live trigger in the active zone; return `{ cue, executing }` for that event |
| `{ zone }` or `{ ref }` without the other, or trigger ref without `event` | Structured failure explaining the accepted shapes/values |
| `{ zone, ref }` with non-trigger ref or dead ref | Same failures as before (`requires a trigger`, `not live`, etc.) |

### `set_trigger_cue`

| Arguments | Behaviour |
|---|---|
| `{ zone, ref, event, cue }` | Decode/validate the authored cue (reject run-state forms), resolve the trigger in the active zone, compare only the selected event cue, and if changed commit one `TriggerSet` through `Selection.updateTriggerRef`; identical value returns `changed: false` with no undo step |
| Missing/invalid `event` | Structured failure naming accepted values |
| Invalid cue, non-trigger/stale ref, non-active zone | Existing failure messages preserved |

The result remains `{ changed, persisted: false, ref }` (plus any existing fields). The update
touches only `Cues.<event>` and leaves the other two event cues untouched.

### `set_trigger`

Remove the `interactable` argument from the schema/description and update `setTrigger` to edit only
`radius`, `height`, and `prompt`; `Cues` is preserved unchanged. The returned `trigger` object uses
the new `triggerJson` shape.

### Cue execution checks and reference text

- `containsExecutingCue` (scenario contents validation) checks all three trigger cues:
  `enter`, `exit`, and `interact` must contain no run-state forms, just as a single trigger cue
  was checked before.
- `get_cue_reference` text and `docs/MCP.md` describe the per-event cues and the required `event`
  selector; the `set_trigger` row drops `interactable`; the `get_cue`/`set_trigger_cue` rows show
  `event` and the new result/tool shapes. No legacy tool compatibility is provided.
- Tool definitions in `mcp/Tools.fs` list `event` for `get_cue` and require `event` for
  `set_trigger_cue`; `set_trigger` no longer advertises `interactable`.

## Tests

- `ProjectTests`: encode/decode round-trip with all three cues populated and with empty `Fin`
  cues; scenario capture/fork/restage preserves cues; no legacy migration test.
- `McpTests`: `triggerJson` carries `cues` and not `interactable`/`cue`; `get_cue` per event;
  `set_trigger_cue` per event changes one cue, one undo step, identical no-op; missing/invalid
  event errors; `set_trigger` shape/prompt edits preserve cues; `containsExecutingCue` rejects a
  run-state form in any of the three cues; `set_trigger` no longer accepts `interactable`.
- Update test trigger fixtures in `EntityTests`, `ZoneTests`, `ScenarioTests`, `ScenarioForkTests`,
  `SpawningTests`, `SelectionTests`, `GameplayStateTests` and `McpTests` for the new
  `TriggerState.Cues` shape.
