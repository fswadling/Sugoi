---
description: "Task list for distance-based window glass"
---

# Tasks: Distance-based window glass

**Input**: Design documents from `/specs/120-fade-window-glass/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — the specification's independent tests, success criteria (SC-001–SC-006), plan testing strategy and `research.md` D11 require headless coverage. Existing test files are extended; no new test module is added.

**Organization**: Tasks are grouped by user story. Foundational tasks add the selection data model, pure pane helpers, project DTO and shader/instancing fade pipeline. US1 delivers the outside distance fade and pane authoring; US2 delivers the inside-side controls and behaviour; US3 preserves all other transparent surfaces and diagnostics. Cross-cutting performance and documentation validation follow.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `physics/`, `render/`, `audio/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `test/`, `shaders/`.
- Authored pane data lives in `world/Entity.fs` (`LayerSettings.Panes`) and `world/Project.fs` DTOs; pure helpers live in `world/EnvironmentLayer.fs`; batch/shader entry points are `world/EnvironmentBatch.fs`, `render/InstanceBuffer.fs`, `render/Gpu.fs`, `shaders/static.vert`, `shaders/static.frag`; editor paths are `editor/Selection.fs` and `editor/Inspector.fs`.
- Canonical contracts: `specs/120-fade-window-glass/contracts/pane-selection.md`, `rendering.md`, `editor-authoring.md`; entities in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.
- No new module or `Sugoi.fsproj` compile-order entry is expected.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project builds and needs no new dependencies or native code.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build/test as-is, `glslc` is available for static shader rebuilds, no new NuGet packages/native libraries are required, and the Midori School assets/scenario are present; record any pre-existing unrelated failures from `dotnet build` / `dotnet test test/Sugoi.Tests.fsproj`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add `SelectedPane`/`LayerSettings.Panes`, pure pane helpers, the optional project DTO field, the extended instance layout and shader fade path.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 In `world/Entity.fs`, add the `[<Struct>] SelectedPane` record (`Name : string`, `SubmeshIndex : int`, `SubmeshCount : int`, `Inside : Vector3`), add `Panes : SelectedPane array` to `LayerSettings`, update `defaultLayerSettings` to `Panes = [||]`, and update comments/defaults per `data-model.md` and `contracts/pane-selection.md`.
- [X] T003 In `world/EnvironmentLayer.fs`, add `validatePanes` (non-empty name, non-negative index, positive count, finite non-zero inside, unique keys), `findSelectedPane` (ordinal name + range linear scan), `unresolvedPanes` (entries with no matching live part or no blended glass submesh), and `proposeInsideDirection` (thinnest local bounds axis, normal-matrix world direction, sign toward owning-layer world-bounds centre, fallback diagnostic) per `contracts/pane-selection.md`.
- [X] T004 In `world/EnvironmentLayer.fs`, add the fixed near/far constants (`6.0f`/`7.0f`), `paneFadeFactor` (inside test; outside shortest distance to the oriented bounds box; smoothstep zero slope at 6 m/7 m; immediate side result) and `effectiveOpacity` (`near + (1 - near) * fade`) per `contracts/rendering.md` and `research.md` D5; keep all helpers device-free and allocation-free.
- [X] T005 In `world/Project.fs`, add `PaneSelectionDto` (`Name`, `SubmeshIndex`, `SubmeshCount`, `Inside : Vec3Dto`) and optional `LayerSettingsDto.Panes : PaneSelectionDto array option`; map to/from `LayerSettings.Panes` (omit empty on encode, missing => empty on decode), validate decoded entries with `EnvironmentLayer.validatePanes`, keep `projectVersion = 3` per `contracts/pane-selection.md` and `research.md` D7. Depends T002, T003.
- [X] T006 [P] In `render/InstanceBuffer.fs`, grow the static instance record from `112` to `160` bytes, update `stride`, binding offsets and comments for the three new Float4 attributes per `contracts/rendering.md`; keep `ensure`/upload/reclaim/release behaviour unchanged.
- [X] T007 [P] In `render/Gpu.fs`, update the static pipeline instance descriptor `Pitch` to `160` and add Float4 instance attributes at locations `10`, `11`, `12` (offsets 112, 128, 144) alongside the existing transform rows per `contracts/rendering.md`; keep the six pipeline variants and shader bindings unchanged.
- [X] T008 [P] Update `shaders/static.vert` and `shaders/static.frag`: read instance fade attributes and add `cameraPos` to the 80-byte PerDraw vertex uniform; compute inside side, OBB distance, smoothstep fade and `vFade` in the vertex shader; mix blend alpha toward 1.0 in the fragment shader while leaving mask cutoff/opaque output unchanged; rebuild `shaders/static.vert.spv` and `shaders/static.frag.spv` with `glslc` per `contracts/rendering.md`.
- [X] T009 In `world/EnvironmentBatch.fs`, add `[<Struct>] PaneFadeParams { Enabled; Min; Max; Inside }`, add `Fade : PaneFadeParams` to `TransparentInstance`, extend `writeInstance` to write the three fade Float4s (disabled zeros for unselected/opaque instances), pass the layer's `SelectedPane array` through `fillRetained`/`fillEntity` to match parts and enable params only for `AlphaMode.Blend` submeshes, preserve fade params in `writeTransparentStaging`, and extend `ViewProjBytes` to 80 bytes with `cameraPos` pushed in `render`/`renderTransparent` per `contracts/rendering.md` and `data-model.md`. Depends T002–T004, T006–T008.
- [X] T010 In `world/Zone.fs`, make `setLayerSettings` validate `settings.Panes` with `EnvironmentLayer.validatePanes` (refuse/raise without partially updating the layer, matching placement validation), mark the zone's `EnvironmentBatch` dirty when `Settings.Panes` changes (preserving existing visible/collision/streaming side effects) per `contracts/pane-selection.md`, `research.md` D1 and D9.
- [X] T011 Update existing test fixtures and compile-time references for `LayerSettings.Panes`/`LayerSettingsDto.Panes` where required (`test/TestSupport.fs`, `test/EntityTests.fs`, `test/ProjectTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/GameplayStateTests.fs`, `test/SelectionTests.fs`, `test/ZoneTests.fs`, `test/McpTests.fs`) and run `dotnet build`; confirm existing layer behaviour is unchanged with empty selections. Depends T002–T010.

