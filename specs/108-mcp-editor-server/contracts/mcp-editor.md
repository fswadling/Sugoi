# Contract: In-Process MCP Editor Server

The external surface of `specs/108`: an MCP Streamable HTTP endpoint served by the running game for
local agent clients, in **edit mode only**.

## Transport and lifecycle

- **Enablement**: disabled by default. `--mcp` starts it on the default port **7317**; `--mcp=<port>`
  selects another port in `1..65535`. An invalid port is reported and disables the server.
- **Binding**: `127.0.0.1` only; no authentication or TLS (local deployment).
- **Endpoint**: Streamable HTTP at `http://127.0.0.1:<port>/mcp` (`MapMcp("/mcp")`), speaking the
  standard MCP initialization, tool and resource methods. Server name: `sugoi`.
- **Startup**: on bind/start success the game prints `MCP: listening on http://127.0.0.1:<port>/mcp`.
  A bind failure is reported via `Diagnostics.reportf` and the game continues with no endpoint.
- **Availability**: discovery (`initialize`, `tools/list`, `resources/list`) is always served; every
  **tool call and resource read** is served only while the gameplay screen is active and
  `Editing = true`. Otherwise it returns a structured error and changes nothing.
- **Threading**: stateful calls are executed on the game's frame thread via the service queue, one
  call at a time, in arrival order. A pending call is served before that frame's screen update; one
  enqueued after a pump is served on the next frame.
- **Timeout**: a call not served within about **5 seconds** returns a structured timeout error and is
  cancelled; if it had not been claimed by a pump it is never applied.
- **Shutdown**: the host is stopped before GPU teardown.

## Conventions

- **Result envelope**: each tool result is a text content block holding JSON:
  - success `{ "ok": true, ... }`, `isError = false`;
  - failure `{ "ok": false, "error": "<message>" }`, `isError = true`.
  Authoring failures (bad args, stale refs, capacity, invalid s-syntax, wrong mode) leave state
  unchanged and add zero history steps.
- **Zone argument**: every zone/entity tool names a `zone`. Reads may name any present zone; every
  **mutation** requires `zone == activeZone` and otherwise returns an error. Switch with `switch_zone`.
- **Entity references**: opaque strings `<kind>:<index>:<generation>:<epoch>`, kind =
  `actor|prop|part|waypoint|trigger`. Reads list refs; mutations target refs (plus `zone`). Stale,
  wrong-zone or environment refs error. Names are lookup inputs only; an ambiguous name errors.
- **Transform**:
  - result: `{ position:{x,y,z}, rotation:{ quaternion:{x,y,z,w}, eulerDegrees:{pitch,yaw,roll} }, scale:{x,y,z} }`;
  - input: position/scale objects; `rotation` may supply `quaternion` or `eulerDegrees` (engine
    convention, degrees); both with conflicting values errors; omitted fields are unchanged (identity
    on spawn).
- **Availability**: `"Always"` or `{ "days": [weekday names], "periods": [period names] }` using
  `Clock.weekdayName`/`Clock.periodName`; unknown names error.
- **Actor physics**: `{ mobility:"Dynamic"|"Kinematic"|"NoPhysics", mass, friction, restitution,
  gravityFactor }`; existing min/max ranges enforced.
- **s-syntax**: cue strings encode a `Cue.Cue` value; scenario contents strings encode a bare
  scenario-contents fragment (zones + cue). Both use the project codec. Run-state (`…State`) cue
  forms are never accepted as authored input.
- **Persistence flag**: mutation results state whether the change is `persisted` (scenario-library
  edit, auto-written to `project.manifest`) or scene-only (not persisted until registered).

## Tool surface (V1)

### Editor, assets and history

| Tool | Arguments | Result |
|---|---|---|
| `get_state` | none | screen/mode, active zone, selection ref, clock (day, weekday, period), fade, advents, dialogue summary, cue `{executing}`, undo/redo depth |
| `get_diagnostics` | none | recent reports `[{message, count}]` and total |
| `get_history` | none | `{ undo: [label], redo: [label] }` (case name + place, no payloads) |
| `undo` | none | `{ changed, label? }`; same history as `Ctrl+Z` |
| `redo` | none | `{ changed, label? }`; same history as `Ctrl+Y` |
| `list_assets` | none | actors (id, name, clips, morphs [all names], manualMorphs [cue-addressable subset], portraits), environments (id, name), props (id, name), music (id, name), sounds (id, name) |
| `get_asset` | `{ kind, id }` | one asset's catalogue entry with the same fields as above; unknown id errors |
| `get_cue_reference` | none | text of the cue vocabulary and s-syntax argument shapes |

### Zones

| Tool | Arguments | Result |
|---|---|---|
| `list_zones` | none | present zones with counts, environment id, active flag, player ref |
| `get_zone` | `{ zone }` | full authored zone summary: staging (environment, light, skydome, props), actors, waypoints, triggers, parts, player |
| `add_zone` | `{ name }` | adds and activates an empty zone (one `ZoneAdd` step); blank/duplicate errors |
| `switch_zone` | `{ zone }` | `ZoneMove` step (or select when already active); frames camera as editor does |
| `delete_zone` | `{ zone }` | `ZoneDelete` step; active/absent zone errors |
| `set_zone_environment` | `{ zone, assetId }` | active zone only; loads/stages the environment as the Asset Browser does (one `SetEnvironment` step) |
| `set_zone_light` | `{ zone, pitch?, yaw?, color?, ambient? }` | active zone only; partial edit, one `SetLight` step |
| `set_zone_skydome` | `{ zone, enabled?, zenith?, horizon? }` | active zone only; partial edit, one `SetSkydome` step |

