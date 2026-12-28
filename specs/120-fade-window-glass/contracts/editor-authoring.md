# Contract: Editor authoring and Midori data

**Feature**: `120-fade-window-glass`

## Inspector (Part selection)

When the Inspector subject is a `Part` entity (`ref.Kind = Part`):

- Resolve its owning layer via `Zone.tryLayerForPart zone ref` and its part record. Show a
  "Window fade" section when the layer/part is loaded and the part has at least one submesh with
  `Material.AlphaMode = Gltf.Blend` and valid bounds. The section is available on both Linked and
  Editable layers; it is not gated by `partEditable`/the linked-layer read-only rule because it edits
  layer settings, not the part arrangement.
- `Fade from outside` checkbox:
  - Reflects whether `layer.Settings.Panes` contains the matching key.
  - On enable: derive the initial inside direction with
    `EnvironmentLayer.proposeInsideDirection` from the part's local bounds, its world/model matrix
    and the owning layer's source world bounds; upsert the `SelectedPane` and call
    `Selection.setLayerSettings` with the updated settings (one `LayerSettingsSet` step).
  - On disable: remove the matching entry and commit one `LayerSettingsSet` step (no-op if absent).
- When selected, show the local inside direction value (or a concise label) and a `Flip inside`
  button; flipping negates `Inside` and commits one `LayerSettingsSet` step.
- Ineligible/malformed part: show a disabled section/diagnostic; do not create an entry. A part with
  no blended submesh or invalid bounds cannot be selected.
- No new panel, window, keybinding or MCP mutation tool; existing Outliner part selection is reused.

## Selection helpers (`editor/Selection.fs`)

- `Selection.setPaneFade` / `togglePaneFade` / `flipPaneInside` (names may be combined into one
  helper pair) build the next `LayerSettings.Panes` via pure `EnvironmentLayer` array helpers and
  commit through the existing `Selection.setLayerSettings` path:
  - validate `EnvironmentLayer.validatePanes`; invalid edit reports and records no step;
  - no-op edits record no step;
  - linked and editable layers both accepted;
  - the resulting state is one `LayerSettingsSet` before/after; undo/redo restores it.
- `Zone.setLayerSettings` marks the batch dirty when `Panes` differs, and reports unresolved panes
  when the layer is active. It keeps existing streaming validation/behavior.

## Persistence and reset contracts

- `LayerTemplate.Settings` copies `Panes` unchanged (`ZoneTemplate.layerTemplateOf` already copies
  `Settings`); `GameplayState.applyStaging` installs `template.Settings` (including `Panes`).
- `Zone.buildResetLayer` preserves `Settings` (including `Panes`) via its record update; reset to
  source never drops selections. Selections that no longer resolve against the reset parts are
  reported (D9) and kept.
- `setLayerLink`/link conversion and layer rename/transform preserve settings/Panes.
- Layer add/remove/reset commands carry full layers/settings; undo/redo restores them.
- `Project.PaneSelectionDto` optional field round-trips selections through save/reopen and scenario
  contents; `projectVersion` remains 3.

## Diagnostics

- `Diagnostics.reportf` messages include layer name, source asset and pane identity/reason; used for:
  - unresolved pane keys at layer activation/source revision change and panes edits;
  - ineligible pane (no blended submesh) or missing layer bounds when proposing an inside direction
    (editor guidance).
- Reporting never runs on the per-frame path; no repeated diagnostics per frame.
- Layer state remains usable (`Active`) when a selection is unresolved; other geometry/fade entries
  still render normally.

## Midori School authored data

- Update the repository `project.manifest` scenario so all Midori room-bounding architectural panes
  (room-facing windows and glazed door panes) are opted in with an inside direction.
- Leave pool water, cabinets, decorative/smoke/service glass and non-room-facing or exterior windows
  unselected; no asset/glTF/manifest schema changes.
- Verify the authored set against the mixed-scene test (Story 3) and the classroom frontage
  (SC-003); adjust individual flips if room geometry suggests the wrong side.
