# Data Model: Environment layers

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

All new hot-path values are structs or flat arrays owned by existing per-zone/per-screen state.
Authored layer data is persisted through the existing s-syntax project manifest; runtime
resources (bodies, renderers, batch snapshots, load state) are never persisted.

## Layer types (`world/Entity.fs`)

```fsharp
[<Struct>]
type LayerSettings =
    { Visible : bool      // render, viewport selection and visible part statistics
      Collision : bool    // physics bodies exist for the layer's active parts
      Locked : bool }     // editor gate: edits/removal blocked until unlocked

let defaultLayerSettings : LayerSettings =
    { Visible = true; Collision = true; Locked = false }

type LayerLink =
    | Linked      // parts materialise from the source asset; only link/placement/settings persist
    | Editable    // parts are authored locally and persisted

type LayerState =
    | Unloaded             // source not loaded/requested yet
    | Loading              // source request in flight (or awaiting reattachment)
    | Active               // source resident, parts resolved and resources attached;
                           //   shown in the editor as "Resident" (FR-012 terminology)
    | Failed of Reason : string          // source load failed (reason from asset manager)
    | Incompatible of Reason : string    // editable part lookup failed against a resident source

[<Struct>]
type EnvironmentLayer =
    { Id : uint32                  // stable layer identity within the zone, never reused
      Name : string
      AssetId : string
      Placement : Transform        // translation, rotation, positive uniform scale about asset origin
      Settings : LayerSettings
      Link : LayerLink
      PartEpoch : uint32           // scopes part refs; never reused within the zone
      Parts : SlotMap<Prop>
      mutable State : LayerState }
```

- `PartEpoch` is the single scope for part refs: `partRef layer.PartEpoch index generation`.
  Layer commands address a layer by `Id`; part operations resolve the owning layer by
  `PartEpoch`.
- `Parts` is each layer's own fixed-capacity `SlotMap<Prop>`. Its capacity is independent per
  layer (default `512`, sized to `max 512 partCount` when materialising a linked source or
  loading an editable template). Exceeding a live map's capacity is refused before mutation.
- `Environment` and `PartsSource` in `world/Entity.fs` are retired; their live behaviour moves to
  `EnvironmentLayer` plus `LayerState`/`LayerLink`.

## Zone (`world/Zone.fs`)

```fsharp
type Zone =
    { Actors : SlotMap<Actor>
      mutable Layers : EnvironmentLayer array   // compact, ascending authored order
      mutable LayerCount : int                  // number of live entries in `Layers`
      mutable NextEpoch : uint32                // monotonic allocator for Id and PartEpoch
      mutable LayersRevision : uint64           // bumps on layer membership/source changes; pins cache this
      mutable Light : Texture.LightSettings
      mutable Skydome : Skydome.Settings
      mutable SkyResidency : Skydome.Residency
      Props : SlotMap<Prop>
      Waypoints : SlotMap<Waypoint>
      Triggers : SlotMap<Trigger>
      Batch : EnvironmentBatch.EnvironmentBatch
      BodyToEntity : Dictionary<Physics.BodyId, EntityRef>
      mutable Player : Handle voption }
```

### Zone layer API (contract summary)

```fsharp
val layerSpan : Zone -> Span<EnvironmentLayer>            // Layers.[0 .. LayerCount-1], no allocation
val tryLayer : Zone -> layerId:uint32 -> EnvironmentLayer voption
val tryLayerForPart : Zone -> ref:EntityRef -> (int * EnvironmentLayer) voption
val partsFor : Zone -> ref:EntityRef -> SlotMap<Prop> option

val createLayer : Zone -> assetId:string -> name:string -> EnvironmentLayer
val captureLayers : Zone -> EnvironmentLayer array   // order-preserving slice used by staging capture
val installLayer : Zone -> Physics.World -> Assets.AssetManager -> EnvironmentLayer -> unit
val removeLayer : Zone -> Physics.World -> layerId:uint32 -> EnvironmentLayer option
val setLayerPlacement : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> Transform -> unit
val renameLayer : Zone -> layerId:uint32 -> string -> unit
val setLayerSettings : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> LayerSettings -> unit
val setLayerLink : Zone -> layerId:uint32 -> LayerLink -> unit
val resetLayerToSource : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> EnvironmentLayer option
val replaceLayer : Zone -> Physics.World -> Assets.AssetManager -> EnvironmentLayer -> unit
val reconcileLayers : Zone -> Physics.World -> Assets.AssetManager -> unit
val environmentStatus : zoneName:string -> Zone -> EnvironmentLayer.ZoneEnvironmentStatus
```

