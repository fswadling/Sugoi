# Contract: Pane selection, identity and persistence

**Feature**: `120-fade-window-glass`

## Authored model

```fsharp
[<Struct>]
type SelectedPane =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Inside : Vector3 }

[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreaming
      Panes : SelectedPane array }   // default [||]
```

- `SelectedPane` lives in `world/Entity.fs`; `LayerSettings` gains `Panes`; `defaultLayerSettings`
  has `Panes = [||]`.
- `LayerTemplate.Settings` and `EnvironmentLayer.Settings` carry `Panes` without shape changes.
- Only parts with at least one submesh whose runtime material is `Gltf.Blend` are eligible panes;
  within a selected part only those blend submeshes fade.

## Identity and resolution

- A pane entry matches a layer part when
  `part.State.Base.Name = Name && part.State.SubmeshIndex = SubmeshIndex && part.State.SubmeshCount = SubmeshCount`.
- `EnvironmentLayer.findSelectedPane : SelectedPane array -> string -> int -> int -> SelectedPane voption`
  is the only match helper used by the renderer; no allocations, ordinal comparison.
- Multiple live parts with the same key all match (editable duplicates keep the fade).
- A key with no matching live part, or whose matching part has no `Gltf.Blend` submesh, is
  **unresolved**: it is reported via `Diagnostics.reportf` on layer activation/source-revision change
  and on panes edits, and is retained in `LayerSettings` (never silently dropped).
- Resolution never consults layer bounds, room identity, layer loading state, visibility or the
  player capsule.

## Inside direction

- `Inside` is a pane-local (instance-local) vector pointing toward the interior side; validated finite
  and non-zero (`Length > 1e-6`); normalized when used.
- The pane plane passes through the pane's local bounds centre; camera is inside iff
  `dot(cameraWorld - centerWorld, normalize(normalMatrix * Inside)) >= 0.0`.
- Editor proposal (`EnvironmentLayer.proposeInsideDirection`):
  1. Pick the pane local bounds axis with the smallest extent (the local plane normal).
  2. Transform its unit vector to world with the pane's normal matrix.
  3. Sign it toward the owning layer's source world-bounds centre
     (`EnvironmentLayer.worldBounds layer asset`), when available and finite.
  4. If bounds are unavailable/ambiguous, use the positive axis and report a diagnostic.
- "Flip inside" negates `Inside`; runtime uses only the stored value.

## Validation

`EnvironmentLayer.validatePanes : SelectedPane array -> Result<unit, string>` requires:

- non-empty `Name`;
- `SubmeshIndex >= 0` and `SubmeshCount > 0`;
- finite `Inside` with non-zero length;
- unique keys `(Name, SubmeshIndex, SubmeshCount)`.

Invalid values are rejected on project/scenario decode (raises), editor enable/flip commit
(diagnostic, no change), and `Zone.setLayerSettings` (raises/reports, no partial update).

## Persistence / DTO contract

```fsharp
[<SymbolicExpansion>]
type PaneSelectionDto =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Inside : Vec3Dto }

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto
      Panes : PaneSelectionDto array option }
```

- `projectVersion` remains `3`; no migration required. Existing v3 files without `Panes` decode to
  `[||]`.
- Encode: `Some` array only when `Panes.Length > 0`; otherwise `None` (does not add text to existing
  projects).
- Decode: `None -> [||]`; validates each entry with `validatePanes`; invalid data raises.
- Carried automatically through `LayerSettings` by `LayerTemplate`, scenario capture/fork/restage,
  `GameplayState.applyStaging`, `Zone.buildResetLayer`, `LayerLinkSet`, layer add/remove/reset,
  `LayerSettingsSet` undo/redo, and project save/reopen.

## Invariants

1. Selection changes never alter collision bodies, physics, streaming thresholds, wanted state or
   part arrangement.
2. A selection remains in `LayerSettings` until explicitly removed by the author or an undo/redo of
   that edit; source/reset/load changes never prune it.
3. Frame-time paths never resolve, validate, repair or report pane selections; resolution happens
   only in dirty fill (finding params) and cold diagnostics/editor paths.