**Checkpoint**: Foundation ready — selection types, pure fade math, DTO persistence, instance layout, shader fade pipeline and batch param plumbing are in place; existing scenes render unchanged with no selected panes.

---

## Phase 3: User Story 1 - Approach a classroom window (Priority: P1) 🎯 MVP

**Goal**: Selected Midori room panes fade smoothly from their authored near appearance to fully opaque across 6–7 m when approached from outside; authors can opt panes in/out with one undo step.

**Independent Test**: Place a high-contrast object behind a selected classroom pane; approach from 8 m to 1 m outside the room and retrace; verify opaque >=7 m, smooth clearing through 6–7 m, near appearance <=6 m, return-path agreement, and selection authoring/undo/persistence.

### Tests for User Story 1

- [X] T012 [P] [US1] Extend `test/EnvironmentLayerTests.fs` for outside fade math: ten 0.1 m samples from 6 m to 7 m produce ten successive opacity increases from 18% to 100%; return path agrees within one percentage point; smoothstep endpoints/slope/monotonicity/fastest-middle; rotated/translated oriented bounds and the wide-pane side-approach case; `validatePanes` rejects non-finite/zero inside, bad ranges and duplicate keys.
- [X] T013 [P] [US1] Extend `test/ProjectTests.fs` for `LayerSettingsDto.Panes`: empty selections encode without the field and decode to empty; non-empty selections with inside directions round-trip in project and scenario contents; missing `Panes` decodes empty; invalid inside/range/duplicate data fails decode; `projectVersion` remains 3 and existing v3 projects decode unchanged.
- [X] T014 [P] [US1] Extend `test/EnvironmentBatchTests.fs` for fade parameters and update contract: a selected pane's `Blend` submesh receives enabled `r.Bounds` + inside params; unselected panes and non-glass submeshes receive disabled params; toggling selection marks the batch dirty and rewrites staging; deselection clears enabled values; a clean fixed camera gathers/uploads nothing and camera-only motion keeps fade params unchanged and allocates nothing (the dedicated 600-frame SC-005 assertion lives in T033).
- [X] T015 [P] [US1] Extend `test/SelectionTests.fs` for pane enable/disable authoring: enabling upserts the pane and commits one `LayerSettingsSet` with a proposed inside direction; disabling removes it in one step; linked and editable layers both work; no-op edits record nothing; invalid/ineligible input is refused with a diagnostic and no state/history change; undo/redo restores settings and marks the batch dirty.

