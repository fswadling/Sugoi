# Contract: Rendering, culling, collision and picking across layers

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

## World transform agreement

For every live part of an `Active` layer, every consumer uses the same world matrix:

```text
M_world = Entity.modelMatrix part.State.Base.Transform
        * renderer.OrientationMatrix          // asset orientation (identity for current assets)
        * Entity.modelMatrix layer.Placement
```

- `renderer` is the per-part `EnvironmentRender.EnvironmentRender` created from the layer's
  `AssetId` and the part's `(SubmeshIndex, SubmeshCount)`; `renderer.Asset` is the shared loaded
  `EnvironmentAsset`.
- `EnvironmentBatch` writes `M_world` into the instance matrix (and its normal matrix).
- Camera culling transforms the part's local `renderer.Bounds` with `M_world`.
- The physics mesh collider bakes the linear part of `M_world` (including layer uniform scale)
  into its vertices and places the body at the composed translation/rotation; toggling/updating
  a layer or part rebuilds or updates bodies so collision stays with the drawn geometry.
- Viewport selection markers and picking use the same bodies and matrix; layered placement is
  therefore reflected in both.

## Layer visibility, collision and lock

| Setting | Rendering/markers | Viewport selection/picking | Visible part stats | Physics bodies | Authoring edits |
|---|---|---|---|---|---|
| `Visible = true`, `Collision = true` | yes | yes | yes | yes | yes unless locked |
| `Visible = true`, `Collision = false` | yes | yes (geometry query) | yes | no | yes unless locked |
| `Visible = false`, `Collision = true` | no | no | no | yes | yes unless locked |
| `Visible = true`, `Collision = false`, `Locked = true` | yes | yes | yes | no | no (except unlock) |

- **Hidden layers** are absent from rendering, markers, visible part statistics and viewport
  selection. Their `Collision` setting is preserved and, when enabled, their bodies remain
  attached so they still obstruct movement in play and editor physics; picking filters those
  bodies out (see below) so hidden geometry cannot be selected.
- **Disabled collision** creates no physics body for any of the layer's parts (`BodyToEntity`
  has no entry), so no physical obstruction exists in editor or play. Visibility remains
  independent: a visible collision-disabled layer is still rendered, counted and selectable via
  the geometric picking path below.
- **Lock** never affects rendering or physics. It blocks authoring edits, conversion, reset and
  removal until unlocked through the Inspector.
- Hiding/showing a layer marks the batch dirty; moving a layer marks it dirty; collision toggles
  create/destroy bodies; all take effect on the next frame.

## Multi-layer batch gather

```fsharp
// world/Zone.fs
let gatherStatic (device: Gpu.Device) (zone: Zone) (frustum: Camera.Frustum voption) : bool

// world/EnvironmentBatch.fs
let gather
    (device: Gpu.Device)
    (batch: EnvironmentBatch)
    (props: SlotMap<Prop>)
    (layers: ReadOnlySpan<LayerPartView>)   // ordered, compact; Built from Zone layer span
    (frustum: Camera.Frustum voption) : bool
```

`LayerPartView` carries the layer's `PartEpoch`, `Parts`, placement world matrix, `Visible` and
`Active` (the latter two as value flags). `Zone.gatherStatic` builds no heap array: it fills a
preallocated/stack-bounded view array or the batch reads the zone layer span directly through an
internal `LayerPartView` buffer sized on layer membership changes.

### Eligibility and traversal order

1. All live placed props in ascending slot order (unchanged).
2. For each layer in zone array order, if `Active && Visible`, all its live parts in ascending
   slot order.
3. Hidden or non-`Active` layers contribute no eligible/retained/culled instances and no visible
   part counts; their retained snapshot flags are cleared so a later show/activation counts as a
   membership change.

### Per-layer retained snapshots

- The batch keeps one `LayerSnapshot { PartEpoch; Flags : bool array }` per layer, grown only
  when the layer is first seen or its part map capacity grows (cold path, on layer membership or
  capacity discovery).
- Every gather compares each visible layer slot's decision with the previous flag; any
  difference sets `changed = true`. Snapshot arrays for removed layers are pruned on the next
  content-dirty gather.
- A hide/show, layer activation/deactivation, layer add/remove, placement change or part edit
  produces either `Dirty = true` (content/placement/membership) or a flag difference so the
  next gather returns `true` and uploads. A transform-only part edit (`markDirty`) and a layer
  placement edit both mark dirty.

### Counting and drawing

- `PartEligible = PartRetained + PartCulled` aggregated over visible active layers;
  `PropEligible = PropRetained + PropCulled` over standalone props.
