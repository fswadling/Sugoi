# Research: Camera frustum culling

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

## D1 — Frustum representation, extraction and conservative box test

- **Decision**: Add struct types in `render/Camera.fs`:
  - `Plane = { Normal : Vector3; Offset : float32 }` where a point is inside when
    `dot(Normal, p) + Offset >= 0`.
  - `Frustum = { Left; Right; Top; Bottom; Near; Far : Plane }` — six named fields, no array
    allocation.
  - `frustum (viewProjection : Matrix4x4) : Frustum` extracts the six planes from the
    row-vector view-projection matrix using the clip-space inequalities `x >= -w`, `x <= w`,
    `y >= -w`, `y <= w`, `z >= 0`, `z <= w` (System.Numerics/DirectX depth `z ∈ [0, 1]`), and
    normalizes each plane's normal so offsets are world distances.
  - `intersectsBox (f : Frustum) (b : Gltf.Bounds) : bool` computes the box centre and half-extents
    and rejects only when, for at least one plane, the maximum signed distance over the box
    (`dot(N, center) + offset + |N.x|*ex + |N.y|*ey + |N.z|*ez`) is below `-tolerance`.
    Touching, intersecting and boxes containing/surrounding the camera are retained.
  - Tolerance is a small normalized-world-space slop (`1e-3` units) so touching boxes and
    float32 matrix rounding never reject visible geometry.
- **Rationale**: Satisfies FR-002/FR-003 and the boundary edge cases with conservative math;
  a six-field struct and centre/extent test allocate nothing on the per-object hot path (FR-010),
  unlike an array of planes or per-frame temporary lists. Using `Gltf.Bounds` makes the same
  function usable for static and actor boxes.
- **Alternatives considered**:
  - Transform all 8 box corners to clip space and test `|x| <= w` etc.: has to special-case
    behind-camera / `w <= 0` corners and is more expensive; rejected.
  - Eight-corner world-plane test: 8 corner transforms per object instead of one centre plus
    9 abs/mul; centre/extent is mathematically equivalent for an AABB vs plane and cheaper.
  - Fixed pixel-based or unspecified tolerance: cannot keep boundary tests deterministic across
    transforms/viewport sizes; normalized world-space slop matches FR-002's "allowance for
    rounding".
  - Array-backed frustum reused in a screen field: adds mutable cross-module state for no benefit.

## D2 — Static object bounds and world transform

- **Decision**: Add `Bounds : Gltf.Bounds` to `EnvironmentRender.EnvironmentRender`, filled at
  creation:
  - placed props: the loaded prop asset's whole-model `Bounds`;
  - environment parts: the matching `EnvironmentPart.Bounds` (the submesh-range bounds computed
    at load).
  Add an `EnvironmentAsset.bounds` accessor for the loaded asset bounds (mirroring
  `submeshes`/`parts`), and make `createPartRender` find the matching part and fail loudly if
  absent. Add pure `Gltf.boundsValid` and `Gltf.transformBounds` helpers in `core/Gltf.fs`: the
  transform moves the box centre by the affine matrix and derives the world half-extents from
  the absolute linear part (the exact AABB of a transformed OBB, conservative for rotation,
  non-uniform scale and offsets).
  At render time each static object's world box is
  `transformBounds (Entity.modelMatrix transform * renderer.OrientationMatrix) renderer.Bounds`,
  matching the matrix `EnvironmentBatch.fillInstance` already uses.
- **Rationale**: FR-002 needs a conservative world-space box enclosing rendered geometry. The
  existing asset/part bounds are already computed from raw vertex positions at load; transforming
  them at render time costs one box transform per object per frame and matches the rendered
  transform path exactly (including non-uniform scales and imported orientation). Putting the
  math beside `Gltf.Bounds` avoids duplicating the centre/extent formula between static and actor
  paths.
