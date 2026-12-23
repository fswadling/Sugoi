# Tasks: Larger Morph Libraries

**Input** — [Spec](spec.md), [plan](plan.md), [research](research.md), [data model](data-model.md), [contract](contracts/morph-library.md) and [quickstart](quickstart.md).

## Format and paths
Paths start at the Sugoi root. [P] tasks can overlap after their prerequisites. Write regression tests before changing the behaviour they cover. Keep real-device evidence distinct from device-free tests.

## Phase 1: Setup
- [X] T001 Record the baseline revision 227d614, original shader and assets/actors/Akane fixture identities, separate build locations and benchmark matrix in specs/107-larger-morph-libraries/benchmarks.md. Record the source locations, identities and availability of the six trial projects (Akane, Rei, Mari, Natsuki, Ren and Shiraishi). Preserve an isolated baseline for later measurement (SC-002, SC-004, SC-005).
- [X] T002 [P] Build deterministic v1 and v2 source fixture helpers for 0, 1, 8, 9, 57, 128 and 129 controls, including a linked correction and manual-only variants in tools/tests/test_morphs.py.
- [X] T003 [P] Build independent manifest, range and posed vertex fixtures in test/ActorTests.fs including overlapping controls, later mesh bases, seams and normal-only changes (SC-001, SC-003).

## Phase 2: Foundational (blocking prerequisites)
Keep the public cap at eight through T010. Land storage, uniform and shader changes together.

- [X] T004 [P] Replace dense assertions in test/ActorTests.fs with an independent sparse decoder and tests for the word base B on both sides of a padding boundary (V=3 gives 4, V=4 gives 8), terminal offsets, untouched vertices, normal-only pairs, zero pairs, overlap, overflow and invalid floats (FR-003, FR-007).
- [X] T005 [P] Cover pre-upload rejection, legacy no-target filtering, valid v1 pairs without identities, invalid ranges in both versions, missing v2 identities and independent stale IQM and binary substitutions, dummy binding and isolated load failures in test/AssetsTests.fs, asserting asset id, companion path and version, affected control or group and cause fields (FR-003, FR-008).
- [X] T006 Implement checked range validation, per-control duplicate detection and one count pass, an offset prefix sum and one fill pass packing directly into final bytes in world/ActorAsset.fs. Return checked uint32 entry base B in words alongside the packed bytes. Preserve playback sample boundaries and avoid dense temporaries (FR-007).
- [X] T007 Persist B on ActorMorphs in world/ActorAsset.fs and carry it with the packed bytes through world/Assets.fs, validating declared capacity before filtering and preserving one shared upload, disposal, existing dummy binding and actionable diagnostics containing asset id, companion path and version, affected control or group and cause (FR-003, FR-007).
- [X] T008 [P] Define 128 physical weight lanes and 528-byte payload constants in render/Gpu.fs. Update world/Actor.fs and world/ActorRender.fs to clear unused lanes, write uvec4 metadata (count, activity, B in words, zero) at byte 512 after combining weights, clear it for dummy draws and push the complete payload on both passes (FR-006, FR-008).
- [X] T009 [P] Implement contracts/morph-library.md in shaders/mesh.vert using existing bindings, uvec4 metadata, record address metadata.z + 8u * i, early inactive bypass and sparse pre-skin accumulation on all three vectors. Rebuild shaders/mesh.vert.spv with glslc (FR-006, FR-008).
- [X] T010 Verify the original eight-control and absent-library cases against independent expected results in test/ActorTests.fs and test/AssetsTests.fs. Check uint32 metadata.z at byte 520 for padded and unpadded tables, idle and dummy draws, independent first and last record addresses, inactive branch, storage layout and regenerated shaders/mesh.vert.spv before lifting the limit (FR-001, FR-006, FR-007, FR-008, SC-001).

## Phase 3: User Story 1 - Keep the full expression library (P1, MVP)
**Goal** — Export, load and inspect all eligible controls. **Independent test** — 57 manual expressions and one linked correction yield 58 names. A 129-control selection fails safely and succeeds after one manual exclusion.

