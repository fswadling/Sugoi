# Contract · MCP actor shader authoring

## Scope

MCP supports only actor-facing operations required by FR-011:

1. list actor-compatible shader definitions;
2. supply an optional shader name when spawning an actor;
3. inspect an actor's current shader name or unassigned state;
4. assign a compatible definition to an existing actor.

Creating, editing, duplicating, renaming or deleting definitions and setting/clearing the project default remain outside MCP for this feature. Existing MCP tools and envelopes keep their current conventions.

## Tool catalog additions/changes

### `list_actor_shaders`

- Input: no required arguments (an empty object is valid).
- Output envelope contains:
  - `shaders`: the actor-compatible definition names in deterministic library order (the same order as the Shaders panel);
  - `default`: the current `DefaultActorShader` name, or `null` when absent.
- Only definitions whose composition is imported cel without window fade are listed. PBR, window-fade and other incompatible definitions are excluded.
- Listing is read-only: it changes no scene state, history, persistence or selection.
- With two compatible and one incompatible definition, exactly the two compatible names are returned.

### `spawn_actor`

- Existing required arguments remain: `zone`, `assetId`; existing optional `name` and `transform` remain.
- Add optional `shader: string`.
- Resolution order:
  1. If `shader` is supplied, trim/validate it against the current library before creating anything. It must exist and be actor-compatible. An unknown, blank or incompatible name fails with an actionable error and no fallback to the default.
  2. If `shader` is omitted, use the current valid project default as an explicit reference when present.
  3. If `shader` is omitted and no default is designated, create the actor unassigned (`Shader = None`).
- Success creates the actor with the resolved explicit reference (or `None`), records one `ActorCreate` undo step, and returns the existing spawn outcome (`zone`, `ref`, `persisted: false`). The actor's shader is observable through `get_entity`, `list_entities` or `get_zone`.
- Rejection of an explicit invalid shader leaves actor count, scene state, assignment state, undo depth and persistence unchanged.
- The default is never consumed as a fallback for an explicitly invalid choice.

### `set_actor_shader`

- Input: required strings `zone`, `ref`, `shader`.
- Requirements:
  - the zone must exist and be active under the same rule as other mutation tools;
  - `ref` must identify a live actor in that zone;
  - `shader` must be a nonblank name that resolves to an existing actor-compatible definition.
- Behaviour:
  - validates before mutation;
  - updates only that actor's authored `Shader` reference and derived appearance;
  - records exactly one undoable `ActorShaderSet` step when the value changes; setting the same value is a no-op;
  - the change is a local scene edit and does not write the manifest until scenario registration, so outputs report `persisted: false`;
  - uses the same validation, undo and registration rules as the Actor Inspector.
- On any unknown/incompatible name or invalid zone/ref, returns an error envelope and changes no actor, history, selection or persistence state.
- The updated assignment is visible through `get_entity`.

## Actor inspection

`actorJson` gains:

- `"shader"`: the actor's authored definition name as a string, or `null` when unassigned.

The field appears in `get_entity`, `list_entities` and `get_zone` actor entries. The reported value matches the Actor Inspector's selected definition/unassigned state after spawn, reassignment and undo.

No effective face/outline fields are required in MCP inspection for FR-011; those remain available in the editor and may be inferred from the compatible definition. No definition-management fields are exposed.

## Validation and side effects

- `register_scenario` uses the existing live validation path extended with actors: every live actor must have a valid compatible assignment; refusal leaves the registered scenario and manifest unchanged.
- `set_scenario_contents` validates all actor references in the incoming fragment against the current library/default-independent rules before installing it; invalid fragments fail with the actor context named and leave registry, history and manifest unchanged.
- `duplicate_entity` for an actor preserves its shader reference (via the copied `ActorState`).
- `undo`/`redo` use the common `tryUndoHistory`/`tryRedoHistory` outcome contract: success reports `changed: true` with the step label, empty history reports `changed: false`, and refusal returns an error envelope naming the invalidating reason with MCP-visible state, actor count and both history stacks unchanged. They restore actor assignments/default/library changes only after validating the candidate state against current live actors (including gameplay-created actors), the default and saved uses; a refused undo/redo is never reported as successfully changed.
- Unknown/incompatible explicit choices never fall back to the default, change the scene, add history or persist.
- Error messages name the offending actor/definition and the compatibility requirement (cel without window fade) where applicable.