- **Alternatives considered**:
  - Recompute bounds by scanning vertices each frame: wasteful and would allocate/scan thousands
    of vertices; rejected.
  - Transform 8 corners and take min/max: equivalent but 8 transforms; centre/extent is cheaper
    and conservative.
  - Store bounds only on `EnvironmentPart`/asset and look them up by submesh range each frame:
    repeated array searches and extra lookups; copying the box into the tiny per-instance renderer
    struct is simpler and contiguous.
  - Use the entity transform only (ignoring `OrientationMatrix`): wrong for environment parts with
    authored orientation; rejected — both render and bounds must use `model * orientation`.

## D3 — Actor bounds from current pose plus precomputed margins

- **Decision**: Add `world/ActorBounds.fs` owning a `[<Struct>] Precomputed` value stored on
  `ActorAsset` as `MotionBounds`:
  - At asset load (one time per asset), `precompute (model : Iqm.Model) (morphMargins : Vector3 array option)`
    builds one bind-space box per joint (`JointBounds : Gltf.Bounds array`, empty boxes represented
    by `Min > Max`) and a `Certain : bool` flag.
  - For each vertex, compute a bind-space point expanded by its morph margin
    (`position ± margin`), and add that box to every joint whose skin weight for the vertex is
    nonzero. Vertices/weights with invalid or non-normalised data make `Certain = false`.
  - At render time, `worldBounds pre pose posedModel outlineWidth : Gltf.Bounds voption`:
    for each non-empty joint box, transform it by `pose.Skinning.[j] * posedModel` using the same
    centre/extent affine transform as static bounds and union the results into one world AABB;
    expand the final AABB by `outlineWidth` on every axis; return `ValueNone` when the precompute
    is not `Certain`, lengths mismatch, no joint has geometry, or any matrix/box is non-finite.
  - `Certain = false` maps to `Culling.RetainUncertain` (never culled, counted as uncertain when
    culling is enabled).
  - The bound uses `ActorRender.outlineWidth` (the existing world-space outline extrusion) as the
    outline expansion; sway is already baked into `Pose.Skinning` because `ActorRender.simulate`
    runs `Sway.apply`/`composeAll` before the render phase.
- **Rationale**: Directly implements clarification 1 and FR-006: the bound is derived from the
  current pose, covers skinning and animation blends through the actual skinning matrices,
  includes conservative precomputed morph margins (morphs displace vertices in bind space before
  skinning), covers the outline with the world-space extrusion width, and naturally includes sway
  through the current pose. Transforming per-joint boxes and taking their union AABB is
  conservative for weighted skinning: a vertex's skinned position is a convex combination of its
  influencing joints' transformed bind positions (weights sum to 1), and the global AABB of all
  joint boxes is convex and contains every joint box, hence the convex hull of their points.
  Working with precomputed per-joint boxes avoids per-frame vertex scans and CPU skinning.
- **Alternatives considered**:
  - One static envelope per asset covering every possible animation/morph pose: rejected by the
    clarification and far too conservative for actors with large motions.
  - Per-frame vertex-level CPU skinning to compute an exact box: O(vertices × bones) per actor per
    frame, expensive and unnecessary; rejected.
  - Rest-pose `ActorAsset.Bounds` transformed by the model matrix: fails for posed limbs/hair/
    sway/morphs; rejected.
  - Per-bone spheres/capsules: conservative with fewer corners but requires scale-radius
    estimation and is looser; boxes are simple and reuse the shared AABB transform helper.
  - Include per-joint boxes for empty/zero-weight vertices using the asset bounds fallback: hides
    invalid data; instead report them as uncertain retained.
- **Uncertainty rule**: `Certain` requires: at least one vertex and one joint; blend index and
  weight arrays present with 4 entries per vertex; each vertex's four weight bytes sum to 255
  (normalised 1.0; the `Ubyte4Norm` shader contract) with at least one nonzero weight; every
  nonzero influence's joint index is within `Joints.Length`; all positions and morph margins
  finite. Any violation yields `Certain = false`. Per frame, non-finite poses/transforms or a
  length mismatch also yields `ValueNone`. Existing invalid-asset loading errors (bad IQM/morph
  payloads) still throw as before. Verified against the seven local project IQM actor assets:
  every vertex in every asset has weight sum exactly 255, so production actors are `Certain`.

