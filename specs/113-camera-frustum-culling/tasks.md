# Tasks: Camera frustum culling

**Input**: Design documents from `/specs/113-camera-frustum-culling/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — FR-010/SC-004 require allocation-free headless checks and SC-006/quickstart require headless boundary, membership and toggle checks; the plan adds `test/ActorBoundsTests.fs`, `test/CullingTests.fs` and `test/FrameStatsTests.fs` and updates existing suites.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `render/`, `world/`, `state/`, `editor/`, `screen/`, `test/`, `docs/`.
- `core/Gltf.fs` owns `Bounds` helpers; `render/Camera.fs` owns the frustum; `world/ActorBounds.fs` owns actor bind/posed bounds; `world/Culling.fs` owns decisions; `world/EnvironmentBatch.fs` owns static filtering/batching; `state/FrameStats.fs` owns the statistics value; `editor/MiscPanel.fs` draws the toggle/readout; `screen/GameplayScreen.fs` orchestrates visibility/submission; `Shell.fs` owns frame timing.
- Canonical contracts: `specs/113-camera-frustum-culling/contracts/frustum.md`, `static-batch.md`, `actor-visibility.md`, `diagnostics.md`; entities are in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project setup needs no new dependencies or configuration.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is with no new package references, shaders or native code; run the baseline build/test (e.g. `dotnet build` and `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`) and record any pre-existing unrelated failures.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Shared pure math (affine bounds, frustum, actor bounds, culling decisions) and compile-order registration required by every user story.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add `boundsValid : Gltf.Bounds -> bool` and `transformBounds : Matrix4x4 -> Gltf.Bounds -> Gltf.Bounds` to `core/Gltf.fs` per `contracts/frustum.md` (finite/Min<=Max predicate; centre plus absolute-linear-part half-extents); no parser behaviour changes.
- [X] T003 Add `Plane`, `Frustum`, `frustumTolerance = 1e-3f`, `frustum : Matrix4x4 -> Frustum` (six normalized clip-plane extraction formulas from `contracts/frustum.md` for `[0,1]` depth) and conservative `intersectsBox : Frustum -> Gltf.Bounds -> bool` to `render/Camera.fs` (invalid bounds retained; touching/intersecting retained); depend on T002.
- [X] T004 Create `world/ActorBounds.fs` with `[<Struct>] Precomputed` (`JointBounds`, `Certain`), `precompute : Iqm.Model -> Vector3 array option -> Precomputed` and `worldBounds : Precomputed -> Actor.PoseFrame -> Matrix4x4 -> float32 -> Gltf.Bounds voption`, and `world/Culling.fs` with `[<Struct>] Decision` (`Retain | RetainUncertain | Cull`), `decideBox` and `decideActor` per `contracts/actor-visibility.md` and `contracts/frustum.md`; register both in `Sugoi.fsproj` in compile order `world/Actor.fs` → `world/ActorBounds.fs` → `world/Culling.fs` → `world/Sway.fs` → `world/ActorAsset.fs`; depend on T002, T003.

**Checkpoint**: Foundation ready — pure bounds/frustum/decision modules compile and are ready for story integration.

---

## Phase 3: User Story 1 - Render only scenery that could be seen (Priority: P1) 🎯 MVP

**Goal**: Static environment parts and placed props are filtered against the current camera frustum before the zone-owned instanced batch is built, with unchanged membership reusing instance data, edits reflected on the next frame, and grouping/order preserved.

**Independent Test**: Place repeated props/environment parts inside, outside and across the camera boundary; move the camera and move objects with it fixed; compare rendered scene/submissions with culling disabled; headlessly assert the 400-part 75% fixture, membership reuse/upload rules and boundary cases.

### Tests for User Story 1

- [X] T005 [P] [US1] Extend `test/CameraTests.fs` with frustum tests (all six sides, near/far `[0,1]` mapping, camera-containing, view-surrounding, touching, corners-outside-but-intersecting, tolerance just inside/outside, viewport/FOV/near/far changes) and `test/GltfTests.fs` with `boundsValid`/`transformBounds` tests (rotation, non-uniform/negative scale, offset origins, empty/invalid boxes) per `contracts/frustum.md`.
- [X] T006 [P] [US1] Create `test/CullingTests.fs` and register it in `test/Sugoi.Tests.fsproj` with static `Culling.decideBox` cases: `ValueNone` retains everything (no uncertain), valid inside/outside/touching boxes, invalid/non-finite bounds yield `RetainUncertain`, and a box crossing the view with no corner inside is retained.
- [X] T007 [P] [US1] Update `test/EnvironmentBatchTests.fs` for the new `Zone.gatherStatic`/`EnvironmentBatch.gather` frustum parameter (`ValueNone` for existing baseline tests) and add US1 cases: a 400-part single-submesh fixture with 100 inside / 300 outside yields `PartEligible=400`, `PartRetained=100`, `PartCulled=300`, `DrawCalls=1`, triangles 25% of all-visible; facing away yields 0 draws/triangles; culling off retains all and matches baseline; grouping/order preserved; clean camera-only membership reuse returns `false` with zero allocations and zero uploads; a camera sweep with changing membership across multiple submesh groups returns `true` only on changes and allocates 0 bytes after the content-dirty warm-up; `InstanceBuffer.Capacity` covers the full scene from the first content-dirty gather and never grows on later membership changes; equal-count replacement returns `true`; same-slot replacement with `Dirty` rebuilds; all-culled view draws nothing; toggle off→on→off rebuilds once per transition and then stays clean; `reset` clears snapshots/counters.

### Implementation for User Story 1

- [X] T008 [US1] Add `Bounds : Gltf.Bounds` to `EnvironmentRender.EnvironmentRender` (`world/EnvironmentRender.fs`) and local bounds to `EnvironmentRender.create`; add `EnvironmentAsset.bounds` accessor in `world/EnvironmentAsset.fs`; update `world/Assets.fs` `createPropRender` (asset bounds) and `createPartRender` (find matching `(SubmeshIndex, SubmeshCount)` part bounds, fail loudly when absent) (depends T002).
- [X] T009 [US1] Extend `world/EnvironmentBatch.fs` per `contracts/static-batch.md`: add `PropRetainedFlags`/`PartRetainedFlags` snapshots, per-category eligible/retained/culled counters, `Uncertain` and `SubmittedTriangles`; implement the filter scan, membership comparison, dirty/rebuild/upload-return rules, and on `Dirty` a full-scene prepass that registers every live object's submesh identities and pre-sizes the instance buffer to the whole scene's instance total (so camera-only changes never register/grow); implement retained-only count/fill passes preserving order and `reset` clearing; change `gather` to accept `Camera.Frustum voption`; change `world/Zone.fs` `gatherStatic` to forward the frustum option (depends T004, T008).
- [X] T010 [US1] Update `screen/GameplayScreen.fs` `renderScene` to compute `viewProjection`/`Camera.frustum` once for the active camera and pass `ValueSome frustum` to `Zone.gatherStatic` (static culling enabled by default; actors unchanged until US2); keep `EnvironmentBatch.upload` only when gather returns `true`; do not change sky/overlay/UI draws (depends T009).
- [X] T011 [US1] Run the US1 headless tests (`CameraTests`, `GltfTests`, `CullingTests`, `EnvironmentBatchTests`, `ZoneTests`) and fix compile/test failures until green; validate US1 independently via `specs/113-camera-frustum-culling/quickstart.md` §2 static checks (fixture ratio, boundary boxes, move/edit/undo, culling-off baseline) (depends T005, T006, T007, T010).

**Checkpoint**: User Story 1 is fully functional and independently testable — static environment parts and props cull in editor and gameplay with reuse and edit invalidation intact.

---

## Phase 4: User Story 2 - Keep animated characters continuous (Priority: P1)

**Goal**: Animated actors are culled using conservative per-frame pose bounds (skin, blends, morphs, sway, outline); rejected actors skip GPU pose/morph uploads and surface/outline draws while CPU simulation continues, and re-entry renders the current state on the first visible frame.

**Independent Test**: Play an actor sequence with limb/hair/clothing/outline/morphs and sway; sweep the camera, reject the actor for many frames and return; compare with an unculled reference at identical simulation times; headlessly assert bound coverage/uncertainty and culled upload/draw no-ops.

### Tests for User Story 2

- [X] T012 [P] [US2] Create `test/ActorBoundsTests.fs` and register it in `test/Sugoi.Tests.fsproj` with US2 bound cases per `contracts/actor-visibility.md`: per-joint bind boxes and posed transforms (identity/rotation/non-uniform scale), rest vs extended limb pose, morph margins (manual/automatic control displacement at weight 1), swayed pose coverage (`Sway.apply` + `composeAll` then `worldBounds`), outline expansion in all directions, and uncertainty for missing/zero/non-normalised weights, out-of-range joints, empty models and non-finite poses/transforms; include `assertAllocatesNothing` over repeated `Camera.frustum`, `Culling.decideActor` and `ActorBounds.worldBounds` calls across moving cameras and changing poses.
- [X] T013 [P] [US2] Extend `test/CullingTests.fs` with `decideActor` cases (`ValueNone` retain/no uncertain, inside/outside, `ValueNone` bounds → `RetainUncertain`, never `Cull` on uncertainty); extend `test/ActorTests.fs` and `test/SwayTests.fs` to assert `ActorRender.Culled = true` makes `upload`/`draw` no-ops on a zero device across a 300-frame rejected sequence, while `simulate` continues animation/morph/sway and cue/physics state; re-entry (`Culled = false`) uses the current pose/morph/sway matching an unculled reference at the same simulation time; verify `Culled` does not affect picking, selection, collisions or undo.

### Implementation for User Story 2

- [X] T014 [US2] Extend `ActorAsset.EmbeddedMorphs` with `VertexMargins : Vector3 array` computed while `parseEmbeddedMorphs` scans each vertex's sparse geometry records (componentwise sum of `abs(dp)`); add `MotionBounds : ActorBounds.Precomputed` to `ActorAsset`; in `world/Assets.fs` `loadActorAsset` compute precomputed bounds from the decoded model and embedded margins; update every `ActorAsset` construction fixture (`test/TestSupport.fs`, `test/ActorTests.fs`, and any other compile sites) (depends T004).
- [X] T015 [P] [US2] Add `mutable Culled : bool` to `ActorRender.ActorRender` in `world/ActorRender.fs`, initialized `false` in `ActorRender.create`; make `ActorRender.upload` and `ActorRender.draw` return immediately when `Culled` is true; leave `ActorRender.simulate` unchanged (depends T004).
- [X] T016 [US2] In `screen/GameplayScreen.fs` `renderScene`, run the actor visibility pass before the copy-pass upload loop: for each live active-zone actor evaluate `Culling.decideActor (ValueSome frustum) actor.Renderer.Asset.MotionBounds actor.Renderer.Pose actor.Renderer.PosedModel ActorRender.outlineWidth` and set `ActorRender.Culled`; skip `ActorRender.upload` and `ActorRender.draw` for culled actors (early returns already protect inside `ActorRender`); preserve simulation and sky/overlay/UI draws (depends T010, T014, T015).
- [X] T017 [US2] Run the US2 headless tests (`ActorBoundsTests`, `CullingTests`, `ActorTests`, `SwayTests`, `ZoneTests`) and fix failures until green; validate actor continuity via `specs/113-camera-frustum-culling/quickstart.md` §3 (limb/hair/outline visibility, rejected-frame draws/uploads, current-pose re-entry, camera cuts) (depends T012, T013, T016).

**Checkpoint**: User Story 2 is fully functional and independently testable — actors cull conservatively, reject GPU work, continue simulation and re-enter at the current pose.

---

## Phase 5: User Story 3 - Compare rendering work in the editor (Priority: P2)

**Goal**: The Miscellaneous panel hosts a session-only culling toggle and cached last-completed-frame statistics (CPU frame time, FPS, per-category eligible/retained/culled, percentage culled, scene draw calls, submitted triangles, uncertain-retained subset); disabling restores previous submission; stats describe one completed frame and do not persist.

**Independent Test**: Freeze a scene with known object/triangle counts, toggle culling, switch to an empty zone and back; compare counters and scene; restart a session and confirm enabled default and unchanged saved data.

### Tests for User Story 3

- [X] T018 [P] [US3] Create `test/FrameStatsTests.fs` and register it in `test/Sugoi.Tests.fsproj` with: `CategoryCounts` invariants (`Eligible = Retained + Culled`), `totalEligible/Retained/Culled`, `percentCulled` partial and zero-eligible (0%), uncertain subset arithmetic, `actorSubmission` draw/triangle cases (0/1/multiple submeshes, outline doubling), `formatLines` required readout fields (including `0.0%` with no eligible objects), `withTiming` CPU/FPS pairing (preserves counts; zero/negative wall → 0 FPS), empty/current-frame stats, `EditorState.create().FrustumCulling = true`, a toggle write not touching undo/project state, and project/scenario save/load round-trip unchanged (no culling field) per `contracts/diagnostics.md`.

### Implementation for User Story 3

- [X] T019 [US3] Create `state/FrameStats.fs` with `[<Struct>] CategoryCounts`/`FrameStats` and pure `empty`, `totalEligible`, `totalRetained`, `totalCulled`, `percentCulled`, `actorSubmission`, `withTiming` and `formatLines` per `contracts/diagnostics.md`; register it in `Sugoi.fsproj` after `state/CueView.fs` and before `state/EditorState.fs`; add `mutable FrameStats : FrameStats.FrameStats` (empty default) to `state/GameplayState.fs`; add `FrustumCulling : bool` (default `true`, session-only) and `FrameStatsCache`/`FrameStatsLines` fields to `state/EditorState.fs` (depends T001).
- [X] T020 [P] [US3] Update `screen/GameplayScreen.fs` `renderScene` to select `frustumOpt = if state.Editor.FrustumCulling then ValueSome (Camera.frustum viewProjection) else ValueNone` for both static gather and actor decisions; count retained/culled/uncertain per category and draw calls/triangles per `contracts/static-batch.md` and `contracts/actor-visibility.md` (static batch counts + `FrameStats.actorSubmission` for each retained actor's submeshes); write `state.FrameStats` with counts and `FrameTimeMs = 0`, `Fps = 0` for the frame being recorded; with `ValueNone` retain all, upload/draw normally, report `Culled = 0` and `Uncertain = 0` (depends T009, T016, T019).
- [X] T021 [P] [US3] Update `editor/MiscPanel.fs` per `contracts/diagnostics.md`: draw the `"Frustum culling"` checkbox writing `EditorState.FrustumCulling` in place (no command/undo/persist; hidden in play via `Editor.draw`), and display the required readout using `FrameStats.formatLines` cached in `FrameStatsCache`/`FrameStatsLines` so unchanged stats reuse the string array (frame time ms, FPS, Parts/Props/Actors eligible-retained-culled, percentage culled, draw calls, submitted triangles, uncertain retained) (depends T019).
- [X] T022 [P] [US3] Update `Shell.fs` to accumulate the completed frame's per-phase CPU work across the seven loop laps (`input`, `update`, `ui` panel build, `imgui` render, `acquire`, `record`, `submit`, excluding the pacing sleep) and, at the start of the next iteration before `ScreenManager.update`/`draw`, complete the previous completed gameplay frame's stats via `FrameStats.withTiming` using that CPU work and the same frame's wall-clock `dtMs` (`1000 / dtMs`) only when the previous iteration actually rendered gameplay (active screen Gameplay and swapchain acquired); leave `DebugOverlay`'s smoothed `fps` unchanged (depends T019).
- [X] T023 [US3] Run the US3 headless tests (`FrameStatsTests`, `EnvironmentBatchTests`, `CullingTests`, `ActorTests`, `ProjectTests`, `GameplayStateTests`) and fix failures until green; validate diagnostics/session behaviour via `specs/113-camera-frustum-culling/quickstart.md` §2 step 6, §3 and §4 (toggle on→off→on rebuilds once per transition and restores baseline; per-category eligible/retained/culled; empty/zone-switched frame reports current-frame zeros and 0.0%; same-frame readout; save/reload/new session default enabled; actor draw/triangle math) (depends T018, T020, T021, T022).

**Checkpoint**: User Story 3 is fully functional and independently testable — the author can toggle culling, compare counts/timing and confirm session-only/persistence guarantees.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Validate the complete feature against the spec, contracts and quickstart; confirm no unrelated behaviour changed.

- [X] T024 Run the full headless validation command from `specs/113-camera-frustum-culling/quickstart.md` §1 plus `dotnet build`; confirm all listed suites pass — including zero-allocation 1000-frame clean and membership-changing camera sweeps, actor bounds/decision allocation and 300-frame rejected-actor continuity/parity checks, toggle/zone-switch cases and frame-stat/helper arithmetic — and run existing regression suites (`SelectionTests`, `RaycastTests`, `PhysicsTests`, `AssetLoadTests`, `AssetsTests`, `GameplayStateTests`, `ZoneTests`) confirming picking, selection, collisions, undo, asset residency and saved data are unchanged; fix any regressions without changing unrelated rules (depends T011, T017, T023).
- [ ] T025 Validate the complete manual quickstart: `specs/113-camera-frustum-culling/quickstart.md` §2 static comparison and boundary tests, §3 actor continuity (limb/hair/outline, 300 rejected frames, re-entry), §4 diagnostics/comparison (same-frame stats, no static uploads on unchanged membership, disable restores, visual captures, SC-001–SC-006); record comparative frame times on the same machine with the 60 fps pacing sleep excluded from frame time (depends T024).
- [X] T026 [P] Update documentation for the new modules and the reinstated feature: list `world/ActorBounds.fs`, `world/Culling.fs` and `state/FrameStats.fs` in `docs/PROJECT_STRUCTURE.md` at their compile positions, and refresh the stale "frustum culling tried and reverted" notes in `docs/RENDER_PERFORMANCE.md`/`docs/RENDERING_NOTES.md` to point to `specs/113-camera-frustum-culling` (depends T024).

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup completion — BLOCKS all user stories (`Gltf` bounds, `Camera` frustum, `ActorBounds`/`Culling` pure math + compile order).
- **User Story 1 (Phase 3)**: Depends on Foundational (Phase 2).
- **User Story 2 (Phase 4)**: Depends on Foundational + US1's `GameplayScreen` frustum wiring (T010) because actor decisions share the frame's frustum; otherwise independent of US1.
- **User Story 3 (Phase 5)**: Depends on Foundational + US1 (batch counts) + US2 (actor gating/counts) because FR-008 reports both categories and the toggle governs both.
- **Polish (Phase 6)**: Depends on all story phases.

### User Story Dependencies

- **User Story 1 (P1, MVP)**: Can start after Foundational; no dependency on US2/US3.
- **User Story 2 (P1)**: Can start after Foundational; integrates with T010 (frustum wiring) but is independently testable via actor bounds/decision/upload-draw tests.
- **User Story 3 (P2)**: Can start after US1/US2 complete; adds the toggle, timing and readout on top of the visibility decisions.

### Within Each User Story

- Tests (where included) are written first and expected to fail before the implementation tasks; do not weaken them to pass.
- Bounds/data changes precede filtering/submission, which precede validation tasks.
- Story complete and independent before moving to the next priority where possible.

### Parallel Opportunities

- T002, T003, T004 are sequential (T003 uses T002; T004 uses both).
- US1 tests T005, T006, T007 touch different files and can run in parallel once T004 completes: T006 only registers `CullingTests.fs` in `test/Sugoi.Tests.fsproj`; do not parallelise edits to the same `.fs` or `.fsproj`.
- US2 tests T012 and T013 touch different files and can run in parallel; T014 and T015 touch different files and can run in parallel after T004.
- US3 implementation T020, T021 and T022 touch different files (`screen/GameplayScreen.fs`, `editor/MiscPanel.fs`, `Shell.fs`) and can run in parallel after T019.
- Polish T025 and T026 are independent after T024.

---

## Parallel Example: User Story 1

```bash
# After Foundational completes, write the independent test surfaces together:
Task: "Extend CameraTests/GltfTests with frustum and bounds-transform tests"
Task: "Create CullingTests.fs for static decisions and register it"
Task: "Update EnvironmentBatchTests.fs with filtered gather, membership reuse and 400-part fixture cases"
```

## Parallel Example: User Story 3

```bash
# After FrameStats/state fields exist:
Task: "Wire the toggle and FrameStats assembly into screen/GameplayScreen.fs"
Task: "Add the checkbox and cached readout to editor/MiscPanel.fs"
Task: "Finalize CPU frame time/FPS pairing in Shell.fs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup (T001).
2. Complete Phase 2: Foundational (T002–T004).
3. Complete Phase 3: User Story 1 (T005–T011) — static environment parts/props cull with reuse, invalidation and grouping preserved.
4. **STOP and VALIDATE**: Run US1 headless tests and quickstart static checks. This is the MVP.