### Implementation for User Story 1

- [X] T016 [US1] In `editor/Selection.fs`, add pane enable/disable helpers that build the next `LayerSettings.Panes` using the `EnvironmentLayer` helpers, validate it, and commit through the existing `Selection.setLayerSettings`/`LayerSettingsSet` path per `contracts/editor-authoring.md`. Depends T002–T004, T010; tests T015.
- [X] T017 [US1] In `editor/Inspector.fs`, add the Part-level "Window fade" section: show for a selected Part whose layer is loaded and whose submesh range contains a runtime-effective `Gltf.Blend` (glass) submesh with valid bounds; add the `Fade from outside` checkbox reflecting the matching `SelectedPane` and committing via the new Selection helper; show the current inside direction readout; call `proposeInsideDirection` when enabling; support linked and editable layers without the part-edit gate. Depends T016.
- [X] T018 [US1] Update `project.manifest` in the repository (Midori School scenario) per the concrete Midori selection criteria in `research.md` D10: inspect layers `midorischool`, `artroom`, `classroom`, `gymnasium`, `infirmary`, `schoolrestrooms`, `schoollibrary`, `midoripool`; select only parts whose submesh range contains a runtime-effective `Gltf.Blend` glass surface bounding a room (known candidates: Classroom `window01_*`/`door01_*` excluding `clock01_1`; Art Room `door03_1_door` excluding cabinet doors; School Library `door`/`door_1` excluding plants; review Midori School shell panes with the same criteria); exclude effective-opaque walls, pool water, cabinets/wagons/weighing machines/clocks/plants/equipment, decorative/smoke/service/tinted glass and exterior/non-room-facing panes; assign inside directions and record the final selected/excluded list in authoring notes per `contracts/editor-authoring.md` and `research.md` D10. Depends T016, T017; use the editor or the pure proposal helper.
- [ ] T019 [US1] Run the US1 headless suites (`EnvironmentLayerTests`, `ProjectTests`, `EnvironmentBatchTests`, `SelectionTests`) and the `quickstart.md` outside-approach scenarios (>=7 m opaque, 6–7 m smooth, <=6 m 18%, return path, ten furnished/empty changes); fix failures without weakening assertions. Depends T012–T018.

**Checkpoint**: User Story 1 is independently functional — Midori classroom panes opt in/out with one undo step, persist, and fade from outside according to distance; pool water, cabinets and unselected surfaces remain unchanged.

---

## Phase 4: User Story 2 - Stay clear when viewed from inside (Priority: P1)

**Goal**: A selected pane stays at its authored near appearance at every distance when viewed from its inside side; authors can review/flip the inside direction; both editor and play use the current active camera; side changes take effect immediately.

**Independent Test**: Hold the character still; view a selected pane from inside at 1 m and 8 m, then outside at 1 m and 8 m; verify inside never becomes opaque, outside follows the distance rule, flipping the inside direction swaps sides, and camera jumps apply the destination side immediately.

### Tests for User Story 2

- [X] T020 [US2] Extend `test/EnvironmentLayerTests.fs` for inside behaviour and authoring: camera on the inside side (`dot >= 0`, including the plane) gives fade 0 at all distances across 6–7 m; side crossing reverses immediately; `proposeInsideDirection` picks the thin local axis oriented toward owning-layer bounds and falls back to the positive axis when bounds are unavailable; flipping negates the direction and swaps inside/outside results.
- [X] T021 [US2] Extend `test/ScenarioForkTests.fs` and `test/GameplayStateTests.fs` for persistence of selections and inside directions through scenario capture, forking, restaging, layer reset-to-source, layer link changes, layer add/remove/undo and project round-trip; verify unresolved selections are preserved and reported on source/reset changes.
- [X] T022 [US2] Extend `test/SelectionTests.fs` for `Flip inside`: it negates the stored inside direction and commits one `LayerSettingsSet` step; undo/redo restores the prior direction; flipping an unselected/ineligible part is refused with no step; the control works on linked and editable layers.