## D4 — Morph displacement margins computed during embedded-morph parsing

- **Decision**: Extend `ActorAsset.EmbeddedMorphs` with `VertexMargins : Vector3 array`.
  While `parseEmbeddedMorphs` already walks every vertex's sparse geometry records to validate
  them, accumulate componentwise `|dp|` for each vertex (each control weight is clamped to
  `[0, 1]`; every control may be active simultaneously). `ActorBounds.precompute` receives these
  margins from `Assets.loadActorAsset`; `Morphs = None` passes `None` (zero margin). The runtime
  `ActorAsset.ActorMorphs` keeps only its existing fields.
- **Rationale**: The parser already has the records in hand, so margins cost one pass at load and
  no per-frame work; summing absolute displacements across all records of a vertex is
  conservative for arbitrary morph weight combinations and both manual/automatic controls.
- **Alternatives considered**:
  - Rescan the uploaded morph buffer per frame: repeats work and needs CPU access to GPU data;
    rejected.
  - Dense per-morph vertex bounds: memory-heavy and still needs weight-combination summation;
    rejected.
  - Ignore morphs and rely on animation-only bounds: risks clipping extreme expressions; rejected
    by FR-006.

## D5 — Static filtering, membership reuse and instancing

- **Decision**: Extend the zone-owned `EnvironmentBatch` (rather than adding a parallel filter
  pass) and change `Zone.gatherStatic` / `EnvironmentBatch.gather` to take a
  `frustum : Camera.Frustum voption`:
  - `ValueNone` means culling disabled (or no camera): retain every object, do no bound test.
  - Every gather call scans the live props and active environment parts (indexed slot loops, no
    closures) and writes each object's retained decision into reused per-slot `bool` snapshots
    (`PropRetainedFlags`, `PartRetainedFlags`, grown lazily once on capacity discovery and cleared
    in `reset`). While scanning it compares each decision with the previous snapshot and counts
    eligible/retained/culled/uncertain per category.
  - When the batch is `Dirty` (first gather, static edit/add/remove/environment change), first
    walk every live prop/part (culled or not) to register every distinct submesh identity and
    count the whole scene's instance total, then `InstanceBuffer.ensure` that full-scene
    capacity. This establishes the registry, per-group arrays and instance buffer for the
    established scene capacity before any frame's retained membership is applied, so a later
    camera-only change can never register a new group or grow a buffer.
  - If the batch is `Dirty` or any retained flag changed, run the two-pass count→offsets→ensure→
    fill path over only retained objects, compute draw calls (`planOffsets` non-empty groups) and
    submitted triangles, mark clean, and return `true` so `GameplayScreen` uploads. Otherwise
    return `false` without rewriting staging or uploading; `DrawCalls`, `InstanceCount` and
    `SubmittedTriangles` remain valid because the retained set and transforms are unchanged.
    On a camera-only membership change after warm-up, the registry/capacity is already complete,
    so only existing arrays are cleared/updated and no managed allocation is introduced.
  - Retained objects are visited in the existing map/slot order (props then environment parts),
    and within each retained object its submesh range is written in the existing order, preserving
    FR-004 grouping and relative order. Culled objects are simply skipped, so empty groups omit
    their draw.
  - `reset` clears the retained snapshots, counters, `DrawCalls`, `InstanceCount` and
    `SubmittedTriangles` and marks dirty; `release` is unchanged.