- `Uncertain` counts invalid/uncertain retained boxes (props + visible layer parts). With
  frustum disabled, `Culled = 0`, `Uncertain = 0`, and all visible active parts are retained.
- `DrawCalls`, `InstanceCount`, `SubmittedTriangles` include standalone props and all visible
  active layer parts; submeshes are grouped by the shared loaded submesh identity as today, and
  a group from an asset used by several layers can batch across them (one draw per distinct
  submesh).
- `EnvironmentBatch.reset` clears the registry/lookup, every layer snapshot, counts and dirty
  flag; `release` frees the instance buffer. The batch is reset on layer add/remove/source
  change/eviction and zone clear so no `LoadedSubmesh` from an outgoing/unloaded asset remains
  reachable.

## Zero-allocation traversal

- After loading and initial sizing (layer membership unchanged, snapshot arrays sized, batch
  registry/capacity established and buffers allocated), a gather and a layer traversal allocate
  no managed memory, including across camera motion and camera membership changes.
- Implementation rules: indexed loop over `Zone.Layers.[0 .. LayerCount-1]` (or span), indexed
  slot loops over `SlotMap.Slots`, stack structs for matrices/decisions, no LINQ/closures/
  temporary lists/`Seq` enumeration in gather, placement, culling or per-frame reconcile.
- SC-006's assertion: after warm-up, `TestSupport.assertAllocatesNothing` over 600 camera frames
  with 17 layers observes zero bytes allocated by `gatherStatic`/layer traversal.

## Physics and picking

- **Bodies by layer**: `attachPart` builds a body for each live part of an `Active` layer only
  when `layer.Settings.Collision` is true and the part resolves in the loaded asset. The body
  maps to `partRef layer.PartEpoch index generation` in `zone.BodyToEntity`.
- **Layer settings changes**: toggling `Collision` creates or destroys every live part body for
  that layer (preserving parts/renderers); hiding/showing does not touch bodies; placement
  updates bodies (in place or rebuild).
- **Zone physics lifecycle**: `deactivatePhysics`/`activatePhysics` traverse every layer's live
  bodies (hidden/collision-enabled included), so only the active zone's bodies are attached to
  the simulation (FR-009). `release` destroys every layer part body and drops the map.
- **Culling and collision are independent**: a part culled by the camera frustum only skips
  rendering/statistics; its enabled collision body remains attached and obstructs movement
  (FR-009).
- **Picking**: `Viewport.pick` selects visible geometry independently of collision. It combines
  the actor capsule scan, the physics raycast for bodies, and a transformed-bounds (or mesh)
  ray test over every visible `Active` layer's parts using the same `M_world` as rendering.
  A physics hit resolves through `BodyToEntity`; if the hit belongs to a part whose owning
  layer is not `Visible`, it is excluded and the nearest visible result wins (filtered raycast
  or repeated raycast ignoring hidden-layer bodies). Hidden layers never produce a viewport
  selection; visible layers and standalone props do, including a visible collision-disabled
  layer whose parts have no body. Locked layers may be selected for inspection; edits remain
  blocked.
- **Picking after transform**: because bodies and the geometric bounds test both use the same
  `M_world`, a moved/rotated/scaled layer's picking region follows the rendered geometry.

## Statistics surface

- `FrameStats.Parts` and `EnvironmentBatch.PartEligible/Retained/Culled` describe only the
  visible active layers of the active zone; hidden layers are excluded (matching the Outliner's
  visible count and the spec's "hiding removes its parts from the visible count").
- `Shell.fs`'s debug readout reports active-zone layer count/visible part total consistently with
  the batch; no per-frame allocation is added to the readout path.
- LOD, shadow, draw-order or visibility algorithms beyond the existing culling are unchanged.

## Headless acceptance tests

- Two layers with different placements, same and different assets: moving/rotating/uniformly
  scaling one layer moves its instances and culling boxes by the expected world matrix while the
  other layer, props, actors and bounds stay unchanged.
- Hidden layer: its parts disappear from `PartEligible/Retained/Culled`, draw calls/instance
  count/triangles and marker/pick results while its collision bodies (if enabled) still exist;
  showing it restores all counts next gather.
- Collision-disabled layer: no bodies for its parts; renderer/markers/stats still present;
  toggling restores bodies.
- Moving/hiding a layer marks dirty and the next gather returns `true`; a clean multi-layer
  camera-only sweep with unchanged membership returns `false` and allocates zero bytes.
- 17 layers from distinct resident test assets, 600 frame camera motion after warm-up:
  `assertAllocatesNothing` observes zero bytes and all layer parts are counted/drawn correctly.
