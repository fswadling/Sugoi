# Tasks: Alpha transparency for static materials

**Input**: Design documents from `specs/116-transparent-materials/`

**Prerequisites**: `plan.md` (required), `spec.md` (required for user stories), `research.md`, `data-model.md`, `contracts/`

**Tests**: Required by the spec's acceptance criteria and SC-006, and exercised by `quickstart.md`; headless xUnit tasks are included in each story.

**Organization**: Tasks are grouped by user story so each priority slice can be implemented and validated independently.

**Format**: `- [ ] [ID] [P?] [Story?] Description with file paths`

- **[P]**: Can run in parallel (different files, no dependency on incomplete tasks)
- **[Story]**: `[US1]`–`[US4]` for user-story phases only; setup/foundational/polish tasks carry no story label
- Exact project-relative file paths are included in every task description

## Path Conventions

- Single project: F# sources in `core/`, `render/`, `world/`, `screen/`, `shaders/`; tests in `test/`; design docs in `specs/116-transparent-materials/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Capture the pre-change reference and prepare the shared fixtures used by all stories.

- [ ] T001 [P] Record the pre-change baseline from `specs/116-transparent-materials/quickstart.md`: opaque-only draw calls, submitted triangles, fixed-camera captures, and Midori School frame time on the reference desktop; write it to `specs/116-transparent-materials/baseline.md` (SC-004, SC-005).

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Shared alpha data, classification, pipeline/shader state, submesh bounds and batch storage that every user story uses.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 [P] In `core/Gltf.fs`, add `Gltf.AlphaMode = Opaque | Mask | Blend`, add `AlphaMode` and `AlphaCutoff` to `Gltf.Material`, and parse `alphaMode` (default `Opaque`, `OPAQUE`/`MASK`/`BLEND`, unknown raises a `gltf:` error) and `alphaCutoff` (default `0.5f`) per `specs/116-transparent-materials/contracts/material-alpha.md` §1.
- [X] T003 [P] In `core/TextureCompression.fs`, add `AlphaClass = AlphaOpaque | AlphaBinary | AlphaPartial`, pure `analyzeAlpha`, `PreparedTexture.Alpha`, and cache header v3 (version 3, byte 10 alpha code, byte 11 reserved 0) read/write/validation per `specs/116-transparent-materials/contracts/material-alpha.md` §2–§3.
- [X] T004 In `render/Texture.fs`, add `AlphaMode`/`AlphaCutoff` to `Texture.Material`, implement `effectiveAlphaMode` with the full classification table (clamped base-colour alpha, exact opaque, binary cutout exception), extend `makeMaterial` with `(alphaMode, alphaCutoff)`, and keep `defaultMaterial` `Opaque`/`0.5f`; depends on T002 and T003.
- [X] T005 [P] In `render/Gpu.fs`, refactor static pipeline creation into a shared private builder and add `StaticBlendPipeline` (depth test on, depth write off, `SrcAlpha`/`OneMinusSrcAlpha`/`Add`, cull none, MSAA unchanged), add it to the `Gpu` context, create it in `Gpu.create` and release it in `Gpu.destroy` per `specs/116-transparent-materials/contracts/static-rendering.md` §3.
- [X] T006 In `render/StaticMesh.fs`, write `uFactors = (metallic, roughness, AlphaCutoff, alphaModeCode)` using the existing 128-byte uniform layout per `specs/116-transparent-materials/contracts/static-rendering.md` §1; depends on T004.
- [X] T007 In `world/EnvironmentAsset.fs`, add `Bounds : Gltf.Bounds` to `LoadedSubmesh`; in `world/Assets.fs`, fill submesh bounds at load, resolve the albedo `PreparedTexture.Alpha` with `Texture.effectiveAlphaMode` + parsed cutoff in `resolveMaterial`, and pass `Gltf.Opaque`/`0.5f` for actor materials per `specs/116-transparent-materials/contracts/material-alpha.md` §4 and `contracts/static-batch.md` §1; depends on T004 and T002/T003.
- [X] T008 In `world/EnvironmentBatch.fs`, add `TransparentInstance`, the separate `TransparentBuffer`/`TransparentItems`/`TransparentCount`/`TransparentDrawCalls`/`LastCameraPos`/`OpaqueUploadDirty`/`TransparentUploadDirty` state, per-submesh opaque/transparent registration/count/fill splitting, content-dirty opaque+transparent capacity pre-sizing, `reset`/`release`, and `upload` of only flagged buffers; extend `gather` in `world/EnvironmentBatch.fs` and `gatherStatic` in `world/Zone.fs` with `cameraPos` per `specs/116-transparent-materials/contracts/static-batch.md` §2–§4; depends on T005, T006 and T007.
- [X] T009 Update `test/TestSupport.fs` to use a real opaque `Texture.Material` and submesh bounds from positions in `loadedSubmesh`/`residentAssetFromModel` (never `Unchecked.defaultof`), and update every existing `gatherStatic` call site in `test/EnvironmentBatchTests.fs` (and any other test call sites) to pass a camera position per `specs/116-transparent-materials/contracts/static-batch.md` §6; depends on T007 and T008.
- [X] T010 In `screen/GameplayScreen.fs`, pass `state.Camera.Position` to `Zone.gatherStatic` so the project compiles with the new signature; depends on T008 and T009.

