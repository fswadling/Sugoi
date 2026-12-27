# Contract: Static batch transparent split, sorting and rendering

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27 | **FRs**: FR-002, FR-003, FR-004, FR-007, FR-008, FR-009, FR-010, FR-012

## 1. Submesh bounds and classification (`world/EnvironmentAsset.fs`)

`LoadedSubmesh` gains `Bounds : Gltf.Bounds`, the local-space AABB of its positions,
computed at load in `Assets.advanceCursor`. `EnvironmentRender.Bounds` (the part/range box
used for frustum culling) is unchanged.

A submesh is **blended** iff `sub.Material.AlphaMode = Gltf.Blend`; `Opaque` and `Mask`
submeshes are **opaque** for batching. A part or prop with a mixed range contributes its
opaque primitives to opaque groups and its blended primitives to the transparent list.

## 2. Batch state (`world/EnvironmentBatch.fs`)

```fsharp
[<Struct>]
type TransparentInstance =
    { Slot : int
      World : Matrix4x4
      Normal : Matrix4x4
      Center : Vector3 }   // world-space centre of the submesh bounds
```

Added fields on `EnvironmentBatch`:

```fsharp
mutable TransparentBuffer : InstanceBuffer.InstanceBuffer
mutable TransparentItems : TransparentInstance array
mutable TransparentCount : int
mutable TransparentDrawCalls : int
mutable LastCameraPos : Vector3
mutable OpaqueUploadDirty : bool
mutable TransparentUploadDirty : bool
```

Semantics:

- `TransparentBuffer` is a separate grow-only `InstanceBuffer` using the same 112-byte
  record layout (`InstanceBuffer.stride`) as opaque instances; it is never interleaved
  with opaque staging/buffer.
- `TransparentItems` is a reusable array; `TransparentCount` is the number of retained
  blended primitive instances.
- `TransparentDrawCalls` is the number of runs of equal consecutive `Slot` values in the
  sorted items; `DrawCalls` is opaque groups + `TransparentDrawCalls`.
- `SubmittedTriangles` includes all retained submeshes regardless of mode.
- `InstanceCount`, `Counts`, `Starts`, `Cursor` continue to describe only opaque/mask
  groups; blended registry slots keep count 0.

## 3. Capacity and invariants

- On a content-dirty gather (`batch.Dirty` or snapshot growth), the full-scene
  registration pass walks all live props and active visible layers and returns:
  - `opaqueTotal`: number of submesh instances in non-blended slots;
  - `transparentTotal`: number of submesh instances in blended slots.
  It registers every submesh identity in `Registry`/`Lookup` and sizes:
  - `InstanceBuffer.ensure` for `Instances` to `opaqueTotal`;
  - `InstanceBuffer.ensure` for `TransparentBuffer` to `transparentTotal`;
  - `TransparentItems` array capacity to at least `transparentTotal` (geometric growth).
- Membership-only changes (frustum/culling/layer) rebuild counts/fills without
  re-registering or growing; retained totals are `<=` full-scene totals.
- Camera-only changes never grow or rebuild opaque staging/buffers; they only sort the
  existing transparent items and, if the order changed, rewrite transparent staging.
- `TransparentCount <= TransparentItems.Length`; `TransparentBuffer.Capacity >= full-scene
  transparent total` after the first content-dirty gather; `TransparentDrawCalls` is
  0 when `TransparentCount = 0` and at most `TransparentCount` otherwise.
- `sortTransparent` returns `true` iff at least two elements swapped; equal distances keep
  their previous relative order (stable insertion sort).
- After any rebuild/sort, `TransparentBuffer.Staging` contains `TransparentCount` records
  in the current item order when `TransparentUploadDirty` is true.
- `gather` returns `true` iff `OpaqueUploadDirty` or `TransparentUploadDirty` was set;
  callers keep the existing `if gatherStatic ... then upload` pattern.

## 4. APIs

```fsharp
/// Stable insertion sort by descending squared distance from cameraPos to item.Center.
/// Returns true iff any two items swapped.
val sortTransparent : TransparentInstance array -> int -> Vector3 -> bool

val gather :
    Gpu.Device -> EnvironmentBatch -> SlotMap<Prop> -> EnvironmentLayer array
    -> int -> Camera.Frustum voption -> Vector3 -> bool

val upload : Gpu.Device -> EnvironmentBatch -> Gpu.CommandBuffer -> unit

val renderTransparent :
    EnvironmentBatch -> Gpu.RenderPass -> Gpu.CommandBuffer -> Gpu.Pipeline
    -> Matrix4x4 -> Light -> Vector3 -> unit

// Zone.fs
val gatherStatic :
    Gpu.Device -> Zone -> Camera.Frustum voption -> Vector3 -> bool
```

### `gather` flow

1. Existing per-prop and per-layer frustum visibility passes write retained flags and set
   `changed` when membership changes; update eligible/retained/culled counters.
2. `contentChanged = batch.Dirty || changed || snapshotsGrew`;
   `cameraMoved = batch.LastCameraPos <> cameraPos`.
3. If `not contentChanged && (not cameraMoved || batch.TransparentCount = 0)`:
   update `LastCameraPos <- cameraPos`; return `false` (no rebuild, upload or allocation).