### Entities

All entity mutations require the active zone and mirror the editor's selection behaviour (spawn and
duplicate select the new entity; deleting the selected entity clears selection). Entity reads include
the read-only `showCollider` debug flag on actors.

| Tool | Arguments | Result |
|---|---|---|
| `list_entities` | `{ zone, kind?, name? }` | summaries (ref, kind, name, transform, flags; kind fields) |
| `get_entity` | `{ zone, ref?, kind?, name? }` | full entity: shared base, transform, flags, kind-specific authored fields; name lookup errors when ambiguous |
| `spawn_actor` | `{ zone, assetId, name?, transform? }` | spawns a kinematic actor (editor default), one `ActorCreate` step, returns its ref; unknown asset/capacity errors |
| `spawn_prop` | `{ zone, assetId, name?, transform? }` | spawns a prop, one `PropCreate` step, returns its ref |
| `spawn_waypoint` | `{ zone, name?, transform? }` | spawns a waypoint, one `WaypointCreate` step, returns its ref |
| `spawn_trigger` | `{ zone, name?, transform? }` | spawns a default trigger, one `TriggerCreate` step, returns its ref |
| `delete_entity` | `{ zone, ref }` | deletes any editable kind (actors, props, parts, waypoints, triggers); stale ref errors; one delete step |
| `duplicate_entity` | `{ zone, ref, name? }` | copies all authored properties (editor Ctrl+D rule; link/trigger shape/prop binding preserved), selects the copy, one create step, returns its ref |
| `rename_entity` | `{ zone, ref, name }` | trimmed non-empty name; one `Rename` step |
| `set_transform` | `{ zone, ref, position?, rotation?, scale? }` | one `Transform` step; rebuilds body/mesh as the engine requires |
| `set_entity_flags` | `{ zone, ref, enabled?, visible?, selectable?, draggable? }` | partial edit; one `EntityFlags` step |
| `set_actor_physics` | `{ zone, ref, mobility?, mass?, friction?, restitution?, gravityFactor? }` | actor only; validated ranges; one `ActorPhysicsSet` step |
| `set_availability` | `{ zone, ref, availability }` | actor or trigger; one availability step |
| `set_trigger` | `{ zone, ref, radius?, height?, interactable?, prompt?, availability? }` | trigger only; one `TriggerSet` step |
| `link_waypoint` | `{ zone, ref, next: ref \| null }` | waypoint only; `null` ends the chain; one `Link` step |
| `set_player` | `{ zone, ref \| null }` | actor ref designates the player (editor promotion rule); `null` clears; one `SetPlayer` step |

### Cue and advents

| Tool | Arguments | Result |
|---|---|---|
| `get_cue` | `{}` for the screen cue, or `{ zone, ref }` for a trigger's authored cue | `{ cue: "<s-syntax>", executing: bool }`; read succeeds even when executing |
| `set_cue` | `{ cue: "<s-syntax>" }` | authored cue only; replaces the screen cue (resetting a mid-run cue) as one `SetCue` step |
| `set_trigger_cue` | `{ zone, ref, cue: "<s-syntax>" }` | authored cue only; one `TriggerSet` step |
| `list_advents` | none | sorted flag names |
| `add_advent` | `{ name }` | trimmed; blank/duplicate errors; one `Advent` step |
| `remove_advent` | `{ name }` | absent errors; one `Advent` step |

### Scenarios

| Tool | Arguments | Result |
|---|---|---|
| `list_scenarios` | none | ordered `[{ name, registered, zoneCount, cueExecuting? }]` |
| `get_scenario` | `{ name }` | `{ name, registered, contents? }`; unregistered succeeds with no contents; unknown name errors |
| `add_scenario` | `{ name }` | trimmed; blank/duplicate errors; one `SetScenario` step |
| `clear_scenario` | `{ name }` | registered scenario only; clears contents, keeps name; unregistered/absent errors; one `SetScenario` step |
| `delete_scenario` | `{ name }` | removes name and contents; absent name errors; one `SetScenario` step |
| `register_scenario` | `{ name }` | existing name only; captures all present zones and the screen cue; refused while `not (ScenarioPanel.canFile cue)`; one `SetScenario` step; persisted |
| `fork_scenario` | `{ name }` | registered scenario only; ensures/stages zones and appends entities + cue fork as one batch step; capacity refusal changes nothing; persisted = false |
| `set_scenario_contents` | `{ name, contents: "<s-syntax>" }` | bare contents fragment; creates at end or replaces in place keeping order; one `SetScenario` step; malformed/out-of-range leaves library and file unchanged; persisted |

## Resources

- `sugoi://state` — the `get_state` JSON.
- `sugoi://project` — the current scenario library encoded as the project-file s-syntax
  (`Project.encode state.Scenarios`).
- `sugoi://assets` — the `list_assets` JSON.
- `sugoi://diagnostics` — the `get_diagnostics` JSON.
- `sugoi://cue-reference` — same text as `get_cue_reference`.

Resource reads go through the same frame-thread queue and edit-mode gate as tool calls.

## Explicitly out of scope

- Playing, player input, simulation stepping, play-time/clock advancing, cue execution control.
- Audio mix editing and sound audition; camera focus; explicit selection tools.
- Direct file-system access, arbitrary code execution, authentication or remote binding.
- Multi-call transactions or implicit batches beyond a single tool's own editor operation.
