# Contract: Actor visibility, precompute and submission gating

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

## Precompute at asset load (`ActorBounds.precompute`)

Inputs: `model : Iqm.Model`, `morphMargins : Vector3 array option` (from
`ActorAsset.EmbeddedMorphs.VertexMargins`, `None` when the asset has no embedded morphs).

1. Create one empty box per joint (`Min = +∞`, `Max = -∞`; an empty box satisfies
   `Min.X > Max.X`).
2. Validate the enclosure data:
   - `Joints.Length > 0` and `Positions.Length > 0`;
   - `BlendIndices` and `BlendWeights` both present with length `4 * vertexCount`;
   - if margins are present, `margins.Length = vertexCount`;
   - every position and margin component is finite.
   If any check fails, set `Certain = false` and return (the boxes are not used for rejection).
3. For each vertex `v`:
   - `p = (Positions[3v], Positions[3v+1], Positions[3v+2])`;
   - `m = margins[v]` or `Vector3.Zero`; ensure components are nonnegative (`abs`);
   - `box = { Min = p - m; Max = p + m }`;
   - read four weight bytes `w0..w3` and joint ids `j0..j3`;
   - if `w0 + w1 + w2 + w3 <> 255` or all four are zero: `Certain = false`;
   - for each slot with `w > 0`: if `j >= Joints.Length` then `Certain = false`, else union `box`
     into `JointBounds[j]`.
4. If no vertex contributed geometry (empty model), `Certain = false`.
5. Return `{ JointBounds = boxes; Certain = certain }`.

Morph margins are computed once while parsing the embedded SUGM geometry
(`parseEmbeddedMorphs`): per vertex, componentwise sum of `abs(dp)` over all its sparse records
(already validated finite). All controls may be active with weight `1`, so this is a conservative
upper bound on morph displacement before skinning.

Weights are `Ubyte4Norm` (byte / 255); requiring a sum of 255 bytes means the shader's weighted
skin matrix blend is a convex combination. If real assets ever fail this rule they are retained
uncertain (never disappear) while existing invalid-asset errors continue to raise at load.

## Per-frame world bounds (`ActorBounds.worldBounds`)

```
worldBounds precomputed pose posedModel outlineWidth : Gltf.Bounds voption
```

- `posedModel` is `ActorRender.PosedModel = upAxisFix * Entity.modelMatrix transform`.
- `outlineWidth` is `ActorRender.outlineWidth` (`0.001f`, world units) and is always applied
  because every actor draw includes the outline pass.
- Return `ValueNone` (uncertain) when:
  - `not precomputed.Certain`;
  - `precomputed.JointBounds.Length <> pose.Skinning.Length`;
  - no joint box is non-empty;
  - any `pose.Skinning.[j]`/`posedModel` element is non-finite;
  - any transformed box/union component is non-finite.
- Otherwise:
  1. Start with an empty running AABB.
  2. For each joint `j` with a non-empty box:
     - `m = pose.Skinning.[j] * posedModel` (row-vector: `v * Skinning * PosedModel`);
     - `box' = Gltf.transformBounds m box`;
     - union `box'` into the running AABB.
  3. Expand the running AABB by `outlineWidth` on all six sides
     (`Min - Vector3(outlineWidth)`, `Max + Vector3(outlineWidth)`), ensuring finite.
  4. Return `ValueSome` of the expanded box.

`pose.Skinning` already contains animation blends, joint scales/translations, and the current
sway rotations because `ActorRender.simulate` runs `Actor.blendWithMorphs` and `Sway.apply` /
`composeAll` before rendering. Morph displacement is covered by the precomputed per-vertex margin
folded into the bind boxes; outline extrusion is covered by the final world-space expansion.

## Decision (`Culling.decideActor`)

- `frustum = ValueNone` (culling disabled): `Retain`; do not compute bounds; do not mark the actor
  uncertain.
- `frustum = ValueSome f`:
  - `worldBounds` returns `ValueNone` ⇒ `RetainUncertain` (actor stays drawable and is counted in
    the uncertain subset);
  - `worldBounds` returns `ValueSome b` ⇒ `Retain` if `Camera.intersectsBox f b` else `Cull`.

## Per-frame submission gating

- `ActorRender.Culled : bool` (mutable, initialized `false`) is the frame decision:
  `Culled = not retained` for every live actor in the active zone, set by
  `GameplayScreen.renderScene` before the copy-pass upload loop.
- `ActorRender.upload : ... -> unit` returns immediately when `Culled = true`; no bone palette
  transfer or morph uniform is pushed/uploaded.
- `ActorRender.draw : ... -> unit` returns immediately when `Culled = true`; neither the outline
  pass nor the cel surface pass issues draws.
- With culling disabled, `Culled` is set `false` for every actor; upload/draw behaviour matches
  the pre-feature build.
- `ActorRender.simulate` and `GameplayScreen.simulateActors` never check `Culled`: animation
  clocks, pose blending, automatic/manual morph evaluation, sway simulation and physics/cue logic
  continue every frame for rejected actors (clarification 4).
- Re-entry: on the first frame the actor's decision is `Retain`, `Culled` becomes `false` before
  the copy pass; `ActorRender.upload` transfers the already-current pose and the draw uses current
  morph weights/sway. No animation restart or stale palette.

## Counts

For the visibility pass in `renderScene` (per live actor in the active zone):

- `Eligible += 1` for each live actor.
- `Retained` or `Culled` increments from the decision; `UncertainRetained` increments for
  `RetainUncertain` (also included in `Retained`).
- For each retained actor:
  - `DrawCalls += 2 * Asset.Mesh.Submeshes.Length` (surface + outline);
  - `SubmittedTriangles += 2 * Σ(sub.IndexCount / 3)`.
- Culled actors contribute 0 draws and 0 triangles. Sky, debug/gizmo, UI and 2D overlays are not
  counted.

## Headless acceptance tests

- `Camera.frustum`, `Culling.decideActor` and `ActorBounds.worldBounds` allocate 0 managed bytes
  across repeated calls over moving camera poses and changing actor poses (struct values, no
  per-call arrays/lambdas); asserted with `assertAllocatesNothing`.
- A synthetic skinned model (two joints, vertices weighted to each) produces junction boxes that,
  under identity and rotated/scaled `posedModel`, bound the transformed vertices; a rotated joint
  moves the bound with the pose; a non-uniform model scale is conservative.
- Bind-pose/rest bounds do not contain a limb extended by an animation pose, and the posed bound
  does.
- A vertex with a morph record `dp` shifts the bound by at least `|dp|` at weight 1; manual and
  automatic controls are covered; exceeding any active control's displacement still lies inside.
- A swayed pose's bounds contain the swayed vertices (apply `Sway.apply` + `composeAll` before
  `worldBounds`); outline expansion contains vertices offset by `outlineWidth` in any direction.
- Missing blend arrays, weight sum ≠ 255, all-zero weights, joint index out of range, zero
  vertices/joints, or NaN pose/transform produce `RetainUncertain` / `ValueNone` and never `Cull`.
- `Culled = true` makes `ActorRender.upload` a no-op even with a zero device (and draw returns
  without touching GPU state); `simulate` still advances slots, morph values and sway while
  `Culled = true`, matching an unculled reference at the same simulation time.
- A 300-consecutive-rejected-frame sequence keeps `Culled = true`, issues zero draws and zero
  bone/morph uploads (zero-device `upload`/`draw` no-ops), and a re-entering actor's animation,
  morph values, sway and gameplay/cue state match an unculled reference at the same simulation
  time; picking, selection, collisions and undo are unaffected by the `Culled` flag.
