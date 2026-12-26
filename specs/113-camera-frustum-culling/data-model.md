# Data Model: Camera frustum culling

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

All new hot-path values are structs or flat arrays owned by existing per-zone/per-screen state;
no new authored record fields are persisted.

## Bounds helpers (`core/Gltf.fs`)

```fsharp
type Bounds = { Min : Vector3; Max : Vector3 }   // unchanged

val boundsValid : Bounds -> bool
// true iff all six components are finite and Min.X <= Max.X, Min.Y <= Max.Y, Min.Z <= Max.Z

val transformBounds : Matrix4x4 -> Bounds -> Bounds
// exact AABB of the transformed OBB:
//   center' = Vector3.Transform((Min+Max)/2, matrix)
//   half.x' = |M11|*ex + |M21|*ey + |M31|*ez  (row-vector convention, similarly y'/z')
//   result = center' +/- half'
```

`Material` / geometry parsing is unchanged. Invalid/empty bounds are represented as-is (empty
joint boxes use `Min > Max`); consumers check `boundsValid` before a culling decision.

## Frustum (`render/Camera.fs`)

```fsharp
[<Struct>]
type Plane =
    { Normal : Vector3
      Offset : float32 }   // inside when dot(Normal, p) + Offset >= 0

[<Struct>]
type Frustum =
    { Left : Plane; Right : Plane; Top : Plane; Bottom : Plane; Near : Plane; Far : Plane }

let frustumTolerance : float32 = 1e-3f

val frustum : Matrix4x4 -> Frustum
val intersectsBox : Frustum -> Gltf.Bounds -> bool
```

- `frustum` extracts planes from the row-vector `viewProjection` (clip space `x` in `[-w,w]`,
  `y` in `[-w,w]`, `z` in `[0,w]`) and normalizes each plane; see
  [contracts/frustum.md](./contracts/frustum.md) for the exact coefficients.
- `intersectsBox` is conservative: a box is outside only when one plane's maximum signed distance
  is below `-(frustumTolerance)`. Touching/intersecting/containing boxes and invalid boxes are
  treated as retained.

## Decision (`world/Culling.fs`)

```fsharp
[<Struct>]
type Decision =
    | Retain
    | RetainUncertain
    | Cull

val decideBox : Camera.Frustum voption -> Gltf.Bounds -> Decision
val decideActor :
    Camera.Frustum voption
    -> ActorBounds.Precomputed
    -> Actor.PoseFrame
    -> Matrix4x4      // PosedModel = upAxisFix * entity model matrix
    -> float32        // world-space outline width
    -> Decision
```

- `ValueNone` frustum ⇒ `Retain` for every object, without computing bounds (culling disabled).
- `decideBox`: `ValueSome f` + invalid bounds ⇒ `RetainUncertain`; valid bounds ⇒ `Retain` when
  `intersectsBox f b` else `Cull`.
- `decideActor`: `ValueSome f` + `ActorBounds.worldBounds` returning `ValueNone` ⇒
  `RetainUncertain`; `ValueSome b` ⇒ `Retain`/`Cull` by `intersectsBox`.

## Actor bounds (`world/ActorBounds.fs`)

```fsharp
[<Struct>]
type Precomputed =
    { JointBounds : Gltf.Bounds array   // bind-space boxes per joint; empty box iff Min > Max
      Certain : bool }                 // false when an enclosure cannot be guaranteed

val precompute : Iqm.Model -> Vector3 array option -> Precomputed
val worldBounds :
    Precomputed -> Actor.PoseFrame -> Matrix4x4 -> float32 -> Gltf.Bounds voption
```

### Precompute invariants

- `JointBounds.Length = model.Joints.Length`.
- For vertex `v`:
  - `p = (Positions[3v], Positions[3v+1], Positions[3v+2])`
  - `margin = VertexMargins[v]` when embedded morphs exist, else `Vector3.Zero`;
    each component is nonnegative and finite.
  - `vertexBox = { Min = p - margin; Max = p + margin }`.
  - For each of the four influence slots with a nonzero weight byte, the slot's joint index
    adds `vertexBox` to that joint's box.
