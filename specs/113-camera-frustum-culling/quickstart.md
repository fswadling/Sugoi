# Quickstart: Validating camera frustum culling

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

This guide validates the feature end to end. Field definitions and exact rules live in
[data-model.md](./data-model.md), [contracts/](./contracts/), and the later `tasks.md`.

## Prerequisites

- .NET 10 SDK (or a runtime with roll-forward available for the test host).
- Repository checked out at the `113-camera-frustum-culling` feature state.
- No GPU device is required for the headless checks.
- For the visual/performance section: a desktop GPU with SDL3 GPU support and the local project
  assets (content is local, not tracked by git), including an environment with many parts, props
  and at least one animated actor with sway/morphs/outline.

## 1. Headless checks (primary validation)

```sh
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~CameraTests|FullyQualifiedName~CullingTests|FullyQualifiedName~ActorBoundsTests|FullyQualifiedName~FrameStatsTests|FullyQualifiedName~EnvironmentBatchTests|FullyQualifiedName~ActorTests|FullyQualifiedName~SwayTests|FullyQualifiedName~ZoneTests|FullyQualifiedName~ProjectTests|FullyQualifiedName~GltfTests|FullyQualifiedName~SelectionTests|FullyQualifiedName~RaycastTests|FullyQualifiedName~PhysicsTests|FullyQualifiedName~AssetLoadTests|FullyQualifiedName~AssetsTests|FullyQualifiedName~GameplayStateTests"
```

Expected green coverage:

| Area | Assertion |
|---|---|
| Frustum math | Six planes reject boxes wholly outside left/right/top/bottom/near/far; touching, intersecting, containing-camera and surrounding boxes retained; near/far respect the camera and `[0,1]` depth; FOV/viewport changes update membership; tolerance retains near-boundary boxes. |
| Bounds transform | `Gltf.transformBounds` matches corner min/max for rotation, non-uniform and negative scale, offsets and parent/axis corrections; invalid bounds are reported as such. |
| Static filtering | 400 identical single-submesh parts with 100 inside / 300 clearly outside: `PartEligible=400`, `PartRetained=100`, `PartCulled=300`, `DrawCalls=1`, submitted triangles exactly 25% of all-visible; facing away gives 0 static draws/triangles. Culling off retains 400 in one draw and reproduces the baseline. |
| Reuse / membership | After warm-up, 1000 gathers with unchanged membership return `false` and allocate 0 bytes; a 300-frame camera sweep with unchanged membership performs zero uploads; a membership-changing camera sweep across multiple groups allocates 0 bytes after the content-dirty warm-up and the full-scene instance capacity never grows; moving one object out and another in with equal counts returns `true`; replacing a visible object in the same slot (`Dirty`) rebuilds; toggle on→off→on rebuilds once per transition and then stays clean; consecutive empty frames draw nothing; `reset` clears snapshots/counters. |
| Actor bounds | Per-joint boxes cover skinned vertices under identity/rotate/non-uniform scale; posed limb/hair bounds differ from rest bounds; morph displacement margins cover manual and automatic controls at weight 1; swayed pose bounds contain swayed vertices; outline expansion covers the outline shell; missing/zero/non-normalised weights, out-of-range joints, empty models and non-finite poses are `RetainUncertain`/`ValueNone`, never culled; repeated frustum/actor decision/bounds calls allocate 0 bytes. |
| Actor submission | `Culled = true` makes `ActorRender.upload`/`draw` return without touching GPU state (zero device) across a 300-frame rejected sequence; `simulate` still advances animation/morph/sway/cue/physics state; re-entry uploads/draws the current pose/morph/sway matching an unculled reference; picking/selection/collisions/undo are unaffected. With culling off every actor is un-culled and matches the baseline. |
| Frame statistics | Per-category `Eligible = Retained + Culled`; uncertain retained is a subset; totals and `percentCulled` (including 0% with zero eligible) are correct; `actorSubmission` includes surface and outline passes; static counts use one pass; `withTiming` pairs CPU work/FPS; `formatLines` exposes all required fields; empty/current-frame stats are zeros. |
| Toggle / persistence | `EditorState.create().FrustumCulling = true`; toggling records no undo step; project/scenario encode/decode round-trips unchanged with no culling field; a fresh session starts enabled; zone switch/empty-view stats describe the current frame. |