4. Else if `not contentChanged` (camera moved with transparent instances):
   - `let reordered = sortTransparent batch.TransparentItems batch.TransparentCount cameraPos`;
   - update `LastCameraPos <- cameraPos`;
   - if `reordered`, rewrite transparent staging in item order and set
     `TransparentUploadDirty <- true`, return `true`; else return `false`.
5. Else (content/membership rebuild):
   - if `batch.Dirty || snapshotsGrew`: register all live submeshes (opaque and blended),
     get `struct (opaqueTotal, transparentTotal)`, ensure/reclaim both instance buffers,
     and ensure `TransparentItems` capacity;
   - zero `Counts` over all registry slots;
   - count retained props/layers: for each retained submesh, blended → increment
     transparent count, non-blended → increment its opaque group count; add triangles
     for all;
   - `planOffsets` for opaque counts → opaque total/groups; set `InstanceCount`,
     `TransparentCount`, ensure opaque buffer for total, ensure transparent buffer for
     `TransparentCount`;
   - copy `Starts` to `Cursor`; fill retained props/layers:
     - compute `world = model * orientation * layerPlacement` and `normal`;
     - non-blended submesh → write 112-byte opaque record at `Cursor.[slot]++`;
     - blended submesh → append `{ Slot; World = world; Normal = normal; Center =
       transformBounds(world, sub.Bounds) centre }` to `TransparentItems`;
   - if `TransparentCount > 0`: sort items with `cameraPos`, rewrite transparent staging
     from sorted items, set `TransparentUploadDirty <- true`, compute
     `TransparentDrawCalls` as equal-slot runs; else `TransparentDrawCalls <- 0`,
     `TransparentUploadDirty <- false`;
   - `OpaqueUploadDirty <- true`; `DrawCalls <- opaqueGroups + TransparentDrawCalls`;
   - update `LastCameraPos <- cameraPos`; `batch.Dirty <- false`; return `true`.

### `upload`

```fsharp
if batch.OpaqueUploadDirty then
    InstanceBuffer.upload device batch.Instances cmd (batch.InstanceCount * InstanceBuffer.stride)
    batch.OpaqueUploadDirty <- false
if batch.TransparentUploadDirty then
    InstanceBuffer.upload device batch.TransparentBuffer cmd (batch.TransparentCount * InstanceBuffer.stride)
    batch.TransparentUploadDirty <- false
```

### `renderTransparent`

- If `TransparentCount = 0` return immediately (no bind, push or draw).
- Write `viewProjection` into `ViewProjBytes`; `PushGPUVertexUniformData(cmd, 0u,
  ViewProjBytes, 64u)`; `BindGPUGraphicsPipeline(renderPass, pipeline)`.
- Scan `TransparentItems[0 .. TransparentCount-1]` in sorted order: each maximal run of
  consecutive equal `Slot` is one `StaticMesh.drawInstanced` call with the run's length
  and an `InstanceBuffer.binding batch.TransparentBuffer runStart`; the submesh is
  `batch.Registry.[slot]`.
- No CPU allocation; no reads/mutations of opaque staging.

### `reset`, `release`

- `reset`: existing clearing plus `TransparentCount <- 0`,
  `TransparentDrawCalls <- 0`, `OpaqueUploadDirty <- false`,
  `TransparentUploadDirty <- false`, `LastCameraPos <- Vector3.Zero`; keep arrays and
  buffers allocated (same as opaque).
- `release`: release both `Instances` and `TransparentBuffer` via
  `InstanceBuffer.release`.

## 5. Integration

- `world/Zone.fs`: `gatherStatic` forwards `cameraPos` to `EnvironmentBatch.gather`.
- `screen/GameplayScreen.fs`: passes `state.Camera.Position` to `gatherStatic`; calls
  `EnvironmentBatch.renderTransparent` with `shared.Gpu.StaticBlendPipeline` after the
  actor loop (before gizmo/UI). `gathered` continues to gate `EnvironmentBatch.upload`.
- All existing `EnvironmentBatchTests`, `ZoneTests` and any `GameplayScreen` test call
  sites for `gatherStatic` add a `Vector3` camera position (use `Vector3.Zero` where
  ordering is not under test).

## 6. Headless test contract

- `TestSupport.loadedSubmesh` and `residentAssetFromModel` set a real opaque
  `Texture.Material` (never `Unchecked.defaultof`) and submesh `Bounds` from positions;
  tests can create blended submeshes by copying with `AlphaMode = Gltf.Blend`.
- Required tests:
  - classification: opaque/mask/blend, exact `BaseColor.W = 1` + texture alpha classes
    (Opaque → opaque, Binary → mask, Partial incl. 250/251 → blend), no-texture blend
    factor 1 → opaque, factor < 1 → blend, unknown alphaMode raises;
  - cache: alpha class round-trips; v2 entry misses; invalid alpha code misses;
  - `sortTransparent`: far-to-near order, stable ties, returns true only on swap;
  - gather: transparent excluded from opaque `Counts`/`InstanceCount`/opaque draw calls;
    `TransparentCount`/`TransparentDrawCalls`/triangles correct; mixed part splits;
    frustum/hidden layer excludes transparent; camera move with transparent reorders and
    returns true only if order changed; camera move with no transparent returns false;
    fixed-camera clean frames return false and allocate nothing; reset/zone switch clears
    transparent state; merge runs same-slot consecutive items.
