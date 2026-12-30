# Tasks: Composable Surfaces and Lighting

**Input** — [Spec 123](spec.md), [plan](plan.md), [research](research.md), [data model](data-model.md), [authoring](contracts/authoring.md), [rendering](contracts/rendering.md) and [quickstart](quickstart.md).

## Format and path conventions

Paths start at the Sugoi repository root. [P] marks work that can run concurrently in the waves below. Story labels identify acceptance ownership. Use the existing F# compile order, flat guards and allocation rules in AGENTS.md. Keep evidence in specs/123-compose-surface-shading/validation.md. Capture failures against the baseline before attributing regressions.

## Phase 1: Setup

**Purpose** — Freeze evidence before editing the example or shaders.

- [X] T001 Record HEAD, tool versions, build and test results from the baseline steps of specs/123-compose-surface-shading/quickstart.md in specs/123-compose-surface-shading/validation.md. Confirm the reference revision 18d41ff and preserve a separate reference checkout.
- [ ] T002 [P] Capture matched Midori School views using project.manifest and screen/GameplayScreen.fs. Record camera, sun, actor pose, frame time and image paths in specs/123-compose-surface-shading/visual-baseline.md, including exterior 6/6.5/7 m, interior, both finish cases, face turns and cutouts. Baseline record complete; interactive visual capture is pending (`visual-baseline.md`).
- [X] T003 [P] Extract the original four Panes blocks from revision 18d41ff into test/fixtures/midori-fades.txt as 196 sorted scenario/zone/layer/part/range/direction tuples. Preserve duplicates and identify unrelated staging, cues and motions to compare after conversion.

## Phase 2: Foundational prerequisites

**Purpose** — Establish shared types and layout without changing the displayed scene.

- [X] T004 Define Imported, recursive WindowFade, Pbr/Cel, inline compositions, whole and slot assignments, part keys and compact technique tags in core/Surface.fs. Insert it before render/Gpu.fs in Sugoi.fsproj. Keep face and outline choices internal.
- [X] T005 [P] Implement pure validation and immutable editing in core/Surface.fs per the authoring contract. Check unique keys, valid ranges and indices, finite nonzero direction, single fade depth and slot → whole → imported precedence. Preserve explicit values equal to inherited ones.
- [X] T006 [P] Centralise instance pitch 160 and offsets 112/128/144 in render/Gpu.fs and consume them in render/InstanceBuffer.fs. Define generic three-vector instance data and preserve buffer growth and retirement.
- [X] T007 Register test/SurfaceTests.fs after test/TestSupport.fs in test/Sugoi.Tests.fsproj. Exercise expression shape, invalid directions, duplicate keys, inheritance and clearing. Run the focused suite and build Sugoi.fsproj.

**Checkpoint** — New value types and tests compile with the original rendering path. Preserve the baseline until the coordinated US1 switch.

## Phase 3: User Story 1 — Preserve the existing scene (P1, MVP)

**Goal** — Replace pane-specific authoring and drawing while preserving static PBR, directional glass and animated actors.

**Independent test** — Open the bundled format 6 scene without any manual repair. Compare the recorded views and full fade multiset. Run the 600-frame camera and idle checks without static cel overrides or the new Inspector.

### Acceptance checks

- [X] T008 [P] [US1] Replace old pane persistence expectations in test/ProjectTests.fs and test/ScenarioForkTests.fs with the format 6 fixture comparison, old-version rejection, linked and editable round trips and unrelated scenario preservation. Locate test/fixtures/midori-fades.txt reliably from the test runner.
- [X] T009 [P] [US1] Adapt test/EnvironmentLayerTests.fs and test/EnvironmentBatchTests.fs for assigned versus ordinary glass, exact smoothstep and opacity endpoints, transformed closest point, inside plane, invalid bounds, opposite directions in one group and unchanged warmed allocation assertions. Assert an imported finish with no fade modifier resolves to the ordinary PBR technique and never enables fading.
- [X] T010 [P] [US1] Extend test/CelTests.fs with body and face reference cases for turning, the azimuth crossing and vertical fallback. Retain test/ActorTests.fs animation and outline-related checks. Use visual evidence for results only observable on the GPU.

