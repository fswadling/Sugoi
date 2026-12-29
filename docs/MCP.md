# MCP Editor Server

Sugoi can expose its live editor to local agent clients through an in-process
[Model Context Protocol](https://modelcontextprotocol.io) server over **Streamable HTTP**.
It is a development aid: it runs only when asked, binds only to loopback, and serves only while
the gameplay screen is in **edit mode**.

## Starting the server

```sh
# Disabled by default — no listener, no change.
dotnet run

# Enabled on the default port 7317.
dotnet run -- --mcp

# Enabled on another port (1..65535).
dotnet run -- --mcp=7399
```

On success the game prints `MCP: listening on http://127.0.0.1:<port>/mcp`. An invalid port is
reported and disables the server; a port that is already busy is reported and the game continues
normally without an endpoint. There is no authentication or TLS — this is for local use only.

A client that speaks Streamable HTTP can point at the endpoint directly:

```json
{
  "mcpServers": {
    "sugoi": { "url": "http://127.0.0.1:7317/mcp" }
  }
}
```

The server identifies itself as `sugoi` and exposes its tools and resources through the standard
`initialize`, `tools/list`, `tools/call`, `resources/list` and `resources/read` methods.

In this repository's Zed setup, the `Run game` task starts the engine with `--mcp`, and
`.zed/settings.json` registers `http://127.0.0.1:7317/mcp` as the `sugoi` context server so the
Zed agent can connect once the game is running.

## What it is (and is not)

The server is a thin transport over the **same editor** the author uses:

- **Edit mode only.** Calls are served only while the gameplay screen is active and `Editing` is
  true. Otherwise a tool call or resource read returns a structured edit-mode error and changes
  nothing. Discovery (`initialize`, `tools/list`, `resources/list`) is always available.
- **One call, one undo step.** Every accepted mutation goes through the editor's write paths and
  adds exactly one step to the one undo history. Refusals add zero steps. Reads and resources never
  change state or history.
- **Active zone rules.** Entity and zone-setting mutations name a zone that must be the active
  zone; switch first with `switch_zone`. Reads may inspect any present zone. Selection parity
  matches the editor: spawning or duplicating selects the new entity, and deleting the selected
  entity clears selection.
- **Scene vs library persistence.** Scene edits report `"persisted": false`; scenario-library edits
  report `"persisted": true` and are written automatically to `project.manifest` by the existing
  persistence path.
- **No play, runtime, audio or camera control.** The surface is inspection and authoring only, and
  there is no direct file-system access or arbitrary code execution.

## Threading and failure behaviour

Transport threads only enqueue requests into an in-process service; they never touch game state.
`Shell` drains the queue on the game's frame thread once per frame, before the screen update, so an
edit becomes visible and persists in that same frame. Calls are served one at a time in arrival
order.

A request that is not served within about five seconds returns a structured timeout error and is
cancelled; if it had not been claimed by a pump it is never applied. If a timed-out call was already
claimed, the caller receives the real result instead. A disconnected client leaves the service
healthy and cannot leave a half-applied edit behind.

## Result envelope

Every tool result is a single text content block containing JSON:

- success: `{ "ok": true, ... }` with `isError = false`;
- failure: `{ "ok": false, "error": "<message>" }` with `isError = true`.

Authoring failures — bad arguments, stale or ambiguous references, unknown assets, capacity limits,
invalid s-syntax, wrong mode — are structured errors and leave state unchanged. Internal invariant
failures remain programming errors.

## Conventions

- **Entity references** are opaque strings `<kind>:<index>:<generation>:<epoch>`, where `kind` is
  `actor`, `prop`, `part`, `waypoint` or `trigger`. Mutations target refs (plus the `zone`
  argument); names are lookup inputs only, and an ambiguous name errors. A part ref is scoped by its
  environment epoch and becomes stale when the environment changes.
- **Transforms** read as
  `{ position:{x,y,z}, rotation:{ quaternion:{x,y,z,w}, eulerDegrees:{pitch,yaw,roll} }, scale:{x,y,z} }`.
  Input may supply `rotation.quaternion` or `rotation.eulerDegrees` (engine convention, degrees);
  supplying both with conflicting values errors; omitted fields are unchanged (identity on spawn).
- **Actor physics** is `{ mobility: "Dynamic"|"Kinematic"|"NoPhysics", mass, friction, restitution,
  gravityFactor }` with the engine's existing ranges enforced.
- **s-syntax** is used for authored values. A cue string encodes a `Cue.Cue` value and a scenario
  contents string encodes a **bare scenario fragment** (its zones and cue) — the same syntax as
  `project.manifest`, without the project wrapper. Run-state (`…State`) cue forms are produced at
  runtime and are rejected as authored input; reads still succeed and report `executing: true`.
- **Environment parts** are addressable as `part` refs (list/read/rename/transform/flags/duplicate/
  delete). They are scene-only and are never captured into scenarios.
- **Trigger event cues** are read and written per event. A trigger object carries
  `cues: { enter, exit, interact }`, each an authored-cue s-syntax string (`Fin` is empty). There is
  no `interactable` field: a trigger is interactable exactly when its `interact` cue is non-`Fin`.
  Trigger cue reads and writes require an `event` selector whose exact value is `"enter"`, `"exit"`
  or `"interact"`; a missing or unknown value is a structured error naming the accepted values.
  The project format is version `4`; trigger cue compatibility with older project files is not
  provided.

## Tool surface (V1)

### Editor, assets and history

| Tool | Arguments | Result |
|---|---|---|
| `get_state` | none | screen/mode, active zone, selection ref, fade, advents, dialogue, cue `{executing}`, undo/redo depth |
| `get_diagnostics` | none | recent reports `[{message, count}]` and total |
| `get_history` | none | `{ undo: [label], redo: [label] }` |
| `undo` / `redo` | none | `{ changed, label? }`, the same history as `Ctrl+Z`/`Ctrl+Y` |
| `list_assets` | none | actors (id, name, clips, morphs, manualMorphs, portraits), environments, props, music, sounds |
| `get_asset` | `{ kind, id }` | one asset catalogue entry; unknown ids error |
| `get_cue_reference` | none | `{ "ok": true, "text": "…" }` — the cue vocabulary and s-syntax argument shapes |

### Zones

| Tool | Arguments | Result |
|---|---|---|
| `list_zones` | none | present zones with counts, environment id, active flag, player ref |
| `get_zone` | `{ zone }` | light, skydome, environment, props, actors, waypoints, triggers, parts, player |
| `add_zone` | `{ name }` | adds and activates an empty zone |
| `switch_zone` | `{ zone }` | makes that zone active |
| `delete_zone` | `{ zone }` | deletes an inactive zone |
| `set_zone_environment` | `{ zone, assetId }` | active zone only; stages the environment |
| `set_zone_light` | `{ zone, pitch?, yaw?, color?, ambient? }` | active zone only; partial edit |
| `set_zone_skydome` | `{ zone, enabled?, zenith?, horizon? }` | active zone only; partial edit |

### Layers

Layers are addressed by the numeric `id` returned in a zone's `layers` list (`list_zones`/`get_zone`).
All layer mutations require the active zone and record one step on the shared history.

| Tool | Arguments | Result |
|---|---|---|
| `set_layer_settings` | `{ zone, layerId, visible?, collision?, streaming? }` | partial edit of a layer's settings; `streaming` is `{ mode: "Manual", loaded? }` or `{ mode: "Proximity", loadDistance?, unloadDistance?, dwellSeconds? }`; invalid proximity values are refused |
| `rename_layer` | `{ zone, layerId, name }` | trimmed, non-empty name |
| `set_layer_placement` | `{ zone, layerId, position?, rotation?, scale? }` | partial placement edit with the same transform input as `set_transform`; validated finite, positive uniform scale |
| `make_layer_editable` | `{ zone, layerId }` | `Linked` → `Editable` (requires `State = Active`) |
| `reset_layer` | `{ zone, layerId }` | resets an editable layer to its source layout, preserving placement and streaming settings |
| `remove_layer` | `{ zone, layerId }` | removes the layer from the active zone |

### Entities

Entity mutations require the active zone and mirror the editor's selection behaviour. All kinds
share `name`, `transform` and the flags `enabled`, `visible`, `selectable`, `draggable`.

| Tool | Arguments | Result |
|---|---|---|
| `list_entities` | `{ zone, kind?, name? }` | entity summaries with refs |
| `get_entity` | `{ zone, ref?, kind?, name? }` | full entity: shared base, transform, flags and kind fields |
| `spawn_actor` | `{ zone, assetId, name?, transform? }` | kinematic actor, returns its ref |
| `spawn_prop` | `{ zone, assetId, name?, transform? }` | prop, returns its ref |
| `spawn_waypoint` | `{ zone, name?, transform? }` | waypoint, returns its ref |
| `spawn_trigger` | `{ zone, name?, transform? }` | default trigger, returns its ref |
| `delete_entity` | `{ zone, ref }` | deletes any editable kind, including parts |
| `duplicate_entity` | `{ zone, ref, name? }` | copies authored properties and selects the copy |
| `rename_entity` | `{ zone, ref, name }` | trimmed non-empty name |
| `set_transform` | `{ zone, ref, position?, rotation?, scale? }` | one transform step |
| `set_entity_flags` | `{ zone, ref, enabled?, visible?, selectable?, draggable? }` | partial flag edit |
| `set_actor_physics` | `{ zone, ref, mobility?, mass?, friction?, restitution?, gravityFactor? }` | actor only, validated ranges |
| `set_trigger` | `{ zone, ref, radius?, height?, prompt? }` | trigger only; shape/prompt edit, cues preserved |
| `link_waypoint` | `{ zone, ref, next: ref \| null }` | waypoint only; `null` ends the chain |
| `set_player` | `{ zone, ref \| null }` | actor ref designates the player; `null` clears |

### Cue and advents

| Tool | Arguments | Result |
|---|---|---|
| `get_cue` | `{}` or `{ zone, ref, event }` | `{ cue: "<s-syntax>", executing }`; trigger reads require `event` = `enter` \| `exit` \| `interact`; reads succeed while running |
| `set_cue` | `{ cue }` | authored cue only; replaces the screen cue (resetting a mid-run cue) |
| `set_trigger_cue` | `{ zone, ref, event, cue }` | authored cue only for one trigger event; `event` = `enter` \| `exit` \| `interact`; one undo step, identical cue is a no-op |
| `list_advents` | none | sorted flag names |
| `add_advent` | `{ name }` | trimmed; blank/duplicate errors |
| `remove_advent` | `{ name }` | absent errors |

### Scenarios

| Tool | Arguments | Result |
|---|---|---|
| `list_scenarios` | none | ordered `[{ name, registered, zoneCount, cueExecuting? }]` |
| `get_scenario` | `{ name }` | `{ name, registered, contents? }`; unregistered succeeds with no contents |
| `add_scenario` | `{ name }` | trimmed; blank/duplicate errors |
| `clear_scenario` | `{ name }` | registered scenario only; clears contents, keeps name |
| `delete_scenario` | `{ name }` | removes name and contents |
| `register_scenario` | `{ name }` | captures all present zones and the screen cue; refused while the cue is mid-run |
| `fork_scenario` | `{ name }` | registered scenario only; materialises zones/entities/cue in one step |
| `set_scenario_contents` | `{ name, contents }` | bare s-syntax fragment; creates at the end or replaces in place |

## Resources

| URI | Contents |
|---|---|
| `sugoi://state` | the `get_state` JSON |
| `sugoi://project` | the scenario library as project-file s-syntax |
| `sugoi://assets` | the `list_assets` JSON |
| `sugoi://diagnostics` | the `get_diagnostics` JSON |
| `sugoi://cue-reference` | the raw cue reference text (the `text` payload of `get_cue_reference`) |

Resource reads go through the same frame-thread queue and edit-mode gate as tool calls.

## Authoring a scenario

1. `list_scenarios` and `get_scenario { "name": "Intro" }` — the contents are a bare scenario
   fragment in s-syntax.
2. Edit the fragment (zones with staging, narrative entities, waypoint chains by index, trigger
   cues, the scenario cue) and install it with
   `set_scenario_contents { "name": "Intro", "contents": "<s-syntax>" }`.
3. The library updates as one undo step and `project.manifest` is written automatically. `undo`
   reverses it and rewrites the file.
4. `fork_scenario { "name": "Intro" }` materialises the scenario into the live scene as one undo
   step and selects nothing; a target zone that lacks room is refused with no scene change.

## References

- Specification: [spec.md](../specs/108-mcp-editor-server/spec.md)
- Contract: [contracts/mcp-editor.md](../specs/108-mcp-editor-server/contracts/mcp-editor.md)
- Data model: [data-model.md](../specs/108-mcp-editor-server/data-model.md)
- Design decisions: [research.md](../specs/108-mcp-editor-server/research.md)
- Quickstart: [quickstart.md](../specs/108-mcp-editor-server/quickstart.md)