**Checkpoint**: Foundation complete — alpha data/classification, blend pipeline, submesh bounds and transparent batch storage compile and existing tests still pass.

---

## Phase 3: User Story 1 - See through glass panes (Priority: P1) 🎯 MVP

**Goal**: Midori School's factor-alpha and texture-alpha glass panes render translucent, showing the scene behind them while opaque materials remain unchanged.

**Independent Test**: Load Midori School, view `glass01_1.001`, `Classroom window glass`, `glass01` and `window01` panes; confirm the scene behind is visible through them while an adjacent opaque wall is solid. Headless tests confirm transparent split, alpha classification and cache round-trip.

### Tests for User Story 1 ⚠️

- [X] T011 [P] [US1] In `test/GltfTests.fs`, add parsing tests for absent `alphaMode` (default `Opaque`), `"BLEND"` → `Blend`, and `baseColorFactor` alpha preservation per `specs/116-transparent-materials/contracts/material-alpha.md` §1.
- [X] T012 [P] [US1] In `test/TextureCompressionTests.fs`, add `analyzeAlpha` tests for all-255 (`AlphaOpaque`) and any 1–254 (`AlphaPartial`), `PreparedTexture.Alpha` cache round-trip, and `Texture.effectiveAlphaMode` cases for factor-alpha/texture-alpha glass (`Blend`) and fully opaque glass/material (`Opaque`) per `specs/116-transparent-materials/contracts/material-alpha.md` §2–§4.
- [X] T013 [P] [US1] In `test/EnvironmentBatchTests.fs`, add tests that blended submeshes are excluded from opaque `Counts`, `InstanceCount` and opaque draw calls, that `TransparentCount`, `TransparentDrawCalls` and `SubmittedTriangles` include them, and that a part with a mixed opaque+blended submesh range splits per primitive per `specs/116-transparent-materials/contracts/static-batch.md` §2–§6.

### Implementation for User Story 1

