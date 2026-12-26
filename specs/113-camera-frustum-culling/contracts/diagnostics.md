# Contract: Diagnostics and frame statistics

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

## Toggle

- `EditorState.FrustumCulling : bool`, default `true` (fresh `EditorState.create`).
- Owned by `GameplayState.Editor`; session-only transient editor state. It is **not** a `Command`,
  is never on the undo stack, and is never written to project/scenario manifests.
- The Miscellaneous panel (`editor/MiscPanel.fs`) draws a checkbox labelled `"Frustum culling"`
  that writes the field in place (the `LiveReload`/`Fade` direct-write pattern):
  ```fsharp
  let mutable culling = state.Editor.FrustumCulling
  if ImGui.checkbox("Frustum culling", &culling) then
      state.Editor <- { state.Editor with FrustumCulling = culling }
  ```
- `Editor.draw` returns early unless `state.Editing`, so the toggle and all statistics are visible
  only while editing. `GameplayScreen.renderScene` reads `state.Editor.FrustumCulling` in both
  edit and play; switching edit ↔ play does not reset it within a session.
- `false` means `frustum = ValueNone`: all eligible static objects and actors are retained and
  submitted exactly as before; counts report `Culled = 0`, `UncertainRetained = 0`, and the
  previous draw/instance/triangle totals are reproduced.
- A new session keeps the default (`true`); authored scene/project content is unchanged.

## Statistics data

`state/FrameStats.fs`:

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
      UncertainRetained : int
      DrawCalls : int
      SubmittedTriangles : int
      FrameTimeMs : float32
      Fps : float32 }