- `Certain` is `true` iff:
  - at least one vertex and one joint exist;
  - `BlendIndices` and `BlendWeights` are present with `4 * vertexCount` entries;
  - every vertex's four weight bytes sum to `255` (normalised weight sum 1 under `Ubyte4Norm`)
    and at least one weight is nonzero;
  - every nonzero influence's joint index is `< Joints.Length`;
  - all positions and all morph margins are finite.
  If any condition fails, `Certain = false`; the boxes may be partial and are never used for
  rejection.
- Geometry: per-joint boxes are the union of all vertices that influence that joint; the
  per-frame global union AABB of all transformed non-empty joint boxes is conservative for
  weighted skinning because each skinned vertex is a convex combination of its influencing
  joints' transformed bind positions (weights sum to 1), and an AABB of all box corners contains
  the convex hull of all boxes.

### Per-frame world bounds

`worldBounds pre pose posedModel outlineWidth`:

1. Return `ValueNone` if `not pre.Certain`, `pre.JointBounds.Length <> pose.Skinning.Length`, or no
   joint box is non-empty.
2. For each non-empty joint box `j`:
   - `m = pose.Skinning.[j] * posedModel` (row-vector order matching the mesh vertex shader:
     `world = v * Skinning * upAxisFix * model`).
   - Reject (`ValueNone`) if any matrix element is non-finite; transform the box with
     `Gltf.transformBounds m box` and union into the running world AABB; reject on non-finite.
3. Expand the resulting box by `outlineWidth` on all six sides (the outline shader offsets world
   positions by a unit direction × width; expanding every axis covers any direction). Return
   `ValueSome` if finite.
4. `outlineWidth` is `ActorRender.outlineWidth`; sway and animation blends are already reflected in
   `pose.Skinning` because `ActorRender.simulate` runs before rendering.

## Embedded morph margins (`world/ActorAsset.fs`)

`EmbeddedMorphs` gains one transient load-time field:

```fsharp
type EmbeddedMorphs =
    { Names : string array
      Count : int
      AutomaticCount : int
      Playback : Actor.MorphPlayback option
      EntryBase : uint32
      GeometryOffset : int
      GeometryLength : int
      VertexMargins : Vector3 array }   // NEW: per-vertex sum of |dp| over its sparse records
```

- `VertexMargins.Length = vertexCount`, each component is the sum of `abs(dp)` componentwise over
  every sparse record belonging to that vertex (all controls may be active with weight `1`).
- The runtime `ActorAsset.ActorMorphs` and GPU morph buffer are unchanged.

`ActorAsset` gains:

```fsharp
type ActorAsset =
    { ...
      MotionBounds : ActorBounds.Precomputed }   // NEW; Bounds for the collider is unchanged
```

- `Assets.loadActorAsset` computes `MotionBounds = ActorBounds.precompute model margins` where
  `margins = embeddedMorphs |> Option.map (fun m -> m.VertexMargins)`.
- `ActorBounds.precompute` is pure and device-free.

## Static renderer (`world/EnvironmentRender.fs`)

```fsharp
[<Struct>]
type EnvironmentRender =
    { Asset : EnvironmentAsset.EnvironmentAsset
      OrientationMatrix : Matrix4x4
      SubmeshIndex : int
      SubmeshCount : int
      Bounds : Gltf.Bounds }        // NEW: local-space box of the rendered submesh range
```

- Placed prop: `Bounds = EnvironmentAsset.bounds asset` (whole loaded prop).
- Environment part: `Bounds = EnvironmentPart.Bounds` for the matching
  `(SubmeshIndex, SubmeshCount)` range; fail loudly if no part matches.
- World box at render time:
  `Gltf.transformBounds (Entity.modelMatrix transform * renderer.OrientationMatrix) renderer.Bounds`.

## Static batch (`world/EnvironmentBatch.fs`)

```fsharp
type EnvironmentBatch =
    { mutable Instances : InstanceBuffer.InstanceBuffer
      Registry : ResizeArray<LoadedSubmesh>
      Lookup : Dictionary<nativeint, int>
      mutable Counts : int array
      mutable Starts : int array
      mutable Cursor : int array
      ViewProjBytes : byte array
      mutable DrawCalls : int
      mutable InstanceCount : int
      mutable Dirty : bool

      // ── spec 113 culling state ──
      mutable PropRetainedFlags : bool array   // one per prop slot, from the last visibility pass
      mutable PartRetainedFlags : bool array   // one per environment-part slot
      mutable PropEligible : int
      mutable PropRetained : int
      mutable PropCulled : int
      mutable PartEligible : int
      mutable PartRetained : int
      mutable PartCulled : int
      mutable Uncertain : int                  // retained static objects whose box was invalid
      mutable SubmittedTriangles : int }

val gather :
    Gpu.Device
    -> EnvironmentBatch
    -> SlotMap<Prop>
    -> SlotMap<Prop> voption
    -> Camera.Frustum voption
    -> bool
```

