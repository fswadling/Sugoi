# Data Model: Layer proximity streaming

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## Settings and runtime shapes

### `LayerProximity`, `LayerStreaming`, `LayerSettings` (`world/Entity.fs`)

```fsharp
[<Struct>]
type LayerProximity =
    { LoadDistance : float32      // margin beyond the layer's world AABB to start loading
      UnloadDistance : float32    // larger exit margin; hysteresis requires >= LoadDistance
      DwellSeconds : float32 }    // time outside UnloadDistance before unloading

type LayerStreaming =
    | Manual of Loaded : bool
    | Proximity of LayerProximity

[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreaming }

let defaultLayerSettings : LayerSettings =
    { Visible = true; Collision = true; Streaming = Manual true }

let defaultLayerProximity : LayerProximity =
    { LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }
```

| Mode | Authored payload | Wanted rule |
| --- | --- | --- |
| `Manual loaded` | `Loaded = bool` | equals `Loaded` |
| `Proximity settings` | `LoadDistance`, `UnloadDistance`, `DwellSeconds` | automatic near-player decision |

### `EnvironmentLayer` (`world/Entity.fs`)

Adds two runtime-only fields beside `mutable State`:

```fsharp
mutable Wanted : bool                    // derived residency want for this frame
mutable ProximityDwellSeconds : float32  // accumulated outside-unload-margin timer
```

- Initialized by `EnvironmentLayer.initialWanted` (`Manual b -> b`, `Proximity _ -> false`) and dwell
  `0.0f` on every install/occupy/replace/reset path; Proximity starts unwanted until a bound player's
  evaluation wants it.
- Not authored, not captured in `LayerTemplate`, not persisted. Zone capture/restore normalizes
  these fields from the layer's `Settings`.
- `Wanted` is the single runtime input to request/pin/reconcile/readout/selection decisions after this
  feature; `Settings.Streaming` is the authored mode.

## Validation rules

`EnvironmentLayer.validateProximity (p: LayerProximity) : Result<unit, string>`:

1. All three fields must be finite (`Single.IsFinite`).
2. `LoadDistance >= 0`, `UnloadDistance >= 0`, `DwellSeconds >= 0`.
3. `UnloadDistance >= LoadDistance`.

Reasons identify the offending field(s) and values. `Selection.setLayerSettings` refuses an invalid
`Proximity` payload with a diagnostic and commits nothing. `Project` decode also validates and raises
so malformed files fail the normal load path.

Defaults on mode switch (destination payload is authored by the switch, not inferred from runtime
residency):

| Selected mode | New `Streaming` value |
| --- | --- |
| `Manual` | `Manual true` |
| `Proximity` | `Proximity defaultLayerProximity` |

Undo/redo restores the complete previous `LayerSettings`, including the previous variant and payload.

## Source bounds metadata (`world/EnvironmentAsset.fs`, `core/Gltf.fs`)

`EnvironmentAsset` metadata gains:

```fsharp
LocalBounds : Gltf.Bounds option
```

- For environment assets, `Assets.scan` computes it with `Gltf.loadBounds` (JSON-only, scene nodes
  and primitive `POSITION` accessor min/max, node transforms applied, unreferenced meshes ignored).
- `Some bounds` for a valid source; `None` plus `Residency = Failed reason` when bounds metadata
  cannot be produced (missing/invalid accessor bounds, malformed scene, no rendered geometry).
- Props carry `None` (no layer proximity use).
- Bounds are finite and `Gltf.boundsValid`; conservative (never smaller than rendered geometry).

Layer world bounds:

```text
worldBounds =
    Gltf.transformBounds
        (Matrix4x4.CreateFromQuaternion asset.Orientation * EnvironmentLayer.placementMatrix layer)
        bounds
```

- Applies to Linked and Editable layers; moving editable parts does not change the region.
- The asset's `LocalBounds` includes glTF node transforms; orientation and layer placement are then
  applied in the render transform order.

## Proximity math (`world/EnvironmentLayer.fs`)

- `distanceSquaredToBounds point bounds`: clamp the point component-wise to `[Min, Max]`, return the
  squared length of `point - closest`; inside the AABB = `0`.
- `stepProximity settings distanceSquared wasWanted dwell dt : struct (bool * float32)`:
  - `distanceSquared <= LoadDistance²` → `(true, 0)`
  - `wasWanted && distanceSquared <= UnloadDistance²` → `(true, 0)`
  - `wasWanted` (outside unload margin) → `(true, min dwell+dt DwellSeconds)` until
    `dwell + dt >= DwellSeconds`, then `(false, 0)`; if `DwellSeconds = 0`, unloads immediately on the
    first outside evaluation.
  - `not wasWanted` outside load margin → `(false, 0)`.

## Runtime update and transitions

Per-frame order (`screen/GameplayScreen.fs`):

```text
Editor.update
GameplayState.updateLayerStreaming(shared, state, dt)
GameplayState.refreshPinned
Assets.pump
Zone.reconcileLayers
play chain (physics, systems, cue)
```

`GameplayState.updateLayerStreaming` resolves:
- active zone, in editing and play alike (mode is not an input to streaming);
- `streaming = the active zone's Player handle refers to a live actor`;
- `playerPosition = player actor State.Base.Transform.Position` when streaming, otherwise ignored.

`Zone.updateStreaming` per layer:

