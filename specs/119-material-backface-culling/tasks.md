# Tasks: Per-material backface culling

**Input**: Design documents from `/specs/119-material-backface-culling/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/material-facing.md, contracts/school-rollout.md, quickstart.md

**Tests**: Included because the feature specification requires testable validation (FR-009, SC-001–SC-004) and `research.md` D9 defines headless parser/material/batch coverage plus interactive validation.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing. This is a single F# project; paths are repo-root-relative unless noted.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: Which user story this task belongs to (`US1`, `US2`, `US3`)
- Include exact file paths in descriptions

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the starting point before changing the static material/render path.

- [X] T001 Run the baseline build and test suite with `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj` and confirm all tests pass before feature changes

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add the shared data fields and GPU pipeline variants that every user story builds on.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 [P] Add `DoubleSided : bool` to `Gltf.Material` and construct it as `false` in the material parser in `core/Gltf.fs`
- [X] T003 [P] Add `DoubleSided : bool` to `Texture.Material`, `Texture.makeMaterial` and `Texture.defaultMaterial` (default `false`) in `render/Texture.fs`, and update the call sites in `world/Assets.fs` to pass `false` initially
- [X] T004 [P] Update the `Texture.Material` and `Gltf.Material` record literals with `DoubleSided = false` in `test/TestSupport.fs` and `test/TextureCompressionTests.fs`
- [X] T005 [P] Add `CullPipelines` and `StaticPipelineSet` types with opaque/blended no-cull, back-cull and front-cull static pipeline variants in `render/Gpu.fs`; add `StaticPipelines : StaticPipelineSet` to the `Gpu` record, create and destroy all six in `Gpu.create`/`Gpu.destroy`, and temporarily point `screen/GameplayScreen.fs` at the `Opaque.DoubleSided`/`Blend.DoubleSided` variants in `shared.Gpu.StaticPipelines` so existing rendering is unchanged

**Checkpoint**: Foundation ready — the project builds, existing behaviour is unchanged, and user stories can begin.

---

## Phase 3: User Story 1 - Control which faces players see (Priority: P1) 🎯 MVP

**Goal**: Honour per-material `doubleSided`, default to single-sided, fail loudly on malformed declarations, and preserve authored facing for normal, mirrored, twice-mirrored and collapsed placements.

**Independent Test**: View adjacent single-sided and double-sided panels from front and behind in editor and play (quickstart sections 2–4); load a malformed asset and verify the diagnostic and neighbouring asset usability; place normal, mirrored, twice-mirrored and collapsed solids.

### Tests for User Story 1

> **NOTE: Write these tests FIRST, ensure they FAIL before implementation.**

- [X] T006 [P] [US1] Add `doubleSided` parser tests in `test/GltfTests.fs`: absent defaults to `false`, explicit `true`/`false` parse, and non-boolean values (string, number, null) fail with the path, material index, material name and raw value
- [X] T007 [P] [US1] Add material-load tests in `test/AssetsTests.fs`: a malformed `doubleSided` fails only its asset with the asset id and material identity, a valid neighbour still loads, an unassigned/default material is single-sided, and `Gltf.Material.DoubleSided` reaches `Texture.Material`
- [X] T008 [P] [US1] Add facing-classification and grouping tests in `test/EnvironmentBatchTests.fs`: positive determinant is normal, negative is mirrored, mirrored parent plus mirrored child cancels, collapsed placement is isolated, a single-sided material splits normal/mirrored groups while a double-sided material stays one group, and a mirrored instance does not change sibling facing or visibility

### Implementation for User Story 1

- [X] T009 [US1] Implement strict optional `doubleSided` parsing in `core/Gltf.fs`: JSON `True`/`False`/absent only; otherwise `failwithf` naming the glTF path, material index, material name and raw value
- [X] T010 [US1] Pass `m.DoubleSided` into `Texture.makeMaterial` in `world/Assets.fs` and keep `Texture.defaultMaterial` single-sided in `render/Texture.fs`
- [X] T011 [US1] Implement determinant facing classification and a `DrawGroup` registry keyed by `(VertexBuffer, mirrored)` in `world/EnvironmentBatch.fs`; update `registerMap`, `slotFor`, `countRetained`, `fillEntity` and transparent slot assignment, registering both facing groups for single-sided materials and holding `world.GetDeterminant() < 0.0f` as the mirrored test
- [X] T012 [US1] Update `EnvironmentBatch.render` and `renderTransparent` in `world/EnvironmentBatch.fs` to take `Gpu.StaticPipelineSet`, select the opaque/blend and cull pipeline per group/run, bind only when the pipeline changes, and pass `shared.Gpu.StaticPipelines` from `screen/GameplayScreen.fs`
- [ ] T013 [US1] Run the US1 tests and quickstart sections 2–4 in `specs/119-material-backface-culling/quickstart.md`; if the front panel is culled, flip the shared static `FrontFace` convention in `render/Gpu.fs` and re-verify the back and mirrored cases

**Checkpoint**: US1 is functional: sidedness, defaults, malformed failure and mirrored placements work independently.

---

## Phase 4: User Story 2 - Preserve rooms during exploration (Priority: P1)

**Goal**: Keep opaque, cutout and blended appearances, transparent ordering, layer streaming/reload and picking/collision correct while sidedness applies.

**Independent Test**: Traverse a small room with solid, cutout and blended panes from both sides; hide, restore, unload and reload the room; pick and collide with a single-sided surface from both sides; confirm actor rendering and editor interface behaviour are unchanged (quickstart sections 5–6).

### Tests for User Story 2

- [X] T014 [P] [US2] Add transparent split-facing ordering tests in `test/EnvironmentBatchTests.fs`: single-sided blended normal and mirrored instances retain back-to-front order, consecutive runs draw with the correct pipeline, and draw counts match the runs
- [X] T015 [P] [US2] Add a both-sides picking regression test in `test/ViewportTests.fs`: a single-sided surface is selectable from its authored front and hidden back with the same geometry hit as before

### Implementation for User Story 2

- [X] T016 [US2] Fix any transparent ordering, run counting or pipeline-switch issue exposed by T014 in `world/EnvironmentBatch.fs`, ensuring `TransparentDrawCalls` and sorted item order remain correct for split facing groups
- [ ] T017 [US2] Run quickstart sections 5–6 in `specs/119-material-backface-culling/quickstart.md`: verify opaque/cutout/blend appearance, transparent order, layer visibility and two unload/reload cycles, picking/collision equivalence, and unchanged actor rendering and editor interface behaviour; correct any defect in `world/EnvironmentBatch.fs` without changing `editor/Viewport.fs`, `editor/Raycast.fs` or `physics/Physics.fs` behaviour

**Checkpoint**: US2 is functional: rooms retain intended appearance and interaction while sidedness is honoured.

---

## Phase 5: User Story 3 - Reduce work in Midori School (Priority: P2)

**Goal**: Account for all 409 audited school material entries, propose and sign off the approved single-sided set, update maintained Blender sources, re-export the eight school assets, and produce rejection/timing evidence.

**Independent Test**: Compare matched views and timing before and after the approved asset changes, with the same loaded rooms, camera positions, lighting and display settings (quickstart sections 7–8).

### Tests and Audit for User Story 3

- [X] T018 [P] [US3] Reconcile `specs/119-material-backface-culling/material-audit.csv` against the current eight school exports in `assets/environments/` by asset and material name, create `specs/119-material-backface-culling/school-decisions.csv` with the `contracts/school-rollout.md` schema, and record all 409 entries with the 57 mixed-use and 230 other review entries marked `keep-double-sided`
- [ ] T019 [US3] Review each of the 122 candidates in `specs/119-material-backface-culling/school-decisions.csv` for opaque, closed, consistently outward-facing geometry and accessible views; record `AffectedObjects`, `Disposition` and `Reason` for every candidate
- [ ] T020 [US3] Present the proposed approved set from `specs/119-material-backface-culling/school-decisions.csv` to the author and record the signed-off approved list and date in `specs/119-material-backface-culling/school-signoff.md` before changing any source or export

### Implementation for User Story 3

- [ ] T021 [US3] Set `use_backface_culling` only for approved materials in the maintained Blender sources (`~/Models/midori school/Midori School.blend`, `~/Models/SchoolPool/MidoriPool.blend`, `~/Models/SchoolLayout/Blender/*.blend`, `~/Models/Classroom/Classroom.blend`, `~/Models/gymnasium/Gymnasium.blend`), and record each approved material's `Source` path in `specs/119-material-backface-culling/school-decisions.csv`
- [ ] T022 [US3] Re-export the eight school assets (MidoriSchool, MidoriPool, Classroom, Infirmary, ArtRoom, SchoolRestrooms, SchoolLibrary, Gymnasium) under `assets/environments/`, confirm approved materials are `doubleSided: false` and all others remain `true`, confirm geometry/textures/placement/streaming are unchanged, and record each approved material's `Export` path in `specs/119-material-backface-culling/school-decisions.csv` (leaving `VerifiedAfterExport` false until T023)
- [ ] T023 [US3] Reopen the Midori School scenario after the fresh export and verify the base school and all seven streamed layers for two unload/reload cycles (no missing surfaces, preserved transparency order, unchanged picking/collision, non-school omitted-sidedness prop); set `VerifiedAfterExport` in `specs/119-material-backface-culling/school-decisions.csv`, and record the result in `specs/119-material-backface-culling/validation.md`
- [ ] T024 [US3] Run the controlled back-face rejection check and matched timing comparison (library, gym and courtyard; three warmed runs per configuration, median and p95, draw/instance counts) between the original and updated exports, and record submitted-triangle versus rejected-face evidence and results in `specs/119-material-backface-culling/validation.md`
- [ ] T025 [US3] Report any deferred or ambiguous audit entries in `specs/119-material-backface-culling/validation.md` and verify zero material changes occurred outside the approved set in `specs/119-material-backface-culling/school-decisions.csv`

**Checkpoint**: US3 is functional: the approved school rollout is signed off, exported, verified and evidenced.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, non-school regression review and final validation.

- [X] T026 [P] Update `docs/RENDERING_NOTES.md` with the per-material sidedness rules: strict `doubleSided` parsing, no-cull/back-cull/front-cull static variants, determinant-based mirror handling, `(submesh, mirrored)` draw grouping and the submitted-versus-rejected reporting distinction
- [X] T027 [P] Audit non-school glTF assets under `assets/` for omitted `doubleSided` declarations and review for visible regressions; record findings in `specs/119-material-backface-culling/validation.md`
- [X] T028 Run the full automated test suite (`DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`) and a Release build (`DOTNET_ROLL_FORWARD=Major dotnet build -c Release`) of `Sugoi.fsproj`, including the `EnvironmentBatchTests` allocation check, and fix failures caused by this feature
- [ ] T029 Complete the end-to-end validation guide in `specs/119-material-backface-culling/quickstart.md` and confirm FR-001–FR-009 and SC-001–SC-004 evidence, including unchanged actor rendering and editor interface behaviour, is recorded in `specs/119-material-backface-culling/validation.md`

---

## Dependencies & Execution Order

### Phase Dependencies

- **Phase 1 (Setup)**: No dependencies — start immediately.
- **Phase 2 (Foundational)**: Depends on Phase 1 — **BLOCKS all user stories**.
- **Phase 3 (US1)**: Depends on Phase 2 — no dependency on later stories.
- **Phase 4 (US2)**: Depends on Phase 3's runtime renderer (T011–T012); its tests and validation extend US1.
- **Phase 5 (US3)**: Depends on US1's runtime engine for post-export verification; audit preparation (T018–T019) can begin in parallel with US1/US2 after Phase 2 if desired.
- **Phase 6 (Polish)**: Depends on all desired user stories being complete.

### User Story Dependencies

- **User Story 1 (P1)**: Starts after Phase 2 — independent MVP.
- **User Story 2 (P1)**: Starts after US1 renderer exists — integrates with US1 but is independently testable via quickstart sections 5–6.
- **User Story 3 (P2)**: Starts audit work after Phase 2; source/export changes depend on author sign-off (T020) and US1's renderer for verification.

### Within Each User Story

- Tests are written first and must fail before implementation.
- Foundational fields/pipelines precede parser, plumbing and batch changes.
- Batch grouping precedes pipeline selection and render wiring.
- US3: audit reconciliation → candidate review → author sign-off → Blender source edit → export → reload/timing verification.

### Parallel Opportunities

- Foundational: T002, T003, T004 and T005 touch disjoint files and can run together.
- US1 tests: T006, T007 and T008 touch different test files and can run together.
- US2 tests: T014 and T015 touch different test files and can run together.
- US3 audit T018 can start after Phase 2 alongside US1 work; T019 follows T018.
- Polish: T026 and T027 touch different files and can run together.

---

## Parallel Example: User Story 1

```bash
# Launch US1 tests together (different files):
Task: "Add doubleSided parser tests in test/GltfTests.fs"
Task: "Add material-load tests in test/AssetsTests.fs"
Task: "Add facing-classification and grouping tests in test/EnvironmentBatchTests.fs"
```

## Parallel Example: Foundational Phase

```bash
Task: "Add DoubleSided to Gltf.Material in core/Gltf.fs"
Task: "Add DoubleSided to Texture.Material in render/Texture.fs"
Task: "Update material literals in test/TestSupport.fs and test/TextureCompressionTests.fs"
Task: "Add StaticPipelineSet variants in render/Gpu.fs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (T001) and Phase 2 (T002–T005).
2. Complete Phase 3 (T006–T013): US1 tests, parser, material plumbing, batch grouping and pipeline selection.
3. **STOP and VALIDATE**: Run US1 tests and quickstart sections 2–4.
4. Deliver the per-material facing MVP.

### Incremental Delivery

1. Foundation + US1 → per-material sidedness and mirrored handling working.
2. Add US2 → preserve rooms, transparency ordering, streaming/reload and picking/collision.
3. Add US3 → signed-off school rollout and rejection/timing evidence.
4. Polish → docs, non-school review and final full validation.

---

## Notes

- [P] tasks touch different files and have no dependency on incomplete work.
- Test tasks must be written and fail before their implementation tasks.
- All runtime changes stay in `core/Gltf.fs`, `render/Texture.fs`, `render/Gpu.fs`, `world/Assets.fs`, `world/EnvironmentBatch.fs` and `screen/GameplayScreen.fs`; no new F# modules or `.fsproj` compile entries are needed.
- Malformed `doubleSided` must fail loudly; never silently coerce or fall back.
- Keep `SubmittedTriangles` literal; prove rejection through controlled views and record matched timing evidence.

---

## Phase 7: Convergence

- [ ] T030 Review the 122 candidate rows in `specs/119-material-backface-culling/school-decisions.csv` against current geometry (opaque, closed, consistently outward-facing) and accessible views, and record `Disposition`, `AffectedObjects` and `Reason` for every candidate per FR-006, SC-002 (partial)
- [ ] T031 Present the reviewed candidate set in `specs/119-material-backface-culling/school-decisions.csv` to the author, obtain sign-off, and create `specs/119-material-backface-culling/school-signoff.md` with the approved list and date before any source or export change per FR-006, FR-008 (missing)
- [ ] T032 Set `use_backface_culling` only for signed-off materials in the maintained Blender sources (`~/Models/midori school/Midori School.blend`, `~/Models/SchoolPool/MidoriPool.blend`, `~/Models/SchoolLayout/Blender/*.blend`, `~/Models/Classroom/Classroom.blend`, `~/Models/gymnasium/Gymnasium.blend`) and record each approved material's `Source` path in `specs/119-material-backface-culling/school-decisions.csv` per FR-008 (missing)
- [ ] T033 Re-export the eight school assets (MidoriSchool, MidoriPool, Classroom, Infirmary, ArtRoom, SchoolRestrooms, SchoolLibrary, Gymnasium) under `assets/environments/`, confirm approved materials are `doubleSided: false` and all others remain `true`, confirm geometry/textures/placement/streaming are unchanged, and record verified `Export` paths in `specs/119-material-backface-culling/school-decisions.csv` per FR-007, FR-008 (missing)
- [ ] T034 Reopen the Midori School scenario after the fresh export and verify the base school and all seven streamed layers through two unload/reload cycles (no unintended missing surfaces, preserved transparency order, unchanged picking/collision and non-school omitted-sidedness prop); set `VerifiedAfterExport` in `specs/119-material-backface-culling/school-decisions.csv`, report deferred/ambiguous entries and confirm zero unapproved changes in `specs/119-material-backface-culling/validation.md` per FR-008, SC-002, SC-003 (missing)
- [ ] T035 Execute the controlled back-face rejection view and matched timing comparison for library, gym and courtyard (three warmed runs per configuration, median/p95, draw/instance counts) and record rejected-versus-submitted evidence and any regression in `specs/119-material-backface-culling/validation.md` per FR-009, SC-004 (missing)
- [ ] T036 Run interactive quickstart sections 2–6 in `specs/119-material-backface-culling/quickstart.md` (front-panel winding, front/back and malformed visibility, mirrored/collapsed placements, opaque/cutout/blend appearance and transparent order, layer visibility and reload, actor/interface and picking/collision equivalence), fix any defect in `render/Gpu.fs`, `world/EnvironmentBatch.fs` or related source, and record results in `specs/119-material-backface-culling/validation.md` per FR-001, FR-003, FR-004, FR-005, SC-001, SC-003 (partial)
