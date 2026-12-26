# Implementation Plan: Camera frustum culling

**Branch**: `113-camera-frustum-culling` | **Date**: 2026-12-26 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/113-camera-frustum-culling/spec.md`

## Summary

Add CPU-side camera frustum culling for the active zone's static scene (imported environment
parts and placed props) and animated actors, in editor and gameplay. A pure frustum extracted
from the camera's view-projection rejects an object only when a conservative world-space box
enclosing all its rendered geometry lies wholly outside one of the six viewing planes. Static
objects use their asset/part bounds transformed by the entity and orientation matrices; actors
use per-frame bounds built from the current posed skinning matrices over precomputed per-joint
bind-space boxes that already include conservative morph displacement margins, then expanded by
the outline width. Static membership is filtered before the existing zone-owned instanced batch
is filled: unchanged membership reuses the previous instance data and uploads nothing; changed
membership or a static edit rebuilds and uploads. Rejected actors skip only their GPU palette
upload and outline/surface draws; CPU animation, pose blending, morph evaluation and sway keep
advancing so re-entry is current. The editor's Miscellaneous panel hosts a session-only toggle
and a cached readout of last-completed-frame statistics (CPU frame time, FPS, per-category
eligible/retained/culled counts, percentage culled, scene draw calls, submitted triangles and
the uncertain-retained subset), with frame time measured as frame CPU work excluding the pacing
sleep and FPS from that same frame's wall-clock interval.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — `SDL3-CS` (SDL_gpu), `System.Numerics`
(camera matrices, bounds math), existing ImGui bindings, existing xUnit 2.9.2 test stack. No
new NuGet packages, shaders or native code.

**Storage**: No authored storage change. The culling toggle is session-only editor state (not
serialized to project/scenario data); statistics are in-memory last-completed-frame state.

**Testing**: Headless xUnit tests over pure math and device-free fixtures (zero/undefined device
handles follow the existing `TestSupport` pattern), including allocation assertions via
`TestSupport.assertAllocatesNothing`; manual visual/performance validation in
[quickstart.md](./quickstart.md).

**Target Platform**: Desktop Windows/Linux/macOS via SDL3 GPU (same as existing build); headless
checks require no GPU.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: After warm-up within established zone capacity, visibility evaluation and
static filtering allocate no recurring managed memory on the frame path (**including camera motion
with changing membership**: a content-dirty gather registers all scene submesh identities and
pre-sizes the instance buffer for the whole static scene, so camera-only changes never grow
registries or buffers); frame time excludes the 60 fps pacing sleep so culling's
CPU-draw-submission savings remain visible. Camera-only sweeps with unchanged static membership
cause zero static instance uploads. No fixed FPS improvement is assumed (per spec).

**Constraints**: Conservative box test (reject only wholly outside one plane; retain touching,
intersecting, containing/surrounding and uncertain cases, with a small rounding allowance);
current-frame camera/projection/viewport/zone/content/transform/pose; preserve per-submesh
grouping, within-group order and existing static invalidation/zone batching; preserve actor CPU
simulation while skipping uploads/draws; statistics from one completed frame and scene geometry
details only; culling defaults enabled and the toggle is session-only; all existing invalid-asset
errors continue to apply. Static registry/buffer capacity is established for every eligible
scene object on a content-dirty gather, so camera-only membership changes remain allocation-free.

**Scale/Scope**: Active-zone capacities are fixed: 32 props, 64 actors, up to 512 environment
parts per zone (default 512 parts capacity). The controlled acceptance fixture uses 400
identical single-submesh environment parts (100 inside / 300 outside). Static instance buffer
growth remains geometric and existing; no asset format changes.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Extends existing modules (`render/Camera.fs`, `core/Gltf.fs`, `world/EnvironmentRender.fs`, `world/EnvironmentBatch.fs`, `world/ActorAsset.fs`, `world/ActorRender.fs`, `world/Assets.fs`, `state/EditorState.fs`, `state/GameplayState.fs`, `editor/MiscPanel.fs`, `screen/GameplayScreen.fs`, `Shell.fs`) plus three small focused modules (`world/ActorBounds.fs`, `world/Culling.fs`, `state/FrameStats.fs`); no new subsystem, shader, pipeline, dependency or manifest kind. |
| II. Fail Loudly | PASS | Missing part bounds at `createPartRender` raise with context; malformed/empty asset bounds, missing or non-normalised skin weights, out-of-range joints and non-finite pose/transform data are not silently defaulted — they produce the explicit conservative `RetainUncertain` path and are counted in diagnostics; structural bugs (length mismatches, impossible slot states) assert/raise. Existing asset invalid-asset failures are unchanged. |
| III. Spec-First | PASS | Derived from `specs/113-camera-frustum-culling/spec.md` and its four 2026-12-26 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `[<Struct>]` plane/frustum/decision/precomputed/stats types; flat arrays and slot-map scans; mutable retained-flag snapshots and batch counters local to the zone-owned batch; no object graph or per-object heap wrapper; hot path works through spans/byrefs. |
| V. Minimise GC Pressure | PASS | Per-frame visibility/filtering loops use indexed arrays/spans with no closures or temporary lists; retained snapshots are allocated once on capacity discovery and reused; `FrameStats` and frustum are stack structs; UI text is cached when statistics are unchanged; zero-allocation frame path is asserted headlessly. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds only bounded struct math/loops and one-time
per-asset/per-zone arrays; no violation appears after the contracts and data model are fixed.

## Project Structure

### Documentation (this feature)

```text
specs/113-camera-frustum-culling/
├── spec.md                  # Feature specification (clarified)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D9)
├── data-model.md            # Phase 1 entities, fields, invariants and state transitions
├── contracts/
│   ├── frustum.md           # Plane extraction, AABB test/tolerance and bounds transform
│   ├── static-batch.md      # Static filtering, membership reuse, ordering and counts
│   ├── actor-visibility.md  # Actor precompute/per-frame bounds, uncertainty and draw/upload gating
│   └── diagnostics.md       # Toggle, Misc panel readout, frame statistics and timing pairing
├── quickstart.md            # Headless and manual validation
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
core/
├── Gltf.fs                    # Bounds validity + affine AABB transform helper (reused by static and actor paths)
render/
├── Camera.fs                  # Plane/Frustum structs, `frustum` extraction from viewProjection, conservative
│                              #   `intersectsBox` with normalized planes and rounding tolerance
world/
├── ActorBounds.fs             # NEW: per-joint bind-space box precompute (skin weights + morph margins) and
│                              #   per-frame posed world bounds (skinning * posedModel + outline expansion)
├── Culling.fs                 # NEW: struct Decision + `decideBox` / `decideActor` (retain/cull/uncertain)
├── Actor.fs                   # (unchanged) pose blending/skinning math reused by ActorBounds
├── Sway.fs                    # (unchanged) sway already writes the current pose before bounds are read
├── ActorAsset.fs              # Add MotionBounds (precomputed); EmbeddedMorphs exposes per-vertex morph margins
├── ActorRender.fs             # Add mutable Culled; upload/draw early-return while culled; simulate unchanged
├── EnvironmentRender.fs       # Add local `Bounds : Gltf.Bounds` to per-instance renderer (prop or part)
├── EnvironmentAsset.fs        # Add a loaded-bounds accessor for prop renderer creation
├── Assets.fs                  # createPropRender/createPartRender populate bounds; loadActorAsset precomputes
│                              #   ActorBounds from model + embedded morph margins
├── EnvironmentBatch.fs        # Filtered gather (frustum voption), retained-flag membership snapshot, dirty/rebuild
│                              #   rules (full-scene identity registration + capacity pre-sizing on dirty), per-category
│                              #   counts, submitted triangles; reset clears snapshots
└── Zone.fs                    # gatherStatic forwards the frame's frustum voption
state/
├── FrameStats.fs              # NEW: CategoryCounts/FrameStats structs, invariants, total/percentage helpers,
│                              #   pure actor submission counting, timing completion and cached-readout line formatting
├── EditorState.fs             # Add session-only `FrustumCulling : bool` (default true) and stat-line cache fields
└── GameplayState.fs           # Add mutable FrameStats field (empty default)
                               # (Compile order: ... CueView.fs -> FrameStats.fs -> EditorState.fs -> GameplayState.fs ...)