## 2. Manual static-scene comparison (US1 / US3 / SC-001 / SC-002)

1. Start the app and edit a zone containing the environment plus placed props, including repeated
   copies of one prop and objects around the camera boundary.
2. Open **Miscellaneous**; confirm **Frustum culling** is checked and the readout has frame time
   (CPU work), FPS, Parts/Props/Actors eligible/retained/culled, percentage culled, scene draw
   calls and submitted triangles, and uncertain retained.
3. Record the all-visible counters, then turn the camera away until a whole group is behind it.
   Confirm retained counts, draw calls and triangles drop, while the rendered image is identical
   to culling disabled (toggle the checkbox off and compare images).
4. Move the camera so a wall whose origin is off screen keeps a visible edge: it stays visible
   until its enclosing box is wholly outside a plane. Test near/far clipping and viewport resize /
   FOV changes; visibility updates immediately.
5. While the camera is stationary, move/rotate/scale/add/remove/undo a prop and an environment
   part; the next frame reflects the edit.
6. Toggle culling off: all objects submit, culled counts and uncertain are 0, percentage is 0.0%,
   and the visible scene is unchanged. Toggle on again: filtering resumes.
7. Switch to an empty zone and back: counters describe only the current frame/zone; the sky,
   editor overlays and UI still render. Save and reopen in a fresh session: culling is enabled and
   authored scene data is unchanged.

Optional controlled check (SC-002): use the headless 400-part fixture above for exact 75%
triangle reduction and one shared draw; in a live scene, count a known repeated prop and compare
the submitted triangle ratio before/after culling.

## 3. Actor continuity (US2 / SC-001 / SC-003)

1. Play a repeatable sequence with a seated character, a standing gesture, blended clips, facial
   and clothing morphs and hair sway. Record the sequence with culling off as a reference.
2. Sweep the camera so only an extended limb, hair, clothing or outline intersects the view; the
   visible portion must render throughout the motion (no popping).
3. Move the camera so the actor is fully outside for several seconds:
   - the actor counts move to `Culled` (0 actor draws and 0 actor triangles in the readout);
   - gestures, cues, physics and sway continue (visible through other cues/effects or by
     re-entering);
   - on return, the first visible frame uses the current pose, expressions and sway with no
     stale frame or animation restart, matching the unculled reference at the same simulation
     time.
4. Repeat across a camera cut/teleport and a viewport/FOV change; the first applicable frame is
   correct.

## 4. Diagnostics and comparison (US3 / SC-004 / SC-005 / SC-006)

1. Compare the readout for all-visible, partially visible and empty views on the same machine:
   - frame time is CPU work excluding the 60 fps pacing sleep (it can drop even when FPS stays at
     the cap);
   - FPS is that same completed frame's wall-clock rate;
   - eligible = retained + culled for each of Parts, Props and Actors;
   - draw calls and triangles match independent counts (static groups + 2× actor submeshes per
     retained actor; actor triangles counted once per surface and once per outline pass).
2. With a fixed camera/scene membership and an unchanged transform set, sweep the camera for ~300
   frames; confirm submitted static instance data is not re-uploaded (zero uploads; the instance
   buffer is reused). Moving membership must update the draw even when the total count is
   unchanged.
3. Disable culling: the readout and submissions return to the previous behaviour (all eligible
   retained, zero culled/uncertain). Re-enable: filtering returns.
4. Render the same scenes at identical simulation times with overlays excluded and compare
   captures for missing geometry/outlines across plane tests, transformed props, camera cuts,
   viewport changes, zone changes and actor re-entry.
5. Check headless boundary/membership coverage in the test run above (SC-006), including
   replacing one visible instance with another at equal count; save/reload and new-session default
   are covered by project/editor-state tests and step 2.7.