`LayersRevision` is bumped by `installLayer`, `removeLayer`, `replaceLayer` and any layer
source change; the gameplay state caches the active zone's distinct source list against this
value so pinning does not rebuild per frame. `createLayer` allocates `Id` and `PartEpoch` from `NextEpoch`, sets `Link = Linked`,
`Placement = transformIdentity`, `Settings = defaultLayerSettings`, an empty parts map, and
`State = Unloaded`; it does not mutate the zone collection. `installLayer` appends it, requests
its source and either activates it (source already resident) or leaves it `Loading`.
`removeLayer` destroys the layer's part bodies, drops its entries from `BodyToEntity`, removes it
from the compact array (preserving surviving layer values) and returns the removed layer with
part attachments cleared for undo. `resetLayerToSource` is defined only for `Editable` layers and
a resident source; it allocates a fresh `PartEpoch` and slot map from the source layout while
retaining `Id`, name, asset id, placement, settings and link.

### ZoneContents (`world/Zone.fs`)

```fsharp
type ZoneContents =
    { Actors : (EntityRef * ActorState) list
      Props : (EntityRef * PropState) list
      Waypoints : (EntityRef * Waypoint) list
      Triggers : (EntityRef * TriggerState) list
      Layers : EnvironmentLayer array          // live order/id/PartEpoch/parts, attachments cleared
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Player : Handle voption }
```

`captureZone` takes the live layer array in order; `occupyZone` reinstalls each layer (clearing
any stale attachment fields) through the one layer-install/reconcile path. `emptyContents` has
`Layers = [||]`.

## Layer helpers (`world/EnvironmentLayer.fs`)

Pure, device-free and asserted headlessly:

```fsharp
val validatePlacement : Transform -> Result<unit, string>
// scale finite and X = Y = Z > 0; position/rotation finite

val placementMatrix : EnvironmentLayer -> Matrix4x4
// Entity.modelMatrix layer.Placement; the full part world matrix (including renderer
// asset orientation) is defined in contracts/rendering-physics.md

val validateParts : EnvironmentAsset.EnvironmentAsset -> SlotMap<Prop> -> Result<unit, string>
// every live part's (SubmeshIndex, SubmeshCount) resolves in the asset's part table;
// failure names the first offending part and its range

type LayerFailure =
    { Zone : string; Layer : string; Source : string; Reason : string }

type ZoneEnvironmentStatus =
    | EnvironmentReady
    | EnvironmentLoading
    | EnvironmentUnloaded
    | EnvironmentFailed of LayerFailure list

val zoneStatus : zoneName:string -> EnvironmentLayer array -> int -> ZoneEnvironmentStatus
// pure projection over the live layers (see rules below)
```

## Layer templates and staging (`world/ZoneTemplate.fs`)

```fsharp
type LayerTemplate =
    { Name : string
      AssetId : string
      Placement : Transform
      Settings : LayerSettings
      Link : LayerLink
      Parts : PropState array }     // empty for Linked; authored part states for Editable

type ZoneStaging =
    { Layers : LayerTemplate array
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Props : PropState array }

let empty : ZoneStaging = { Layers = [||]; Light = defaultLight; Skydome = defaultSettings; Props = [||] }

val layerTemplateOf : EnvironmentLayer -> LayerTemplate
```

- `layerTemplateOf` captures name, asset id, placement, settings and link; for `Linked` it emits
  `Parts = [||]`; for `Editable` it captures each live part's `PropState` in slot order (including
  deleted/duplicated arrangements).
- `ZoneStaging` replaces the previous `Environment : ZoneTemplate option`; `ZoneTemplate` is
  retired along with its DTO. A zone with no layers has `Layers = [||]`.
- `world/ZoneTemplate.fs` is compiled before `world/Zone.fs`, so it does not name `Zone`; the
  live-zone capture (`ScenarioZone.captureStaging`) reads `Zone.captureLayers` and maps each layer
  through `layerTemplateOf`. No `ofZone` helper exists in `ZoneTemplate.fs`.

## Commands (`state/Command.fs`)

