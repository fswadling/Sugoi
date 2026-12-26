# Contract: Static filtering and batch reuse

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

## API

```fsharp
// world/Zone.fs
let gatherStatic (device: Gpu.Device) (zone: Zone) (frustum: Camera.Frustum voption) : bool

// world/EnvironmentBatch.fs
let gather
    (device: Gpu.Device)
    (batch: EnvironmentBatch)
    (props: SlotMap<Prop>)
    (parts: SlotMap<Prop> voption)
    (frustum: Camera.Frustum voption) : bool
```

`renderScene` passes `ValueSome (Camera.frustum viewProjection)` when
`EditorState.FrustumCulling` is true and `ValueNone` otherwise. `gatherStatic` passes the active
environment's `Parts` map when `Zone.Active`, otherwise `ValueNone`.

## Eligibility and visibility

- Eligible static objects are one per live placed prop and one per live environment part in the
  active environment. An object with several submeshes is one eligible object.
- For each eligible object:
  - `frustum = ValueNone`: retain; no bounds computation; `Uncertain = 0`.
  - `frustum = ValueSome f`: compute
    `world = Gltf.transformBounds (Entity.modelMatrix transform * renderer.OrientationMatrix) renderer.Bounds`,
    then `Culling.decideBox (ValueSome f) world`: `Retain`/`RetainUncertain` means keep,
    `Cull` means omit. `RetainUncertain` increments the retained count and `Uncertain`.
- Counters recorded on the batch each gather call:
  `PropEligible/PropRetained/PropCulled`, `PartEligible/PartRetained/PartCulled`, `Uncertain`.
  For each category `Eligible = Retained + Culled`.

## Membership snapshot and rebuild rule

The batch keeps `PropRetainedFlags` / `PartRetainedFlags`, one bool per slot of the corresponding
map, grown once when a gather sees a larger map. For every slot (alive or dead):

- an alive slot writes its new decision; a dead slot writes `false`;
- if the written value differs from the previous value, `changed = true`.

A gather does the following, in order:

1. Scan prop slots and part slots as above, computing decisions/counts and comparing flags.
2. If `not batch.Dirty && not changed`, return `false`. `DrawCalls`, `InstanceCount` and
   `SubmittedTriangles` are unchanged because the retained set and all transforms are unchanged;
   no staging bytes are rewritten and the caller does not upload.
3. Otherwise (`Dirty` or `changed` or snapshot array grew):
   - **Full-scene setup when `Dirty` (or the snapshot arrays grew)**: first walk every live prop
     and part (retained or culled) to register every distinct submesh identity into
     `Registry`/`Lookup`, grow `Counts`/`Starts`/`Cursor` to cover the registry, and compute the
     whole scene's instance total; `InstanceBuffer.ensure` that full-scene total (and `reclaim`)
     so established scene capacity covers every object regardless of current visibility. This
     path is the only one that registers identities or grows capacity.
   - clear the per-submesh `Counts` for the registry;
   - count each retained object's submesh range into its already-registered submesh identity slot,
     accumulating `SubmittedTriangles` as `indices.Length / 3` per submesh instance (one pass for
     static geometry);
   - `planOffsets` produces `Starts`, total `InstanceCount` and non-empty `DrawCalls` groups;
   - fill retained instances in order into the existing staging buffer;
   - set `Dirty = false` and return `true` so the caller uploads.

On a camera-only membership change (`changed = true`, `Dirty = false`), the registry, count
arrays and instance-buffer capacity are already complete from the last `Dirty` gather; the
rebuild touches only existing arrays/staging and allocates nothing.

`reset` clears the registry/lookup, every retained flag, counts, `DrawCalls`, `InstanceCount`,
`SubmittedTriangles` and sets `Dirty = true`. Buffers remain for reuse.

## Ordering and grouping

- Objects are visited in the existing order: all prop slots in ascending slot index, then all
  part slots in ascending slot index.
- Each retained object's submesh range is written contiguously in ascending submesh index.
- Retained flags only skip objects; the relative order of remaining instances inside each
  submesh-identity group is unchanged (FR-004).
- Empty groups produce no draw call; `EnvironmentBatch.render` already skips `count = 0` and
  early-returns when `InstanceCount = 0`.

## Upload/reuse guarantees

- Camera-only movement with unchanged retained membership causes no staging rewrite and no
  `EnvironmentBatch.upload` call for the static buffer (SC-004: zero instance uploads across a
  300-frame sweep).
- A membership change updates the draw even if the total `InstanceCount` is unchanged: flags
  differ, the rebuild path runs, staging is rewritten and upload is triggered. Replacing one
  visible object with another in the same slot marks the batch `Dirty` (add/remove) and rebuilds.
- A transform/style edit marks `Dirty` through existing `Zone` paths; the next gather rebuilds
  and returns `true` so the edit is reflected on the next frame.
- `EnvironmentBatch.upload` is still only called by `GameplayScreen.renderScene` when gather
  returns `true`.
- Consecutive frames with zero visible objects have `InstanceCount = 0`/`DrawCalls = 0`; no stale
  static draw is issued.

## Allocation and ownership

- Per-frame scans use indexed slot loops over `SlotMap.Slots` spans; no closures, LINQ, temporary
  lists or boxing. After the first `Dirty` gather has established per-slot flags, the complete
  submesh registry/count arrays and the full-scene instance-buffer capacity, camera-only motion
  (including membership changes across all groups) allocates nothing; only content changes
  (`Dirty`) may perform one-time registration/capacity work.
- Toggling culling off/on transitions through `changed` and reuses the established capacity; it
  does not register identities or grow buffers.
- The batch remains owned by the zone (spec 020). No GPU resources were added; `release`
  behaviour is unchanged; headless `gather` with a zero device works as today.

## Headless acceptance tests

- With a frustum, 400 identical single-submesh parts positioned as 100 inside / 300 clearly
  outside produce `PartEligible = 400`, `PartRetained = 100`, `PartCulled = 300`,
  `DrawCalls = 1`, `SubmittedTriangles` = 100 instances' worth (75% reduction); culling disabled
  retains 400 in 1 draw with 400 instances; facing away yields 0 draws and 0 triangles.
- After a content-dirty gather, `InstanceBuffer.Capacity` is at least the full-scene instance
  total even when most objects are culled; revealing those objects across a camera sweep grows
  nothing and allocates nothing.
- Camera moves over frames with unchanged membership: `gatherStatic` returns `false` after the
  first frame and `assertAllocatesNothing` observes 0 bytes over 1000 iterations.
- A camera sweep that changes membership across multiple submesh groups (including an equal-count
  swap and an all-culled frame followed by a visible frame) returns `true` only on membership
  changes and allocates 0 bytes across the warmed-up frames.
- Moving one object out of view and another into view with equal counts returns `true`, changes
  the retained flags, and the staged instance bytes/group membership reflect the new object.
- Swapping a visible object for a different object in the same slot (`Dirty`) rebuilds and
  uploads.
- An all-culled view has `InstanceCount = 0`, `DrawCalls = 0`, `SubmittedTriangles = 0`; a later
  visible object rebuilds and uploads.
- Toggling off/on: off retains all (`Culled = 0`, `Uncertain = 0`) and reproduces the pre-culling
  draw/instance/triangle totals; on filters again; each transition rebuilds once, then stays
  clean.
- Empty scene (no props, no environment): all counts 0, no draw, no error.
- `reset` clears every snapshot/counter and forces the next gather to return `true`.