- [X] T014 [P] [US1] Update `shaders/static.frag` to sample albedo as `vec4`, compute `alpha = sampled.a * uBaseColor.a`, and output alpha `alpha` for mode `Blend` (`uFactors.w > 1.5`) and `1.0` otherwise (opaque output remains unchanged); rebuild `shaders/static.frag.spv` with `glslc shaders/static.frag -o shaders/static.frag.spv` per `specs/116-transparent-materials/contracts/static-rendering.md` §2.
- [X] T015 [US1] In `world/EnvironmentBatch.fs`, implement `renderTransparent` (bind the blend pipeline, push `viewProj`, draw transparent items through `StaticMesh.drawInstanced` with the transparent buffer binding) and include transparent draws/triangles in `DrawCalls`/`SubmittedTriangles`; make `render` skip zero-count blended slots per `specs/116-transparent-materials/contracts/static-batch.md` §4 and `contracts/static-rendering.md` §4–§5; depends on T011–T013 and T008.
- [X] T016 [US1] In `screen/GameplayScreen.fs`, call `EnvironmentBatch.renderTransparent` with `shared.Gpu.StaticBlendPipeline` after the actor loop and before the gizmo/UI drawing per `specs/116-transparent-materials/contracts/static-rendering.md` §4; depends on T015.

**Checkpoint**: US1 is independently functional — glass draws with blended alpha and opaque scenes are unchanged.

---

## Phase 4: User Story 2 - Overlapping transparent surfaces layer correctly (Priority: P1)

**Goal**: Blended panes composite back-to-front, update order with camera movement, respect opaque occlusion/actors, and merge same-submesh runs without touching opaque work.

**Independent Test**: View two separated transparent panes with an actor and walls; orbit/pass between panes and confirm back-to-front ordering, no popping, opaque walls hiding glass, actors visible/occluding correctly. Headless tests verify sort order, camera reordering and culling/layer exclusion.

### Tests for User Story 2

- [X] T017 [US2] In `test/EnvironmentBatchTests.fs`, add tests for `sortTransparent` (far-to-near by squared camera distance, stable ties, returns true only on swap), gather ordering for two separated transparent instances and reversal when the camera moves to the other side, camera movement with no transparent returning false, camera-only reorder not touching opaque staging/upload flags, run merging for consecutive same-slot items, and exclusion of frustum-culled/hidden-layer transparent instances per `specs/116-transparent-materials/contracts/static-batch.md` §3–§6.

### Implementation for User Story 2

- [X] T018 [US2] In `world/EnvironmentBatch.fs`, implement `sortTransparent` as an in-place stable insertion sort by descending `Vector3.DistanceSquared(cameraPos, Center)`, sort rebuilt items and camera-moved items, rewrite only transparent staging when order changes, set `TransparentUploadDirty` accordingly, count `TransparentDrawCalls` as equal-slot runs, and have `renderTransparent` draw sorted consecutive same-slot runs with per-run binding offsets per `specs/116-transparent-materials/contracts/static-batch.md` §3–§4; depends on T017.

**Checkpoint**: US2 works on top of US1 — ordering is correct under camera motion and opaque-only camera sweeps remain free.

---

## Phase 5: User Story 3 - Authored opacity is trusted (Priority: P2)

**Goal**: Cutout materials are crisp and depth-correct; fully opaque `BLEND`-marked materials stay opaque; near-opaque partial alpha blends at its authored value; malformed declarations fail loudly.

**Independent Test**: View `corridor_wall02_1*`, `wall02_1`, `window01_1*` (solid, no glass bleed), `fence01_1`, `fence01_1_net`, `glass01_2.001`, `glass01_1.004` (crisp cutouts), `glass02` (~98% alpha blending) and opaque glass-named materials (solid); corrupt an `alphaMode` string and confirm an actionable load diagnostic. Headless tests cover the full classification table, binary alpha and cache invalidation.

### Tests for User Story 3

