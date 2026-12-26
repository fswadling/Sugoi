# Research: Environment layers

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## D1 — Live layer model, growable collection and identity

### Decision

Replace the single `Zone.EnvironmentState : ZoneEnvironment` and `Environment` value with an
ordered, dynamically sized array of layer values on the zone:

```fsharp
[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Locked : bool }

type LayerLink =
    | Linked
    | Editable

type LayerState =
    | Unloaded
    | Loading
    | Active
    | Failed of Reason : string
    | Incompatible of Reason : string

[<Struct>]
type EnvironmentLayer =
    { Id : uint32                 // stable layer identity within the zone
      Name : string
      AssetId : string
      Placement : Transform       // translation, rotation, positive uniform scale about asset origin
      Settings : LayerSettings
      Link : LayerLink
      PartEpoch : uint32          // scopes this layer's part refs; never reused
      Parts : SlotMap<Prop>
      mutable State : LayerState }
```

- `Zone` holds `mutable Layers : EnvironmentLayer array`, `mutable LayerCount : int` (compact,
  insertion order) and `mutable NextEpoch : uint32`. The array grows geometrically on add;
  removal compacts the surviving entries while copying their values unchanged, so surviving
  layers keep their `Id`, `PartEpoch`, part slot map and part refs. There is no fixed layer-count
  limit (FR-014).
- `Zone.NextEpoch` allocates both a new layer's `Id` and its initial `PartEpoch`. A reset to
  source allocates a fresh `PartEpoch` (and new part slot map) while keeping the layer `Id`,
  placement, name and settings. Layer ids and part epochs are monotonic per zone and never
  reused, so a removed layer's replacements and a late load cannot resolve old refs (FR-006,
  edge case "removing a loading layer and adding another with the same name").
- Each layer owns its own `SlotMap<Prop>` (capacity independent per layer). New layers start
  with the existing headroom constant `512` slots; a linked layer that materializes an asset with
  more parts sizes its fresh map to `max 512 assetPartCount` before adding any part, and an
  editable template sizes to `max 512 templatePartCount`. An add/duplicate that exceeds a live
  layer's capacity is refused and reported before any mutation (FR-014, edge case).
- Standalone placed props stay in `Zone.Props` with `Zone.PropsCapacity = 32`; they are not a
  layer and keep their existing placement, editing, loading and capacity behaviour (FR-001).
- Layer traversal on the frame path is indexed loops over `Layers.[0 .. LayerCount - 1]` (or a
  `Span` slice); no `ResizeArray` enumerators, LINQ or closures are introduced in hot paths.

### Rationale

The per-layer slot map is required by independent ownership, independent part capacity and
per-layer culling snapshots. A compact array with an explicit count gives stable order, no
per-frame allocation when membership is unchanged, and direct indexing for pure helpers/tests.
Monotonic per-zone tokens give both layer identity and a part-ref scope that can invalidate a
layer's arrangement on reset without inventing a second ref field.

### Alternatives considered

- **One global parts slot map tagged with a layer id.** Rejected: couples capacities across
  layers, makes per-layer visibility/collision/culling and ownership lookups hotter, and cannot
  preserve a single layer's capacity independently.
- **`Dictionary<uint32, EnvironmentLayer>` as the collection.** Rejected: enumeration order and
  hot-path traversal become less direct; preserving layer order needs a second ordering store.
- **A fixed `SlotMap<EnvironmentLayer>`.** Rejected: would impose the predefined layer limit
  FR-014 forbids, and the layer value holds a reference-typed part map anyway.
- **Baking layer placement into eached part's transform.** Rejected: loses local part transforms
  and makes linked/editable capture and undo ambiguous.

## D2 — Layer placement math and cross-system agreement

### Decision

- A layer's `Placement` is a `Transform` (translation, rotation, positive uniform scale) applied
  around its asset origin. Rotation is applied before translation (existing `Entity.modelMatrix`
  TRS convention). Scale must be finite, strictly positive and uniform (`X = Y = Z > 0`); any
  other value is refused and reported before applying the change (FR-003, edge case).
- A part's world matrix is
  `Entity.modelMatrix part.State.Base.Transform * renderer.OrientationMatrix * Entity.modelMatrix layer.Placement`
  (row-vector order: part local → asset orientation → layer placement). The batch writes this
  matrix; culling transforms the part's local `Bounds` with it; the physics mesh collider bakes
  the same linear part of the matrix into its vertices and places the body at the composed
  translation/rotation; picking reads the body map the renderer agrees with.