- [X] T011 [P] [US1] Test both converter paths in tools/tests/test_morphs.py for every T002 boundary, replacing former nine-control rejection and six-place allowance expectations. Cover v1 structural failures, missing or stale v2 IQM and binary identities, oversized automatic groups, default and explicit order, all exclusions, empty and normal-only keys, named counts, invalid ranges, duplicates, asserted asset/path/version/control/cause diagnostics and rollback (FR-001–003).
- [X] T012 [P] [US1] Exercise direct loader bypass of conversion in test/AssetsTests.fs for every boundary, including 129 declared controls rejected before filtering, legacy compatibility, zero manual controls and unrelated actor survival (SC-001).
- [X] T013 [P] [US1] Replace the nine-group rejection in tools/tests/blender_morphs.py with 8/9/128 success, allowance checks before manual-key eligibility and named 129 rejection with rollback. Test linked groups as one logical control each and excess optional candidates. Then migrate linked_groups and animated_sidecars in tools/iqm_export_with_morphs.py to 128 required groups and report 128 minus the grouped count before manual-key eligibility (FR-002, FR-001, SC-001).
- [X] T014 [US1] Add manual-only and mixed SC-002 round trips plus all-empty and tiny nonzero cases using the smallest positive normal (1.1754944e-38) and smallest positive subnormal (1.4012985e-45) float32 values in tools/tests/blender_morphs.py. Update exportMorphSidecars and animated_sidecars in tools/iqm_export_with_morphs.py to inventory names before pruning, evaluate position and corner-normal changes and preserve normal-only and any nonzero targets without an epsilon, treating each verified automatic linked group as one control. Update tools/morphs_to_sugoi.py to validate all source ranges before eligibility for v1, v2 and legacy v1 files, skip and report only exactly empty manual keys across targets, retain normal-only and subnormal changes and preserve required-group validation (FR-002, FR-003).
- [X] T015 [US1] Apply the 128 combined limit, listing required, selected and remaining counts after empty-key exclusion even on overflow, ordered subsets, --automatic-only and default selection to both paths in tools/morphs_to_sugoi.py. Validate staged outputs and preserve prior files on failure (FR-001–003).
- [X] T016 [US1] Raise Gpu.MorphsMax in render/Gpu.fs and enforce it independently for v1 and v2 in world/ActorAsset.fs. Size manual slots by available manual names and automatic arrays by prefix in world/ActorRender.fs, supporting zero capacity without changing skeletal limits (FR-001, FR-007).
- [X] T017 [US1] Add filter predicate tests in test/ActorTests.fs and implement live case-insensitive substring, ownership and positive effective-weight filtering in editor/Inspector.fs with reusable state, clear action, empty results and read-only corrections. Include unheld names and preserve edits when hidden (FR-004).
- [X] T018 [US1] Run the US1 selection, rejection, legacy and live filter scenarios from specs/107-larger-morph-libraries/quickstart.md and record observed counts and filter transitions there (SC-001, SC-002).

## Phase 4: User Story 2 - Combine expressions during animation (P1)
**Goal** — Every control contributes without affecting another instance. **Independent test** — Use the synthetic 127 manual plus one automatic fixture with all weights positive alongside a neutral copy.

- [X] T019 [P] [US2] Exercise zero-valued Add, remove, re-add, clamping, index 127, reset, independent instances and every supported boundary in test/ActorTests.fs. Extend 106 timing, loop and interrupted blend cases to full capacity (FR-005).
- [X] T020 [P] [US2] Test high-index manual cues and rejected automatic crossfade endpoints without partial writes in test/CueTests.fs. Check authoring lists independently of Inspector filters in test/CuePanelTests.fs (FR-004, FR-005).
- [X] T021 [US2] Preserve one slot per held manual name, editable zero weights and complete reset on rebuild in world/Actor.fs and world/ActorRender.fs. Check combined weights for all-automatic and all-manual libraries and eliminate fixed-eight assumptions (FR-005).
- [X] T022 [US2] Verify and correct any remaining capacity or ownership assumptions in editor/CueEditor.fs and state/CueEngine.fs, including name resolution and both endpoints before mutation (FR-004, FR-005).
- [X] T023 [US2] Generate the ActivePose and NeutralPose fixture with identical bone transforms and constant automatic tracks of 1 and 0 respectively. Test direct switching and manual clearing through normal playback. Derive expected weight, world and clip values from source deltas and known transforms independently of packing. Compare skinned positions, both normal paths and outline extrusion against decoded packed results for all 128 controls, neutral reset and later meshes in test/ActorTests.fs within 0.0001 (SC-003).
- [ ] T024 [US2] Follow the GPU capture procedure in specs/107-larger-morph-libraries/quickstart.md for T023. Compare captured weights and indexed post-vertex outputs in preview and gameplay for cel and outline, active and reset, with a neutral second instance. Verify matching bone matrices, zero reset weights, unchanged neutral instance and metadata.z on each pass. Record inputs, maximum errors and inactive reset evidence in specs/107-larger-morph-libraries/benchmarks.md (SC-003).