- [X] T019 [US3] In `test/GltfTests.fs`, add tests for `"MASK"` parsing, `alphaCutoff` default `0.5` and explicit values, and unknown `alphaMode` raising a message containing the material/value per `specs/116-transparent-materials/contracts/material-alpha.md` §1; depends on T011 (same test file).
- [X] T020 [US3] In `test/TextureCompressionTests.fs`, add `analyzeAlpha` binary cases (mixed 0/255, all 0, all 255) and the full `effectiveAlphaMode` table (declared `Opaque`/`Mask`, `Blend` + factor `< 1`, `Blend` + factor 1 or >1 saturated + absent/`AlphaOpaque` → `Opaque`, `AlphaBinary` → `Mask`, `AlphaPartial` including 250–251 → `Blend`), plus invalid alpha-code cache rejection per `specs/116-transparent-materials/contracts/material-alpha.md` §2–§4; depends on T012 (same test file).
- [X] T021 [P] [US3] In `test/TextureCacheCleanupTests.fs`, add/adjust tests that a v2 header and an invalid alpha-code v3 header are treated as malformed/stale and deleted, while a valid v3 entry survives cleanup per `specs/116-transparent-materials/contracts/material-alpha.md` §3.
- [X] T022 [US3] In `test/EnvironmentBatchTests.fs`, add tests that `Mask` and `Opaque` submeshes stay in opaque groups with depth-writing counts, only `Blend` submeshes enter the transparent list, and opaque-marked-as-`BLEND` materials are not drawn in the transparent pass per `specs/116-transparent-materials/contracts/material-alpha.md` §4 and `contracts/static-batch.md` §1–§2; depends on T013 and T017 (same test file).

### Implementation for User Story 3

- [X] T023 [US3] Update `shaders/static.frag` to discard when `alphaMode == Mask` (`uFactors.w` in `(0.5, 1.5)`) and `alpha < uFactors.z` (cutoff), keeping `Mask` output alpha `1.0`; rebuild `shaders/static.frag.spv` with `glslc shaders/static.frag -o shaders/static.frag.spv` per `specs/116-transparent-materials/contracts/static-rendering.md` §2; depends on T014 (same shader file).
- [X] T024 [US3] Finalize malformed-alpha diagnostics and effective classification wiring: ensure `core/Gltf.fs` names the source path, material index/name and value for unsupported `alphaMode`, and `world/Assets.fs` applies `effectiveAlphaMode` + `m.AlphaCutoff` for all declared modes without name-based guessing per `specs/116-transparent-materials/contracts/material-alpha.md` §1 and §4; add an assertion in `test/AssetsTests.fs` that `AssetLoad.decodeEnvironment` returns `LoadFailed` with the asset id and a message naming the unsupported material/value; depends on T002 and T007.

**Checkpoint**: US3 behaviours are independently verifiable on Midori School and headless tests; cutouts and mislabeled opaque materials behave correctly.

---

## Phase 6: User Story 4 - No cost or regression for existing scenes (Priority: P3)

**Goal**: Opaque-only scenes are unchanged; clean fixed-camera frames do no rebuild/upload/allocation; camera motion reorders only transparent instances; stats include transparency and transitions leave no stale state.

**Independent Test**: Compare an opaque-only scene with the T001 baseline; run 1000 clean frames and camera sweeps while asserting return values/flags/allocations; verify Midori School frame time within 5% and no per-frame allocation. Headless tests cover the contracts.

### Tests for User Story 4

- [X] T025 [P] [US4] In `test/EnvironmentBatchTests.fs`, add tests for opaque-only scene draw calls/triangles matching the pre-change baseline, 1000 clean fixed-camera gathers returning false and allocating nothing (with and without transparent instances), camera sweep over a transparent scene reordering only transparent items and never setting `OpaqueUploadDirty`, transparent runs/stats included in `DrawCalls`/`SubmittedTriangles`, and `reset`/zone-switch plus asset release/reload/eviction clearing transparent state with no stale instances per `specs/116-transparent-materials/contracts/static-batch.md` §3–§6.

### Implementation for User Story 4