- A layer placement edit updates every live part's body (in place when the combined scale is
  unchanged, rebuilt otherwise) and marks the static batch dirty; undo re-applies the previous
  placement through the same path.
- Visibility gates rendering, viewport markers/selection and part statistics; collision gates
  physics bodies only. They are independent: a hidden collision-enabled layer stays collidable
  but is invisible; a visible collision-disabled layer renders and remains selectable through a
  transformed-bounds/mesh geometry ray test, but creates no body. Lock is an editor gate only and
  never changes rendering or physics.
- Hiding or showing a layer marks the batch dirty so the next frame reflects the new visible
  membership; collision-disabled/enabled toggles create/destroy the layer's live part bodies
  without touching renderers or authored parts.

### Rationale

One world-matrix formula used by the renderer, culler, collider builder and marker builder is
what makes FR-003's "rendering, visibility checks, picking and enabled collisions MUST agree"
structural rather than a convention. Keeping placement on the layer (not baked into parts) keeps
editable transforms local and makes placement undo a single value swap.

### Alternatives considered

- **Apply layer scale only in the renderer.** Rejected: culling boxes, colliders and picking would
  disagree with the drawn geometry.
- **Non-uniform or negative layer scale.** Rejected by FR-003 and because mesh colliders/body
  transform agreement and positive-origin scaling are simplified by uniform-positive validation.
- **Bake placement into parts on edit.** Rejected: destroys per-part local transforms, leaks into
  linked/editable persistence and complicates undo.

## D3 — Part ownership, commands, locks and stale selections

### Decision

- A part ref's `Epoch` field is the owning layer's `PartEpoch`; `partRef layer.PartEpoch index
  generation` is the one constructor. `Zone.partsFor` locates the layer whose `PartEpoch` equals
  the ref's epoch (a small indexed scan) and returns its part map; `tryEntityAt`,
  `capturePart`, `occupyPart`, `setTransform`, `setName`, `setFlags` and `removePart` resolve
  through that owner. Duplicate names and repeated assets are irrelevant to resolution because
  ownership is by epoch, not name or asset id (FR-006).
- A part edit requires the owning layer to be `Editable`; linked layers refuse part
  transform/rename/duplicate/delete with a diagnostic. A locked layer refuses all edits,
  placement/name/settings changes (except unlocking), conversion, reset and removal; the lock
  setting itself remains toggleable in the Inspector. These gates live in the editor/MCP write
  surfaces (`Selection`, `Spawning`, `Editor`, `Inspector`, `mcp/Tools`), not inside
  `Command.apply`/`undo`, so undoing a previously recorded step still works under a later lock
  (LIFO puts the lock step above it).
- Command shapes (all zone-aware and undoable, FR-007):
  - `LayerAdd` / `LayerRemove`: carry the live `EnvironmentLayer` value (same slot map, ids and
    epoch); `LayerRemove` also carries its original `Index` so undo re-installs it in the same
    order. Apply installs/removes it; undo reverses. They are state-level (`placeOf = None`,
    handled by `Undo`) because removing a layer reassesses residency across all present zones.
  - `LayerTransform`, `LayerRename`, `LayerSettingsSet`, `LayerLinkSet`: zone-level
    before/after commands by `LayerId`.
  - `LayerReset`: carries before/next live layer values (same `Id`, name, asset, placement,
    settings, link; next has the source layout and a fresh `PartEpoch`); zone-level.
  - Part commands keep their existing `PartCreate`/`PartDelete`/`Transform`/`Rename`/`EntityFlags`
    shapes; the ref carries the owning layer epoch.
- Removing a layer destroys its parts' bodies, drops any selection of that layer or its parts,
  and returns the layer value with attachments cleared for undo; re-installing reattaches from
  authored part state. Reset bumps `PartEpoch` and replaces the slot map so old part refs cannot
  alias the new layout. A shared "drop stale selection" check runs after layer removal/reset and
  after undo/redo, independent of the existing environment-swap hook (FR-006).

### Rationale

The existing epoch-scoped part ref already encodes "which container produced this part"; reusing
it avoids widening `EntityRef` and keeps all slot-map safety rules intact. State-level placement
for collection-changing layer operations is necessary because only the gameplay state can see
every present zone when reassessing residency. Keeping lock/editable checks at the interaction
surface preserves a single undo history without making undo conditional.

### Alternatives considered