editor/
└── MiscPanel.fs               # "Frustum culling" checkbox + cached statistics readout from FrameStats.formatLines
                               #   (editor-only via Editor.draw)
screen/
└── GameplayScreen.fs          # Build frustum once; pass to static gather; decide actors; skip culled uploads/draws;
                               #   assemble last-frame FrameStats
Shell.fs                       # Per-frame CPU work accumulation; finalize previous gameplay frame's CPU time/FPS
Sugoi.fsproj                   # Register ActorBounds.fs, Culling.fs, FrameStats.fs at the correct compile positions
test/
├── TestSupport.fs             # Update ActorAsset/EnvironmentRender fixtures for new fields
├── CameraTests.fs             # Frustum plane extraction and six-side boundary tests; AABB transform tests
├── CullingTests.fs            # NEW: static/actor decisions, uncertain classifications, boundary/toggle cases
├── ActorBoundsTests.fs        # NEW: joint boxes, morph margins, posed transforms, outline, sway, uncertainty
├── FrameStatsTests.fs         # NEW: category invariants, totals, percentage and zero-eligible rule
├── EnvironmentBatchTests.fs   # Filtered gather, membership reuse/no-upload, equal-count replacement, empty view,
│                              #   per-category counts/triangles, zero allocations
├── ActorTests.fs / SwayTests.fs # Culled upload/draw no-op, simulation continuity and boundary coverage
├── ZoneTests.fs / ProjectTests.fs # gatherStatic signature, session default, persistence unchanged
└── Sugoi.Tests.fsproj         # Register the new test modules
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional compile
order. `render/Camera.fs` already owns camera matrices, so the frustum value and box test live
there; `core/Gltf.fs` owns `Bounds`, so bounds validity/transform helpers sit beside the type.
`world/ActorBounds.fs` and `world/Culling.fs` are pure, device-free world math placed after
`world/Actor.fs` and before `world/ActorAsset.fs`, allowing the asset loader to precompute and
carrying no GPU dependency. `state/FrameStats.fs` sits before `EditorState.fs` and
`GameplayState.fs` so the editor/state types and `editor/MiscPanel.fs`/`Shell.fs` can use the
per-frame readout without cycles. `world/EnvironmentBatch.fs` remains the one owner of static batching/filtering; no new
top-level directory, project, shader or native component is introduced.

