# Contract: Residency, async loading, eviction recovery and status

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## Source referencing model

- A layer references exactly one environment asset by `AssetId`; several layers (in one zone or
  across zones) may reference the same asset. Residency stays keyed by asset id and shared: one
  `EnvironmentAsset` / loaded unit / load-queue entry / cache entry per id.
- "Referenced" means at least one layer in at least one **present** zone names the asset id,
  whatever that layer's state or settings (hidden, collision-disabled, editable, linked,
  unloaded, failed all count as references while the layer exists).
- **Active pin set** = the distinct `AssetId`s of every layer in the active zone. The active pin
  set is the protection set; inactive zones' layers are references for release decisions but are
  not pinned, so their sources are eligible for the existing LRU eviction.

## Requesting and pinning

- `Assets.requestEnvironment` is called for every layer source:
  - when a layer is installed (`LayerAdd`, staging/zone present, fork restage, zone delete undo,
    reset), and
  - when switching to a zone (all its layer sources; resident ids are touched, not reloaded).
- `GameplayState` maintains the active pin set:
  - it caches the active zone name and the active zone's layer-membership revision;
  - when either changes, it rebuilds the distinct source list (deduplicated) and calls
    `Assets.setPinned`; otherwise it does no work/allocates nothing per frame;
  - repeated references in one zone are sent once;
  - direct switches between two zones sharing an asset keep that id in both pin sets, so it is
    never dropped from protection, never evicted and never reloaded (SC-002).
- Pinned ids are protected by `Assets` in both places the existing system enforces protection:
  - `AssetLoad.LoadQueue.Pinned` → a pending request is never dropped from the queue;
  - `Assets.evictionCandidates` → a resident pinned id is never an eviction victim, even when
    `ResidentBytes > EnvironmentBudgetBytes`.
- When the active set itself exceeds the budget, all pinned active sources remain resident under
  the existing protection rule.

## Release and reference reassessment

After any operation that can remove a source reference — layer removal, reset that changes the
source (reset keeps the same asset id), zone delete, staging replacement, zone clear /
`replaceZones` — the gameplay state reassesses references:

1. Collect the asset ids of all layers in every present zone (after the change).
2. For source ids that left the referencing set, call `Assets.releaseEnvironment` once.
3. Leave ids still referenced by any present zone resident (shared owners preserved).
4. Update eviction if protection narrowed while over budget.

- **Zone switch** does not eagerly unload the outgoing zone: its zones remain present and their
  layers remain references; they are unpinned and become normally LRU-evictable. The incoming
  zone's layers are requested/touched. Shared ids stay pinned and resident.
- **Zone delete**: release each source of the deleted zone's layers that no remaining present
  zone's layer references (shared sources stay).
- **World clear / `replaceZones`**: compute retired sources and incoming contents' sources;
  release only retired minus incoming; bring the new world up through the normal install/reconcile
  path.
- `Assets.setPinned` (and release/reconcile) runs tail-first LRU eviction over non-pinned
  residents whenever `ResidentBytes > EnvironmentBudgetBytes`, using the existing
  `evictionCandidates` order and actual freed bytes. When protection ends, eligible assets return
  to normal eviction (edge case).

## Async loading and layer state reconciliation

All source loading remains asynchronous on the existing worker pool + frame-budget pump; no layer
operation blocks or loads on the calling thread.

`Zone.reconcileLayers` (active zone, once per frame after `Assets.pump`, and immediately after
requests on install/switch/staging) drives each layer:

| Asset residency / layer condition | Layer transition / action |
|---|---|
| Source `Resident`, layer linked, parts map empty | materialize `assetPartStates` into a fresh/reused map (capacity `max 512 parts`), attach renderers/bodies → `Active` |
| Source `Resident`, layer editable (parts exist) | validate every live part lookup in the asset; all resolve → attach resources → `Active`; any miss → tear down any attachments → `Incompatible(reason)` |
| Source `Loading` | `Loading` (no resources attached) |
| Source `NotLoaded` while layer needs it | request source and set `Loading` |
| Source `Failed msg` | `Failed(msg)`; no retry loop; a later explicit request (switch/re-add/retry path) may retry |
| Layer `Active` but source no longer `Resident` (evicted) | deactivate parts (destroy bodies, clear attachments), reset batch for its submeshes, report `Loading`/`Unloaded` and request the source |
| Source resident again after eviction | linked: reuse materialized parts if present (or materialize if empty); editable: revalidate; attach per `Collision` → `Active` or `Incompatible` |
| Layer `Incompatible` | stays incompatible until an explicit Reset to Source (or source reload/revalidation changes it); edits preserved, out of rendering/collision |
| Layer `Failed` | stays failed while asset failed; other layers unaffected |