- **Add a `LayerId` field to `EntityRef`.** Rejected: every ref constructor and snapshot/test
  churn for no semantic gain when the epoch can be the layer's part scope.
- **Resolve layer/part ownership by name or asset id.** Rejected by FR-006 (duplicate names and
  repeated assets must resolve to exactly one owning layer).
- **Enforce lock/editable inside `Command.apply`/`undo`.** Rejected: undo of a step made before a
  lock must still work; gates belong to the authoring write paths.

## D4 — Linked/editable layers, incompatibility and reset

### Decision

- `LayerLink = Linked | Editable` replaces the old `PartsSource` distinction. A **linked** layer
  keeps only `AssetId`, placement, settings and name; its part map is materialized from
  `assetPartStates` when the source becomes resident and the map is empty (a fresh map sized to
  the asset's part count). An **editable** layer owns its authored parts (including deletions and
  duplicates) and persists them.
- "Make Editable" is offered on a loaded (`Active`) linked layer; it changes `Link` to `Editable`
  while retaining the currently materialized part arrangement; undo restores linkage. Part edits
  require `Editable`, so linked layers cannot drift from their source (FR-005, FR-007).
- After an editable layer's source asset is resident, validate every live part against the
  loaded asset's part table by `(SubmeshIndex, SubmeshCount)` (the same lookup used by
  `createPartRender`/`propCollider`). If any part misses, the layer enters
  `Incompatible(reason)` naming the part and source; no parts of that layer get renderers or
  bodies (existing ones are torn down), its authored arrangement is preserved, its placement and
  settings stay, other layers remain usable, and one diagnostic identifies zone/layer/source/
  reason (FR-013).
- Only an explicit **Reset to Source** replaces an editable layer's arrangement. Reset requires
  the editable layer's source asset to be resident (otherwise it is refused and reported); it
  builds the source layout from `assetPartStates` into a fresh slot map with a fresh
  `PartEpoch`, keeps the layer `Id`/name/placement/settings/link, reattaches resources when the
  asset is usable, and is one undoable `LayerReset` step carrying the previous arrangement
  (including an incompatible arrangement) for undo (FR-013). Reset clears any selection of the
  old part refs.
- A failed source load sets the layer `Failed(reason)` while preserving all authored settings and
  leaving other layers usable; a later successful request reconciles it back to `Active`
  (FR-012). Asset change tracking/versioning/remapping remains out of scope per the spec's
  assumptions.

### Rationale

The existing code already separates "parts from asset" from "authored parts" (`PartsSource`) and
already validates submesh ranges in the renderer/collider paths. Naming the incompatible state
explicitly turns a previously fatal lookup into a layer-level reportable condition without
silently dropping or remapping edits.

### Alternatives considered

- **Automatically remap parts when the source changes.** Out of scope by the spec (manifest
  versioning and reordered-but-passing geometry excluded).
- **Silently skip missing parts.** Violates Fail Loudly and FR-013's requirement to report the
  layer incompatible and preserve edits.
- **Allow reset with the asset unloaded.** Rejected: there is no source layout to install until
  the asset is resident; refuse and report before mutation.

## D5 — Multi-layer batching, culling, statistics and zero-allocation traversal

### Decision

- `EnvironmentBatch.gather` takes the zone's layer slice (each layer's part map, placement,
  visibility/active state) in addition to placed props and the optional frustum. It walks props
  then each visible `Active` layer's part slots.
- Per-layer retained visibility snapshots (`LayerSnapshot = { PartEpoch; Flags : bool array }`)
  live on the batch's zone-owned state and grow only when a layer is first seen or its part map
  capacity grows. Hidden/inactive layers are excluded from eligibility and their flag array is
  cleared (so a hide/show or active/inactive transition counts as a membership change). When a
  layer is removed or its source is replaced/evicted, the batch is reset as on today's
  environment swap so no `LoadedSubmesh` from an outgoing asset survives in the registry.
- Each part's decision/world box and instance write use the D2 world matrix including layer
  placement. `PartEligible/PartRetained/PartCulled` aggregate across visible active layers;
  hidden layers' parts are not counted as visible parts (FR-009, edge case "hiding removes its
  parts from the visible count"); hidden collision-enabled parts still have bodies and are
  integrated into play physics. `EnvironmentBatch.reset` clears every snapshot; `markDirty` on a
  placement/settings/part edit rebuilds the next frame.
