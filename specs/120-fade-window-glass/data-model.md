# Data Model: Distance-based window glass

**Feature**: `120-fade-window-glass` · **Date**: 2026-12-28

No new source module or subsystem. The authored model adds one struct record and one field to
`LayerSettings`; the render model adds one struct record for per-instance shader parameters. All
authored data rides existing layer-settings persistence/undo machinery.

## Authored entities

### SelectedPane

Location: `world/Entity.fs` (beside `LayerSettings`).

```fsharp
[<Struct>]
type SelectedPane =
    { Name : string          // part's authored name (Base.Name after asset materialization)
      SubmeshIndex : int     // part submesh range start
      SubmeshCount : int     // part submesh range length
      Inside : Vector3 }     // pane-local interior-side normal; non-zero/finite; normalized on use
```

- **Identity**: `(Name, SubmeshIndex, SubmeshCount)` identifies a placed part within one layer.
  Matching is ordinal on `Name` and exact on the range; it mirrors `EnvironmentLayer.validateParts`
  and `EnvironmentAsset.tryPart`. If an editable layer has duplicate matching parts, all matching
  parts are treated as selected (deterministic; no priority rule).
- **Inside**: points toward the room/interior side of the pane plane. The plane passes through the
  pane's local bounds centre; the pane-local bounds box is the part's `EnvironmentRender.Bounds`.
  Runtime transforms the direction by the instance's normal matrix; it does not use layer bounds.
- **Panes that fade**: only submeshes of a matching part whose material is `Gltf.Blend`; frames and
  opaque/mask submeshes stay unchanged.
- **Persistence representation**: `PaneSelectionDto` in `world/Project.fs`, keyed inside
  `LayerSettingsDto.Panes : PaneSelectionDto array option`.

### LayerSettings

Location: `world/Entity.fs`; carried by `EnvironmentLayer`, `ZoneTemplate.LayerTemplate`,
`EnvironmentLayer` commands, scenarios and the project.

```fsharp
[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreaming
      Panes : SelectedPane array }   // empty by default
```

- `defaultLayerSettings` sets `Panes = [||]`.
- Because `Panes` lives in `LayerSettings`, the existing `Command.LayerSettingsSet` (before/after
  `LayerSettings`), `Undo` runners, `ZoneTemplate.layerTemplateOf`, `ScenarioZone.captureStaging`,
  `GameplayState.applyStaging`, `Zone.buildResetLayer` and layer add/remove/reset carry it unchanged.
- `EnvironmentLayer`, `LayerTemplate`, `PropState`, `EnvironmentLayer.validateParts` and
  `EnvironmentAsset.EnvironmentPart` need no new fields.
- `Zone.setLayerSettings` treats a `Panes` change as a static-batch content change: it marks the
  zone's `EnvironmentBatch` dirty. `Panes` does not affect wanted/streaming, collision bodies or
  physics.

### PaneSelectionDto

Location: `world/Project.fs`.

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
      Panes : PaneSelectionDto array option }   // None/absent => empty
```

- `projectVersion` stays `3` (additive optional field; existing v3 projects open with no selections).
- Encode writes `Panes = Some [...]` only when non-empty; otherwise `None` (existing text output
  remains stable).
- Decode maps `None` to `[||]` and validates every entry with `EnvironmentLayer.validatePanes`;
  malformed data raises (fail loudly).

### Selected-pane rules and validation

`EnvironmentLayer.validatePanes` returns `Result<unit, string>` and checks, per entry:

1. `Name` is non-empty (trimmed/ordinal match).
2. `SubmeshIndex >= 0` and `SubmeshCount > 0`.
3. `Inside` components are finite and `Inside.Length() > 1e-6` (a zero/degenerate direction is
   invalid; runtime/editor normalize before use).
4. Keys `(Name, SubmeshIndex, SubmeshCount)` are unique within the array.

Validation is called on project/scenario decode, editor enable/flip commits and `Zone.setLayerSettings`
(invalid settings raise/report and leave the stored value unchanged via the editor's guard).
Structural validity is separate from **resolution** (below).

### Resolution and diagnostics

- `EnvironmentLayer.findSelectedPane panes name submeshIndex submeshCount` returns the matching
  `SelectedPane` (value option) for the renderer's dirty fill; linear scan over a small struct array.
- `EnvironmentLayer.unresolvedPanes layer` returns entries that resolve to no live part, or resolve
  to a part whose submesh range contains no `Gltf.Blend` submesh. String/array work is cold-path.
- `Zone.reconcileLayerAt` reports unresolved panes when a layer becomes active or its source revision
  changes (including reset-to-source, reload, staging install); `Zone.setLayerSettings` reports them
  when `Panes` changes while active. Entries are never pruned or rewritten automatically; they stay
  in `LayerSettings` so later source changes/undo can resolve them.
- Diagnostics name the zone (when available), layer, source asset and pane identity/reason using
  `Diagnostics.reportf`; reporting does not run per frame and does not make the layer Incompatible.

### Editor authoring model

- The Inspector displays a "Window fade" section for a selected Part in a loaded layer (linked or
  editable). Eligibility: at least one submesh in the part range has `AlphaMode.Blend` and its bounds
  are valid.
- Toggle on: compute an initial `Inside` via `EnvironmentLayer.proposeInsideDirection`
  (`thinnest local bounds axis` transformed by the normal matrix and signed toward the owning
  layer's world-bounds centre; fallback +axis with a diagnostic when bounds are unavailable); upsert
  the entry; commit one `LayerSettingsSet` step through `Selection.setLayerSettings`.
- Toggle off: remove the matching entry; commit one `LayerSettingsSet` step.
- "Flip inside": negate `Inside`; commit one `LayerSettingsSet` step.
- No-op edits record no step; invalid operations are refused with a diagnostic; no part-edit gate
  (linked layers are allowed).

## Render-side entities

### PaneFadeParams

Location: `world/EnvironmentBatch.fs` (private/internal value).

```fsharp
[<Struct>]
type PaneFadeParams =
    { Enabled : bool
      Min : Vector3        // pane-local bounds min
      Max : Vector3        // pane-local bounds max
      Inside : Vector3 }   // pane-local inside direction