## Phase 5: User Story 3 - Assess the cost of a larger cast (P2)
**Goal** — Establish real storage and frame costs. **Independent test** — Reproduce one- and six-instance idle and active runs on named hardware with both passes enabled.

- [X] T025 [P] [US3] Add warmed allocation tests over 1,000 full-capacity playback and packing frames in test/ActorTests.fs. Require zero recurring morph allocations (SC-004).
- [X] T026 [US3] Verify upload ownership and lifetime across two instances in test/AssetsTests.fs and compare actual packed Akane bytes to the 5,121,280-byte dense baseline in test/ActorTests.fs after T025, noting that actual graphics allocation is recorded in T029 (FR-007, SC-004).
- [ ] T027 [P] [US3] Use tools/iqm_export_with_morphs.py and tools/morphs_to_sugoi.py on separate prepared copies of the six identified sources (Akane, Rei, Mari, Natsuki, Ren and Shiraishi); record any unavailable source with reason and do not sign off SC-002. Record matching artifacts, source inventories, groups, omissions with reasons and load results in specs/107-larger-morph-libraries/cast.md (FR-009, SC-002).
- [ ] T028 [US3] Define named target hardware, driver, resolution, sync mode, reproducible camera, actor placement, overlap weights, warm-up, timing collection and graphics allocation accounting in specs/107-larger-morph-libraries/benchmarks.md. Reuse the exact harness for old and new eight-key runs (SC-005).
- [ ] T029 [US3] Measure both eight-key builds, full-library and 128-control overlap cases across one and six instances and idle and active states. Publish all 16 cells with hardware, settings, at least 1,000 measured frames each, median, p95, memory and upload counts in specs/107-larger-morph-libraries/benchmarks.md (SC-004, SC-005).

## Phase 6: Polish and cross-cutting concerns
- [X] T030 [P] Update tools/morphs_to_sugoi.py help and docs/EDITOR_DESIGN.md for default selection, empty-key reports, opt-outs, capacity recovery, conversion, trial import, filters, ownership, preview and playback (FR-009).
- [X] T031 [P] Document the new capacity, sparse layout, no-morph playback path and shader rebuild in docs/RENDERING_NOTES.md. Add supersession notes to 037 FR-006 and 106 FR-008 referencing this feature, without editing historical acceptance evidence.
- [X] T032 Execute specs/107-larger-morph-libraries/quickstart.md including Python, Blender, Release tests and shader comparison. Reconcile SC-001–005 against the evidence files (quickstart.md, cast.md, benchmarks.md). Keep any unavailable GPU checks open; a missing cast source leaves SC-002 open and blocks feature closure. Verify production assets remain untouched.

## Dependencies & Execution Order
Phase 1 → Phase 2 → US1 → US2 → US3 → final verification. T004 precedes T006, T005 and T006 precede T007. T007 supplies the asset field for T008. T008 and T009 join at T010. T011 and T013 feed T014–T015. T012 precedes T016. T015–T017 join at T018. T019 precedes T021 and T020 precedes T022. T021–T022 precede T023–T024. T027 needs T001 and can start after US1. T028 needs T001 and T024. T025–T028 precede T029. T032 closes the feature only with complete evidence.

## Parallel examples
- US1 — T011 converter fixtures, T012 direct loading and T013 Blender coverage use separate files.
- US2 — T019 state tests and T020 cue tests can run independently.
- US3 — T025 allocation checks and T027 trial exports can run concurrently. T026 follows T025 for the shared test file.

## Implementation Strategy
Deliver US1 first as the authoring MVP. Prove full concurrent rendering in US2 before interpreting US3 timings. Keep existing fit work and production replacement out of scope. Do not infer target performance from calculated sizes.