### Per-frame invariants

- `PropEligible = PropRetained + PropCulled`; `PartEligible = PartRetained + PartCulled`.
- `Uncertain <= ΣPropRetained + ΣPartRetained` (subset of retained); with `frustum = ValueNone`,
  `Uncertain = 0` and `Culled = 0` for both categories.
- `PropRetainedFlags.Length >= propSlots.Length` and `PartRetainedFlags.Length >= partSlots.Length`
  after the first gather; flags for dead slots are `false`.
- After any `Dirty` gather: `Registry`/`Lookup`/`Counts`/`Starts`/`Cursor` cover every distinct
  submesh identity in the live static scene (retained or culled), and
  `Instances.Capacity >= Σ(all live objects' submesh counts)` (the full scene instance total).
  Camera-only membership changes reuse these tables and capacity without registering or growing.
- `DrawCalls` = number of non-empty submesh groups among retained instances; `InstanceCount` =
  total retained instances (one per retained object per submesh in its range).
- `SubmittedTriangles` = total triangles of retained objects' submeshes
  (`Σ indices.Length / 3`) once per instance (single static pass).
- `Dirty = false` after a gather that rebuilt; `Dirty` remains true only if an unexpected
  early-exit path (none expected).

### Lifecycle and state transitions

| Event | Effect |
|---|---|
| `create` | Empty buffer/registry/counts/flags; `Dirty = true`; all counters 0. |
| First gather | Allocates per-slot flag arrays to the map lengths; performs the full-scene registration/capacity pass (all live submesh identities + full-scene instance capacity); computes decisions; rebuilds retained set and returns `true`. |
| Static transform change / add / remove (`markDirty`) | `Dirty = true`; next gather performs the full-scene registration/capacity pass and rebuilds retained set, returning `true` even if the retained set looks unchanged. |
| Camera moves, same frustum membership | Scan updates counts; flags compare equal; `Dirty` false; no staging write/upload; returns `false`; `DrawCalls`/`InstanceCount`/`SubmittedTriangles` stay valid. No registry/buffer capacity work, hence no allocations. |
| Camera moves, membership changes (even with same total) | Flag difference makes `changed = true`; the registry/capacity from the last `Dirty` gather is already complete; count→plan→fill runs for the new retained set using existing arrays; staging rewritten; returns `true` so `renderScene` uploads. No allocations. |
| Environment switch / `reset` | Registry, lookup, flags, counts, `DrawCalls`, `InstanceCount`, `SubmittedTriangles` cleared; `Dirty = true`; buffers remain for reuse. |
| Culling toggle off → on or on → off | Retained flags change; next gather rebuilds/updates; toggle off sets all retained, `Culled = 0`, `Uncertain = 0`. |
| `release` | Frees the instance buffer (existing behaviour); no new GPU resource exists for culling. |

`EnvironmentBatch` never reads a `Zone`; `Zone.gatherStatic` forwards the active environment's part
map and the frame's frustum option.

## Actor render gating (`world/ActorRender.fs`)

```fsharp
[<Struct>]
type ActorRender =
    { ...
      mutable Culled : bool }   // NEW, default false; set each render frame from the visibility pass
```

- `ActorRender.create` initializes `Culled = false`.
- `ActorRender.simulate` ignores `Culled` and runs as before (CPU animation/pose/morph/sway
  advance every frame).
- `ActorRender.upload` and `ActorRender.draw` return immediately when `Culled = true`; the
  surface and outline draws and the bone-palette/morph uploads are skipped together.
- `GameplayScreen.renderScene` sets `Culled` from `Culling.decideActor` each frame before the copy
  pass; `Culled = false` for all actors when the toggle is off. Re-entry therefore uploads and
  draws the current pose on the first retained frame.