## Complexity Tracking

No Constitution Check violations to justify.

## Phase 0: Outline & Research

All unknowns are resolved in [research.md](./research.md):

- D1: Frustum representation, extraction, AABB test and rounding tolerance.
- D2: Static bounds source and world transform composition.
- D3: Actor bounds derivation from current pose with precomputed skin/morph margins and outline.
- D4: Morph margin computation in the embedded-morph parser.
- D5: Static filtering/membership reuse preserving instancing, order and invalidation.
- D6: Actor upload/draw gating while preserving CPU simulation.
- D7: Diagnostics placement, session-only toggle and last-completed-frame timing pairing.
- D8: Statistics counting rules (draw calls, triangles, categories, percentage, uncertain).
- D9: Compile order, module seams and headless test strategy.

## Phase 1: Design & Contracts

- [data-model.md](./data-model.md) — frustum, bounds precompute, renderer/batch/actor fields, statistics
  structs, toggle state, invariants and lifecycle.
- [contracts/frustum.md](./contracts/frustum.md) — plane extraction formulas, conservative box test,
  tolerance and affine bounds transform.
- [contracts/static-batch.md](./contracts/static-batch.md) — eligibility, filtering, snapshot
  comparison, rebuild/upload rules, ordering and static counts.
- [contracts/actor-visibility.md](./contracts/actor-visibility.md) — precompute validity, morph
  margins, per-frame bounds, outline/uncertainty and upload/draw gating.
- [contracts/diagnostics.md](./contracts/diagnostics.md) — Misc panel toggle/readout, FrameStats
  fields, same-frame timing and percentage rules.
- [quickstart.md](./quickstart.md) — runnable headless checks and manual scenarios for US1–US3 and
  SC-001–SC-006.
