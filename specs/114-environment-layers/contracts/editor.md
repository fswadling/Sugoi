# Contract: Editor surfaces, commands and interaction gates

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## Selection model

```fsharp
type EditorState =
    { ...
      Selection : EntityRef option
      SelectedLayer : uint32 option        // NEW: transient layer id selection
      LayerNameBuffer : byte[]             // NEW: reused rename field buffer
      ... }
```

`SelectedLayer`/`LayerNameBuffer` are declared in the foundational compile-adaptation task and
wired to real behavior in the US1 editor task; they are not re-declared later.

- `SelectedLayer` selects a layer subject in the Inspector; it is transient editor state, never
  persisted or undoable by itself.
- Selecting a layer clears `Selection`; selecting an entity/part clears `SelectedLayer`.
  Zone switch clears both (like the existing `enterZone` clear).
- `Selection` still holds `EntityRef` for actors/props/parts/waypoints/triggers; a part ref's
  `Epoch` identifies its owning layer's `PartEpoch`.
- After any layer removal/reset and after undo/redo, a selection whose ref/layer no longer
  resolves is dropped (`dropStaleSelections`) so no stale part/layer remains actionable
  (FR-006).

## Asset Browser (`editor/AssetBrowser.fs`)

- The Environments section lists discovered environment assets; clicking an environment
  **adds a new layer** to the active zone in one action:
  - `Zone.createLayer` allocates a fresh layer id/epoch, default linked, visible, unlocked,
    collision-enabled, origin placement, identity rotation, unit scale, name from the asset;
  - commit one `LayerAdd` step (apply adds/activates or loads asynchronously; undo removes it);
  - the layer is **appended** to the layer order; existing layers, props, actors, lighting and
    sky are untouched.
- The old single-slot replace gesture is retired. Environments with `Assets.Environments` map
  unchanged; no capacity gate on layer count (dynamic collection).

## Outliner (`editor/Outliner.fs`)

- **Zones** section:
  - Each present zone row shows an aggregate environment status marker derived from
    `Zone.environmentStatus zoneName zone` (`EnvironmentReady`, `EnvironmentLoading`,
    `EnvironmentUnloaded`, `EnvironmentFailed`), with failed entries surfacing through
    diagnostics and the Inspector summary. The zone add/select/delete behaviour is unchanged.
  - Zero layers reports `Ready` (marker may use the existing "no content" glyph; the status
    contract is the DU value, not a glyph).
- Active zone sections: Actors, Props, **Layers** (replaces the single Parts section), Triggers,
  Waypoints.
  - `Layers` lists each layer in zone order with: name, source asset id/name, per-layer state
    (`Unloaded`/`Loading`/`Resident`/`Failed`/`Incompatible`, where the internal `Active` state is
    displayed as "Resident" to match FR-012), and click-to-select
    (`EditorState.SelectedLayer`).
  - Each layer row expands to its parts using the existing slot-row controls (select, `Del`,
    `Dup`) scoped by `partRef layer.PartEpoch index generation`.
  - Part `Del`/`Dup` are disabled/refused when the layer is `Linked` or `Locked`; `Dup` also
    requires free capacity in that layer's parts map and reports before any mutation.
  - Hidden layers remain listed for inspection/editing of settings/structure but their parts are
    excluded from viewport selection and visible statistics.

## Inspector (`editor/Inspector.fs`)

### Layer subject (`SelectedLayer = Some layerId`)

Shows and edits the selected layer:

- **Identity/source**: name (editable committed text field, one `LayerRename` step per commit),
  source asset display, layout order, per-layer state and reason.
- **Placement**: position X/Y/Z, rotation Euler degrees, uniform scale field. Each committed
  drag/text edit validates finite translation/rotation and positive uniform scale before
  creating a `LayerTransform` step; invalid input is refused with a report and the previous
  placement remains. Placement is about the asset origin; translation/rotation/uniform-scale
  apply to all parts of the layer as one.
- **Settings**: independent checkboxes `Visible`, `Collision`, `Locked`, each one
  `LayerSettingsSet` step. `Visible` updates render/markers/stats/picking next frame;
  `Collision` creates/destroys bodies; `Locked` gates edits/removal. When `Locked = true`, all
  other controls for the layer (name, placement, Visible/Collision, Make Editable, Reset,
  Remove, part edits) are disabled; the unlock checkbox remains enabled.
- **Link**:
  - Linked + `Active`: `Make Editable` button → `LayerLinkSet` to `Editable`, retaining the
    current parts arrangement; undo restores `Linked` (FR-005, FR-007).
  - Editable: display editable state; no conversion back to linked except undo of the
    conversion.
- **Reset to Source**: enabled only for an `Editable` layer whose source is resident and whose
  state is `Incompatible` (or explicitly requested): builds the source layout preserving
  placement/settings/name/id, bumps `PartEpoch`, commits `LayerReset` (before/next), supports
  undo; drops stale part selections. Refused with report if source not resident.
- **Remove**: emits `LayerRemove` (state-level) and drops selected layer/parts; disabled while
  locked. Undo re-installs the layer at its previous order with identities/parts intact.
- When the selected layer is hidden or incompatible, its parts are not selectable/pickable in
  the viewport, but its layer subject remains available (including Reset for incompatible).

### Fallback subject (no entity or layer selected)