### Implementation

- [X] T011 [US1] Add standalone assignments to PropState and part entries to LayerSettings in world/Entity.fs. Replace SelectedPane storage, update constructors in world/Zone.fs, world/ZoneTemplate.fs and test/TestSupport.fs, and fix affected record literals. Part snapshots carry empty prop assignments.
- [X] T012 [US1] Replace pane lookup and validation in world/EnvironmentLayer.fs with exact layer-local part matching. Retain direction suggestion, flip and CPU fade reference. Handle ambiguous names and unresolved keys without retargeting.
- [X] T013 [US1] Implement format 6 in world/Project.fs using inline DTOs for both scopes. Remove legacy version branches and empty-pane stripping while retaining PartMotions omission. Report invalid syntax with assignment context and reject conflicting ownership.
- [X] T014 [US1] Convert project.manifest directly to version 6. Replace each pane with whole Pbr over WindowFade(Imported, direction), populate required empty fields and compare against test/fixtures/midori-fades.txt. Do not ship a legacy reader.
- [X] T015 [US1] Add a placement-owned resolved slice to world/EnvironmentRender.fs and implement world/SurfaceResolver.fs after world/EnvironmentLayer.fs in Sugoi.fsproj. Resolve imported PBR and blended-only fade with full placement bounds, generic instance vectors (window min plus enabled flag, max, inside) and diagnostics; invalid bounds clear the flag rather than switching technique. Do not mutate shared submeshes.
- [X] T016 [US1] Refresh slices in world/Zone.fs on creation, restore, attachment, assignment edit and source revision. Retain missing assignments, diagnose once per change and retry on residency. Invalidate registrations before stale resources expire. Keep pose and camera updates out of resolution.
- [X] T017 [P] [US1] Extract one body ramp and light colour rule in shaders/common/cel.glsl. Update shaders/cel.frag to call it with the original face-only adjustment. Retain actor cutoff, output conversion, mesh.vert interface and separate shaders/outline.frag.
- [X] T018 [P] [US1] Extract shared sampling and GGX lighting from shaders/static.frag into shaders/common/static-material.glsl and shaders/common/pbr.glsl. Isolate oriented fade and finish in shaders/common/window.glsl. Compose shaders/static.vert, shaders/static.frag, shaders/window.vert and shaders/window.frag with matching varyings and no window inputs on ordinary surfaces. Keep the finish mix gated on an enabled fade and the absent-finish sentinel (negative roughness), so a missing finish leaves colour and roughness unchanged.
- [X] T019 [US1] Compile those five affected entry points with glslc -Ishaders and check in corresponding shaders/*.spv outputs. Extend CopyShaders in Sugoi.fsproj and verify the compiled uniforms, locations and samplers against contracts/rendering.md.
- [X] T020 [US1] Generalise render/Gpu.fs pipeline creation and teardown for ordinary PBR opaque/mask, ordinary blend and window blend across all three cull modes. Handle partial failures, reuse modules and release owned resources exactly once.
- [X] T021 [US1] Move uniform packing and sampler binding from render/StaticMesh.fs into render/SurfaceBinding.fs after render/Texture.fs in Sugoi.fsproj. Use reusable 128/144-byte static packing, preserve the absent-finish sentinel, and leave only geometry binding and drawing in StaticMesh.
- [X] T022 [US1] Express skinned Imported + Cel defaults with explicit face and outline context in world/ActorRender.fs and render/Mesh.fs. Keep bone and morph bindings, 80-byte cel uniforms, outline first and zero extrusion on the body.
- [X] T023 [US1] Replace pane scans in world/EnvironmentBatch.fs with resolved slices. Share the vertex-buffer/technique/facing key across registerMap, countRetained and fillEntity. Register culled entries and possible mirrored faces. Bound registry growth on changes and scatter the generic payload.
- [X] T024 [US1] Carry vectors with each sorted item in world/EnvironmentBatch.fs. Bind each run’s resources even on unchanged pipelines, count adjacent equal slots only and preserve idle and reorder-only paths. Wire screen/GameplayScreen.fs for opaque → actors → blended submission.
- [X] T025 [US1] Retire pane-specific controls and mutation helpers from editor/Inspector.fs and editor/Selection.fs. Replace affected old fixtures and assertions in test/SelectionTests.fs, test/ZoneTests.fs and test/GameplayStateTests.fs. Check all former Panes and SelectedPane call sites before building.
- [ ] T026 [US1] Run the US1 subset of specs/123-compose-surface-shading/quickstart.md with the five US1 shader entries. Record fixture totals, full build/test results, SC-001 visual comparisons (including both finish cases) and SC-004 allocation and upload evidence in specs/123-compose-surface-shading/validation.md. Headless US1 evidence is recorded in `validation.md`; interactive SC-001 visual comparison is pending.

**Checkpoint** — Renderable parity milestone. This increment uses inline manifest authoring. Complete US3 before releasing the replacement editor workflow.

## Phase 4: User Story 2 — Reuse lighting across different objects (P1)

**Goal** — Support all four static combinations on independently assigned objects and slots.

**Independent test** — Use a disposable format 6 manifest with two desks, two fading panes and a mixed door. Exercise assignments without Inspector support. Verify cel banding, isolation, fallback and glass ordering.

### Acceptance checks

- [X] T027 [P] [US2] Extend test/SurfaceTests.fs for the four combinations, a repeated source slot, actual default −1 matching only unmaterialed submeshes, mixed frames, slot replacement omitting inherited fade, clearing each level and incompatible targets.
- [X] T028 [P] [US2] Exercise A/B/A transparent runs, camera reversal, culled re-entry, mirrored facing, actor occlusion setup and pose-only motion in test/EnvironmentBatchTests.fs. Assert equal instance-only variations coalesce and different techniques split.
- [X] T029 [P] [US2] Cover source replacement, missing-slot recovery, layer hide/unload/return, independent sibling copies and generation reuse in test/ZoneTests.fs. Assert no stale ownership or repeated resolution during motion.

### Implementation

- [X] T030 [US2] Complete static technique selection in world/SurfaceResolver.fs using EnvironmentAsset.LoadedSubmesh.MaterialIndex within the actual rendered range. Apply whole or complete slot overrides to every matching primitive, including −1. Gate fade by Blend alpha-mode eligibility independently of lighting and reject incompatible new targets.
- [X] T031 [US2] Compose shaders/static-cel.frag and shaders/window-cel.frag with the shared body band and window functions. Use geometric normals, albedo, static cutoff and opacity rules without face treatment or outlines. Compile both binaries and add them to Sugoi.fsproj.
- [X] T032 [US2] Extend render/Gpu.fs and render/SurfaceBinding.fs with the nine static cel pipelines and albedo-only sampler binding. Verify all 18 static variants, identical window inputs, correct 128/144-byte uploads and cleanup on shutdown.
- [X] T033 [US2] Integrate lifecycle changes in world/Zone.fs and state/Command.fs for editable rename, duplicate, explicit deletion and undo. Preserve unresolved keys, reject collisions, copy by value and retain assignments across link-mode and revision changes. Check editor/Spawning.fs duplication paths.
- [ ] T034 [US2] Run the mixed-scene checks in specs/123-compose-surface-shading/quickstart.md. Record SC-002 and SC-005 evidence in specs/123-compose-surface-shading/validation.md including shared GLSL source locations, ordered runs, isolated edits and restoration after clearing. Headless US2 evidence is recorded in `validation.md`; interactive SC-002/SC-005 checks are pending.

**Checkpoint** — All static combinations work through inline data. The draw loops contain no glass or lighting-specific decisions.

## Phase 5: User Story 3 — Edit the same expression in the Inspector and manifest (P2)

**Goal** — Provide one recursive editor for whole objects and material slots, with reversible edits and matching S-syntax.

**Independent test** — On a linked part and standalone prop, create, expand, flip, unwrap and clear an assignment. Undo and redo each action, save twice, edit only lighting externally and reopen.

### Acceptance checks

- [X] T035 [P] [US3] Add two-cycle round-trip and diagnostic cases in test/ProjectTests.fs for inline nested values, empty scopes, explicit inherited-equivalent overrides, unknown modifiers, duplicate fades and missing targets. Check reported location and reason.
- [X] T036 [P] [US3] Cover linked and editable part edits, prop edits, one history entry per gesture, stale drafts, invalid/no-op edits, inheritance and undo/redo in test/SelectionTests.fs. Include two panes sharing an asset with opposite directions.

### Implementation

- [X] T037 [US3] Add PropSurfacesSet in state/Command.fs with zone, stable entity reference and immutable before/after values. Route apply and revert through a validated world/Zone.fs prop setter. Update the correct live slot, refresh resolution and preserve physics and motion.
- [X] T038 [US3] Implement shared commit logic in editor/Selection.fs for props and parts. Use LayerSettingsSet with copied arrays for parts, including linked layers. Revalidate identity and scope, suppress invalid or equal commits and preserve project dirty tracking.
- [X] T039 [US3] Add whole-object and distinct material-slot scopes to editor/Inspector.fs for standalone props and both layer modes. Show inherited origin, copy applicable effective values on override, clear to parent and expose unresolved entries for removal.
- [X] T040 [US3] Implement a single recursive expression tree in editor/Inspector.fs. Support lighting changes, Imported leaves, wrapping and promoting input on removal, expansion, direction suggestion/edit/flip and disabled-action explanations. Preserve last valid values without a separate pane toggle.
- [X] T041 [US3] Scope Inspector draft state in editor/Inspector.fs to owner, generation, layer epoch, slot and node path. Cancel stale drafts on selection or history changes. Commit discrete actions immediately and continuous changes once on deactivation via editor/Selection.fs.
- [ ] T042 [US3] Execute the round-trip, invalid-edit and missing-target scenarios in specs/123-compose-surface-shading/quickstart.md. Record SC-003 and SC-006 results for both scopes and history operations in specs/123-compose-surface-shading/validation.md. Headless US3 evidence is recorded in `validation.md`; interactive SC-003/SC-006 checks are pending.

**Checkpoint** — The Inspector and text format express the same supported tree. No named libraries, graph editor or splat maps.

## Phase 6: Polish and cross-cutting checks

- [X] T043 [P] Update docs/ARCHITECTURE.md and docs/PROJECT_STRUCTURE.md for placement ownership, format 6, module order, linked lifetimes and material-index renumbering risk.
- [X] T044 [P] Document recursive edits, inheritance, errors and history in docs/EDITOR_DESIGN.md. Include a working inline example and explain how to review slot assignments after asset re-export.
- [X] T045 [P] Update docs/RENDERING_NOTES.md with shared lighting, variant table, shader rebuild procedure, instance offsets, transparent ordering and explicit retirement of the spec 120 pane path.
- [ ] T046 Run every command and visual check in specs/123-compose-surface-shading/quickstart.md on the integrated revision. Verify copied SPIR-V files, clean shutdown, frame allocations and no stale assignments. Reconcile baseline failures, fix regressions and record evidence for all six outcomes in specs/123-compose-surface-shading/validation.md before convergence. Headless checks, shader validation and the full suite pass; interactive/visual checks remain pending (see `validation.md`).

## Dependencies & execution order

Setup → foundation → US1 → US2 → US3 → polish. US2 builds on the US1 static binding path. US3 needs US2 resolution for live preview and inheritance. Acceptance can be exercised separately with the fixtures described in each story.

Within each phase follow ID order except for the waves below. Write the specified checks before the corresponding behaviour. New tests may initially fail. Treat T011–T025 as one coordinated cutover and do not publish a partial schema or leave a compatibility bridge. Integrate project-file edits serially. Rebuild dependent shader outputs after include edits.

## Parallel examples by story

| Phase | Ready after | Independent work | Join before |
|---|---|---|---|
| Setup | T001 | T002 visual reference and T003 data fixture | T004 |
| Foundation | T004 | T005 validation and T006 layout | T007 |
| US1 | T007 | T008 persistence, T009 batch and T010 actors | T011 |
| US1 | T016 | T017 actor cel and T018 static PBR/window extraction | T019 |
| US2 | T026 | T027 resolver, T028 ordering and T029 lifecycle checks | T030 |
| US3 | T034 | T035 serialization and T036 editor history checks | T037 |
| Polish | T042 | T043 architecture, T044 editor and T045 rendering notes | T046 |

## Implementation strategy

**MVP first** — Stop at T026 to review matched frames and the 196-entry comparison. A passing build alone cannot establish visual parity. T034 proves the composition boundary independently of the Inspector. T042 restores the authoring workflow. T046 is the final integrated gate. Parallel contributors should use only the disjoint waves above.

## Acceptance traceability

| Requirement | Principal tasks | Outcome |
|---|---|---|
| FR-001 Shared composition and format change | T004, T011–T016, T022 | SC-001 |
| FR-002 Expression validation and single lighting evaluation | T005, T007, T017–T018, T031, T035 | SC-003, SC-005 |
| FR-003 Inline assignments and precedence | T008, T013–T014, T027, T030, T035 | SC-002, SC-003 |
| FR-004 Fade eligibility and independent lighting | T009, T015, T030–T031, T040 | SC-002 |
| FR-005 Fade appearance and ordering | T002, T009, T018, T024, T026 | SC-001 |
| FR-006 PBR and static cel | T018–T021, T031–T034 | SC-001, SC-002 |
| FR-007 Actor behaviour | T010, T017, T022, T026 | SC-001 |
| FR-008 Isolation and lifecycle | T016, T023–T024, T028–T029, T033–T034 | SC-002, SC-004 |
| FR-009 Reuse and batching | T017–T024, T028, T031–T034 | SC-005 |
| FR-010 Idle and camera budget | T009, T016, T024, T026, T028, T046 | SC-004 |
| FR-011 Diagnostics and recovery | T005, T012–T016, T029, T035, T042 | SC-003 |
| FR-012 Recursive Inspector | T036–T042 | SC-006 |

## Phase 7: Convergence

- [ ] T047 Capture the matched Midori School reference and current frames at identical camera, sun, pose and frame time for the exterior 6/6.5/7 m, interior/plane, both finish cases, ordinary scenery, actor turns and cutouts; compare and record the results in visual-baseline.md and validation.md per SC-001 (partial)
- [ ] T048 Run the interactive SC-002/SC-005 mixed-scene checks: PBR/cel desk and pane pairs, static cel banding and isolation, reversed glass ordering around an actor, layer hide/stream-return, and record evidence in validation.md per SC-002, SC-005 (partial)
- [ ] T049 Run the interactive SC-003/SC-006 Inspector and round-trip checks for Whole and a blended slot: expand, wrap, flip, unwrap, clear, undo/redo each edit, save and reopen twice, external lighting edit and rejected second fade; record evidence in validation.md per SC-003, SC-006 (partial)
- [ ] T050 Execute the full integrated quickstart on a display-capable revision, checking startup/exit resource release, copied SPIR-V files, 600-frame allocations, restaging/streaming and negative diagnostics; record all six outcomes and reconcile any regressions in validation.md per SC-004, FR-008 (partial)