- [X] T026 [US4] Verify and adjust `world/EnvironmentBatch.fs` and `screen/GameplayScreen.fs` so `renderTransparent` early-returns before any pipeline/uniform work when `TransparentCount = 0`, `upload` only touches flagged buffers, opaque staging/buffers are untouched by camera-only moves, and `FrameStats.DrawCalls`/`SubmittedTriangles` equal `batch.DrawCalls`/`batch.SubmittedTriangles` plus actor contributions per `specs/116-transparent-materials/contracts/static-rendering.md` §5 and `contracts/static-batch.md` §3–§4.
- [ ] T027 [US4] Run the performance/regression checks in `specs/116-transparent-materials/quickstart.md` §4 against `specs/116-transparent-materials/baseline.md` (opaque-only draw calls/triangles/pixels, clean-frame behaviour, Midori School frame time within 5% on the same machine, steady-state allocation) and record results in `specs/116-transparent-materials/verification.md`.

**Checkpoint**: Non-regression and performance acceptance criteria are verified with evidence.

---

## Final Phase: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, full validation and clean-up across stories.

- [X] T028 [P] Document the transparency modes, blend pipeline, sorting/upload behaviour and texture cache v3 change in `docs/RENDERING_NOTES.md` and `docs/RENDER_PERFORMANCE.md` as appropriate (contracts in `specs/116-transparent-materials/contracts/` remain the detailed reference).
- [X] T029 [P] Run `dotnet build` and the full `dotnet test test/Sugoi.Tests.fsproj` suite plus the quickstart headless filter; fix any compile/test diagnostics and confirm `specs/116-transparent-materials/checklists/requirements.md` remains green.
- [ ] T030 Run the manual Midori School visual validation in `specs/116-transparent-materials/quickstart.md` §3 and §5 (factor/texture glass, layered panes, actors/walls, cutouts, near-opaque, opaque glass names, editor/play/layer transitions including reload/re-enter, stats, cache upgrade, MSAA edges, colour/opacity matching, and unchanged actor/UI rendering) and record pass/fail evidence in `specs/116-transparent-materials/verification.md`.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: T001 can start immediately.
- **Foundational (Phase 2)**: T002–T010 — blocks all user stories. Within it:
  - T002, T003, T005 are parallel (`core/Gltf.fs`, `core/TextureCompression.fs`, `render/Gpu.fs`).
  - T004 depends on T002/T003; T006 depends on T004; T007 depends on T004/T002/T003; T008 depends on T005/T006/T007; T009 depends on T007/T008; T010 depends on T008/T009.
- **User Stories (Phase 3–6)**: All depend on Foundational completion.
  - US1 (T011–T016) is the MVP base; US2 (T017–T018) builds on the same batch file and US1 render path; US3 (T019–T024) modifies shader/diagnostics and classification verification, so its shader/test tasks sequence after the US1/US2 files they extend; US4 (T025–T027) verifies performance/regression contracts across the completed feature.
- **Polish (Final Phase)**: T028–T030 depend on all desired user stories being complete.

### User Story Dependencies

