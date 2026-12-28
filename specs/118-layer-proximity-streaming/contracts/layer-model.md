# Contract: Layer streaming model, bounds and proximity math

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## Authored settings

```fsharp
[<Struct>]
type LayerProximity = { LoadDistance : float32; UnloadDistance : float32; DwellSeconds : float32 }

type LayerStreaming =
    | Manual of Loaded : bool
    | Proximity of LayerProximity

[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreaming }
```

- `LayerSettings.Loaded` is removed. No legacy field or migration is kept.
- Defaults: `defaultLayerSettings = { Visible = true; Collision = true; Streaming = Manual true }`;
  `defaultLayerProximity = { LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }`.
- Mode switch payload defaults: `Manual` → `Manual true`; `Proximity` →
  `Proximity defaultLayerProximity` (never sampled from runtime residency). Undo/redo restores the
  previous full `LayerSettings`.

## Proximity validation

`EnvironmentLayer.validateProximity : LayerProximity -> Result<unit, string>`:

| Rule | Failure message includes |
| --- | --- |
| all fields finite | `finite` + offending field(s) |
| `LoadDistance >= 0`, `UnloadDistance >= 0`, `DwellSeconds >= 0` | field name + negative value |
| `UnloadDistance >= LoadDistance` | `unload distance` / `load distance` + values |

Invalid values are refused by `Selection.setLayerSettings` with a diagnostic and no state/undo change;
`Project` decoding validates and raises so malformed project files fail the normal startup path.

## Source bounds metadata

- `core/Gltf.fs` exposes `loadBounds : string -> Bounds`, reading only the glTF JSON:
  scene graph roots, node TRS transforms accumulated `local * parentWorld`, scene node meshes, each
  primitive `POSITION` accessor `min`/`max` (3 finite numbers, `Gltf.boundsValid`), transformed by
  the accumulated world matrix with `Gltf.transformBounds`, unioned over rendered primitives.
  Unreferenced meshes are ignored; instanced nodes contribute per reference. Unsupported node
  `matrix`, cycles, non-triangle modes, missing/invalid `POSITION` bounds or no rendered geometry
  fail loudly.
- `EnvironmentAsset.LocalBounds : Gltf.Bounds option`: `Some` for valid environment metadata;
  `None` with `Residency = Failed reason` when bounds metadata fails during scan; props carry `None`.
- `EnvironmentLayer.worldBounds (layer) (asset)`:
  `Gltf.transformBounds (Matrix4x4.CreateFromQuaternion asset.Orientation * placementMatrix layer) bounds`.
  Linked and Editable layers use the same source-bound region; local part edits do not alter it.
- Unknown asset or `LocalBounds = None` => no valid region; with a bound player a Proximity layer
  computes `Wanted = true` so reconciliation reports its `Failed`/unknown-source error rather than
  treating it as always loaded or silently never loading. With no bound player it rests unwanted.

## Proximity math (`world/EnvironmentLayer.fs`)

`distanceSquaredToBounds point bounds`:
- clamp `point` component-wise to `[Min, Max]`; return squared length of `point - closest`.
- inside the AABB => `0`; 3D Euclidean, not horizontal-only or centre-based.

`stepProximity settings distanceSquared wasWanted dwell dt : struct (bool * float32)`:

| Condition | Result `(wanted, dwell)` |
| --- | --- |
| `distanceSquared <= LoadDistance²` | `(true, 0)` |
| `wasWanted && distanceSquared <= UnloadDistance²` | `(true, 0)` |
| `wasWanted && outside unload && dwell + dt < DwellSeconds` | `(true, dwell + dt)` |
| `wasWanted && outside unload && dwell + dt >= DwellSeconds` | `(false, 0)` |
| `not wasWanted && distanceSquared > LoadDistance²` | `(false, 0)` |

- Re-entering within the unload margin resets the dwell timer.
- `DwellSeconds = 0` unloads on the first evaluation outside `UnloadDistance`.
- Squared distances avoid `sqrt`; no allocation.

## Runtime fields and labels

`EnvironmentLayer` runtime fields: `mutable Wanted : bool`, `mutable ProximityDwellSeconds : float32`.
`initialWanted` (`Manual b -> b`, `Proximity _ -> false`) normalizes runtime state on
install/occupy/replace/reset; a Proximity layer starts unwanted and only a bound player's streaming
pass can want it. Templates and persistence never carry the fields.

`stateLabel` precedence:

| Condition | Label |
| --- | --- |
| `Manual false` | `Unloaded (disabled)` |
| `Proximity _ && not Wanted` | `Unloaded (proximity)` |
| `Active` | `Resident` |
| `Unloaded` | `Unloaded` |
| `Loading` | `Loading` |
| `Failed reason` | `Failed: <reason>` |
| `Incompatible reason` | `Incompatible: <reason>` |

`unloadedCount` counts `not Wanted` layers. `zoneStatus` skips `not Wanted` layers (no loading/
unloaded/failure contribution); all layers non-wanted => `EnvironmentReady`. Failures report only for
wanted layers.

## Invariants

- One mode per layer; `Manual` alone carries a loaded boolean, `Proximity` alone carries thresholds.
- Runtime `Wanted` never appears in authored settings, staging or project files.
- World bounds are conservative and available before the asset is loaded.