- **Rationale**: Satisfies FR-004/FR-005/FR-010 and clarifications 2/3. Per-slot flag comparison
  detects membership changes exactly (no hash collisions), works when the total instance count is
  unchanged (one retained instance replaced by another changes flags and/or marks dirty), and
  skips staging/upload on a camera-only frame with unchanged membership (SC-004). Full-scene
  registration/capacity on a content-dirty gather means camera motion — even when membership
  changes — cannot lazily register submesh identities or grow buffers, so the established
  capacity really is established before a camera sweep; only content changes pay one-time
  registration/growth. Scanning flags every frame is required anyway to produce current-frame
  statistics; it is allocation-free once the snapshot arrays exist. Keeping filtering inside
  `EnvironmentBatch` preserves the zone owns its batch (spec 020) and grouping/submesh identity
  rules (spec 018).
- **Alternatives considered**:
  - Rebuild and upload the entire static scene every frame: violates FR-005 and SC-004; rejected.
  - Register submesh identities lazily from retained objects only: a camera sweep revealing a new
    group could allocate in `Registry`/`Lookup`/counts and grow the instance buffer during camera
    motion, contradicting FR-010's allocation-free motion guarantee; rejected in favour of a
    content-dirty full-scene registration/capacity pass.
  - Pre-size the buffer to a fixed zone maximum rather than the current scene: wastes memory and
    does not avoid registry/count allocations; rejected.
  - A hash/fingerprint of the visible set: possible collisions can skip a required rebuild;
    rejected. A sorted list/dictionary membership record allocates; rejected.
  - Filter at draw time by issuing per-object draws: destroys instancing; rejected.
  - Track visible sets per category separately: unnecessary — each object belongs to exactly one
    map (prop or part); the existing maps are already the category partition.
- **Note on uncertain static objects**: static boxes are derived from load-time geometry; if an
  asset/part box is invalid/non-finite or its world transform is non-finite, the object is
  retained and counted in the uncertain subset rather than rejected.

## D6 — Actor upload/draw gating with unchanged CPU simulation

- **Decision**: Add `mutable Culled : bool` to `ActorRender.ActorRender` (created `false`).
  `GameplayScreen.renderScene` runs one visibility pass over the active zone's actors before the
  copy pass: each actor's decision is derived from its `Pose`/`PosedModel` and the frame frustum
  plus `ActorRender.outlineWidth`, then `Renderer.Culled` is set to `not retained`.
  `ActorRender.upload` and `ActorRender.draw` early-return when `Culled` is true, so rejected
  actors issue no bone-palette upload, no morph uniform push, no surface draw and no outline draw.
  `ActorRender.simulate` and `GameplayScreen.simulateActors` are unchanged: animation clocks, pose
  blending, morph evaluation, sway and gameplay systems continue every frame; the first retained
  frame uploads the palette from the already-current pose.
- **Rationale**: Clarification 4 requires CPU animation/pose/morph/sway to continue and only GPU
  uploads/draws to be skipped; storing the decision on the per-instance renderer avoids a separate
  visibility array allocation and makes both the copy pass and draw pass read the same decision.
  Re-entry is inherently current because no simulation state is paused and the visibility pass
  reruns each frame from the current pose.