- Resource attachment respects `Settings.Collision`: bodies exist only when collision is enabled;
  renderers exist for all active parts. An inactive zone detaches built bodies as today.
- **Eviction recovery** restores the layer's parts, placement, visibility, collision and
  interactions after the source reloads; because deactivation reset the batch and cleared
  attachments, no stale geometry, body or `BodyToEntity` entry from the previous residency
  survives.
- **Late completion / removal**: reconcile walks the zone's current layer array by its current
  values (`Id`/`PartEpoch`). A completion for an asset whose old layer was removed simply
  updates the shared asset; no removed layer exists to consume it, and a new replacement layer
  has a fresh `PartEpoch`, so old selections/refs never resolve to it. A removed loading layer's
  absence is not observed as a completion by the replacement.

## Per-layer failure and aggregate zone status

```fsharp
type LayerState =
    | Unloaded | Loading | Active | Failed of Reason : string | Incompatible of Reason : string
// `Active` is the resident state; the editor displays it as "Resident" (FR-012 wording).

type LayerFailure = { Zone : string; Layer : string; Source : string; Reason : string }

type ZoneEnvironmentStatus =
    | EnvironmentReady
    | EnvironmentLoading
    | EnvironmentUnloaded
    | EnvironmentFailed of LayerFailure list
```

`EnvironmentLayer.zoneStatus (zoneName: string) (layers) (count)` is the pure projection.

Rules (FR-015):

1. If any layer is `Failed` or `Incompatible`, return `EnvironmentFailed` with one entry per
   affected layer, each naming the affected zone, layer, its source asset id and the reason.
   All layers, including hidden and collision-disabled ones, are considered.
2. Else if the zone has zero layers or every layer is `Active`, return `EnvironmentReady`
   (hidden and collision-disabled layers count as usable; no layers is Ready).
3. Else if any layer is `Loading`, return `EnvironmentLoading`.
4. Else return `EnvironmentUnloaded`.

- Status is derived on demand from the live layer array and its states; it updates immediately
  when layers change. It is report-only: zone switching, simulation, triggers and cue execution
  never read it for waits, halts or delays (supersedes the earlier waiting/halt clarification).
- **Diagnostics**: on the transition of a layer into `Failed` or `Incompatible`, emit exactly one
  `Diagnostics.reportf` line containing:
  - the zone name,
  - the layer name,
  - the source asset id,
  - the reason (load error or incompatible part lookup).
  Loading failures preserve all authored layer settings and leave other layers usable, so the
  failed layer's placement/settings survive save/reopen.
- The editor displays each layer's source and its state (`Unloaded`/`Loading`/`Active`/
  `Failed`/`Incompatible`) in the Outliner/Inspector, and the zone's aggregate status for every
  zone (Outliner zone rows; Inspector environment summary when no selection). Each failed entry
  and diagnostic identifies the affected zone, layer, source and reason.

## Headless acceptance tests

- Active zone with two layers referencing one asset requests one residency entry; repeated
  references share the resident unit; removing one layer keeps the source resident/pinned for
  the other (FR-010, FR-011).
- 20 direct switches between two zones sharing a loaded asset: pin set never drops the shared
  id, `Assets` cache evictions and load counts for it remain zero, and each zone's layer keeps
  its own placement (SC-002).
- Active layers' sources are requested asynchronously (`Loading` state) and are present in the
  manager pin set while loading; a pending request for an active source is not dropped when the
  queue is over capacity.
- Removing one of two owners of a source leaves it resident; removing the final owner releases
  it; an inactive zone's source becomes LRU-evictable when over budget and is evicted only as
  the existing policy allows; when protection ends over budget, eligible assets are evicted back
  towards the budget.
- Evict a zone's parked layer source while away, switch back: the layer deactivates (no stale
  draw/body), requests again, then restores parts/placement/collision after load; no duplicate
  geometry/entries (SC-004).
- Removing a loading layer and adding another with the same name/asset: the new layer gets a
  fresh `PartEpoch`, old part refs do not resolve, the old selection is dropped, and the late
  completion cannot attach to the old layer (edge case).
- Status truth table: no layers → Ready; all active (including hidden/collision-disabled) →
  Ready; active + loading (either completion order) → Loading then Ready; failed + loading →
  Failed with diagnostics, removing failed → Loading, removing last → Ready; active + unloaded →
  Unloaded; empty/partial states update as layers change (SC-007).
- No status-derived wait or halt: a cue sequence and zone switch complete identically with all
  layers loading/failed (assumption/FR-015).