- Steady-state gather allocates zero bytes: indexed loops over layer entries and slot arrays,
  snapshot lookup without LINQ/closures/temporary lists, stack matrices/decisions. Loading and
  initial sizing (layer add, snapshot capacity discovery, full-scene registration) is the only
  allocation window; SC-006's 600-frame camera sweep after warm-up observes zero bytes.

### Rationale

Keeping one zone-owned static batch and one instance buffer preserves the existing draw grouping
and camera-cull reuse; layers only add another outer loop and a per-layer world matrix.

### Alternatives considered

- **One batch per layer.** Rejected: multiplies GPU instance buffers/draw state and complicates
  the existing full-scene capacity/culling guarantees.
- **Flatten all layers into one parts map for rendering.** Rejected: loses per-layer transforms,
  visibility snapshots, ownership and independent capacity.
- **Rebuild the batch every frame when layers exist.** Rejected by FR-009 (moving/hiding updates
  the next frame without per-frame allocations) and existing reuse tests.

## D6 — Multi-source residency, pinning, eviction recovery and late completion

### Decision

- The active zone's distinct layer `AssetId`s form the pin set. `GameplayState` caches a
  layer-membership revision for the active zone (bumped on layer add/remove/source change and
  zone switch); only when it changes does it rebuild the distinct source list and call
  `Assets.setPinned`. Requests for every layer source happen on layer add and zone switch
  (`Assets.requestEnvironment`); repeated references share the one asset id/residency entry.
- `Assets.setPinned` protects pinned ids in both the pending queue (never dropped) and eviction
  candidates (never evicted); `settle` keeps pinned assets even when the budget is exceeded. When
  protection narrows or ends (zone switch to a smaller set, layer removal, zone delete, world
  clear), `Assets` immediately runs the existing tail-first LRU eviction over non-pinned
  residents while over budget (new small `evictOverBudget` helper using `evictionCandidates`).
  Inactive sources remain cached and become normally evictable; dropping one owner preserves
  shared ids because releases happen only when no present zone/layer references the id.
- Reference reassessment scans the present zones' layers:
  - layer removal / reset that changes a source / zone delete: release each source no longer
    referenced by any present zone's layer; leave shared sources resident;
  - zone switch: no eager unload of the outgoing zone's layers (they stay present, become
    unpinned and LRU-evictable); shared ids stay pinned continuously because the new pin set
    still contains them; incoming layer sources are requested/touched (resident ones produce no
    load);
  - world clear / `replaceZones`: release the union of retired sources that the incoming world
    does not reference.
- Reconcile each active layer every frame after `Assets.pump`:
  - if an `Active` layer's source is no longer resident (evicted), deactivate its parts (destroy
    bodies, clear attachments), reset the batch for the outgoing submeshes, request the source
    again, and set `Loading`/`Unloaded` — so no stale geometry renders or collides;
  - when the source is resident and the layer is not active, materialize linked parts (if empty)
    or validate editable parts, then attach resources according to `Collision` and set `Active`
    (or `Incompatible`/`Failed` on validation/load failure);
  - asset-manager failure/reason maps to `Failed(reason)` without retry-loops; a new request from
    switching/re-adding can retry as today;
  - reconcile matches current layers by their own value (`Id`/`PartEpoch`), so a removed layer's
    late load affects nothing and a replacement layer with the same name receives only its own
    fresh `PartEpoch`; old selections/refs do not resolve.
- Zone switch also immediately requests/reconciles the incoming zone's layers so an already
  resident shared source restores placement/collision on the first frame; inactive zones continue
  to build and detach bodies as today.

### Rationale

The existing queue/cache already keys by asset id with a pin set and LRU eviction. Replacing the
single pinned id with the active zone's distinct layer ids is the smallest change that satisfies
shared residency, loading-time protection, continuous switch protection and LRU returns. Adding
eviction when protection ends closes the edge case the current settle-only eviction does not.

### Alternatives considered

- **Reference counting inside `Assets`.** Rejected: ownership is zone-scoped presentation state;
  a manager-side owner table duplicates the present-zone scan and is harder to keep in sync on
  undo/clear/fork.
- **Unload inactive zone layer sources on switch.** Rejected: violates LRU eligibility/return
  semantics and risks reload churn against SC-002.
- **Keep rendering an evicted layer's stale meshes until reload.** Rejected: explicitly forbidden
  by FR-011 and the edge case about returning after eviction.

## D7 — Layer states, aggregate zone status and reporting

### Decision

