# Contract: Residency, reconciliation, eviction and status

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## Request set

`Assets.requestEnvironment` is issued only for layers with `Settings.Loaded = true`:

| Site (`world/`, `state/`) | Change |
| --- | --- |
| `Zone.installLayerWith` | gate explicit request on `recorded.Settings.Loaded` |
| `Zone.occupyZoneWith` | gate explicit request on `recorded.Settings.Loaded` |
| `Zone.replaceLayerWith` | gate explicit request on `incoming.Settings.Loaded` |
| `Zone.reconcileLayerAt` | unloaded-layer branch returns before the request branch |
| `GameplayState.requestZoneLayers` | skip unloaded layers |
| `GameplayState.applyStaging` | pin only loaded incoming active-zone templates |
| `GameplayState.replaceZones` | pin only loaded layers of the incoming active zone |

Resident sources requested again only on a loaded layer's request path are touched, not reloaded;
unloaded layers never call `requestEnvironment`.

## Active pin set

`GameplayState.refreshPinned` builds the distinct source list from **loaded** layers of the active
zone only. Rebuild triggers on active-zone change or `Zone.LayersRevision` change; `Zone.setLayerSettings`
bumps `LayersRevision` when `Loaded` changes. `addLayerInternal` similarly pins the active zone's
loaded sources plus the incoming layer's source only when the new layer is loaded.

Unchanged: `Assets.setPinned` mirrors to `AssetLoad.LoadQueue.Pinned`; `Assets.evictOverBudget`
reclaims non-pinned residents only while `ResidentBytes > EnvironmentBudgetBytes`; the existing
protection rule keeps pinned sources even over budget; no new queue or thread changes.

### Effect

- A source referenced only by unloaded layers is unpinned and eligible for LRU eviction; it is **not**
  eagerly freed under budget (clarification 1), so re-enabling restores from cache without storage
  reads (SC-010).
- A source referenced by any loaded layer (same zone, another zone, or a required active source)
  remains pinned/protected while that loaded layer exists (FR-013, SC-007).
- `releaseUnreferenced` / `referencedSources` are unchanged and still run only on layer removal,
  staging replacement, zone delete and world replace; a `Loaded` toggle does not call them.

## Reconcile transitions (`Zone.reconcileLayerAt`)

Unloaded-layer branch runs first, before the asset lookup:

```fsharp
if not layer.Settings.Loaded then
    if layer.State = Active then
        do destroyLayerParts zone world layer
        do EnvironmentBatch.reset zone.Batch
    if layer.State <> Unloaded then
        layer <- { layer with State = Unloaded }
        zone.Layers.[index] <- layer
    // no request, no diagnostic, no attachment
else
    // existing reconcile body unchanged
```

- `destroyLayerParts` destroys bodies and clears `Physics`/`Renderer`; `Parts`/`SourceRevision` remain.
- `Failed`/`Incompatible` are cleared to `Unloaded` silently while disabled; re-enabling re-derives
  them (revalidate/reload) and reports through the existing `reportLayerFailure` transition.
- Re-enable with a resident source and unchanged revision: parts are reused and re-attached; with a
  changed revision linked layers rematerialise and editable layers revalidate (existing code).
- Re-enable with `NotLoaded`/evicted source: normal request → `Loading` → attach when resident.
- Unloading while `Loading`/queued: layer becomes `Unloaded`; an in-flight payload that settles into
  the cache does not attach anything (reconcile never attaches a disabled layer) and is available
  for a later cached re-enable; no late geometry or presence appears (FR-006, SC-008).
- `Zone.setLayerSettings` writes the new settings and bumps `LayersRevision` on a `Loaded` change; it
  does not reconcile. The active-zone frame order (`GameplayScreen.update`: `Editor.update` →
  `refreshPinned` → `Assets.pump` → `Zone.reconcileLayers`) applies the toggle in the same update;
  `GameplayState.reconcileZoneLayers` covers scripted edits. Diagnostics use the zone name from the
  reconcile caller.

## Status

`EnvironmentLayer.zoneStatus` skips disabled layers (see `contracts/layer-model.md`).
The status remains report-only: no zone-transition wait, failure halt, cue gating or simulation
change is introduced (FR-008/FR-011).

## Zero-allocation steady state

- The unloaded-layer branch's steady state (`Loaded = false`, `State = Unloaded`) performs no allocation.
- Filtering in request/pin loops is a bool branch inside existing indexed loops.
- Existing allocation test (`reconcileLayers with active layers allocates nothing after warmup`) is
  extended to a mixed loaded/unloaded 17-layer zone; `assertAllocatesNothing` over 50 frames must
  report zero.

## Headless acceptance tests

- Active loaded layer → set `Loaded = false` → reconcile: `State = Unloaded`, parts retained, no
  `Physics`, `BodyToEntity` empty, batch dirty, pin set excludes the source (unless shared), zone
  status `Ready`, `unloadedCount = 1`; other layers unchanged.
- Under budget, asset stays resident after unload; re-enable + reconcile reattaches in one pass with
  no request issued (`Assets.Pool` stays absent/load count unchanged).
- Evict the source while the layer is disabled, then re-enable: asynchronous load path, then
  restore with no duplicate parts/bodies.
- Set `Loaded = false` while the source is `Loading`, complete the load, reconcile: layer stays
  `Unloaded` and parts remain unattached; re-enable then attaches normally.
- Two layers share a source; unload one: the other stays `Active`, and the source remains pinned and
  resident through 20 zone switches with zero evictions/reloads. Unload the last loaded user: the
  source is unpinned, still resident under budget, and over budget it is evicted by `evictOverBudget`
  (then re-enabling loads asynchronously).
- An unloaded layer with an unknown/missing/failed source reports no failure and no request while
  unloaded; setting `Loaded = true` produces `Failed` and one diagnostic, and marking a
  failed/incompatible layer unloaded returns it to `Unloaded` until re-enabled.
- Toggling `Loaded = false` while the source is loading and completing the load 10 out of 10 times
  leaves the layer `Unloaded` with no late geometry; re-enabling restores it normally.
- Over 600 frames and 20 zone switches, unloaded layers produce zero load requests.
- Zone switch / staging / fork with an unloaded layer: no request for it, not pinned; loaded layers
  behave as today.
- `refreshPinned` unchanged revision does no work; `Loaded` toggle bumps `LayersRevision` once and
  narrows the pin set.