- Shows the active zone's aggregate environment status (`Ready`/`Loading`/`Unloaded`/`Failed`
  with each failed layer/source/reason) above the existing Lighting/Sky sections; no blocking
  or waiting control is introduced.
- Zone lighting/sky/player behaviour is unchanged.

### Part/entity subject (existing)

- Part subject remains editable only when its owning layer is `Editable` and not `Locked`;
  otherwise fields/actions are read-only/disabled with a reason. Part selection resolves through
  the layer epoch so duplicate part names and repeated assets target only the chosen part.

## Viewport (`editor/Viewport.fs`, `editor/Editor.fs`, `editor/Spawning.fs`, `state/Selection.fs`)

- **Markers** (`buildLines`): iterate each visible `Active` layer's parts with the layer's
  `PartEpoch`; hidden layers draw no part markers. Layer placement affects rendered part world
  positions; selection highlights only the selected ref's part.
- **Picking**: returns visible geometry only. Actor scan, physics bodies and the transformed
  bounds/mesh test for visible layer parts all use the shared world matrix; hidden-layer bodies
  are excluded from the result; visible collision-disabled layer parts remain selectable through
  the geometry test. A locked layer's parts may be selected for inspection but edits fail.
- **Gizmo/nudge/transform** continue to target the selected entity/part; a layer's placement is
  edited through its Inspector controls (no second transform mode). Moving/rotating/scaling a
  part stays local to its layer; changing a layer placement moves all its parts together while
  other layers, props, actors, lighting and sky stay put.
- **Spawning/Selection/MCP gates**:
  - `Selection.deleteRef` / `duplicateRef` / `renameRef` and `Editor` transform/nudge paths
    check: ref alive, owning layer exists, layer `Link = Editable`, layer `Locked = false`;
    otherwise report and no-op, leaving existing selections and unrelated edits untouched.
  - `Spawning.duplicate` checks the owning layer's part capacity before creating any part.
  - Layer removal/reset/undo/redo run the stale-selection drop.
  - Standalone prop and actor behaviour is unchanged.

## Commands and undo

```fsharp
| LayerAdd of ZoneId : string * Layer : EnvironmentLayer
| LayerRemove of ZoneId : string * Index : int * Layer : EnvironmentLayer
| LayerTransform of ZoneId : string * LayerId : uint32 * Before : Transform * After : Transform
| LayerRename of ZoneId : string * LayerId : uint32 * Before : string * After : string
| LayerSettingsSet of ZoneId : string * LayerId : uint32 * Before : LayerSettings * After : LayerSettings
| LayerLinkSet of ZoneId : string * LayerId : uint32 * Before : LayerLink * After : LayerLink
| LayerReset of ZoneId : string * Before : EnvironmentLayer * Next : EnvironmentLayer
```

- `LayerAdd`/`LayerRemove` are **state-level** (handled by `Undo`, `placeOf = None`): apply/undo
  go through `GameplayState` so active pinning and cross-zone source release are reassessed on
  both directions; the layer value carries its id/epoch/part map so undo/redo preserve identity
  and part refs.
- `LayerTransform`/`LayerRename`/`LayerSettingsSet`/`LayerLinkSet`/`LayerReset` are zone-level
  content commands (`placeOf = Some zone`), applied/undone by `Command` through the zone. A
  failed edit creates no command and leaves the prior arrangement intact (FR-007).
- Undoing `LayerLinkSet` `Linked → Editable` restores linkage; undo of `LayerReset` restores the
  previous arrangement including an incompatible one; undo of `LayerRemove` re-installs the layer
  in its old order; undo of `LayerAdd` removes it.
- All commands act on their named zone even when another zone is active (existing `placeOf`
  rules), and layer operations never change the active zone, camera or unrelated entities.

## MCP compatibility (`mcp/Tools.fs`, `mcp/Wire.fs`)

- Zone summary/detail responses expose the ordered layers (name, asset/source, state/settings,
  part counts) instead of a single `environment` value (an `environment` compatibility field may
  be omitted/nulled; existing tests updated to layers).
- `collectEntities` walks every layer's parts with refs scoped by each layer's `PartEpoch`.
- `entityJson`/duplicate/delete/transform continue to resolve part refs through the owning layer
  and apply the same editable/unlocked/capacity gates as the editor.
- `set_zone_environment` adds a layer to the active zone following the Asset Browser path,
  returning the new layer identity/info; no replacement of other layers.

## Headless acceptance tests

- Asset Browser/layer add via `GameplayState`/`Undo`: adding a second layer leaves first layer,
  props, actors, light, sky and selection untouched; undo removes only the added layer; redo
  restores it with the same id/epoch/parts.
- `Selection`/`Spawning` gates: linked layer refuses part delete/duplicate/rename/transform;
  locked layer refuses edits and removal but unlock succeeds; capacity overrun refuses duplicate
  without changing selection or parts; duplicate names in different layers resolve to their own
  layer.
- Hidden layer is excluded from marker list/pick results/visible counts while collision-enabled
  hidden bodies remain in the physics world; visible collision-disabled parts are pickable and
  have no bodies.
- Layer placement edit moves all parts of that layer and nothing else; undo restores transforms,
  bodies and batch; invalid scale leaves layer unchanged and creates no undo step.
- Layer removal/reset/undo/redo drop stale part/layer selections.
- MCP zone/entity/duplicate/set-environment calls reflect layers and gates.