- Per-layer `LayerState` is the single source for editor display and aggregate status:
  `Unloaded`, `Loading`, `Active`, `Failed(reason)`, `Incompatible(reason)`.
- `Zone.environmentStatus zoneName zone` (via pure helpers in `world/EnvironmentLayer.fs`) returns:
  ```fsharp
  type LayerFailure = { Zone : string; Layer : string; Source : string; Reason : string }
  type ZoneEnvironmentStatus =
      | EnvironmentReady
      | EnvironmentLoading
      | EnvironmentUnloaded
      | EnvironmentFailed of LayerFailure list
  ```
  Rules (FR-015): collect every `Failed`/`Incompatible` layer (hidden and collision-disabled
  included) → `EnvironmentFailed` listing each with zone/layer/source/reason; else if the zone
  has zero layers or every layer is `Active` → `EnvironmentReady`; else if any layer is
  `Loading` → `EnvironmentLoading`; else `EnvironmentUnloaded`. Status updates as
  layers/state change and is only a report — zone switching, simulation and cue execution never
  inspect it for waits or halts (clarification).
- One diagnostic is reported on a layer's transition into `Failed`/`Incompatible`, containing the
  zone name, layer name, source asset id and reason (`Diagnostics.reportf`); the same fields are
  surfaced by the editor (Outliner zone/status and Inspector layer/summary).
- Loading stays on the existing frame-thread `Assets.pump` budget; no synchronous load/wait is
  introduced, so the editor remains responsive (FR-012, FR-015).

### Rationale

A pure status projection over layer states is directly assertable headlessly (SC-007) and avoids
storing a second status derivation that could drift from the layer states reconcile maintains.

### Alternatives considered

- **Derive status solely from `Assets` residency.** Rejected: cannot express editable
  incompatibility or layer-level failure identity.
- **Wait for layers before allowing switches/cues.** Explicitly superseded by the 2026-12-26
  clarification; out of scope.

## D8 — Scenario staging, zone contents, project persistence and v1 migration

### Decision

- `ZoneTemplate` (single environment recipe) is replaced by `LayerTemplate`:
  ```fsharp
  type LayerTemplate =
      { Name : string; AssetId : string; Placement : Transform; Settings : LayerSettings
        Link : LayerLink; Parts : PropState array }   // Parts ignored/empty for Linked
  type ZoneStaging =
      { Layers : LayerTemplate array; Light : LightSettings; Skydome : Skydome.Settings
        Props : PropState array }
  ```
  Capture emits layers in zone order; `Linked` layers capture name/asset/placement/settings/link
  only (empty parts), `Editable` layers capture the live part states in slot order (including
  local deletions/duplicates). Live runtime state (`State`, bodies, renderers) is never persisted.
- `ScenarioZone.captureStaging` and `applyStaging` use the layer array. Applying staging clears
  the zone's existing layers and installs the staging's layers fresh (new ids/epochs from the
  zone counter); an identical staging is skipped by the existing equality comparison, and even a
  forced restage replaces rather than appends, so reapplying identical staging never duplicates
  layers (FR-008). Forking into an existing zone restages through the same single path.
- `ZoneContents` (delete/restore) stores the zone's live `EnvironmentLayer array` (order,
  `Id`, `PartEpoch`, part slot map and attachment-free state) so undo restores layer and part
  identities exactly; `Zone.emptyContents` has zero layers. Zone deletion releases bodies/batch
  and reassesses source residency across remaining zones.
- `Project.fs` gains `LayerDto` (name, asset id, placement, settings, link, parts) with
  `StagingDto.Layers : LayerDto array option`; `projectVersion` becomes `2`. `ofStagingDto` uses
  `Layers` when present and otherwise converts a legacy v1 `Environment : TemplateDto option`
  into zero layers (`None`) or one **editable** layer (name from the template base, asset id,
  placement from the template base transform, default settings, template parts). `ofProject`
  accepts versions 1 and 2; `toProject` writes 2. An existing empty zone round-trips with zero
  layers; an existing single-environment zone round-trips as one editable layer with all its
  authored parts/appearance/interactions (FR-008, SC-005).

### Rationale

`ZoneStaging` is already the one authored recipe used by scenarios, forks, restaging and project
persistence; changing its environment field to a layer array updates every path consistently.
Keeping the v1 DTO shape readable avoids a manual migration and matches the spec's requirement
that existing projects open with zero layers or one editable layer.

### Alternatives considered