```fsharp
| LayerAdd of ZoneId : string * Layer : EnvironmentLayer
| LayerRemove of ZoneId : string * Index : int * Layer : EnvironmentLayer
| LayerTransform of ZoneId : string * LayerId : uint32 * Before : Transform * After : Transform
| LayerRename of ZoneId : string * LayerId : uint32 * Before : string * After : string
| LayerSettingsSet of ZoneId : string * LayerId : uint32 * Before : LayerSettings * After : LayerSettings
| LayerLinkSet of ZoneId : string * LayerId : uint32 * Before : LayerLink * After : LayerLink
| LayerReset of ZoneId : string * Before : EnvironmentLayer * Next : EnvironmentLayer
```

- `LayerAdd`/`LayerRemove` are **state-level** (`placeOf = None`, handled by `Undo`) so the
  gameplay state can reassess source residency across every present zone and update the active
  pin set on both apply and undo/redo. `LayerTransform`/`LayerRename`/`LayerSettingsSet`/
  `LayerLinkSet`/`LayerReset` name a place and are applied/undone by the zone-level runner.
  `LayerReset` carries two live layer values with the same `Id`, name, asset id, placement,
  settings and `Link = Editable`; only `Parts`, `PartEpoch` and `State` differ.
- Existing `PartCreate`/`PartDelete`/`Transform`/`Rename`/`EntityFlags` carry refs whose `Epoch`
  names the owning layer's `PartEpoch`; no new part command kind is needed.
- Lock and editable gates live in the editor/MCP write paths, not in `Command.apply`/`undo`, so
  recorded steps remain reversible under a later lock.

## Gameplay state additions (`state/GameplayState.fs`)

```fsharp
type GameplayState =
    { ...
      mutable PinnedRevision : uint64          // active zone/layer membership revision last pinned
      mutable PinnedSources : string array }   // distinct active-zone layer sources (cached)
```

- `PinnedSources` is rebuilt only when `state.ActiveZone` or the active zone's layer membership
  revision changes; the same array is compared/forwarded to `Assets.setPinned` otherwise (no
  per-frame list allocation).
- Layer helpers on the state: request a zone's layer sources on add/switch; reconcile the active
  zone's layers after `Assets.pump`; reassess references after layer add/remove/reset, zone
  delete, staging replacement and `replaceZones`/clear; release only sources no present zone's
  layer references.

## Batch additions (`world/EnvironmentBatch.fs`)

```fsharp
[<Struct>]
type LayerPartView =
    { PartEpoch : uint32
      Parts : SlotMap<Prop>
      World : Matrix4x4        // layer placement matrix
      Visible : bool
      Active : bool }

type LayerSnapshot =
    { PartEpoch : uint32
      mutable Flags : bool array }   // one per part slot; grown only on discovery
```

- `EnvironmentBatch` adds `LayerSnapshots : ResizeArray<LayerSnapshot>` and keeps the existing
  aggregate part counters. `gather` takes a span/array of `LayerPartView` (built by
  `Zone.gatherStatic` without allocation from `Zone.Layers`, or assembled into a preallocated
  buffer) and writes per-layer retained flags; snapshots are added/pruned only when layer
  membership changes (cold). Hidden/inactive layers clear their flags and contribute nothing to
  visible part counts. `reset` clears all snapshots and marks dirty.

## Project DTOs (`world/Project.fs`)

```fsharp
[<SymbolicExpansion>]
type TransformDto =
    { Position : Vec3Dto
      Rotation : QuatDto
      Scale : Vec3Dto }

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Locked : bool }

[<SymbolicExpansion>]
type LayerDto =
    { Name : string
      AssetId : string
      Placement : TransformDto
      Settings : LayerSettingsDto
      Link : LayerLink
      Parts : PropDto array }

[<SymbolicExpansion>]
type StagingDto =
    { Layers : LayerDto array option          // written by v2
      Environment : TemplateDto option        // legacy v1 read only
      Light : LightDto
      Skydome : SkydomeDto
      Props : PropDto array }

[<Literal>]
let projectVersion = 2
```

- Encode writes `Versions = 2` with `Layers = Some ...` and `Environment = None`.
- Decode accepts version 1 or 2. For a version-1 staging: `Environment = None` → `Layers = [||]`;
  `Environment = Some template` → a single `LayerTemplate` with `Link = Editable`, name/base
  placement from the template, default settings, and the template's `Parts`. Existing zones thus
  open with zero layers or one editable layer (FR-008, SC-005).
