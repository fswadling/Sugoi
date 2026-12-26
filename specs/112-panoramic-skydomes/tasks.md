# Tasks: Panoramic skydomes

**Input**: Design documents from `/specs/112-panoramic-skydomes/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — FR-011 requires defaults, legacy interpretation, validation, undo/redo, zone isolation and persistence to be verifiable without a graphics device; the plan adds `test/PanoramicSkydomeTests.fs` and updates existing suites.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `shaders/`, `test/`.
- `render/Skydome.fs` owns the authored sky value and renderer; `world/Assets.fs` owns discovery and the refcounted texture table; `world/Zone.fs` owns per-zone residency; `world/Project.fs` owns the s-syntax DTO; `editor/Inspector.fs` and `state/EditorState.fs` own the controls; `screen/GameplayScreen.fs` owns the draw selection and per-frame reconcile.
- The canonical contracts are `specs/112-panoramic-skydomes/contracts/sky-settings.md`, `sky-inspector.md`, `panorama-residency.md`, `sky-render.md`; the entities are in `data-model.md` and decisions in `research.md`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project setup needs no new dependencies or configuration.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is and require no new package references, confirm `glslc` is available for the new shader, and record the baseline build/test result (noting any known pre-existing unrelated failures).

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The shared sky value/mode model, validation helpers, persistence DTO and compilation baseline are required by every user story.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add `SkyMode` (`Disabled | Procedural | Panoramic`), the extended `Skydome.Settings` (`Mode`, `Zenith`, `Horizon`, `Panorama : string option`, `Rotation : float32`, `Brightness : float32`), updated `defaultSettings` (`Mode = Disabled`, `Panorama = None`, `Rotation = 0`, `Brightness = 1`, spec 092 colours), and pure validation helpers (`normalizeRotation`, `trySetBrightness`, `validateDimensions` exact 2:1, `validateWith` decoder seam, `validateFile`, `validateSettings`) plus the `Skydome.Resident` and `Skydome.Residency` (`Unloaded | Loaded | Failed`) types in `render/Skydome.fs`, matching `data-model.md`, `contracts/sky-settings.md` and `contracts/panorama-residency.md`.
- [X] T003 [P] Add `MaterialRole.Sky` mapped to `TextureInterpretation.Display` in `core/TextureCompression.fs` and the `sky` role rank/name in `core/TextureReport.fs` (`contracts/panorama-residency.md`); ensure existing report/residency tests still compile.
- [X] T004 [P] Extend `world/Project.fs`: add optional `Mode : SkyMode option`, `Panorama : string option`, `Rotation : float32 option`, `Brightness : float32 option` to `SkydomeDto`; encode all fields plus derived `Enabled = (Mode <> Disabled)`; decode missing fields with the legacy mapping (`Enabled = true` → `Procedural`, `false` → `Disabled`, rotation 0, brightness 1, panorama none) and structural validation raising on invalid values, per `contracts/sky-settings.md` (depends T002).
- [X] T005 [P] Update `mcp/Tools.fs`: extend `skydomeJson` with `enabled` (derived), `mode`, `zenith`, `horizon`, `panorama`, `rotation`, `brightness`, and extend `set_zone_skydome` to accept the new optional fields (legacy `enabled` mapping) through `Selection.setSkydome`, applying the same validation and returning error outcomes on invalid values, per `contracts/sky-settings.md` (depends T002).
- [X] T006 [P] Migrate `editor/Inspector.fs` `drawSkydome` to the new `Mode` value: a three-mode combo committing `Selection.setSkydome` (choosing `Panoramic` without a reference leaves the setting unchanged), with the existing procedural zenith/horizon colour pickers shown for `Procedural` and the existing undo/colour-buffer behaviour retained; full panorama picker is T016 and rotation/brightness/live gesture are T022–T023 (depends T002).
- [X] T007 [P] Migrate `screen/GameplayScreen.fs` `renderScene` sky draw selection from `sky.Enabled` to `sky.Mode = Procedural` so the existing procedural dome still draws and `Disabled`/`Panoramic` draw nothing until US1 adds the panoramic path (depends T002).
- [X] T008 Update existing compile-broken call sites and fixtures for the new `Settings`/DTO/MCP shapes: `test/SkydomeTests.fs` (Mode/defaults and the `setSkydome` test), `test/ProjectTests.fs` (`authoredZone` sky and the legacy staging DTO literal), `test/ScenarioForkTests.fs` (sky fixture), `test/McpTests.fs` (skydome JSON/tool assertions), and any other `*.fs` compile errors; confirm `dotnet build test/Sugoi.Tests.fsproj` passes with procedural/disabled behaviour preserved (depends T004, T005, T006, T007).

**Checkpoint**: Foundation ready — the project builds on the extended sky value; procedural and disabled skies behave as before; legacy project files still load.

---

## Phase 3: User Story 1 - See a distant skyline from anywhere in a zone (Priority: P1) 🎯 MVP

**Goal**: A zone can render an equirectangular panorama discovered from `assets/skies/`, with the whole image wrapping around the camera, an upright horizon, distinct poles, foreground occlusion and no extra sun, selectable from the Inspector.

**Independent Test**: Use a seamless labelled panorama in an empty zone and in a room with unobstructed windows/foreground objects; walk, rotate and look straight up and down in the editor and in play. Headlessly verify discovery/resolution/validation and shared residency/release.

### Tests for User Story 1

- [X] T009 [P] [US1] Create `test/PanoramicSkydomeTests.fs` and register it in `test/Sugoi.Tests.fsproj` with US1 headless cases: `Assets.discoverSkies` extension/recursion/sorting and missing-folder behaviour, `resolveSkyReference` absolute/escaping rejection, exact 2:1 accept/reject via `Skydome.validateDimensions` and `validateWith` decoder seam (readable/missing/corrupt), and residency sharing/release using a seeded derived cache plus fake loader entry (two compatible acquires share one entry with refcount 2, releasing one keeps the other, releasing the last frees, rotation/brightness changes cause no re-acquire, leaving `Panoramic` releases, `Zone.reconcileSky` transitions and `Failed` state without retry) (depends T002, T003, T008).

### Implementation for User Story 1

- [X] T010 [P] [US1] Add `shaders/skydome_pano.frag` implementing the equirectangular fragment stage in `contracts/sky-render.md` (direction mapping, rotation sign, brightness multiply, gamma encode, sampler set 2 binding 0, uniform set 3 binding 0), compile it to `shaders/skydome_pano.frag.spv` with `glslc`, and add `skydome_pano.frag.spv` to the `CopyShaders` target in `Sugoi.fsproj`.
- [X] T011 [US1] Add `Gpu.SkydomePanoramicPipeline` to `render/Gpu.fs`: create/destroy the pipeline beside `SkydomePipeline` using `skydome.vert.spv` and `skydome_pano.frag.spv` (fragment `loadShader` 1 uniform, 0 storage, 1 sampler; same position-only vertex layout, no depth test/write, no culling, MSAA sample count), wire it into `Gpu.create` and `Gpu.destroy` (depends T010).
- [X] T012 [US1] Extend the renderer in `render/Skydome.fs`: create/own the dedicated sky sampler (U `Repeat`, V `ClampToEdge`, W `ClampToEdge`, linear min/mag/mipmap), reused 16-byte panoramic uniform bytes and one-entry `GPUTextureSamplerBinding` array; implement `drawPanoramic` (camera-centred rotation-only view-projection, bind pipeline/vertex/index/sampler, push `(rotationRadians, brightness)` transform, draw indexed sphere) and release the sampler in `Skydome.release`; keep the procedural `draw` unchanged (depends T002, T011).
- [X] T013 [P] [US1] Add panorama discovery, resolution, validation and residency API to `world/Assets.fs`: `discoverSkies root` (recursive `skies` scan with `.png/.jpg/.jpeg/.bmp/.tga/.webp`, normalized sorted assets-relative paths), `AssetManager.Skies` populated by `scan`, `resolveSkyReference root reference` (empty/absolute/escaping rejection, canonical resolution), `validateSkyReference` (resolve + decode/aspect validation), `acquireSkyWith cacheDir`/`acquireSky`/`releaseSky` over `Loader.Textures` with `MaterialRole.Sky` in a one-shot upload batch (prepare via `Texture.prepareWith`, validate 2:1 on prepared dimensions, return `Result<Skydome.Resident, string>` errors), and update the `test/TestSupport.fs` manager fixture for `Skies` (depends T002, T003).
- [X] T014 [US1] Add per-zone sky residency in `world/Zone.fs` (`mutable SkyResidency : Skydome.Residency` default `Unloaded`, `reconcileSky name zone assets` state machine, `releaseSky zone assets`), wire `state/GameplayState.fs` to reconcile on `applyStaging` and release in `deleteZone`/`replaceZones`, and call `reconcileSky` for the edited zone in `editor/Selection.fs` `setSkydome` (depends T013).
- [X] T015 [P] [US1] In `screen/GameplayScreen.fs`, reconcile every present zone each frame in `update` and choose sky draw in `renderScene` per `contracts/sky-render.md` (`Procedural` → existing draw; `Panoramic` with `Loaded` residency matching the current reference → `Skydome.drawPanoramic`; `Disabled` or mismatch → nothing) (depends T012, T014).
- [X] T016 [P] [US1] Add the minimal Panoramic selection UI: transient `SkyPickError`, `SkyPendingPanoramic` and zone-change tracking fields in `state/EditorState.fs`; update `editor/Inspector.fs` to show the picker combo over `shared.Assets.Skies` in `Panoramic`/pending-without-reference, validate via `Assets.validateSkyReference`, reject invalid picks with the transient reason + expected format leaving settings and undo history unchanged, commit valid picks (mode + reference together when entering) via `Selection.setSkydome`, and leave the zone unchanged when no image is chosen (depends T006, T013, T014).
- [ ] T017 [US1] Run the US1 tests in `test/PanoramicSkydomeTests.fs` and existing suites, fix failures until green, then validate US1 independently via `specs/112-panoramic-skydomes/quickstart.md` §4 items 1–3 (empty-zone panorama, windowed-room occlusion, full turn/poles) and §1 US1 rows (depends T009, T012, T013, T014, T015, T016).

**Checkpoint**: User Story 1 is fully functional and independently testable — a panorama in `assets/skies/` renders behind any zone and occludes correctly.

---

## Phase 4: User Story 3 - Reopen and share authored skies (Priority: P1)

**Goal**: Mode, reference, rotation, brightness and procedural colours round-trip through project and scenario saves, legacy disabled/procedural zones keep their appearance, and a broken active reference shows the disabled appearance with an actionable diagnostic and can be repaired.

**Independent Test**: Round-trip a project with two zones sharing a panorama and different settings, an environment-less zone and a legacy scenario; repeat with a missing/corrupt image and repair it.

### Tests for User Story 3

- [X] T018 [US3] Extend `test/PanoramicSkydomeTests.fs` with US3 cases: full settings round-trip through `Project.encode`/`decode` and scenario capture/fork (two zones sharing one panorama with different rotation/brightness, environment-less zone), legacy DTO without a mode maps `Enabled` true/false to `Procedural`/`Disabled` preserving zenith/horizon/sun, a changed source image is used on the next project load (new revision/cache miss), missing, corrupt and incorrect-aspect active references each transition to `Failed` with one diagnostic naming zone/reference/reason (distinct reasons per cause) and no drawn sky, a valid replacement restores the sky, and `Zone.captureZone`/`occupyZone` (zone delete/world clear undo) preserve and restore the authored sky (depends T009, T004, T014).

### Implementation for User Story 3

- [X] T019 [US3] Implement US3-specific recovery and staging behaviour: in `world/Zone.fs` `reconcileSky` emit exactly one `Diagnostics.reportf "sky '%s': panorama '%s' could not be used: %s"` on the transition to `Failed` (none for inactive modes, no repeats; the reason distinguishes missing/unreadable/corrupt from a non-2:1 aspect), extend `ZoneContents`/`captureZone`/`occupyZone` to carry `Skydome.Settings` so zone delete/world clear undo restores the sky, ensure `state/GameplayState.fs` `applyStaging`/`presentZone`/`stageZone` and `state/Undo.fs` zone-delete undo reconcile restored skies including environment-less zones and that `deleteZone`/`replaceZones` release loaded skies; verify `world/Project.fs` and `world/ScenarioZone.fs` preserve every settings field and adjust any gap (depends T014).
- [ ] T020 [US3] Run the US3 tests in `test/PanoramicSkydomeTests.fs`, `test/ProjectTests.fs` and `test/ScenarioForkTests.fs`, then validate US3 via `specs/112-panoramic-skydomes/quickstart.md` §3 (project/scenario round-trip, legacy fixture, broken-reference diagnostic and repair, picker rejection); fix failures until green (depends T018, T019).

**Checkpoint**: User Story 3 is fully functional and independently testable — authored skies reopen, share and recover correctly.

---

## Phase 5: User Story 2 - Compose the view in the inspector (Priority: P2)

**Goal**: The author composes a panorama in the Inspector with rotation and brightness controls that preview live, each drag is one undo step, mode switches preserve inactive settings, and lighting stays independent of the sky.

**Independent Test**: Assign one panorama to two zones; rotate and dim one, undo and redo the edits, then switch between all three sky modes.

### Tests for User Story 2

- [X] T021 [US2] Extend `test/PanoramicSkydomeTests.fs` with US2 cases: rotation 90°/negative/>360 wrapping, brightness 0/0.5/1/2 accepted and negative/>2/NaN/infinity rejected, mode switches retaining inactive panorama/procedural settings, live preview writes the zone's sky in place and commits exactly one `SetSkydome` step on release, a no-op/return-to-start drag records nothing, undo reverses the whole drag and redo restores the final value in the edited zone only, lighting changes leave the sky unchanged, and per-zone isolation (depends T009, T016).

### Implementation for User Story 2

- [X] T022 [US2] Add the sky gesture to `state/EditorState.fs` (`SkyGesture : (string * Skydome.Settings) option` plus transient reset state) and `editor/Selection.fs` (`previewSkydome` writing the active zone's sky in place and capturing `Before`, `commitSkydomeGesture` pushing one `SetSkydome` via `UndoStack.push` only when changed, clearing the gesture in `setSkydome`, and clearing sky transient state on zone switch/selection change), per `contracts/sky-inspector.md` (depends T016).
- [X] T023 [US2] Complete the `editor/Inspector.fs` sky section per `contracts/sky-inspector.md`: pending-panoramic entry flow, picker over `Assets.Skies` with invalid-selection transient reason + expected format, procedural zenith/horizon colour pickers with live preview and one-step gesture, panoramic bounded rotation drag (0–360°) and brightness drag (0–2) with live preview and one-step gesture, disabled drawing nothing, mode switches preserving inactive settings, and transient UI clearing on zone change (depends T022, T016, T013).
- [ ] T024 [US2] Run the US2 tests in `test/PanoramicSkydomeTests.fs`, then validate US2 via `specs/112-panoramic-skydomes/quickstart.md` §4 items 4–8 (rotation/dim/isolation/undo/mode switch/editor-play agreement) and §3 rejection; fix failures until green (depends T021, T023).

**Checkpoint**: All user stories are independently functional — composition, live preview and reversibility work.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Validate the complete feature against the spec, contracts and quickstart; confirm no unrelated behaviour changed.

- [X] T025 [P] Document the `assets/skies/` panorama source folder and assets-root-relative reference convention in `assets/README.md` (and any other project documentation that lists asset folders or sky settings), matching `spec.md` assumptions and `data-model.md`.
- [X] T026 Run the full build and test suite (`dotnet build Sugoi.fsproj`, `dotnet build test/Sugoi.Tests.fsproj`, `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`), fix type/compile/diagnostic/compile-order issues introduced across `Sugoi.fsproj` and the test project, and record any known pre-existing unrelated failures.
- [ ] T027 Execute the complete `specs/112-panoramic-skydomes/quickstart.md` §1–§4 validation (headless rows, residency/memory report ≤ 11 MiB shared and zero uploads on rotation/brightness edits, project/scenario/diagnostics, visual acceptance incl. SC-002/SC-003 measurements) and record results; confirm implementation matches `contracts/` and `data-model.md`.
- [X] T028 Review the changed files (`render/Skydome.fs`, `render/Gpu.fs`, `world/Assets.fs`, `world/Zone.fs`, `world/Project.fs`, `editor/Inspector.fs`, `editor/Selection.fs`, `state/EditorState.fs`, `state/GameplayState.fs`, `screen/GameplayScreen.fs`, `mcp/Tools.fs`, `shaders/skydome_pano.frag`, `test/`) for per-frame allocations in the reconcile/draw paths, dead code or unused APIs, procedural/cache behaviour unchanged, and unused shader/pipeline resources; clean up as needed and re-run the affected tests.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories.
- **User Story 1 (Phase 3)**: Depends on Foundational (T002–T008).
- **User Story 3 (Phase 4)**: Depends on Foundational and US1 residency/render APIs (T009, T012–T016); it shares `test/PanoramicSkydomeTests.fs` with US1.
- **User Story 2 (Phase 5)**: Depends on Foundational and US1 controls/picker (T009, T016); it shares `test/PanoramicSkydomeTests.fs` with US1/US3 and builds on `editor/Selection.fs`/`Inspector.fs`.
- **Polish (Phase 6)**: Depends on all user stories, as desired.

### User Story Dependencies

- **US1 (P1)**: Foundation-only dependency; delivers the MVP (discovered, validated and rendered panorama).
- **US3 (P1)**: Integrates with US1 residency/acquire/release and the foundational DTO; adds recovery diagnostics, staging round-trip verification and repair.
- **US2 (P2)**: Integrates with US1's picker and residency; adds rotation/brightness controls, live preview and one-step gestures.

### Within Each User Story

- Tests (T009/T018/T021) are written before their story's implementation and must fail until it lands.
- Models/types (T002) before persistence/MCP (T004–T005) and story services.
- Assets API (T013) before Zone residency (T014), which precedes screen draw/reconcile (T015) and Inspector picker (T016).
- US3 tests precede US3 diagnostics/staging implementation; US2 tests precede gesture/Inspector implementation.
- A story is complete before moving to the next priority; US3 and US2 are independent of each other after US1/foundational.

### Parallel Opportunities

- **Foundational**: T003 (core role/report), T004 (project DTO), T005 (MCP), T006 (Inspector mode migration) and T007 (GameplayScreen procedural check) touch different files and can run in parallel after T002; T008 (existing test fixtures) waits for T004–T007.
- **US1**: T009 (tests) and T010 (shader) can start together; T012 (renderer) and T013 (Assets API) touch different files and can run in parallel after their prerequisites; T015 (screen) and T016 (Inspector/EditorState) can run in parallel after T012/T013/T014.
- A new story's tests (T018/T021) can be written alongside unrelated polish, but the shared test module means US3 and US2 test edits are sequential.

---

## Parallel Example: User Story 1

```bash
# After Foundational (T002–T008):
Task: "T009 [P] [US1] Create test/PanoramicSkydomeTests.fs and register it in test/Sugoi.Tests.fsproj"
Task: "T010 [P] [US1] Add shaders/skydome_pano.frag, compile .spv, add to Sugoi.fsproj CopyShaders"