```

- `Eligible = Retained + Culled` for each category.
- `UncertainRetained` is a subset of total retained across categories (never a fourth category;
  uncertain objects are retained).
- `percentCulled = if totalEligible = 0 then 0f else 100f * float32 totalCulled / float32 totalEligible`.
- Zero eligible objects yields `0%` culled.
- `DrawCalls` and `SubmittedTriangles` count only scene geometry: static instanced groups plus
  retained actor surface/outline pass draws, per `contracts/static-batch.md` and
  `contracts/actor-visibility.md`. Sky, debug/gizmo lines, editor overlays and the 2D UI layer are
  excluded.
- Pure helpers in `state/FrameStats.fs`:
  - `actorSubmission (submeshes : Mesh.Submesh array) : struct (int * int)` returns
    `(2 * submeshes.Length, 2 * Σ(sub.IndexCount / 3))` — the retained actor's scene draw calls and
    submitted triangles across the surface and outline passes.
  - `withTiming (stats) (cpuMs : float32) (wallMs : float32) : FrameStats` sets
    `FrameTimeMs = cpuMs` and `Fps = if wallMs > 0 then 1000 / wallMs else 0` while preserving
    counts/draws/triangles.
  - `formatLines (stats) : string array` produces the required readout lines below, including
    `0.0%` when no eligible objects exist; `MiscPanel` renders these cached lines.

## Single-frame guarantee and timing

All fields of the displayed `FrameStats` describe the same completed gameplay frame.

### Producer side

1. **Frame N (iteration of the main loop)**: after `ScreenManager.update` has posed all actors and
   `ScreenManager.draw` has built panels:
   - `GameplayScreen.renderScene` computes the frustum, calls `Zone.gatherStatic` (updating static
     counts/draws/triangles), runs the actor visibility pass (updating actor counts and setting
     `ActorRender.Culled`), uploads retained static and actor data, and draws retained static and
     actors;
   - it writes `GameplayState.FrameStats` with the new counts/draws/triangles/uncertain and
     `FrameTimeMs = 0`, `Fps = 0` (timing is not known until the frame ends);
   - `Shell` accumulates the per-frame CPU work of this iteration from the `Stopwatch` laps
     (`input`, `update`, `ui`, `imgui`, `acquire`, `record`, `submit`), excluding the 60 fps
     pacing sleep, and stores it as `lastFrameCpuMs` at the end of the iteration; the spec's
     "UI" wording covers both the `ui` panel-building lap and the `imgui` render lap, and
     "submit" covers both the `acquire` and `submit` laps;
   - `Shell` records whether this iteration actually rendered gameplay (active screen was
     `Gameplay` **and** a swapchain texture was acquired so `renderScene` ran).
2. **Start of frame N+1**, before `ScreenManager.update`/`draw`:
   - if the previous iteration rendered gameplay:
     - `dtMs = (now - prevTicks) / 1e6` is the completed frame N's wall-clock interval (including
       pacing sleep; the loop already computes it at this point);
     - write into `GameplayState.FrameStats` via
       `FrameStats.withTiming stats (float32 lastFrameCpuMs) (float32 dtMs)`;
   - `GameplayScreen.draw` (`Editor.draw` → `MiscPanel.draw`) then displays the previous completed
     frame's full stats;
   - later in the iteration `renderScene` replaces the counts for frame N+1.
3. Menu frames and minimized frames (no swapchain) do not update gameplay statistics; the last
   completed gameplay frame remains displayed when returning to editing.

The existing smoothed `fps` used by `DebugOverlay` is unchanged and is not used for these
statistics.

### Panel readout

While editing, the Miscellaneous panel draws, in one section (checkbox first):

- `"Frustum culling"` checkbox.
- Frame time: completed-frame CPU work in milliseconds (e.g. one decimal/two decimal `ms`).
- FPS: same completed frame's wall-clock rate.
- Parts: eligible / retained / culled counts.
- Props: eligible / retained / culled counts.
- Actors: eligible / retained / culled counts.
- Overall percentage culled (one decimal; `0.0%` when no eligible objects).
- Scene draw calls.
- Submitted triangles.
- Uncertain retained objects (subset count).

- Formatting is the required pure `FrameStats.formatLines`; `MiscPanel` caches the resulting array
on `EditorState` (`FrameStatsCache` / `FrameStatsLines`) so an unchanged `FrameStats` value
reuses the previous string lines rather than reallocating each frame.

## Headless acceptance tests

- `EditorState.create().FrustumCulling = true`; toggling does not touch undo/project state;
  project encode/decode and scenario capture/fork round-trip without adding any culling field.
- `FrameStats` helpers: each category invariant; `totalEligible/totalRetained/totalCulled`;
  `percentCulled` for partial views and exactly `0` when no eligible objects; uncertain is a subset
  and never changes `Eligible = Retained + Culled`.
- `FrameStats.actorSubmission` cases: 0/1/multiple submeshes yield `2*N` draw calls and twice the
  `Σ(IndexCount/3)` triangle count; a culled actor contributes 0.
- `FrameStats.withTiming` cases: preserves counts/draws/triangles, sets CPU ms and `1000/wallMs`
  FPS, and yields `0` FPS for a zero/negative wall interval; together with the Shell pairing this
  proves all fields describe one completed frame.
- `FrameStats.formatLines` cases: includes frame time, FPS, Parts/Props/Actors eligible-retained-
  culled, percentage (including `0.0%` when no eligible objects), draw calls, submitted triangles
  and uncertain retained; lines are reused when the stats value is unchanged.
- Static 400-part fixture (100 inside / 300 outside): Parts eligible 400 / retained 100 / culled
  300, DrawCalls 1, SubmittedTriangles = 25% of all-visible; facing away gives 0 static draws;
  toggle on→off→on rebuilds once per transition and then stays clean.
- Culling disabled: eligible = retained for every category, culled 0, uncertain 0, draws/triangles
  match all-visible baseline; an empty/zone-switched frame reports zeros and 0.0%.
- Actor visibility counts and draw/triangle math use `FrameStats.actorSubmission` headlessly:
  a retained actor with `S` submeshes contributes `2*S` draws and twice its triangle count
  (surface + outline); a culled actor contributes 0.
- The Shell timing pairing is covered by the pure `withTiming` contract plus the manual quickstart
  check of the live readout, toggle and frame-time behavior under the 60 fps pacing cap.
