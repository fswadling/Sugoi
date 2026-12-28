# Contract: Runtime streaming, residency and reconciliation

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## Per-frame update

`GameplayScreen.update` order becomes:

```text
Editor.update
GameplayState.updateLayerStreaming(shared, state, dt)
GameplayState.refreshPinned
Assets.pump
Zone.reconcileLayers
play chain / physics / cues
```

`GameplayState.updateLayerStreaming`:
- active zone only, in editing and play alike (mode is not an input to streaming);
- `streaming = zone.Player` refers to an alive actor;
- player anchor = that actor's `State.Base.Transform.Position`;
- calls `Zone.updateStreaming shared.Assets streaming playerPosition dt zone`.

`Zone.updateStreaming` computes per-layer `(Wanted, dwell)`:

| Mode | Context | Result |
| --- | --- | --- |
| `Manual b` | any | `(b, 0)` |
| `Proximity p` | no bound player | `(false, 0)` |
| `Proximity p` | bound player, known bounds | `stepProximity p distanceSquaredToBounds(playerPos, worldBounds layer asset) layer.Wanted layer.ProximityDwellSeconds dt` |
| `Proximity p` | bound player, unknown source/no bounds | `(true, 0)` to surface source failure |

- Writes a layer only if runtime fields change; if any `Wanted` flips, bumps `Zone.LayersRevision`
  once; dwell-only changes do not bump it.
- Inactive zones are not evaluated; switching to a zone evaluates it before request/pin/reconcile so
  stale incoming proximity wanted bits do not trigger out-of-range requests.
- With no bound player, Proximity layers rest unwanted; switching edit/play never changes a layer's
  wanted state. A bound player's position drives streaming in both modes.

## Wanted drives the existing lifecycle

Every spec-117 `Settings.Loaded` check becomes `layer.Wanted`:

| Site | Rule |
| --- | --- |
| `Zone.reconcileLayerAt` | `if not layer.Wanted` → teardown/rest; no request, no diagnostic |
| `Zone.installLayerWith` / `occupyZoneWith` / `replaceLayerWith` | normalize runtime fields from settings; gate explicit request on `Wanted` |
| `GameplayState.requestZoneLayers` | request wanted layers of the zone |
| `GameplayState.refreshPinned` | distinct asset ids of active-zone wanted layers only |
| `GameplayState.addLayerInternal` | pin active wanted + incoming wanted source |
| `GameplayState.applyStaging` / `replaceZones` | use `initialWanted` for incoming templates/layers; normalize on install |
| `Zone.setLayerSettings` | sync `Wanted` for Manual; reset dwell on mode change; bump `LayersRevision` when `Streaming` changes |

`LayerState` is unchanged (`Unloaded | Loading | Active | Failed | Incompatible`). An unloaded
Proximity layer rests at `State = Unloaded`; its authored parts, identity, placement and settings stay
intact. Part coordinates/physics are destroyed by the existing `destroyLayerParts` teardown.

## Hysteresis and dwell

- Load margin (`LoadDistance`) and unload margin (`UnloadDistance >= LoadDistance`) are margins beyond
  the world AABB; inside AABB distance is zero.
- A wanted layer remains wanted through the band; it unloads only after being outside
  `UnloadDistance` for `DwellSeconds`; re-entering within the band resets dwell.
- Player anchor is the actor world position; 3D distance to closest point on AABB.

## Residency and budget

- **Lazy unload**: when `Wanted` becomes false, the layer detaches on next reconcile and its source is
  unpinned; the existing `Assets.evictOverBudget` reclaims non-pinned residents only over budget.
  Re-entry while cached restores in the next rendered frame; after eviction it loads asynchronously.
- **Shared sources**: a source referenced by any wanted active-zone layer stays pinned/protected;
  releasing one layer leaves other wanted layers' geometry/collision intact.
- **Active-zone scope**: inactive-zone Manual/Proximity layers are not requested, pinned or
  streamed; their sources are eligible for normal eviction and reconcile on reactivation.
- **Over budget**: all wanted active-zone layers stay protected even if their total exceeds the
  budget. No cap, ranking or rejection is implemented; exceeding the budget is an authoring
  responsibility.
- **Late loads**: leaving proximity while a request is in flight sets `Wanted = false`; when the
  source settles resident the layer stays `Unloaded` (no late geometry), and a later re-entry can
  reuse the cache. Re-entering before completion does not duplicate geometry or leave it stuck.
- **Invalid/missing bounds**: environment source with unparseable bounds is recorded `Failed reason`;
  an unknown source or `LocalBounds = None` makes a Proximity layer wanted so reconcile reports its
  failure (`Failed`/unknown source) and issues no request. Manual-unloaded layers still defer that
  report until wanted.
- **No blocking**: loading, unloading, proximity evaluation and zone transitions never wait; no
  placeholder collision or movement gating is added.

## Zero allocation

Per-frame proximity update, pin cache check with unchanged `LayersRevision`, and reconcile steady
state perform indexed loops/struct math only: zero managed allocations over 600 frames with 17 layers
and unchanged wanted membership. Bounds metadata parsing is a cold scan operation only.

## Headless acceptance checks

- Proximity layer out of range: not requested/pinned, no geometry/collision/pick/part stats, label
  `Unloaded (proximity)`, zone status Ready when wanted layers ready.
- Player enters load margin: request issued asynchronously; on resident, geometry/collision/pick
  appear exactly once; no frame wait.
- Player leaves beyond unload margin for dwell: detaches next frame, source unpinned and remains
  cached under budget; re-entry restores in one frame; after eviction loads async.
- Boundary oscillation within band: zero repeated load/unload cycles; dwell expiry unloads exactly
  once.
- No player: all Proximity layers unwanted/unloaded in editing and play; switching modes changes
  nothing; active-zone only; inactive zones produce zero proximity requests.
- Shared source with Manual/wanted Proximity stays protected across 20 transitions; leaving
  one layer removes only its own geometry.
- Over-budget wanted set: all wanted layers remain protected.
- Unknown/invalid-bounds Proximity source: failed when wanted; no silent always-loaded region.
- 600-frame allocation check with mixed 17 layers reports zero bytes.