# After T011 (pipeline) and T002/T003:
Task: "T012 [US1] Extend render/Skydome.fs renderer (sky sampler, drawPanoramic)"
Task: "T013 [P] [US1] Add discovery/resolution/validation/acquireSky/releaseSky in world/Assets.fs"

# After T012/T013/T014:
Task: "T015 [P] [US1] Reconcile skies and select panoramic draw in screen/GameplayScreen.fs"
Task: "T016 [P] [US1] Add minimal Panoramic picker UI in editor/Inspector.fs + EditorState.fs"
```

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 setup check and Phase 2 foundation.
2. Complete Phase 3: shader/pipeline/renderer, `assets/skies` discovery/validation/residency, per-zone reconcile and minimal Inspector picker.
3. **STOP and VALIDATE**: Run US1 headless tests and the US1 quickstart visual checks (empty zone full turn/poles, windowed-room occlusion). This is the MVP.

### Incremental Delivery

1. Foundation → build/test green with disabled/procedural behaviour and legacy project files.
2. US1 → panoramic image renders and is selectable from the Inspector.
3. US3 → project/scenario round-trip, legacy appearance and broken-reference recovery verified.
4. US2 → rotation/brightness composition with live preview and one-step undo.
5. Polish → full build/test and complete quickstart/contract review.

### Parallel Team Strategy

The shared files (`render/Skydome.fs`, `world/Assets.fs`, `world/Zone.fs`, `editor/Inspector.fs`, `test/PanoramicSkydomeTests.fs`) limit parallel coding. After foundation, one implementer can run the US1 tasks in order while a second prepares the shader/pipeline and test fixtures; US3 and US2 should follow US1 sequentially because they build on its APIs and shared test module.

---

## Notes

- Tests are included because FR-011 explicitly requires device-free verification; run them with `DOTNET_ROLL_FORWARD=Major` if the host lacks the .NET 10 runtime.
- `[P]` tasks assume the repository's single-project layout and different files; never parallelise edits to the same file.
- This feature leaves all existing environment assets untouched; the acceptance classroom fixture is assumed provided separately (clarification 3).

---

## Phase 7: Convergence

- [X] T029 Retry a failed same-reference sky residency when its repaired image is selected again (reset `Failed` for that reference before reconciling, e.g. in `editor/Selection.fs` / `editor/Inspector.fs` / `world/Zone.fs`), and add a headless regression test in `test/PanoramicSkydomeTests.fs` proving an in-place-repaired panorama restores the sky per FR-009 (partial).
- [X] T030 Add a headless zone-isolation test in `test/PanoramicSkydomeTests.fs` with two present zones: editing, live-previewing and undoing one zone's sky must leave the other zone's sky settings and sky residency unchanged per FR-011 (partial).