## Frame statistics (`state/FrameStats.fs`)

```fsharp
[<Struct>]
type CategoryCounts =
    { Eligible : int
      Retained : int
      Culled : int }

[<Struct>]
type FrameStats =
    { Parts : CategoryCounts
      Props : CategoryCounts
      Actors : CategoryCounts
      UncertainRetained : int    // subset of total retained
      DrawCalls : int            // scene geometry only (static groups + actor surface/outline)
      SubmittedTriangles : int   // triangles once per submitted instance per pass
      FrameTimeMs : float32      // completed frame CPU work excluding pacing sleep
      Fps : float32 }            // 1000 / same completed frame's wall-clock interval

val empty : FrameStats
val totalEligible : FrameStats -> int
val totalRetained : FrameStats -> int
val totalCulled : FrameStats -> int
val percentCulled : FrameStats -> float32   // 0 when totalEligible = 0
// Pure helper for a retained actor's scene submission contribution:
//   drawCalls = 2 * submeshes.Length; triangles = 2 * Σ(sub.IndexCount / 3)
val actorSubmission : Mesh.Submesh array -> struct (int * int)
// Complete a frame's timing fields from the completed frame's CPU work (ms) and wall interval (ms):
//   FrameTimeMs = cpuMs; Fps = if wallMs > 0 then 1000 / wallMs else 0
val withTiming : FrameStats -> cpuMs : float32 -> wallMs : float32 -> FrameStats
// Required panel readout lines (frame time, FPS, category counts, percentage, draws, triangles, uncertain)
val formatLines : FrameStats -> string array
```

Invariants enforced by construction and asserted in tests:

- For each category, `Eligible = Retained + Culled`.
- `UncertainRetained <= totalRetained` (a subset, never an extra category).
- `percentCulled = 100 * totalCulled / totalEligible` and exactly `0` when `totalEligible = 0`.
- All fields describe the same completed frame. The panel displays the last completed gameplay
  frame; the menu/minimized frames do not advance gameplay statistics.

### Ownership on `GameplayState`

```fsharp
type GameplayState =
    { ...
      mutable FrameStats : FrameStats.FrameStats }   // initialized to FrameStats.empty
```

- Written by `GameplayScreen.renderScene` for counts/draws/triangles/uncertain; timing fields reset
  to `0` there.
- Completed by `Shell` at the top of the next iteration (CPU phase work from the completed
  iteration, wall interval from `now - prevTicks`) for the same FrameStats record, only when the
  previous iteration rendered gameplay.
- Read by `editor/MiscPanel.fs` while editing.

## Session toggle (`state/EditorState.fs`)

```fsharp
[<Struct>]
type EditorState =
    { ...
      FrustumCulling : bool                       // NEW, default true, session-only, not persisted
      mutable FrameStatsCache : FrameStats.FrameStats
      mutable FrameStatsLines : string array }    // cached Misc-panel readout
```

- `EditorState.create` sets `FrustumCulling = true`, `FrameStatsCache = FrameStats.empty`,
  `FrameStatsLines = [||]`.
- Toggling is a direct write (`state.Editor <- { state.Editor with FrustumCulling = v }`), like
  `LiveReload`/`Fade`: no `Command`, no undo step, no project/scenario serialization.
- Because `Editor.draw` returns early unless `state.Editing`, the toggle and readout are visible
  only while editing; the value still governs `GameplayScreen.renderScene` in both modes.
- A new session/process starts from `EditorState.create`, hence enabled, while authored scene data
  and saved projects are untouched.

## Display contract fields (Miscellaneous panel)

The panel draws, from a single `FrameStats` value:

- `"Frustum culling"` checkbox (bound to `EditorState.FrustumCulling`).
- Frame time in milliseconds (completed frame CPU work).
- FPS (same completed frame's wall-clock rate).
- Eligible / retained / culled counts for `Parts`, `Props` and `Actors` separately.
- Overall percentage culled (0% with no eligible objects).
- Scene draw calls.
- Submitted triangles.
- Uncertain retained objects (subset count).

Exact text labels are fixed by [contracts/diagnostics.md](./contracts/diagnostics.md);
`FrameStats.formatLines` produces them, and the panel reuses the array when the stats value is
unchanged.
