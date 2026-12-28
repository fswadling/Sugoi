# Contract: Layer model — Loaded setting, unloaded-layer invariants and readouts

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## Setting

`Entity.LayerSettings` gains `Loaded : bool`; `defaultLayerSettings` sets `Loaded = true`.

- `Loaded = false` means **intentionally unloaded**: the designer's authored intent that this
  layer is not requested, pinned or attached. It is independent of `Visible`, `Collision` and
  `Locked`.
- New layers (`Zone.createLayer`), legacy-migrated layers and pre-feature project files default to
  `Loaded = true`.
- `LayerState` is unchanged: no `Dormant`/`Suspended` case. Intent is `Settings.Loaded`; `State`
  reports residency. A disabled layer rests at `State = Unloaded` after reconciliation.

## Unloaded-layer invariants (post-reconcile, `Settings.Loaded = false`)

- `State = Unloaded`; no live part has `Physics` attached or a renderer; `BodyToEntity` has no entry
  for its parts; the scene batch is marked dirty when it went from `Active`.
- `Parts`, `Id`, `Name`, `AssetId`, `Placement`, `Link`, `PartEpoch`, `SourceRevision` and the
  layer's position in `Zone.Layers` are unchanged.
- No request is issued and no failure/incompatibility diagnostic is emitted for its source.
- `EnvironmentBatch.gather` already gates on `State = Active && Visible`, so a disabled layer
  contributes zero eligible/retained/culled parts, zero draw calls and zero instances; no change to
  `EnvironmentBatch` is required. The editor's authored part count/list remains inspectable as
  layer metadata (disabled in the Outliner); "rendering or culling part statistics" means the
  batch/culling counters, not the authored parts list.
- `editor/Viewport.fs` marker and picking paths already require `State = Active && Visible`, so an
  unloaded layer is neither drawn as a marker nor picked; `test/ViewportTests.fs` asserts this and
  its restoration on re-enable.

## Readout

`EnvironmentLayer.stateLabel (layer: EnvironmentLayer) : string`:

| Condition | Result |
| --- | --- |
| `Settings.Loaded = false` | `"Unloaded (disabled)"` |
| else `Active` | `"Resident"` |
| else `Unloaded` | `"Unloaded"` |
| else `Loading` | `"Loading"` |
| else `Failed reason` | `"Failed: " + reason` |
| else `Incompatible reason` | `"Incompatible: " + reason` |

Both `editor/Inspector.fs` (`drawLayer` state line) and `editor/Outliner.fs` (layer row state text)
use this helper. `Outliner`'s layer row remains selectable; its part rows are disabled while the
layer is unloaded.

## Status projection

`EnvironmentLayer.zoneStatus (zoneName: string) (layers: EnvironmentLayer array) (count: int) :
ZoneEnvironmentStatus` — signature and result type unchanged.

Rules:
1. Layers with `Settings.Loaded = false` are skipped entirely (no failure, loading or unloaded
   contribution).
2. Among loaded layers, any `Failed`/`Incompatible` → `EnvironmentFailed` (one entry per affected
   layer, as today).
3. Else if `count = 0` or every loaded layer is `Active` → `EnvironmentReady` (all-disabled zone is
   Ready).
4. Else any loaded layer `Loading` → `EnvironmentLoading`.
5. Else → `EnvironmentUnloaded`.

New pure helper:
`EnvironmentLayer.unloadedCount (layers: EnvironmentLayer array) (count: int) : int` — counts live
layers with `Settings.Loaded = false`.
`Zone.unloadedLayerCount (zone: Zone) : int` — wraps it for the zone.

Truth-table additions (headless):

| Layers | Expected status | Expected `unloadedCount` |
| --- | --- | --- |
| none | Ready | 0 |
| loaded active + disabled | Ready | 1 |
| loaded loading + disabled | Loading | 1 |
| loaded active + loaded unloaded (not disabled) | Unloaded | 0 |
| loaded failed + disabled failed | Failed (loaded entries only) | 1 |
| disabled × N only | Ready | N |

An intentionally unloaded layer with an unknown, missing or failed source reports no failure and
emits no diagnostic until it is set to loaded; marking a failed/incompatible layer unloaded clears
its state to `Unloaded` and re-enabling re-evaluates it (and emits the failure diagnostic if it
still fails).

## Validation

`Loaded` is a `bool`; no placement/part validation change. `EnvironmentLayer.validatePlacement` and
`validateParts` are untouched. Behaviours of existing checks (`Locked` gating, placement validation,
part capacity) are unchanged.
