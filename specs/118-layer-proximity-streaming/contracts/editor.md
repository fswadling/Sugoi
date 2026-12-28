# Contract: Editor, selection and MCP surfaces

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## Inspector (`editor/Inspector.fs`)

`drawLayer` replaces the `Loaded` checkbox with a streaming mode control:

- A `Streaming` combo offering `Manual` and `Proximity` (existing `beginCombo`/`selectable`
  pattern). Selecting a different mode commits one `LayerSettingsSet` via
  `Selection.setLayerSettings` with destination defaults:
  - `Manual` → `Streaming = Manual true`;
  - `Proximity` → `Streaming = Proximity defaultLayerProximity`.
- When `Manual`: show the `Loaded` checkbox; toggling commits `Manual (not loaded)`.
- When `Proximity`: show `Load distance`, `Unload distance` and `Dwell seconds` numeric drag fields
  (non-negative ranges; seconds for dwell), committing new settings on `isItemDeactivatedAfterEdit`.
  Invalid combinations (negative, non-finite, unload < load) are refused with a diagnostic and the
  layer keeps prior settings.
- The state line uses `EnvironmentLayer.stateLabel`, so Manual disabled reads `Unloaded (disabled)`
  and out-of-range Proximity reads `Unloaded (proximity)`.
- `drawEnvironment` appends ` (<N> unloaded)` from `Zone.unloadedLayerCount` when `N > 0`; count
  includes all `not Wanted` layers (Manual disabled + Proximity out of range). Failure rows unchanged.
- Layer-level controls (name, placement, Visible, Collision, link/reset/remove) remain available as
  before; `Make Editable` still requires `State = Active`; `Reset to Source` still requires a resident
  source and preserves `Settings.Streaming`.

## Settings write path and validation (`editor/Selection.fs`)

- `setLayerSettings` rejects an invalid `Proximity` payload (via `EnvironmentLayer.validateProximity`)
  with a diagnostic and leaves state and undo unchanged.
- A valid change commits exactly one `LayerSettingsSet (Before, After)` step; no-op equality check
  stays.
- Undo/redo applies the prior/next `LayerSettings` through the existing `Command` runner and
  `Zone.setLayerSettings`, which synchronizes runtime `Wanted` for Manual and resets dwell on
  mode change; the next frame reconciles. Proximity payload changes take effect on the next update
  pass.

## Selection and part gates

- `partEditAllowedQuiet` / `partEditAllowed`: after the linked check, use the owning layer's runtime
  `Wanted` instead of `Settings.Loaded`; a non-wanted layer refuses with the existing
  "part edit refused: layer '<name>' is unloaded; load it first" diagnostic family.
- `dropStalePartSelection` (`Selection.fs`) and `Undo.dropStaleSelections`: drop a part selection
  when not alive or its owning layer is not `Wanted`; `SelectedLayer` remains selected when the layer
  still exists.
- `editor/Spawning.fs` duplicate gate uses `not layer.Wanted` for the unloaded refusal.
- Viewport picking/markers/batch already exclude non-`Active` layers; with proximity unload the layer
  reaches `State = Unloaded` and is excluded; restoration brings geometry/collision/pick back next
  frame (existing behavior).
- Editing mode does not force Proximity layers wanted: `updateLayerStreaming` still evaluates around
  the active zone's bound player in edit and play alike. An out-of-range Proximity layer stays
  unloaded/read-only until a player is bound in range (or it is switched to Manual loaded). Switching
  edit/play never mutates a layer's streaming state.

## Outliner (`editor/Outliner.fs`)

- Layer rows keep using `EnvironmentLayer.stateLabel` (now includes `Unloaded (proximity)`).
- Part rows use `beginDisabled(not layer.Wanted)`; layer row selection, Hide/Show and delete remain
  available regardless of `Wanted`.
- Zone markers `[+]`/`[~]`/`[ ]`/`[x]` come from `Zone.environmentStatus`, which skips non-wanted
  layers.

## MCP (`mcp/Tools.fs`)

`layerJson` emits:
- `"streaming"`: `"Manual" | "Proximity"`;
- `"loaded"`: `jbool layer.Wanted` (runtime residency intent; for Manual it equals the authored bool);
- `"proximity"`: `{ "loadDistance", "unloadDistance", "dwellSeconds" }` or `null`.

`partEditRefusal` uses `not layer.Wanted` for its unloaded-layer refusal. No new MCP mutation tool,
argument schema or cue op is added.

## Undo and tests

- Mode switch, Manual toggle and proximity field edit each record one `LayerSettingsSet` step.
- Undo/redo restores the previous mode/settings/effects and the runtime wanted state after the next
  update/reconcile.
- Mode switch defaults are deterministic (`Manual true`, default proximity) and never derived from
  current residency.
- Part selection drops when its layer stops being wanted; layer selection persists; edit/duplicate
  refusals match the Selection/MCP messages.
- `SelectionTests` covers validation refusal, mode switch/undo/redo, Manual gate, proximity editing
  in edit mode, and stale selection cleanup.