## Phase 7: Convergence
- [X] T033 Report the required control count and manual allowance (0 required, 128 allowed) from the manual-only Blender export path in tools/iqm_export_with_morphs.py before manual-key eligibility, without pruning optional candidates (FR-002, plan: Blender exporter reporting; partial).
- [ ] T034 Complete the GPU capture evidence for T023 using RenderDoc or an equivalent post-vertex capture on target hardware, comparing weights, post-vertex outputs and metadata on both passes and recording maximum errors and inactive reset evidence in specs/107-larger-morph-libraries/benchmarks.md (SC-003, quickstart GPU capture; missing).
- [ ] T035 Produce the six-cast trial exports (Akane, Rei, Mari, Natsuki, Ren and Shiraishi) with the Blender exporter and converter, recording artifacts, source inventories, groups, omissions with reasons and load results in specs/107-larger-morph-libraries/cast.md (FR-009, SC-002; missing).
- [ ] T036 Define named target hardware, driver, resolution and sync mode and measure the 16-cell one/six-instance idle/active matrix for old and new eight-key, full-library and 128-control cases, recording median, p95, memory and upload counts in specs/107-larger-morph-libraries/benchmarks.md (SC-004, SC-005; missing).
- [X] T037 Execute the full quickstart including Blender and GPU checks, reconcile SC-001–SC-005 against quickstart.md, cast.md and benchmarks.md, and leave unavailable cast/GPU checks open without signing off feature closure (FR-009, plan: validation; partial).

## Phase 8: Convergence
- [ ] T038 Complete the GPU capture evidence for T023 using RenderDoc or an equivalent post-vertex capture on target hardware, comparing weights, post-vertex outputs and metadata on both passes and recording maximum errors and inactive reset evidence in specs/107-larger-morph-libraries/benchmarks.md (SC-003, quickstart GPU capture; missing).
- [ ] T039 Produce the six-cast trial exports (Akane, Rei, Mari, Natsuki, Ren and Shiraishi) with the Blender exporter and converter, recording artifacts, source inventories, groups, omissions with reasons and load results in specs/107-larger-morph-libraries/cast.md (FR-009, SC-002; missing).
- [ ] T040 Define named target hardware, driver, resolution and sync mode and measure the 16-cell one/six-instance idle/active matrix for old and new eight-key, full-library and 128-control cases, recording median, p95, memory and upload counts in specs/107-larger-morph-libraries/benchmarks.md (SC-004, SC-005; missing).
- [X] T041 Execute the full quickstart including Blender and GPU checks, reconcile SC-001–SC-005 against quickstart.md, cast.md and benchmarks.md, and leave unavailable cast/GPU checks open without signing off feature closure (FR-009, plan: validation; partial).

## Phase 9: Convergence
- [ ] T042 Complete the GPU capture evidence for T023 using RenderDoc or an equivalent post-vertex capture on target hardware, comparing weights, post-vertex outputs and metadata on both passes and recording maximum errors and inactive reset evidence in specs/107-larger-morph-libraries/benchmarks.md (SC-003, quickstart GPU capture; missing).
- [ ] T043 Produce the six-cast trial exports (Akane, Rei, Mari, Natsuki, Ren and Shiraishi) with the Blender exporter and converter, recording artifacts, source inventories, groups, omissions with reasons and load results in specs/107-larger-morph-libraries/cast.md (FR-009, SC-002; missing).
- [ ] T044 Define named target hardware, driver, resolution and sync mode and measure the 16-cell one/six-instance idle/active matrix for old and new eight-key, full-library and 128-control cases, recording median, p95, memory and upload counts in specs/107-larger-morph-libraries/benchmarks.md (SC-004, SC-005; missing).

## Phase 10: Convergence
- [ ] T045 Complete the GPU capture evidence for T023 using RenderDoc or an equivalent post-vertex capture on target hardware, comparing weights, post-vertex outputs and metadata on both passes and recording maximum errors and inactive reset evidence in specs/107-larger-morph-libraries/benchmarks.md (SC-003, quickstart GPU capture; missing).
- [ ] T046 Produce the six-cast trial exports (Akane, Rei, Mari, Natsuki, Ren and Shiraishi) with the Blender exporter and converter, recording artifacts, source inventories, groups, omissions with reasons and load results in specs/107-larger-morph-libraries/cast.md (FR-009, SC-002; missing).
- [ ] T047 Define named target hardware, driver, resolution and sync mode and measure the 16-cell one/six-instance idle/active matrix for old and new eight-key, full-library and 128-control cases, recording median, p95, memory and upload counts in specs/107-larger-morph-libraries/benchmarks.md (SC-004, SC-005; missing).