### Implementation for User Story 2

- [X] T023 [US2] In `editor/Selection.fs`, add the `flipPaneInside` helper (negate the matching pane's normalized `Inside`, validate, commit one `LayerSettingsSet`) and ensure `Inspector`/enable uses `EnvironmentLayer.proposeInsideDirection` for room-oriented initial sides per `contracts/editor-authoring.md`. Depends T016, T003.
- [X] T024 [US2] In `editor/Inspector.fs`, add the `Flip inside` button (and clear inside-direction readout) to the Part-level Window fade section, wiring it to `Selection.flipPaneInside` and handling linked/editable layers and ineligible parts per `contracts/editor-authoring.md`; verify the existing editor and play paths pass the current `state.Camera.Position` to `Zone.gatherStatic`/`EnvironmentBatch` (no player-only camera path) per FR-002. Depends T017, T023.
- [X] T025 [US2] Review and, where needed, flip the Midori `project.manifest` pane inside directions against the recorded D10 selected-pane list so every selected room pane is clear from inside its room and faded from the corridor/exterior; verify both sides at 1 m and 8 m per `quickstart.md` Story 2. Depends T018, T024.
- [ ] T026 [US2] Run the US2 headless suites (`EnvironmentLayerTests`, `ScenarioForkTests`, `GameplayStateTests`, `SelectionTests`) and the `quickstart.md` inside/side-crossing scenarios; fix failures without weakening assertions. Depends T020–T025.

**Checkpoint**: User Story 2 is independently functional — inside views stay transparent at every distance, inside directions can be proposed/flipped and persist, and outside distance fades and side switches behave per spec.

---

## Phase 5: User Story 3 - Preserve other transparent surfaces (Priority: P2)

**Goal**: Only selected architectural glass fades; frames, opaque/mask submeshes, water, cabinets, props, unselected glass and existing transparency/collision/streaming behavior remain unchanged; ineligible/unresolved selections are reported without dropping authored data.

**Independent Test**: Compare a designated window, glazed sliding door, cabinet, pool water, decorative/service glass and unselected window at 1 m and 8 m from outside and inside; verify only selected glass changes, open doorways stay clear, moving sliding panes move the effect, and collision/loading points are unchanged.

### Tests for User Story 3

- [X] T027 [US3] Extend `test/EnvironmentBatchTests.fs` for surface preservation: in a part containing both opaque/mask and blend submeshes (e.g. frame + glass), only the blend submesh gets enabled fade params and opaque/mask output stays on its pipeline; unselected panes and standalone props (including glass props/cabinets/water) receive disabled params; transparent ordering/statistics/culling/hidden-layer behavior is unchanged from spec 116.
- [X] T028 [US3] Extend `test/SelectionTests.fs` and `test/ZoneTests.fs` for diagnostics and integrity: a part with no blended glass submesh or invalid bounds cannot be enabled (diagnostic, no step); an unresolved selection is reported on layer activation, source-revision change, reset-to-source and panes edits and is retained in `LayerSettings.Panes`; changing panes does not change collision bodies, streaming wanted state or layer placement/parts; invalid `validatePanes` input is refused and direct `Zone.setLayerSettings` with invalid panes is rejected without partial update.
- [X] T029 [US3] Extend `test/GameplayStateTests.fs`/`ZoneTests.fs` (or existing physics/collision assertions) to confirm selecting panes does not alter collision bodies, open-gap traversal, sliding-pane placement or the existing room loading/unloading sequence.

### Implementation for User Story 3

- [X] T030 [US3] In `world/Zone.fs`, wire `EnvironmentLayer.unresolvedPanes` reporting into layer activation/source-revision reconciliation and `setLayerSettings` when `Panes` changes, naming the zone/layer/source/pane and reason via `Diagnostics.reportf`; ensure no per-frame reporting, no automatic pruning, and leave layer `State` usable per `contracts/pane-selection.md` and `research.md` D9. Depends T003, T010.
- [X] T031 [US3] In `editor/Inspector.fs` and `editor/Selection.fs`, finalize eligibility refusal/diagnostics for a selected Part with no runtime-effective blended glass or invalid bounds and ensure linked/editable selection does not alter part arrangement, collision or physics; verify against the D10 recorded list that the authored Midori exclusions (effective-opaque walls, pool water, cabinets/wagons/weighing machines/clocks/plants/equipment, decorative/smoke/service/tinted glass, non-room-facing/exterior windows) remain unselected in `project.manifest`. Depends T017, T024, T030.
- [ ] T032 [US3] Run the US3 headless suites (`EnvironmentBatchTests`, `SelectionTests`, `ZoneTests`, `GameplayStateTests`) and the `quickstart.md` Story 3 mixed-scene/collision/open-doorway/sliding-pane scenarios; fix failures without weakening assertions. Depends T027–T031.

**Checkpoint**: User Story 3 is independently functional — unselected surfaces and all existing transparency, physics and streaming behavior are preserved; stale/ineligible selections are visible diagnostics and are never silently dropped.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Validate the cross-cutting performance contract, update documentation and perform full regression/manual validation.

- [X] T033 Add/extend the dedicated SC-005 performance/allocation assertions in `test/EnvironmentBatchTests.fs` and `test/GameplayStateTests.fs`: 600 warmed-up camera-motion frames along the classroom frontage introduce zero managed allocations per frame; a fixed camera with unchanged scene produces zero fade-driven rebuilds/uploads; camera motion changes no fade params and causes no fade-driven uploads (existing spec 116 transparent ordering/re-staging is the clarified exclusion).
- [X] T034 [P] Update `docs/RENDERING_NOTES.md` (extension of §16 or a new section) with the 160-byte instance layout, locations 10–12, 80-byte PerDraw vertex uniform, fade math/alpha mix and camera-motion/upload behavior; update `docs/ARCHITECTURE.md` if the layer model description needs to mention `LayerSettings.Panes`; keep `quickstart.md` commands/expected outcomes accurate.
- [ ] T035 Confirm `shaders/static.vert.spv` and `shaders/static.frag.spv` are rebuilt from the current sources (rebuild with `glslc` only if they are stale since T008), run `dotnet build` and the full `dotnet test test/Sugoi.Tests.fsproj`, then execute the full manual `quickstart.md` validation for SC-001–SC-006 in Midori School (outside approach/retreat, inside views, side changes, mixed scene, persistence/undo, performance); fix any residual issues and confirm no unrelated regressions. Depends all prior phases.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; can start immediately.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories. T002 before T003/T010; T003 before T004/T005/T009; T004 before T009; T005 before T011; T006/T007/T008 before T009; T009/T010 before T011.
- **User Story 1 (Phase 3)**: Depends on Foundational; no other story dependency. Tests T012–T015 can run once Foundation is complete; implementation T016–T018 then validation T019.
- **User Story 2 (Phase 4)**: Depends on Foundational and US1's authoring path (T016–T018) for flip/authoring flows; tests T020–T022 cover the inside rule and persistence.
- **User Story 3 (Phase 5)**: Depends on Foundational and US1/US2 authoring paths; diagnostics implementation T030–T031 follows foundational data/render and US1/US2 UI.
- **Polish (Phase 6)**: Depends on all desired story phases completing; T033 runs after the test-bearing story phases, T034 (docs) may proceed independently once implementation is settled, and T035 is final.

### Within Each User Story

- Tests are specified first and should fail for the story-specific implementation before implementation tasks run.
- Models/helpers precede editor/batch integration; validation and diagnostics follow their callers.
- Each user story ends with a checkpoint validation task; complete the check before moving on (or before final delivery).

### Parallel Opportunities

- Foundational independent files: T006 (`render/InstanceBuffer.fs`), T007 (`render/Gpu.fs`) and T008 (`shaders/static.*`) have no F# type dependencies and can proceed in parallel; T005 (`world/Project.fs`) follows T003 and T009 (`world/EnvironmentBatch.fs`) waits on T006–T008 and T002–T004.
- Within US1, tests T012–T015 touch different test files and can run in parallel; T016–T018 touch different files (with T017 depending on T016).
- US2 test tasks T020–T022 are serialized with earlier story test tasks because they extend the same test files (`EnvironmentLayerTests.fs`, `GameplayStateTests.fs`, `SelectionTests.fs`); implementation T023–T025 is sequential on `editor/Selection.fs` → `editor/Inspector.fs` → `project.manifest`.
- US3 test tasks T027–T029 are serialized: T028 and T029 both extend `test/ZoneTests.fs`, and T027 shares `test/EnvironmentBatchTests.fs` with US1; T030 (`world/Zone.fs`) precedes T031 (editor/exclusions) precedes T032 validation.
- Polish: T034 (docs) may proceed independently once implementation is settled; T033 (performance tests) runs after the preceding test-bearing story phases; T035 is the final gate.

---

## Parallel Example: User Story 1

```bash
# After Foundation (T001–T011), run the four US1 test files in parallel:
Task: "Extend test/EnvironmentLayerTests.fs for outside fade math and pane validation (T012)"
Task: "Extend test/ProjectTests.fs for optional Panes DTO round-trip/manual validation (T013)"
Task: "Extend test/EnvironmentBatchTests.fs for fade params and clean camera contract (T014)"
Task: "Extend test/SelectionTests.fs for pane enable/disable undo (T015)"

# Then implement authoring in dependency order:
Task: "Add pane enable/disable helpers to editor/Selection.fs (T016)"
Task: "Add Part-level Window fade section to editor/Inspector.fs (T017)"
Task: "Author Midori room-bounding pane selections in project.manifest (T018)"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (Setup) and Phase 2 (Foundation).
2. Complete Phase 3 (US1): outside distance fade, selection authoring, Midori authoring data.
3. **STOP and VALIDATE**: Run US1 tests and the outside-approach quickstart; confirm no unselected surface changes.
4. Use this increment as the MVP.

### Incremental Delivery

1. Foundation ready (T001–T011) → existing scenes unchanged.
2. Add US1 → outside fade + authoring + persistence (MVP).
3. Add US2 → inside orientation/flip and one-directional side behavior.
4. Add US3 → surface preservation, exclusion and unresolved/ineligible diagnostics.
5. Polish → performance assertions, documentation and full quickstart/full-suite validation.

### Notes

- [P] tasks touch different files and have no incomplete-task dependency; do not parallelize tasks marked without [P].
- All authored selection changes must go through `Selection.setLayerSettings`/`LayerSettingsSet`; do not introduce a second undo command shape.
- Keep `projectVersion = 3` and omit empty `Panes` in encoded project text.
- Verify shader math (`shaders/static.*`) and pure `EnvironmentLayer.paneFadeFactor` stay in sync; rebuild `.spv` with `glslc` after shader edits.
- Commit after each task or logical group; stop at each story checkpoint to validate independently.


---

## Phase 7: Convergence

- [ ] T036 Complete the US1 Midori School manual validation in `specs/120-fade-window-glass/quickstart.md` (outside approach/retreat: >=7 m opaque, 6–7 m smooth clearing, <=6 m near appearance, return-path agreement, ten furnished/empty changes) per US1/AC1–3, SC-001–SC-003, T019 (partial)
- [ ] T037 Complete the US2 Midori School manual validation in `specs/120-fade-window-glass/quickstart.md` (inside at 1 m/8 m stays near, outside follows distance, flip inside swaps sides, side-crossing immediate) per US2/AC1–4, SC-002, T026 (partial)
- [ ] T038 Complete the US3 Midori School manual validation in `specs/120-fade-window-glass/quickstart.md` (only selected glass fades; open doorway clear; sliding pane moves effect; collision and room loading/unloading unchanged) per US3/AC1–2, SC-004, T032 (partial)
- [ ] T039 Complete the full manual `quickstart.md` validation for SC-001–SC-006 in Midori School (including editing/undo/persistence and performance checks) after the headless build/test/shader checks that already pass, and record the result per SC-001–SC-006, T035 (partial)