- **Alternatives considered**:
  - Skip CPU pose blending/morph evaluation while rejected and rebuild on re-entry: rejected by
    clarification 4 / increases re-entry complexity and risk.
  - Keep a separate per-screen `bool array` of actor decisions: extra state and synchronization;
    the inline mutable flag is simpler and contained.
  - Skip only draws but keep uploads: violates FR-006/SC-003 ("zero per-frame bone and morph
    uploads"); rejected.
  - Check visibility again inside `draw`/`upload` from scratch: computes bounds twice per actor per
    frame; rejected.

## D7 — Diagnostics: placement, session toggle, timing pairing

- **Decision**:
  - Add `FrustumCulling : bool` to `EditorState`, default `true`. It is transient/session state
    (never a command/undo step, never persisted). `MiscPanel` draws a `"Frustum culling"` checkbox
    writing it in place (the Live reload/Fade direct-write pattern). `Editor.draw` is already
    gated by `state.Editing`, so the toggle and readout are visible only while editing; the flag
    still governs rendering in both edit and play within the session.
  - Add `state/FrameStats.fs` with `[<Struct>] CategoryCounts` and `[<Struct>] FrameStats`
    containing `Parts`, `Props`, `Actors`, `UncertainRetained`, `DrawCalls`, `SubmittedTriangles`,
    `FrameTimeMs` and `Fps`, plus pure `totalEligible/totalRetained/totalCulled/percentCulled`
    helpers (zero eligible → 0%), `actorSubmission` (draw calls/triangles for one retained actor's
    submesh array), `withTiming` (completes a frame's CPU-ms/FPS values) and `formatLines` (the
    panel's required readout lines). Add `mutable FrameStats : FrameStats.FrameStats` to
    `GameplayState`, initialized empty. `GameplayScreen.renderScene` writes the visibility counts,
    draw calls, triangles and uncertain count for the frame it records (timing fields reset to 0),
    using `actorSubmission` for actor counts; `Shell` uses `withTiming`; `MiscPanel` draws
    `formatLines` and caches the lines keyed on value equality. These pure helpers make the
    counting, timing and displayed-field contract headlessly assertable.
  - Timing is completed by `Shell` at the start of the next loop iteration, *before*
    `ScreenManager.update/draw`, only for a previous iteration that actually rendered the gameplay
    scene (active screen was Gameplay and a swapchain texture was acquired):
    - **Frame time** = the completed frame's CPU work, measured from the existing per-phase
      `Stopwatch` laps (`input`, `update`, `ui`, `imgui`, `acquire`, `record`, `submit`), summed
      for that iteration and excluding the 60 fps pacing sleep. In spec wording, UI panel building
      and ImGui rendering are the two UI phases, and command-buffer acquisition is part of the
      presentation/submit CPU work.
    - **FPS** = `1000 / dtMs` where `dtMs` is that same completed frame's wall-clock interval
      (the loop's existing `now - prevTicks` measured at the next iteration start, including
      sleep). The existing smoothed `fps` variable remains only for `DebugOverlay`.
  - Because the panel is drawn before `renderScene` in a frame, it displays the previous
    iteration's completed counts together with the timing finalized at that iteration's start —
    every displayed field describes the same completed frame. On the first gameplay frame before
    any completed frame, zeros are shown; frames on the menu/minimized do not update gameplay
    stats.
  - `Shell` keeps the existing per-second console log; this feature adds the per-frame stats
    pairing described above.
- **Rationale**: Directly implements clarifications 2 and 3 and FR-008/FR-009. The existing loop
  already measures phase laps for its console log; reusing them gives CPU work excluding the
  pacing sleep, which is the work culling reduces. Using the next-iteration `dtMs` pairs FPS with
  the same completed frame without changing simulation timing. A dedicated `FrameStats` struct
  keeps the renderer, state, panel and Shell decoupled and headless-testable. EditorState keeps
  the toggle session-only and auto editor-only visibility with zero persistence changes.
- **Alternatives considered**:
  - Wall-clock frame time as "frame time": the 60 fps cap hides culling savings; rejected by
    clarification 3.
  - Smoothed FPS with per-frame counts: mixes frames and conflicts with FR-009 "same completed
    frame"; rejected.
  - Hiding the toggle in the Inspector or a new panel: rejected by clarification 2 (Miscellaneous
    panel).
  - Storing the toggle in project/scenario data: violates session-only/default-enabled; rejected.
  - Measuring timings in `renderScene` only: the project requires CPU work including update/UI
    and submit; rejected.

## D8 — Statistics counting and percentage rules

- **Decision**:
  - Per-category counts (`Parts`, `Props`, `Actors`) are counts of eligible objects (one per live
    prop / live environment part / live actor; an object with multiple submeshes counts once).
    Always `Eligible = Retained + Culled`.
  - With culling disabled (`frustum = ValueNone`), all objects are retained, `Culled = 0`,
    `UncertainRetained = 0`, and the counts/draw calls/triangles match the pre-feature submission.
    With culling enabled, a bound-unavailable actor/static object is retained and counted in
    `UncertainRetained` (a subset of total retained, not removed from `Retained`).
  - Static `DrawCalls` = non-empty submesh groups from `EnvironmentBatch.planOffsets`; static
    `SubmittedTriangles` = sum over retained static instances of their submesh triangle counts
    (`indices.Length / 3`) once per instance (one static pass).
  - Actor `DrawCalls` = `2 * Submeshes.Length` per retained actor (surface + outline passes);
    actor `SubmittedTriangles` = `2 * Σ(sub.IndexCount / 3)` per retained actor (once per pass, per
    clarification/FR-009), implemented once as pure `FrameStats.actorSubmission` and used by
    `GameplayScreen` and its headless tests. Total scene draw calls/triangles = static + retained
    actors only.
  - `percentCulled = if totalEligible = 0 then 0 else 100 * totalCulled / totalEligible`.
  - Sky, debug/gizmo overlays, editor UI and the 2D layer are never counted.
- **Rationale**: Directly encodes FR-004/FR-008/FR-009 and SC-002/SC-005. Counting actor outlines
  as their own draws and triangles matches the actual two `Mesh.draw*` calls; static instances
  contribute per instance while sharing a group draw. The subset rule keeps retained/eligible
  arithmetic exact while still exposing conservative decisions.
- **Alternatives considered**:
  - Count triangles from `StaticMesh.IndexCount` only (unavailable on device-free fixtures):
    `LoadedSubmesh.Indices` is the source geometry and matches; rejected for testability and
    consistency.
  - Exclude actor outlines from draws/triangles: contradicted by FR-009 "including actor
    outlines"; rejected.
  - Count a multi-submesh object multiple times for eligibility: contradicts FR-004; rejected.
  - Treat uncertain objects as a fourth category outside retained: breaks eligible = retained +
    culled and makes stats harder to compare; rejected in favour of a subset count.

## D9 — Module layout, compile order and headless test seams

- **Decision**: Add `world/ActorBounds.fs` (pure, after `world/Actor.fs`; before
  `world/ActorAsset.fs`), `world/Culling.fs` (pure decision helpers, after `ActorBounds.fs` and
  `render/Camera.fs`), and `state/FrameStats.fs` (before `state/EditorState.fs` and
  `state/GameplayState.fs`). Extend
  `core/Gltf.fs`, `render/Camera.fs`, `world/ActorAsset.fs`, `world/ActorRender.fs`,
  `world/EnvironmentRender.fs`, `world/EnvironmentAsset.fs`, `world/Assets.fs`,
  `world/EnvironmentBatch.fs`, `world/Zone.fs`, `state/EditorState.fs`, `state/GameplayState.fs`,
  `editor/MiscPanel.fs`, `screen/GameplayScreen.fs`, `Shell.fs`, and both `.fsproj` compile lists.
  Headless tests exercise pure decisions/bounds/stats/submission/timing/format helpers and
  device-free `Zone.gatherStatic` with fake device handles; allocation tests cover both clean and
  membership-changing camera sweeps and actor bounds/decisions; quickstart covers visual and GPU
  behaviors.
- **Rationale**: Keeps compile order one-directional and preserves existing ownership boundaries
  (zone owns batch; assets own precompute; screen orchestrates; editor consumes state; Shell owns
  timing). Pure modules are directly testable without SDL/GPU.
- **Alternatives considered**:
  - Put actor bound math in `ActorAsset`/`Assets`: loader modules would mix parsing/upload with
    per-frame geometry math and tests would need asset construction; rejected.
  - Put decisions and stats in `GameplayScreen`: not headless-testable without device/ImGui
    dependencies; rejected.
  - Create a new top-level subsystem/directory: overkill for ~3 small modules; rejected.
