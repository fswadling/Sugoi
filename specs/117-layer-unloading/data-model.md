# Data Model: Environment layer unloading

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## Layers and settings

### `LayerSettings` (`world/Entity.fs`)

```fsharp
[<Struct>]
type LayerSettings =
    { Visible : bool      // render, viewport selection and rendering/culling part statistics
      Collision : bool    // physics bodies exist for the layer's active parts
      Locked : bool       // editor gate: edits/removal blocked until unlocked
      Loaded : bool }     // authored residency intent; false = intentionally unloaded

let defaultLayerSettings = { Visible = true; Collision = true; Locked = false; Loaded = true }
```

| Field | Authored | Effect when `false` |
| --- | --- | --- |
| `Visible` | yes | Active layer is neither rendered nor pickable; remains loaded, resident, collidable |
| `Collision` | yes | Active layer's parts have no physics bodies |
| `Locked` | yes | Editor refuses all settings/placement/rename/link/remove/part edits until unlocked |
| `Loaded` | yes | Layer is torn down to `State = Unloaded`; never requested, never pinned, no render/pick/collision/stats; parts and settings retained |

- `Loaded` is independent of `Visible` and `Collision`; toggling either while `Loaded = false` does
  not start a load and their values are preserved for the next load (FR-012).
- Changing any setting requires the layer to be unlocked; `LayerSettingsSet` records before/after.
- Default for new layers (`Zone.createLayer`) and for layers migrated from existing projects is
  `Loaded = true` (FR-001).

### `EnvironmentLayer` (`world/Entity.fs`) — unchanged shape

```fsharp
[<Struct>]
type EnvironmentLayer =
    { Id : uint32; Name : string; AssetId : string; Placement : Transform
      Settings : LayerSettings; Link : LayerLink; PartEpoch : uint32
      Parts : SlotMap<Prop>; SourceRevision : uint64
      mutable State : LayerState }
```

Invariants for an intentionally unloaded layer (`Settings.Loaded = false`), after reconciliation:

1. `State = Unloaded` (no `Loading`/`Active`/`Failed`/`Incompatible` resting state).
2. Every live part has `Physics = None` and its renderer cleared (the `destroyLayerParts` result);
   `Zone.BodyToEntity` contains no entry for its parts; the batch marks dirty.
3. `Parts` is retained untouched (ids/epochs/names/transforms/local edits/deletions/duplicates),
   along with `Id`, `Name`, `AssetId`, `Placement`, `Link`, `PartEpoch`, `SourceRevision`.
4. The layer remains in `Zone.Layers` in its original order and count.
5. No storage request is issued for its `AssetId`, and the active zone's pin set omits it unless a
   loaded layer also references that source.

### `LayerState` (`world/Entity.fs`) — unchanged

`Unloaded | Loading | Active | Failed of string | Incompatible of string`.

- `Active` is the resident state (displayed as `Resident`).
- `Unloaded` is the transient/waiting state for a loaded layer and the resting state for a disabled
  layer; intent is carried by `Settings.Loaded`, not by a new state case.

### Readout labels (`EnvironmentLayer.stateLabel`)

| Condition | Label |
| --- | --- |
| `Settings.Loaded = false` | `Unloaded (disabled)` |
| `Loaded = true`, `Active` | `Resident` |
| `Loaded = true`, `Unloaded` | `Unloaded` |
| `Loaded = true`, `Loading` | `Loading` |
| `Loaded = true`, `Failed reason` | `Failed: <reason>` |
| `Loaded = true`, `Incompatible reason` | `Incompatible: <reason>` |

Used by `editor/Inspector.fs` (layer state line) and `editor/Outliner.fs` (layer tree label).

## State transitions

Per layer, on each reconcile (`Zone.reconcileLayerAt`):

| `Settings.Loaded` | Current state | Source residency | Next state | Resources |
| --- | --- | --- | --- | --- |
| false | `Active` | any | `Unloaded` | parts/bodies destroyed, attachments cleared, batch reset |
| false | `Loading`/`Unloaded`/`Failed`/`Incompatible` | any | `Unloaded` | none exist; failures cleared silently (no diagnostic) |
| false | `Unloaded` | any | `Unloaded` (no-op fast path, no allocation) | none; no request |
| true | `Unloaded`/`Loading` | `Resident` (same revision, parts exist) | `Active` | renderers/bodies attached per `Collision`; batch dirty |
| true | any non-active | `Resident` (new revision, linked) | `Active` | parts re-materialised from source, then attached |
| true | any non-active | `Resident` (editable) | `Active` or `Incompatible` | parts validated; attached or reported |
| true | any non-active | `Loading` | `Loading` | none |
| true | any non-active | `NotLoaded` | request issued → `Loading` | none |
| true | any non-active | `Failed reason` | `Failed reason` | one diagnostic on entering the state |
| true | `Active` | source no longer resident | `Unloaded`/`Loading`/`Failed` | torn down (existing eviction recovery) |

The `Loaded = true` rows are the existing reconcile behaviour unchanged.

## Status model

`EnvironmentLayer.zoneStatus (zoneName: string) (layers: EnvironmentLayer array) (count: int)`:

1. Skip every layer with `Settings.Loaded = false` (no failure entry, no loading/unloaded effect).
2. Among loaded layers: any `Failed`/`Incompatible` → `EnvironmentFailed` with one entry per
   affected loaded layer `{ Zone; Layer; Source; Reason }`.
