# Contract: Scenario staging, zone contents and project persistence

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## Authored layer template

```fsharp
type LayerTemplate =
    { Name : string
      AssetId : string
      Placement : Transform
      Settings : LayerSettings
      Link : LayerLink
      Parts : PropState array }     // Linked: empty; Editable: authored part states in slot order

type ZoneStaging =
    { Layers : LayerTemplate array
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Props : PropState array }
```

- `ZoneTemplate`/`ZoneStaging.Environment : ZoneTemplate option` are retired; `Layers` replaces
  the single environment. A zone with no layers carries `Layers = [||]`.
- Capture order is zone layer array order.
- `Linked` layers persist name, asset id, placement, settings and link only (`Parts = [||]`); a
  linked layer obtains its parts from the source on load and does not duplicate them in storage.
- `Editable` layers persist their live part states in slot order (renames, transforms, deletions
  and duplicates included); an editable layer whose parts were all deleted persists an empty
  parts array and reloads empty (edge case).
- Runtime-only layer fields (`State`, part slot map/attachments, bodies/renderers, batch
  snapshots) are never captured.

## Scenario capture, fork and restage

- `ScenarioZone.captureStaging` captures `ZoneStaging.Layers` using `LayerTemplate`; the rest
  of the staging (light, sky, standalone props) is unchanged.
- **Forking a scenario**:
  - an absent zone is created and staged from its `Layers` (each template installs one live layer
    in order with a fresh id/epoch; linked layers are left to materialize on load; editable
    layers get a fresh slot map sized `max 512 parts`);
  - a present zone with differing staging is restaged by clearing its existing layers and
    installing the template layers; a present zone with identical staging is left unchanged;
  - restaging **replaces** the layer set, never appends, so reapplying identical staging never
    creates duplicate layers (FR-008). The comparison uses `ZoneStaging` structural equality over
    templates (which deliberately excludes linked materialized parts).
- `ScenarioFork` capacity pre-check still checks actors/waypoints/triggers/standalone props;
  the layer count is unbounded. Layer template validation (placement finite/positive-uniform;
  editable part arrays fit their chosen capacity) runs before clearing an existing zone's
  layers, so an invalid staging is reported and refused with the prior arrangement, selections
  and edits intact (edge case).
- Fork's returned undo commands keep the existing `ZonePresent`/`ZoneStage` (staging carries the
  full layer array); undoing a fork restores the previous staging including its layers in order.
  No per-layer commands are needed for a staging swap.

## Zone delete and restoration (`ZoneContents`)

```fsharp
type ZoneContents =
    { Actors : (EntityRef * ActorState) list
      Props : (EntityRef * PropState) list
      Waypoints : (EntityRef * Waypoint) list
      Triggers : (EntityRef * TriggerState) list
      Layers : EnvironmentLayer array          // live values: order, Id, PartEpoch, parts slot maps
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Player : Handle voption }
```

- `captureZone` records the live layer array in order (runtime state and attachments stay with
  the live values only as required for reattachment; `Zone.release`/`occupyZone` clears/rebuilds
  attachments).
- `occupyZone` reinstalls recorded layers in place through the one install/reconcile path,
  preserving layer order, ids, `PartEpoch` and part slot identities so refs held across a
  delete/undo resolve again.
- `Zone.emptyContents` and the reset start zone have zero layers.
- Zone delete releases the zone's bodies/batch; the state then releases each source asset no
  other present zone's layers reference (shared sources stay resident); undo restores the zone
  and requests its layer sources asynchronously again.
- `replaceZones`/world clear retires every zone's layers and releases sources not referenced by
  the incoming contents.

## Project manifest (`world/Project.fs`)

```fsharp
[<SymbolicExpansion>]
type TransformDto =
    { Position : Vec3Dto; Rotation : QuatDto; Scale : Vec3Dto }

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool; Collision : bool; Locked : bool }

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
      Environment : TemplateDto option        // read for v1 legacy projects only
      Light : LightDto
      Skydome : SkydomeDto
      Props : PropDto array }

[<Literal>]
let projectVersion = 2
```

- Encode (`toStagingDto`) writes `Version = 2`, `Layers = Some ...` (ordered), and
  `Environment = None`. Linked layers write `Parts = [||]`; editable layers write all parts.
  Placement uses `TransformDto` (position/rotation/scale); layer settings/link are persisted
  explicitly.
- Decode accepts `Version = 1` and `Version = 2`; any other version remains a loud failure.
  - Version 2: `Layers = Some layers` → those templates; `Layers = None` → zero layers.
  - Version 1 legacy: `Environment = None` → zero layers; `Environment = Some template` → one
    `LayerTemplate` with `Name = template.Base.Name` (fallback `template.AssetId`),
    `AssetId = template.AssetId`, `Placement = template.Base.Transform`, `Settings =
    defaultLayerSettings`, `Link = Editable`, `Parts = template.Parts`. The legacy template's
    light/sky/props equal the staging's own fields, which are decoded as before. The legacy
    `Orientation` is not folded into placement (asset orientation is applied by the renderer);
    existing data uses identity orientation. This preserves authored parts, appearance and
    interactions (SC-005).
- `ProjectTests` assert:
  - a v2 project round-trips ordered layers (linked with empty parts, editable with edits,
    settings/placement/link/names preserved);
  - a v1 empty zone decodes to zero layers; a v1 single-environment zone decodes to one
    editable layer with its parts, placement and asset;
  - re-encoding a decoded v1 project writes v2 and preserves the same arrangement;
  - unsupported versions still fail.

## Reapplying identical staging

- `ScenarioFork`/`ZoneStage` compares `ScenarioZone.captureStaging zone` with the scenario's
  staging before applying. Capturing a linked layer ignores its materialized parts (Link =
  Linked), so a zone whose linked layer loaded and a scenario storing only the link compare
  equal and no restage/duplicate occurs. Editable layers compare their part arrays, so live
  edits that differ cause a genuine restage; identical edits do not.
- Restage installs exactly one layer per template in order; there is never an append path for
  staging layers.

## Headless acceptance tests

- Capture/fork into absent and present zones: layer order, names, asset ids, placement,
  settings, link and editable parts match the scenario exactly once; forking twice does not
  duplicate staging layers when unchanged (FR-008).
- A scenario with linked + editable layers round-trips through project encode/decode and forks
  identically; edited/deleted/duplicated parts in an editable layer survive save/reopen/fork,
  including an all-deleted editable layer staying empty (SC-003).
- Zone delete + undo restores layers, ids, epochs, part slot identities, part edits and settings
  exactly; unrelated zones unchanged; shared source remains resident across delete/undo (FR-008,
  SC-004).
- Legacy v1 project with empty zone and v1 project with one environment open as zero / one
  editable layer with no missing parts or prop count changes (SC-005).
- Reapplying identical staging leaves layer count/order/ids unchanged; invalid staging placement
  or capacity is refused with no partial change.