### Incremental Delivery

1. Foundation → bounds/frustum/decision modules compile, baseline unchanged.
2. US1 → static culling works with the 400-part fixture, membership reuse and edits.
3. US2 → actor pose bounds/culling, GPU upload/draw skipping, continuous simulation and current-pose re-entry.
4. US3 → editor toggle, last-completed-frame statistics and timing pairing, session-only/persistence guarantees.
5. Polish → full suite, manual quickstart/captures and docs.

### Parallel Team Strategy

The shared files (`world/ActorBounds.fs`, `world/Culling.fs`, `world/EnvironmentBatch.fs`, `screen/GameplayScreen.fs`, `state/GameplayState.fs`, `Sugoi.fsproj`) limit parallel coding. After Phase 2, one implementer can take US1 tests/implementation while a second prepares US2 actor-bound tests/`ActorRender` changes; US3 waits until US1/US2 APIs and counts exist, then its screen/panel/Shell tasks proceed in parallel.

---

## Notes

- `[P]` tasks assume different files; never parallelise edits to the same file (especially `.fsproj` compile lists and shared test fixtures).
- Run headless tests with `DOTNET_ROLL_FORWARD=Major` where the host lacks the .NET 10 runtime.
- The culling toggle is session-only and defaults to enabled; no project/scenario/manifest field is added, and authored data must remain unchanged.
- Actor CPU simulation (animation clocks, pose blending, morphs, sway) continues while rejected; only GPU bone-palette/morph uploads and surface/outline draws are skipped.
- Statistics must always come from one completed gameplay frame: counts/draws/triangles from `renderScene`, CPU work/time paired by `Shell` at the next frame start before the panel draws; sky/overlay/UI draws are excluded.
- No new dependencies, shaders or native components are introduced; `world/ActorBounds.fs` and `world/Culling.fs` must compile after `world/Actor.fs`, and `state/FrameStats.fs` before `state/EditorState.fs`.