| Mode | Streaming context | Computed `(Wanted, dwell)` |
| --- | --- | --- |
| `Manual loaded` | any | `(loaded, 0)` |
| `Proximity settings` | no bound player | `(false, 0)` |
| `Proximity settings` | bound player, known bounds | `stepProximity ...` on distance to world AABB |
| `Proximity settings` | bound player, unknown source or no bounds | `(true, 0)` so failure surfaces when wanted |

- Write back a layer only when its runtime fields change; if any `Wanted` flips, bump
  `Zone.LayersRevision` once so `refreshPinned` rebuilds; dwell-only changes do not bump it.
- On zone activation (`swapZone`) and `GameplayState.reconcileZoneLayers`, evaluate streaming for the
  zone before requesting/reconciling it; inactive zones are not evaluated or requested.

## Reconcile transitions (`Zone.reconcileLayerAt`)

The first branch becomes `if not layer.Wanted then` (was `not Settings.Loaded`):

| `Wanted` | Current state | Source residency | Next state | Resources |
| --- | --- | --- | --- | --- |
| false | `Active` | any | `Unloaded` | parts/bodies destroyed, attachments cleared, batch reset |
| false | non-active | any | `Unloaded` | none; no request, no diagnostic |
| true | any non-active | `Resident` | `Active` / `Incompatible` | existing attach/validate/rematerialise logic |
| true | any non-active | `Loading` | `Loading` | none |
| true | any non-active | `NotLoaded` | request issued → `Loading` | none |
| true | any non-active | `Failed reason` | `Failed reason` | one diagnostic on entering state |
| true | `Active` | source no longer resident | existing recovery | torn down/re-loaded per existing logic |

`Zone.setLayerSettings` writes settings; syncs `Wanted` for `Manual`; resets dwell on mode
change; bumps `LayersRevision` when `Streaming` changes (mode or proximity payload); preserves
visibility/collision side effects and no-revision-change for those fields.

## Residency model

- **Request set**: only `Wanted` layers request sources — install/occupy/replace/reconcile,
  `requestZoneLayers`, staging/fork/zone-restore.
- **Active pin set**: `GameplayState.refreshPinned` builds distinct asset ids from the active zone's
  `Wanted` layers; rebuilt when active zone or `Zone.LayersRevision` changes (including wanted flips).
- **Eviction**: existing `Assets.evictOverBudget` on non-pinned residents only while over budget.
  All wanted layers of the active zone stay protected even if over budget; no capping/ranking.
- **Inactive zones**: not requested, pinned or streamed; their layers reconcile on activation.
- **Shared sources**: a source referenced by any wanted active-zone layer remains protected;
  releasing one layer keeps shared geometry/residency for other wanted layers.
- **Late loads**: leaving proximity while a request is in flight sets `Wanted = false`; reconcile
  keeps the layer `Unloaded` when the source later becomes resident, ready for cached restore.

## Readouts and status

`EnvironmentLayer.stateLabel`:

| Condition | Label |
| --- | --- |
| `Streaming = Manual false` | `Unloaded (disabled)` |
| `Streaming = Proximity _ && not Wanted` | `Unloaded (proximity)` |
| otherwise `Active` / `Unloaded` / `Loading` / `Failed reason` / `Incompatible reason` | `Resident` / `Unloaded` / `Loading` / `Failed: reason` / `Incompatible: reason` |

- `unloadedCount` counts layers with `not Wanted` (Manual disabled + Proximity out of range).
- `zoneStatus` skips layers with `not Wanted` when computing Ready/Loading/Unloaded/Failed; failures
  report only for wanted layers. `count = 0` and all-non-wanted both report Ready.

## Authored staging, commands and Project DTO

`LayerTemplate`/`ZoneStaging`/`ScenarioZone` are unchanged and carry `Settings : LayerSettings`.
`Command.LayerSettingsSet` carries `Before`/`After : LayerSettings` unchanged and remains one undo step
for mode, Manual toggle and proximity field edits.

`Project.fs` (project format version 3):

```fsharp
[<SymbolicExpansion>]
type LayerProximityDto =
    { LoadDistance : float32
      UnloadDistance : float32
      DwellSeconds : float32 }

type LayerStreamingDto =
    | Manual of Loaded : bool
    | Proximity of Proximity : LayerProximityDto

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto }
```

- No `Loaded` field, no legacy decode, no runtime `Wanted`/dwell in the DTO.
- `ofStreamingDto` validates proximity values and raises on invalid data; `projectVersion = 3`;
  `ofProject` accepts version 1 (existing single-environment template migration with
  `defaultLayerSettings`) or 3.
- Unknown/invalid source with `LocalBounds = None` is `Failed` at asset scan; a layer referencing it
  reports `Failed` when `Wanted` and does not issue a request.

## Invariants (testable)

- Every layer has exactly one streaming mode; `Manual` is the only mode carrying a loaded boolean,
  `Proximity` the only mode carrying thresholds; no invalid combination exists.
- `Wanted` is runtime-derived and never mutates authored `Settings`, undo history or project files.
- A layer's `Wanted` change updates its request/pin/reconcile behaviour in the same frame; dwell-only
  changes allocate nothing and do not rebuild pins.
- A Proximity layer's world AABB equals the source scene bounds transformed by orientation and layer
  placement, available before the source loads; missing bounds never behave as an always-loaded
  region.
- Over 600 frames with unchanged wanted membership, proximity evaluation, pin cache check and
  reconcile allocate zero managed bytes.
