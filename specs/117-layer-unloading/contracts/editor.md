# Contract: Editor and MCP surfaces

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## Inspector (`editor/Inspector.fs`)

- `drawLayer` adds a `Loaded` checkbox beside `Visible` and `Collision`, inside the existing
  `beginDisabled(layer.Settings.Locked)` settings block. A change calls
  `Selection.setLayerSettings shared &state layerId { layer.Settings with Loaded = loaded }` — one
  undoable `LayerSettingsSet` step.
- The state line (`State: ...`) uses `EnvironmentLayer.stateLabel layer` (`Unloaded (disabled)`
  when disabled).
- Layer-level controls (name, placement, visibility, collision, lock, link/reset/remove) stay
  available for an unloaded layer under existing lock/state rules; `Make Editable` remains gated on
  `State = Active` and `Reset to Source` on a resident source.
- `drawEnvironment` appends ` (<N> unloaded)` to the status line when
  `Zone.unloadedLayerCount zone > 0` (Ready, Loading, Unloaded and Failed first lines); failure
  rows unchanged.

## Lock (`editor/Selection.fs`)

`setLayerSettings`'s unlock exception includes the new field:

```fsharp
let unlocking =
    layer.Settings.Locked && not settings.Locked
    && settings.Visible = layer.Settings.Visible
    && settings.Collision = layer.Settings.Collision
    && settings.Loaded = layer.Settings.Loaded
```

A locked layer refuses any settings change with the existing "layer '<name>' is locked" diagnostic;
unlocking records one step and no other field changes. No new command type: `LayerSettingsSet`
already carries `Before`/`After : LayerSettings`; undo/redo restores `Loaded` and its effects through
`Zone.setLayerSettings` + the normal frame reconcile.

## Selection and part gates

- `dropStalePartSelection` (`Selection.fs`) and `dropStaleSelections` (`Undo.fs`): a `Part`
  selection is dropped when the part is not alive **or** its owning layer is intentionally unloaded
  (`Zone.tryLayerForPart` → `Settings.Loaded = false`). `SelectedLayer` remains selected when the
  layer still exists.
- `partEditAllowed` / `partEditAllowedQuiet`: after the existing linked and locked checks, refuse a
  part whose owning layer is unloaded (`"part edit refused: layer '<name>' is unloaded; load it
  first"`). Other part behavior (transform, rename, delete, duplicate) routes through these gates.
- Viewport picking already excludes non-`Active` layers (state `Unloaded` after reconcile), and
  `test/ViewportTests.fs` asserts marker/pick exclusion and restoration on re-enable.
- `makeLayerEditable` (requires `State = Active`) and `resetLayer` (requires resident source) keep
  their existing rules; a reset preserves `Settings` including `Loaded` because the replacement
  copies the before-layer settings.

## Outliner (`editor/Outliner.fs`)

- Layer label state text uses `EnvironmentLayer.stateLabel` (which includes the failure reason, so
  Outliner rows now show `Failed: <reason>` / `Incompatible: <reason>` where they previously showed
  only `Failed` / `Incompatible`; this wording consistency with the Inspector is intentional).
- Layer row selection and Hide/Show buttons remain available (subject to Locked); part rows are
  rendered inside `beginDisabled(not layer.Settings.Loaded)` so an unloaded layer's parts cannot be
  selected or edited from the tree.
- Zone rows keep the `[+]`/`[~]`/`[ ]`/`[x]` markers from `Zone.environmentStatus`; disabled layers
  do not affect the marker.

## MCP (`mcp/Tools.fs`)

- `layerJson` adds `"loaded", jbool layer.Settings.Loaded`; existing fields unchanged.
- `partEditRefusal` mirrors the unloaded-layer refusal for part edits (same message family as the
  Selection gate). No new MCP tool is added; existing tool argument schemas are unchanged.

## Undo and selection tests

- Locked layer with `Loaded` change: refused, no history step, no setting change. Unlock succeeds and
  records one `LayerSettingsSet`.
- Undo/redo of the toggle restores `Loaded` and the corresponding reconcile state (torn down /
  attached) and bumps `LayersRevision` as needed.
- Part selection dropped when its layer becomes unloaded (via commit, undo and redo paths); layer
  selection preserved; part edit functions refused with a diagnostic while unloaded.
- Layer-level rename, placement and settings edits on an unloaded (unlocked) layer still commit and
  survive re-enable; a locked layer refuses them as before.
- Toggling `Loaded` while a layer is selected as `SelectedLayer` keeps it selected.