- A v2 `Linked` layer persists `Parts = [||]`; a v2 `Editable` layer persists all authored parts,
  including empty arrays (a layer whose parts were all deleted stays empty on reload).

## Validation and failure rules

| Condition | Result | Timing |
|---|---|---|
| Layer placement scale non-finite, non-positive or non-uniform | Refuse edit; report reason; layer unchanged | Before any mutation/command |
| Layer part map at capacity when adding/duplicating a part | Refuse; report layer/capacity; existing selection and unrelated edits untouched | Before spawning/command |
| Linked layer part edit (transform/rename/duplicate/delete) | Refuse; report requires editable | At editor/MCP write surface |
| Locked layer edit/settings change/removal/reset/conversion | Refuse; report locked; unlock control remains enabled | At editor/MCP write surface |
| Editable part lookup misses in a resident source | Layer `Incompatible(reason)`; no render/collision for that layer; edits preserved; other layers unchanged | On activation/reconciliation after source becomes resident |
| Source load fails | Layer `Failed(reason)`; authored settings preserved; other layers usable; one diagnostic | When asset manager reports `Failed` |
| Reset to source without a resident source or on a linked layer | Refuse; report; no partial change | Before command creation |
| Source not resident while layer `Active` (evicted) | Deactivate layer parts/bodies, reset batch for its submeshes, request source, state `Loading`/`Unloaded` | Next reconcile after pump |

## Layer state transitions

| Event | Transition |
|---|---|
| Layer installed, source not loaded | `Unloaded` → `Loading` after request |
| Layer installed, source resident & linked | materialise parts → attach resources → `Active` |
| Layer installed, source resident & editable | validate parts → attach or `Incompatible` / `Failed` |
| Source load completes while active layer `Loading` | linked: materialise/attach → `Active`; editable: validate → `Active` or `Incompatible`; failure → `Failed(reason)` |
| Source fails while `Loading` | `Failed(reason)` (reported once; retried only by a later request) |
| Source becomes resident again after eviction | materialise/validate/attach → `Active` or `Incompatible`/`Failed` |
| `Active` layer's source no longer resident | deactivate parts/bodies → `Loading`/`Unloaded` then request |
| Placement change (valid) | remains `Active`; parts' bodies updated; batch dirty |
| `Settings.Visible` change | remains `Active`; batch dirty; rendering/selection/stats gated next frame |
| `Settings.Collision` change | remains `Active`; create or destroy live part bodies |
| `Settings.Locked` change | no runtime state change; editor gates update |
| `Link` Linked → Editable (active layer) | parts kept, link becomes Editable |
| `Link` Editable → Linked (undo) | link restored; parts remain materialized |
| Reset to Source (editable, resident) | new part slot map + `PartEpoch`, source parts installed, resources reattached → `Active` (or `Inactive` if not active zone) |
| Layer removal | bodies destroyed, `BodyToEntity` entries removed, layer compacted out, batch reset, residency reassessed |
| Zone delete / clear | all layers released like removal; sources without remaining references released |

## Aggregate zone status

```fsharp
let zoneStatus (zoneName: string) (layers: EnvironmentLayer array) (count: int) : ZoneEnvironmentStatus =
    let failures =
        layers.[0 .. count - 1]
        |> Array.choose (fun l ->
            match l.State with
            | Failed reason | Incompatible reason ->
                Some { Zone = zoneName; Layer = l.Name; Source = l.AssetId; Reason = reason }
            | _ -> None)
    if failures.Length > 0 then EnvironmentFailed failures
    elif count = 0 then EnvironmentReady
    elif allActive then EnvironmentReady          // includes hidden and collision-disabled layers
    elif anyLoading then EnvironmentLoading
    else EnvironmentUnloaded
```

- `EnvironmentFailed` lists every failed/incompatible layer; each entry identifies the affected
  zone, layer, source and reason (the same four fields the diagnostic carries).
- `EnvironmentReady` includes a zone with no layers and any zone whose layers are all `Active`,
  regardless of `Visible`/`Collision`.
- `EnvironmentLoading` applies only after the failure check and only if some layer is `Loading`.
- Otherwise `EnvironmentUnloaded` (e.g. a layer whose source is not loaded/requested).
- Status is report-only; no system, transition or cue reads it to wait or halt.
