# Contract: Layer model, identity, placement and capacity

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## Types and invariants

```fsharp
[<Struct>]
type LayerSettings = { Visible : bool; Collision : bool; Locked : bool }
let defaultLayerSettings = { Visible = true; Collision = true; Locked = false }

type LayerLink = Linked | Editable

type LayerState =
    | Unloaded | Loading | Active | Failed of Reason : string | Incompatible of Reason : string

[<Struct>]
type EnvironmentLayer =
    { Id : uint32; Name : string; AssetId : string; Placement : Transform
      Settings : LayerSettings; Link : LayerLink; PartEpoch : uint32
      Parts : SlotMap<Prop>; mutable State : LayerState }
```

- A zone holds zero or more layers in authored order. Order is the compact array order; adding
  appends; removing compacts survivors. There is no fixed layer count limit.
- `Id` and `PartEpoch` are allocated from the zone's monotonic `NextEpoch` counter. Neither is
  ever reused within a zone. `Id` identifies the layer to layer commands/UI; `PartEpoch` scopes
  its part refs (`partRef layer.PartEpoch index generation`). A reset-to-source replaces
  `PartEpoch` and the part slot map while keeping `Id`; a new layer (including a replacement with
  the same name/asset after a removal) always receives fresh values.
- Each layer owns exactly one `SlotMap<Prop>` and one capacity. Slot indices/generations belong
  to that layer; a part ref resolves to exactly one layer via its `Epoch`.
- Standalone props remain in `Zone.Props` (`Zone.PropsCapacity = 32`) and are never a layer;
  they survive layer removal unchanged. Removing the last layer leaves a usable zone with its
  standalone props, actors, waypoints, triggers, lighting and sky untouched.
- Runtime `State` is derived (reconcile) and never persisted. `Name`, `AssetId`, `Placement`,
  `Settings` and `Link` are authored; `Parts` are authored only for `Editable` layers, and
  materialized from the source for `Linked` layers.

## Placement validation and composition

- `Placement : Transform` is the layer's translation, rotation and scale about its asset origin.
- `EnvironmentLayer.validatePlacement : Transform -> Result<unit, string>` accepts only when:
  - `Position`, `Rotation` and `Scale` are all finite;
  - `Scale.X = Scale.Y = Scale.Z` and `Scale.X > 0` (positive uniform scale).
  Any other value returns `Error` with a human-readable reason (non-uniform, non-positive or
  non-finite scale). No partial write occurs on refusal.
- Part world matrix (row-vector, matching `Entity.modelMatrix`):

  ```text
  M_world(part, layer) =
      Entity.modelMatrix part.State.Base.Transform
      * renderer.OrientationMatrix              // asset-level orientation (identity for current assets)
      * Entity.modelMatrix layer.Placement
  ```

  `EnvironmentLayer.placementMatrix` computes `Entity.modelMatrix layer.Placement` and
  `Entity.modelMatrix` remains the one TRS builder. Part local transforms remain authored in
  `part.State.Base.Transform`; layer placement is never baked into them.
- A layer placement edit:
  1. validates the new transform before mutation;
  2. writes `Placement` on the layer and returns the previous value for the undo command;
  3. for every live part of that layer with a body, updates the body in place when the combined
     scale is unchanged, otherwise rebuilds the collider/body from the new world matrix;
  4. marks the zone's static batch dirty so culling/render use the new matrix next frame.
- Moving a layer changes no other layer, no standalone prop, actor, lighting or sky.

## Capacity and overrun refusal

- A layer's part capacity is its slot map's `Capacity`. New layers start at `512`; a linked
  layer's fresh map may be sized to `max 512 assetPartCount` at materialisation (before any
  part is added) and an editable layer's map to `max 512 initialPartCount`; no map shares
  capacity with another layer or with `Zone.Props`.
- Before adding or duplicating a part, check `layer.Parts.Count < layer.Parts.Capacity`. If
  full, report a diagnostic naming the zone, layer and capacity and make no change (the existing
  selection and unrelated edits survive).
- Part add/duplicate/delete/rename/transform operations resolve the owning layer by the ref's
  `PartEpoch`; an unresolvable ref is a no-op for edit paths (as today) or raises for restore
  paths (`occupy*`). Duplicate names and repeated assets cannot redirect an operation to another
  layer.

## Layer lifecycle API (`world/Zone.fs`)

```fsharp
val createLayer : Zone -> assetId:string -> name:string -> EnvironmentLayer
val installLayer : Zone -> Physics.World -> Assets.AssetManager -> EnvironmentLayer -> unit
val removeLayer : Zone -> Physics.World -> layerId:uint32 -> EnvironmentLayer option
val setLayerPlacement : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> Transform -> unit
val renameLayer : Zone -> layerId:uint32 -> string -> unit
val setLayerSettings : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> LayerSettings -> unit
val setLayerLink : Zone -> layerId:uint32 -> LayerLink -> unit
val resetLayerToSource : Zone -> Physics.World -> Assets.AssetManager -> layerId:uint32 -> EnvironmentLayer option
val replaceLayer : Zone -> Physics.World -> Assets.AssetManager -> EnvironmentLayer -> unit
val tryLayer : Zone -> layerId:uint32 -> EnvironmentLayer voption
val tryLayerForPart : Zone -> ref:EntityRef -> (int * EnvironmentLayer) voption
```

- `createLayer` does not mutate the zone; it allocates `Id`/`PartEpoch`, sets default linked,
  visible, unlocked, collision-enabled, identity placement/settings and an empty parts map.
- `installLayer` appends the layer, requests its source asynchronously, and either activates it
  immediately (source already resident) or leaves it loading; it resets/marks the batch and bumps
  the zone's layer revision.
- `removeLayer` destroys the layer's part bodies and body-map entries, removes the layer from
  the compact array preserving surviving values, resets the batch for outgoing submesh
  references, drops related selections and returns the removed layer with part attachments
  cleared. The caller/state reassesses source residency.
- `renameLayer`, `setLayerPlacement`, `setLayerSettings`, `setLayerLink` operate by `LayerId` and
  no-op for an absent id; validity/authoring gates are checked before they are called.
- `setLayerLink layerId Editable` on an `Active` linked layer keeps the materialized parts;
  `Editable -> Linked` is only an undo of that conversion (parts remain materialized).
- `resetLayerToSource` requires an `Editable` layer and a resident source; it builds a fresh
  part slot map (`max 512 sourcePartCount`) with a fresh `PartEpoch` from `assetPartStates`,
  preserving `Id`, name, asset id, placement, settings and link, reattaches resources, and
  returns the replaced arrangement (attachments cleared) for the undo payload. It returns
  `None` (and reports) when refused.
- `replaceLayer` swaps a recorded layer value in place by `Id` (used by `LayerReset` apply/undo):
  it tears down the old layer's bodies, installs the replacement value with its own part map and
  `PartEpoch`, and attaches/reconciles resources when its source is resident.
- `reconcileLayers` drives each layer's `State` from asset residency (see
  `contracts/residency-status.md`).

## Refusal summary

| Request | Refusal point | Effect |
|---|---|---|
| Non-uniform/non-positive/non-finite layer scale | Before command creation/`validatePlacement` | Report; layer and selection unchanged |
| Part add/duplicate over per-layer capacity | Before spawning | Report; no partial add |
| Part edit on `Linked` layer | Editor/MCP write surface | Report "layer is linked; make it editable"; no change |
| Edit/conversion/reset/removal on `Locked` layer | Editor/MCP write surface | Report locked; no change; unlock still allowed |
| Reset on linked layer or non-resident source | Before command creation | Report; no change |