- **US1 (P1)**: After Foundational; no dependency on US2–US4. Delivers glass transparency.
- **US2 (P1)**: After Foundational and US1 (uses US1's transparent render path and `TransparentItems`). Delivers ordering/camera behaviour.
- **US3 (P2)**: After Foundational and US1 (T019/T020/T023 depend on T011/T012/T014); T022 also depends on US2's T017 because it extends `test/EnvironmentBatchTests.fs`. Its classification/diagnostic logic is otherwise independent of US2 sort work. Delivers cutout/mask and effective-opacity correctness.
- **US4 (P3)**: After Foundational + US1/US2 (verifies their performance/regression contracts); can begin test authoring alongside US2 once the batch API is stable. Delivers evidence for non-regression and stats.

### Within Each User Story

- Tests (T011–T013, T017, T019–T022, T025) are written first and expected to fail before the matching implementation tasks.
- Models/data before services: T002–T004 before T006–T008.
- Core batch/split before `renderTransparent` and screen integration: T008 before T015–T016; T018 before US4 validation.
- Story checkpoint ends each phase; validate independently before moving on.

### Parallel Opportunities

- Foundational: T002, T003, T005 (three different files) can be developed in parallel.
- US1: T011, T012, T013 (three test files) can run in parallel; T014 (shader) can proceed alongside T015 (batch render), while T016 depends on T015.
- US3: T019/T020/T022/T023 follow their stated T011/T012/T013/T017/T014 dependencies because they extend the same test/shader files; T021 has no US1/US2 test-file dependency and can run alongside earlier work after Foundational, and T024 (different files) can run alongside T023 once T014 is complete.
- Polish: T028 (docs) can run in parallel with T029 (build/test) once code is complete.

---

## Parallel Example: US1

```bash
# Launch US1 tests and independent shader work together:
Task: "Add BLEND/default glTF parse tests in test/GltfTests.fs"            # T011
Task: "Add analyzeAlpha/cache/classification tests in test/TextureCompressionTests.fs"  # T012
Task: "Add transparent split tests in test/EnvironmentBatchTests.fs"      # T013
Task: "Update static.frag blend alpha output and rebuild static.frag.spv" # T014
```

## Parallel Example: US3

```bash
# T021 is independent of the shared test files and can run alongside earlier story work:
Task: "Add v2/invalid alpha-code cleanup tests in test/TextureCacheCleanupTests.fs"  # T021

# T019/T020/T022 run after their stated dependencies (T011/T012/T013/T017):
Task: "Add MASK/cutoff/unknown alphaMode tests in test/GltfTests.fs"             # T019
Task: "Add binary alpha/full classification/cache validation tests in test/TextureCompressionTests.fs"  # T020
Task: "Add mask-stays-opaque batch tests in test/EnvironmentBatchTests.fs"       # T022
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup (record baseline).
2. Complete Phase 2: Foundational (data/classification/pipeline/batch storage/compile updates).
3. Complete Phase 3: US1 (blend alpha shader, basic transparent render, screen call).
4. **STOP and VALIDATE**: run T011–T013, verify Midori glass panes are see-through and opaque scenes are unchanged.
5. Demo/commit the MVP before adding ordering/cutout/performance verification.

### Incremental Delivery

1. Setup + Foundational → foundation ready.
2. Add US1 → see-through glass → validate independently (MVP).
3. Add US2 → correct overlapping ordering and camera behaviour → validate independently.
4. Add US3 → cutouts and effective-opacity correctness → validate independently.
5. Add US4 → performance/non-regression evidence → validate independently.
6. Polish → docs, full test suite, manual Midori School validation.

### Parallel Team Strategy

With multiple developers:

1. Team completes Setup + Foundational together; T002/T003/T005 can run in parallel.
2. Once Foundational is done:
   - Developer A: US1 (glass transparency MVP)
   - Developer B: US3 (cutout/classification correctness; co-ordinate shader edits with US1)
   - Developer C: US4 test authoring after US1/US2 API stabilizes; US2 follows US1 in the batch file.
3. Stories integrate and validate independently at each checkpoint.

---

## Notes

- `[P]` tasks touch different files and have no dependency on incomplete tasks; tasks sharing a file across stories are sequenced by explicit dependencies even when marked `[P]` relative to same-phase tasks.
- `[Story]` labels map tasks to `spec.md` user stories for traceability.
- Shader edits require `glslc`; the compiled `.spv` is committed and copied by the existing MSBuild target.
- Current existing `gatherStatic` call sites must all pass a camera position after T008; `Vector3.Zero` is suitable where ordering is not under test.
- Never use `Unchecked.defaultof<Texture.Material>` in new fixtures; use a real opaque material so alpha classification is well-defined.
- Keep `FrameStats` fields unchanged; totals already flow from `EnvironmentBatch.DrawCalls`/`SubmittedTriangles` plus actor contributions.
- Commit after each coherent task group; stop at each checkpoint to validate the story independently.