```

- Default/disabled value: `Enabled = false`, zero vectors.
- Written to each static instance's extra attribute area; opaque instances and non-glass submeshes
  get the disabled value.
- `TransparentInstance` gains `Fade : PaneFadeParams` so transparent re-staging (sorting/reordering)
  preserves the pane parameters; sorting and depth keys remain `Slot`/`Center`.

### Per-instance layout (extended)

`render/InstanceBuffer.fs` (`stride = 160` bytes) and `render/Gpu.fs` (static pipeline `Pitch = 160`,
attributes at locations 10–12):

| Offset | Attribute | Values |
|--------|-----------|--------|
| 0–15, 16–31, 32–47, 48–63 | locations 3–6 | model rows (unchanged) |
| 64–79, 80–95, 96–111 | locations 7–9 | normal-matrix rows (unchanged) |
| 112–127 | location 10 | `(Min.X, Min.Y, Min.Z, Enabled ? 1 : 0)` |
| 128–143 | location 11 | `(Max.X, Max.Y, Max.Z, 0)` |
| 144–159 | location 12 | `(Inside.X, Inside.Y, Inside.Z, 0)` |

- Attribute total: 13 (3 vertex attributes + 10 instance attributes), within SDL_gpu's
  `SDL_GPU_MAX_VERTEX_ATTRIBUTES` (16); verify at pipeline creation.
- `EnvironmentBatch.ViewProjBytes` grows to 80 bytes: `viewProj` at 0 and `(cameraPos, 0)` at 64.
  Both `render` and `renderTransparent` push 80 bytes to vertex uniform slot 0.

### Fade math

- Constants: `NearDistance = 6.0 m`, `FarDistance = 7.0 m`.
- `inside`: `dot(cameraPos - centerWorld, normalize(normalMatrix * Inside)) >= 0`, where
  `centerWorld` is the world transform of the local bounds centre.
- Outside distance `d`: shortest 3D Euclidean distance from the camera to the oriented local bounds
  box (OBB defined by the instance model matrix; its axes are orthogonal for TRS rotation + scale with
  uniform layer scale). If `d <= 6`, `fade = 0`; if `d >= 7`, `fade = 1`; otherwise
  `t = d - 6`, `fade = t * t * (3 - 2 * t)`.
- Inside: `fade = 0` at every distance.
- Fragment effective alpha for `AlphaMode.Blend`:
  `outAlpha = baseAlpha + (1 - baseAlpha) * fade`, where
  `baseAlpha = sampled.a * uBaseColor.a`. Colour/tint and texture colour are unchanged; at
  `fade = 1` alpha is 1.0 (albedo texture alpha no longer reveals the scene). `Mask` cutoff and
  `Opaque` output are unchanged.

## Lifecycle and transitions

- **Enable/flip/disable selection**: editor computes/edits `LayerSettings.Panes` → `LayerSettingsSet`
  → `Zone.setLayerSettings` stores settings and marks the batch dirty; next gather writes updated
  fade params.
- **Undo/redo**: `LayerSettingsSet` before/after restores `Panes` (and marks dirty); layer
  add/remove/reset commands carry full layer/settings values.
- **Save/reopen, capture, fork, restage, reset-to-source**: staging copies `LayerSettings` (including
  `Panes`); linked layers rematerialize parts but keep `Settings.Panes`; selections resolve against
  the new part set and unresolved entries are reported, never dropped.
- **Source revision reload**: linked parts rebuild; editable parts validate as today; pane fade
  params are rewritten by the next dirty gather from the current part set/transforms; unresolved
  entries reported on the revision change.
- **Layer visibility/streaming**: hidden/unloaded layers render nothing (unchanged); when loaded,
  fade depends only on the current camera pose and the stored pane parameters, not loading state.
- **Camera motion**: no authored/runtime data changes and no fade-driven instance writes/uploads;
  shader recomputes fade from `cameraPos`. Existing transparent reorder staging still applies.
- **Camera jump/cross-room side change**: shader evaluates the destination pose immediately; no
  temporal state.