3. Else zero layers, or all loaded layers `Active` → `EnvironmentReady` (a zone with all layers
   disabled is Ready).
4. Else any loaded layer `Loading` → `EnvironmentLoading`.
5. Else → `EnvironmentUnloaded`.

`EnvironmentLayer.unloadedCount (layers) (count) : int` returns the number of live layers with
`Settings.Loaded = false` across all live layers (independent of status).
`Zone.unloadedLayerCount (zone) : int` wraps it.

Editor readouts:
- Inspector environment line: `Environment: <Status>` plus ` (<N> unloaded)` when `N > 0`
  (for example `Environment: Ready (2 unloaded)` or `Environment: Failed (1 unloaded)` followed by
  the existing failure rows).
- Outliner zone markers keep `[+]`/`[~]`/`[ ]`/`[x]` from `Zone.environmentStatus`; disabled layers
  do not alter the marker.

## Authored staging and persistence

`LayerTemplate` (`world/ZoneTemplate.fs`) keeps `Settings : LayerSettings`, so `ZoneStaging`,
`ScenarioZone.capture`, `LayerAdd`, `layerTemplateOf`, `applyStaging`, `buildResetLayer`,
`ZoneContents` capture/restore and scenario fork/restage all carry `Loaded` unchanged. No staging
shape change.

### `Project.LayerSettingsDto` (`world/Project.fs`)

```fsharp
[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Locked : bool
      Loaded : bool option }
```

Conversions:

| Direction | Mapping |
| --- | --- |
| `toLayerSettingsDto` | `Visible/Collision/Locked` copied; `Loaded = Some s.Loaded` |
| `ofLayerSettingsDto` | `Loaded = defaultArg s.Loaded true` |

- Existing v2 files lack `Loaded`: Prime parses the missing field as `None` (verified), so they
  decode as `Loaded = true`.
- V1 legacy template migration (`ofLegacyTemplate`) uses `defaultLayerSettings` (`Loaded = true`).
- `Project.projectVersion` remains `2`; optional fields are the existing compatibility precedent.

## Commands and undo

- `Command.LayerSettingsSet of ZoneId * LayerId * Before : LayerSettings * After : LayerSettings`
  (unchanged) carries the new field automatically. Apply/undo call `Zone.setLayerSettings`.
- `Zone.setLayerSettings`: writes the new settings; keeps the existing collision/visibility side
  effects; adds `bumpLayersRevision` when `Loaded` changes. Reconciliation runs on the existing
  active-zone frame pass (`GameplayScreen.update`) or `GameplayState.reconcileZoneLayers`.
- Undo/redo restores settings and effects through the same path; part-selection cleanup runs in the
  existing `Undo`/`Selection` stale-selection hooks.

## Residency model

- **Request set**: every loaded layer's `AssetId` when installed (add/install, staging, fork,
  zone-delete undo, reset), when switching to a zone (`requestZoneLayers`), and when reconciling a
  loaded layer whose source is `NotLoaded`. Unloaded layers are excluded everywhere.
- **Active pin set** (`GameplayState.refreshPinned`): distinct `AssetId`s of the active zone's
  **loaded** layers only. Rebuilt when the active zone or `Zone.LayersRevision` changes;
  `LayersRevision` is bumped on layer membership/source changes (existing) and on `Loaded` changes
  (new).
- **Eviction**: unchanged. `Assets.setPinned` → `evictOverBudget` reclaims unpinned residents only
  while `ResidentBytes > EnvironmentBudgetBytes`; under budget a source referenced only by unloaded
  layers remains cached, so re-enabling restores from cache within the next rendered frame.
- **Reference reassessment** (`releaseUnreferenced`): unchanged; it counts references by layer
  existence for layer removal, staging replacement, zone delete/clear, not for toggling `Loaded`.

## Invariants (testable)

- Setting `Loaded = false` on an active layer removes its geometry, bodies, picks and rendering/
  culling part statistics (the authored parts list stays inspectable as layer metadata) on the next
  reconcile; no other entity changes (SC-001).
- No load request is issued for an unloaded layer on install, zone switch, staging, fork or
  reconcile; pins exclude unloaded-only sources (FR-004/FR-011, SC-002/SC-007).
- A source referenced only by unloaded layers is never pinned; a source referenced by any loaded
  layer stays pinned and resident while that layer is loaded (FR-013, SC-007).
- Re-enabling a layer whose source is cached attaches geometry/collision in the next rendered frame
  without re-reading storage; otherwise it loads asynchronously (FR-005, SC-010).
- Unloading while a source is loading leaves the layer `Unloaded` after the load completes; no late
  geometry appears; the cached source may remain resident (FR-006, SC-008).
- Unloaded layers retain order, identity, settings and parts; part selection is cleared; layer
  selection and layer-level editing remain available under lock rules (FR-007).
- `zoneStatus` ignores disabled layers; `unloadedCount` matches the exact number of disabled layers
  (FR-008/FR-009, SC-011/SC-012).
- Project/staging/fork/restage/reset/delete-undo preserve `Loaded`; missing-field legacy decodes
  loaded (FR-010, SC-004).
- Steady-state reconcile/pin/gather with unchanged mixed layers allocates zero bytes per frame
  (FR-014, SC-006).