- **Keep the single `Environment` field and add a parallel layers field.** Rejected: two
  competing recipes would drift; v1 decode can be handled by reading the old field into the new
  type at the one conversion boundary.
- **Leave project version at 1 and opportunistically read `Layers`.** Rejected: version makes the
  format change explicit while decode still accepts legacy; tests can assert both.
- **Persist runtime layer state or linked parts.** Rejected: linked layers must obtain parts
  from the source on load; runtime state is derived.

## D9 — Editor surfaces, selection, MCP, compile order and test seams

### Decision

- **Asset Browser**: clicking an Environment adds a new layer to the active zone (default
  linked, visible, unlocked, collision-enabled, origin placement, identity rotation, unit scale,
  name from the asset); it is one `LayerAdd` undo step. The old single-slot replacement gesture is
  retired.
- **Outliner**: zone rows use the aggregate environment status marker; the active zone replaces
  the single `Parts` section with a `Layers` section. Each layer row shows name/source/state,
  selects the layer, and expands to its part rows with the existing selection/rename/transform/
  duplicate/delete controls (gated by editable/unlocked). Hidden layers' part rows still exist
  for inspection but are excluded from viewport selection/stats.
- **Inspector**: when `EditorState.SelectedLayer = Some layerId`, the Inspector shows the layer
  subject — name, source, per-layer state/status, placement (position, Euler rotation, uniform
  scale with validation and one step per drag release), visibility/collision/lock checkboxes,
  linked/editable state with Make Editable, Reset to Source (for an incompatible editable layer),
  and Remove. Lock disables all edits/removal/conversion/reset except the unlock checkbox.
  With no entity or layer selected, the fallback summary shows the active zone's aggregate
  environment status (and diagnostics for failures); the existing zone lighting/sky sections
  remain. `SelectedLayer` is transient editor state, mutually exclusive with `EntityRef`
  selection.
- **Viewport**: layer part markers are drawn only for visible layers; picking excludes bodies
  belonging to hidden layers (either by a filtered Jolt raycast or repeated casts excluding
  hidden-layer bodies) and adds a transformed-bounds/mesh ray test for visible layer parts so a
  visible collision-disabled layer remains selectable while collision stays independent. Hidden
  geometry cannot be selected; locked layers can be selected for inspection but edit operations
  are refused.
- **Selection/Spawning/Editor/MCP**: all part write paths resolve the owning layer by the ref's
  epoch, check `Editable` and not `Locked`, check the owning layer's part capacity before
  duplicating, and drop stale part/layer selections after layer removal/reset and after undo/redo
  when the ref no longer resolves. Layer transforms are authored in the layer Inspector (the
  existing gizmo continues to target selected entities/parts); no new gizmo mode is added.
- **MCP**: `get_zone`/zone summary expose the ordered layers (name/source/state/settings/parts
  counts), `collectEntities` walks parts across all layers with epoch-scoped refs, duplicate
  capacity reads the owning layer, and `set_zone_environment` adds a layer (or is documented as
  the add-layer operation) consistent with the Asset Browser. Wire/kind names stay compatible.
- **Compile order**: `world/EnvironmentLayer.fs` is registered immediately after
  `world/Entity.fs` and before `world/EnvironmentBatch.fs`, `world/ZoneTemplate.fs` and
  `world/Zone.fs`; `world/ScenarioZone.fs`, `world/Project.fs`, `state/*` and editor modules
  follow their existing dependencies. `test/EnvironmentLayerTests.fs` is registered in the test
  project.

### Rationale

The existing editor is panel-per-surface and the Inspector already hosts zone-level subjects
(light/sky), so a transient layer selection plus an Inspector layer section is the smallest
addition that covers rename/placement/settings/link/reset/remove without inventing a new panel.
Picking through the existing physics bodies keeps renderer/collider/picker agreement while the
hidden filter preserves the collision setting.

### Alternatives considered

- **A dedicated Layers panel.** Rejected: the Outliner already owns the hierarchical tree and the
  spec asks for layers and parts there; the Inspector is the single editing surface for a
  selection.
- **Extend the viewport gizmo to layers.** Rejected for minimalism: the spec requires the
  operations, which numeric Inspector placement controls satisfy without a second transform
  selection mode; the existing gizmo/part editing stays unchanged.
- **Rewrite MCP out of scope.** Rejected: the existing tools name `Zone.Environment` and will not
  compile/serialize correctly otherwise; minimal layer-aware updates keep the editor/server
  consistent.
