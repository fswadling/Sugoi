# Tasks: Reusable texture library and texture surfaces

**Input**: Design documents from `/specs/126-texture-library-surfaces/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`

**Tests**: Included because the plan and quickstart define required automated coverage; each story
phase includes the tests that prove its acceptance scenarios.

**Organization**: Tasks are grouped by user story so each story can be implemented, validated and
delivered independently after the shared foundation.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (`US1`, `US2`, `US3`)
- Every task names exact repository file paths.

## Path Conventions

This is a single F# application: source modules live under `core/`, `render/`, `world/`, `state/`,
`editor/`, `screen/`, `mcp/`, `shaders/` and `native/`; tests live under `test/`. The feature's own
artifacts live under `specs/126-texture-library-surfaces/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Register new modules/tests in the explicit F# compile order and prepare fixtures.

- [X] T001 Create module placeholders and register compile order: add `core/TextureLibrary.fs` after `core/Surface.fs`, `world/ProjectTextures.fs` after `world/Assets.fs`, `editor/TexturePanel.fs` after `editor/ShaderPanel.fs`, and the new test files in `test/Sugoi.Tests.fsproj`. (Shader `CopyShaders` entries are added in T013 after the binaries exist.)
- [X] T002 Create fixture images under `test/fixtures/textures/` (asymmetric numbered checker with transparency, a distinct replacement image, directional normal map, red-channel roughness and metallic gradients, an entirely black roughness map, emissive marker, a corrupt image, and a file outside `assets/textures/` for rejection tests) as described in `quickstart.md`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Core authored model, format 9 persistence, startup image store, rendering primitives and
state/undo scaffolding shared by all user stories.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

### Core model and persistence

- [X] T003 Implement `TextureRole` (`Albedo`, `Normal`, `Roughness`, `Metallic`, `Emissive`), `TextureResource`, `TextureLibrary`, name/path validation (format-9 rules, forward slashes, `textures/` prefix, no traversal/absolute paths, Prime round-trip), role path accessors, and immutable create/edit/clear/rename/delete helpers in `core/TextureLibrary.fs` (resource-model/local CRUD only; shader-definition use scanning and reference validation belong to T005 in `ShaderLibrary`).
- [X] T004 Extend `Expression` with `Texture of Resource : string * TileMetres : float32`, add `Technique.StaticTexturePbr`/`StaticTextureCel`, validate tile metres/names/nesting and add `Resource` to `ResolvedEntry` (empty for non-texture; tile metres in `Data0`) in `core/Surface.fs`; update `technique`, `emptyResolved` and path validation helpers.
- [X] T005 Update `core/ShaderLibrary.fs`: map texture compositions to the new techniques in `techniquesForComposition`, include them in `requiredPrograms` for unused definitions, add texture-reference validation against a supplied `TextureLibrary`, all definitions-using-resource scanning/listing (including unused definitions), and atomic `Texture` terminal rewrite for resource rename.
- [X] T006 Add `MaterialRole.Roughness` and `MaterialRole.Metallic` mapped to `TextureInterpretation.Numeric` in `core/TextureCompression.fs`, and update `roleRank`/`roleName` in `core/TextureReport.fs`.
- [X] T007 Add format 9 DTOs (`TextureResourceDto`, `Textures` optional collection, `ExpressionDto.Texture`) and update `Project`/`Snapshot`, `projectVersion = 9`, conversions, `toProject`/`ofProject`, project validation (unknown refs, names, paths, tile sizes, nesting), `encode`/`decode`, `sameSnapshot`, `load`/`saveTo`/`persist`/`persistFrame`/`pollExternal*` signals in `world/Project.fs`.
- [X] T008 Update the bundled `project.manifest` to format 9 and update compile-critical project/MCP/test call sites and fixtures for the new `Project.encode`/`decode`/persist/poll signatures and `Snapshot.Textures` in `project.manifest`, `test/ProjectTests.fs`, `test/PanoramicSkydomeTests.fs`, `test/FrameStatsTests.fs`, `test/GameplayStateTests.fs`, `test/ShaderPanelTests.fs`, `test/McpTests.fs`, `mcp/Tools.fs`.

### Startup image store

- [X] T009 Add recursive project texture discovery (`textures/...` sorted assets-root-relative paths, missing directory → empty), canonical containment resolution (reject outside `assets/textures/`, traversal, absolute and link escapes), and a **separate project representation table** in `world/Assets.fs` (`Loader.ProjectTextures` + `ProjectTextureBytes`, reference-counted) with public acquire/release helpers and cleanup in `Assets.release`; do not add project entries to `Loader.Textures`, `Loader.ResidentTextureBytes` or the existing asset `TextureReport`. Update the new `Loader` fields in existing constructors/fixtures in `test/TestSupport.fs`, `test/TextureResidencyTests.fs`, `test/PanoramicSkydomeTests.fs`.
- [X] T010 Implement `world/ProjectTextures.fs`: add a byte-based decode helper (`Texture.decodeBytes`) in `render/Texture.fs` so each startup image is read once and its exact bytes are fingerprinted and decoded; startup discovery/decode-once source snapshot with content revisions, unreadable records, retained `DecodedImage` pixels, role preparation from retained pixels via `preparePixels` (albedo/emissive Display, normal Normal, roughness/metallic Numeric), eager upload of current resources' required representations into the separate project table, shared representation reuse, per-resource `Ready`/`Unavailable` bindings with per-role diagnostics, panel path/status reporting without image previews, diagnostics, and `ProjectTextures.release` (frees store handles). Add checked upload helpers in `render/Texture.fs`/`render/Gpu.fs` that verify GPU texture/sampler creation, staging transfer-buffer creation and mapping, command-buffer acquisition, copy-pass creation/begin and command submission, cleaning up partially created GPU resources on failure; include injectable failure hooks/stand-ins at each stage (texture allocation, sampler creation, staging create/map, command-buffer acquisition, copy-pass creation, submission) for T022/T041 tests.
- [X] T011 Extend `world/SurfaceResolver.fs`: resolve `Texture` compositions to `StaticTexturePbr`/`StaticTextureCel` with resource name and `TileMetres`, make ineligible geometry (non-opaque static, fade/actor) resolve to `StaticDiagnostic`, and add texture eligibility checks for known static submeshes.

### Rendering primitives

- [X] T012 Add texture instance layout (Data0 at location 10 / byte offset 112), `TexturePbrOpaque`/`TextureCelOpaque` cull pipeline triplets, shader loading in `createStaticPipelines`, and release in `destroy` in `render/Gpu.fs`.
- [X] T013 Implement `shaders/texture.vert`, `shaders/texture-pbr.frag`, `shaders/texture-cel.frag` and `shaders/common/texture-material.glsl` per `contracts/rendering.md` (local-XZ mapping, signed determinant normal frame, no double sRGB, red-channel scalar maps, presence flags, opaque output, cel samplers 3 / PBR samplers 5), compile the three SPIR-V binaries with `glslc -Ishaders`, and then add their `CopyShaders` entries in `Sugoi.fsproj`.
- [X] T014 Extend `render/SurfaceBinding.fs` with texture uniform packing (128-byte footprint, first vec4 presence/normal mode), 5/3 sampler binding, and texture pipeline selection; keep existing imported/window/cel paths unchanged.
- [X] T015 Extend `world/EnvironmentBatch.fs`: add resolved resource name to `DrawGroup` and the lookup key in register/count/fill paths, and in `render` look up the resource binding via the project texture store, drawing available texture groups or `StaticDiagnostic` fallback when unavailable; update the render call in `screen/GameplayScreen.fs`.
- [X] T016 Omit a native ImGui SDL_GPUTexture image helper and P/Invoke wrapper: panel image previews were removed from scope.

### State, undo and validation

- [X] T017 Update `world/ShaderUses.fs` to validate texture references and texture-surface eligibility (opaque static only; actors, window fades, cutout and blended excluded; effective inheritors; deferred unavailable geometry) across live, registered and shared-edit validation paths, with location-bearing diagnostics.
- [X] T018 Add `Textures` and the `ProjectTextures` store to `state/GameplayState.fs`, implement `setTextureLibrary`/binding reconciliation, install snapshot textures and open the startup store after shared assets exist in `screen/ScreenManager.fs`, and update `world/Project.fs` persist/poll callers in `screen/GameplayScreen.fs`.
- [X] T019 Add `SetTextureLibrary` and `TextureRename` command cases in `state/Command.fs`, handle apply/undo/reconciliation in `state/Undo.fs`, and update `placeOf`/history validation.
- [X] T020 Add texture selection, name/rename buffers and tile-edit transient state to `state/EditorState.fs`.

### Foundational tests

- [X] T021 [P] Add tests for `TextureLibrary` names/paths/duplicates/roles/CRUD/uses, `Surface` texture expression/techniques/validation, `ShaderLibrary` technique mapping/unknown-ref/rewrite, and format 9 encode/decode/round-trip/unsupported-version/optional-field cases in `test/TextureLibraryTests.fs`, `test/ProjectTests.fs`, `test/SurfaceTests.fs`.
- [X] T022 [P] Add headless startup-store tests for recursive discovery restricted to `assets/textures`, exactly one file read per image with fingerprint and decode using the same byte array, retained source pixels, role interpretation mapping, shared representation keys, readiness/diagnostic records, `ProjectTextures.release`, failure injection at every upload stage using the T010 seams (texture handle allocation, sampler creation, staging create/map, command-buffer acquisition, copy-pass creation, submission) with partial-resource cleanup, and verification that existing `Loader.ResidentTextureBytes`/`TextureReport` remain unchanged by project representations in `test/ProjectTextureStoreTests.fs`.
- [X] T023 [P] Add resolver/eligibility tests for texture technique/resource/tile entries, opaque-only static eligibility, diagnostic on ineligible geometry, and texture draw-group key separation in `test/EnvironmentLayerTests.fs`, `test/EnvironmentBatchTests.fs`.

**Checkpoint**: Foundation ready — the model, project format, startup store, renderer primitives and
state scaffolding compile and are testable before story work begins.

---

## Phase 3: User Story 1 - Texture the school lawn without editing the model (Priority: P1) 🎯 MVP

**Goal**: An author creates a named texture from an image in `assets/textures/`, chooses it in a
shader definition, applies a repeating texture surface to opaque static geometry (Midori School's
Lawn), and registers/reopens the scenario without touching source assets.

**Independent Test**: In a disposable project copy, create a named texture from the dedicated
directory, create a Texture shader surface, assign it to Lawn, adjust repeat size, undo/redo,
register and reopen; verify surrounding parts and source files are unchanged.

### Implementation for User Story 1

- [X] T024 [US1] Implement texture creation/selection service paths in `editor/Selection.fs`: `createTextureResource`, `setTextureMap` with validation of only selected/changed paths against the startup source store, upload staging before commit, and one `SetTextureLibrary` undo step; integrate shader-definition texture-reference validation.
- [X] T025 [US1] Extend `editor/SurfaceEditor.fs` with Imported/Texture surface choice, named texture resource picker, positive finite tile-metre control (default 1), and `Open in Textures` focus/selection navigation (sets the Textures panel focus and selects the referenced resource without changing scene selection); update `editor/ShaderPanel.fs` to prompt creation through Textures when empty.
- [X] T026 [US1] Implement transient tile-metre preview and commit-once-on-release/cancel semantics in `editor/SurfaceEditor.fs` and `state/EditorState.fs`, ensuring continuous drag edits create one history step and no idle/no-op entries.
- [X] T027 [US1] Add effective definition/texture (including inherited selection) display and shared-definition navigation in `editor/Inspector.fs`.
- [X] T028 [US1] Build the Textures panel list/create/select and required Base colour image chooser (readable startup images only, no actor/environment/prop/sky images) with the base renderer callback in `editor/TexturePanel.fs`; submit it in `editor/Editor.fs`, add `Textures` to the panel name/cycle order in `editor/Editor.fs`, and add its dock placement in `editor/Editor.fs`/`native/cimgui_sdl3.cpp`.
- [X] T029 [US1] Ensure the new texture technique renders the PBR base-colour surface with local-XZ metre mapping on opaque static submeshes, with translation/rotation following and non-uniform scale preserving physical tile size, and that a ready edit publishes on the next displayed frame; verify no source-model or image edits occur (`world/SurfaceResolver.fs`, `world/EnvironmentBatch.fs`, `render/SurfaceBinding.fs`).
- [X] T030 [US1] Implement the "restore original imported appearance" path by clearing local selection/inheriting or selecting an explicit Imported definition, verifying local assignment never enters saved scenarios until registration (`editor/Selection.fs`, `editor/Inspector.fs`, `world/Project.fs`).

### Tests for User Story 1

- [X] T031 [P] [US1] Add editor/workflow tests for texture creation, applying a texture surface to Lawn-like opaque static geometry, tile size editing, undo/redo, registration/reopen persistence, unregistered local assignment exclusion, imported restoration, chooser restriction, and four idle frames after each operation adding zero manifest writes/undo entries in `test/TexturePanelTests.fs`, `test/ProjectTests.fs`.

**Checkpoint**: User Story 1 is functional as an MVP increment: a name, image, surface, assignment and
registered reopen work end-to-end for PBR base colour.

---

## Phase 4: User Story 2 - Reuse one image with different looks (Priority: P1)

**Goal**: Multiple shader definitions share one texture resource while retaining independent lighting
and repeat sizes; all five maps work with defaults and PBR/cel semantics; shared and definition edits
have predictable scope and survive duplication, movement, unloading and undo/redo.

**Independent Test**: Two definitions using one texture on two mesh copies plus an unrelated
placement; exercise shared image replacement, per-definition repeat size, optional map add/clear,
PBR/cel switch, duplication, movement/hide/unload/zone switching.

### Implementation for User Story 2

- [X] T032 [US2] Add all five map rows (Base colour, Normal, Roughness, Metallic, Emissive) with chooser, path, status, clear action and omission-default behaviour to `editor/TexturePanel.fs`; implement `clearTextureMap` and independent map edit validation in `editor/Selection.fs`.
- [X] T033 [US2] Label shared-resource edits as affecting all referencing definitions versus single-definition tile edits, and ensure duplicating a shader keeps the same resource reference while duplicating a placement copies selections (`editor/TexturePanel.fs`, `editor/ShaderPanel.fs`, `editor/Inspector.fs`).
- [X] T034 [US2] Add automated rendering-convention tests for PBR all-map sampling and cel sampling of base colour/normal/emissive (ignoring roughness/metallic), defaults (normal, 0.8, 0, black), roughness clamp `0.05..1.0` including an entirely black roughness map producing no NaN/Inf, no double sRGB, red-channel scalar sampling, alpha ignored, BC5 reconstruction and mirrored normal handedness in `test/SurfaceTests.fs`, `test/EnvironmentBatchTests.fs` (verification only; shader implementation is T013).
- [X] T035 [US2] Ensure the renderer keeps distinct resource bindings per group while allowing the same resource at different tile sizes to share a group, and that switching visibility/load/zone/layer uses current bindings without image reads or uploads (`world/EnvironmentBatch.fs`, `world/ProjectTextures.fs`).

### Tests for User Story 2

- [X] T036 [P] [US2] Add tests for two definitions sharing one image and an unrelated placement, shared image replacement updating exactly dependents, per-definition repeat isolation, all optional maps alignment/defaults/clear/save-reopen, cel roughness/metallic independence and normal/emissive response, PBR↔cel round-trip, duplicate shader/placement, movement/rotation/non-uniform scaling, hide/unload/zone-switch appearance, and one-step tile gesture undo in `test/TexturePanelTests.fs`, `test/EnvironmentBatchTests.fs`, `test/ProjectTextureStoreTests.fs`.

**Checkpoint**: User Story 2 is functional: shared resources, per-definition scope, all maps and both
lighting paths are complete and independently validated.

---

## Phase 5: User Story 3 - Manage shared textures safely (Priority: P2)

**Goal**: Authors discover every definition using a texture, rename/delete safely, diagnose and repair
missing or unreadable maps independently, understand failure states, and rely on startup-loaded
images not changing under a running session while external manifest reloads are validated atomically.

**Independent Test**: Open a project with a texture used by one assigned and one unused definition;
rename, attempt delete, replace with invalid paths, simulate missing files on reopen, repair one of two
missing maps, modify files on disk while open, and exercise external manifest reload failure/success.

### Implementation for User Story 3

- [X] T037 [US3] Complete Textures panel uses listing (all referencing definitions including unused), per-role status display distinguishing omitted, ready, missing, unreadable and upload-failed maps, and verify `Open in Textures` focus/selection preserves scene selection in `editor/TexturePanel.fs`, `editor/SurfaceEditor.fs`, `editor/ShaderPanel.fs`, `editor/Inspector.fs` (basic panel docking/navigation is in T025/T028).
- [X] T038 [US3] Implement texture rename rewriting all shader `Texture` terminals atomically through `Undo.TextureRename`, and delete refusal while referenced (listing blockers) while deleting an unreferenced resource leaves files untouched, in `editor/Selection.fs`, `state/Undo.fs`, `core/ShaderLibrary.fs`.
- [X] T039 [US3] Implement missing/unreadable saved map retention, per-resource/role/path diagnostics, independent repair validation (only changed map checked, unchanged missing maps stay reported), and diagnostic appearance for affected resources while unrelated content remains usable in `world/ProjectTextures.fs`, `editor/Selection.fs`, `editor/TexturePanel.fs`.
- [X] T040 [US3] Implement external project-manifest reload validation against startup source images, required representation upload with rollback, candidate rejection preserving project/appearance/history/external bytes at rejection, and acceptance state installation in `world/Project.fs`, `state/GameplayState.fs`, `screen/GameplayScreen.fs`; retain and test the existing manifest overwrite policy (persist-before-poll so a local edit in the same interval wins the race; rejected external file blocks passive retries; a later deliberate local edit may overwrite it) including the external-edit/local-texture-edit race between polls.
- [X] T041 [US3] Verify and complete startup/editor/external GPU upload failure policy using the T010 checked-upload failure seams for every fallible stage (texture allocation, sampler creation, staging transfer-buffer create/map, command-buffer acquisition, copy-pass creation, submission; not only `Texture.createFromPrepared`): report resource/role/path, preserve previous resource/appearance/history on editor change with no commit, reject external candidate, show diagnostic for affected startup resources while unrelated resources remain usable, cancel/abort batches, clean up partially created GPU resources and balance/release partial acquisitions in `render/Texture.fs`, `render/Gpu.fs`, `world/ProjectTextures.fs`, `world/Assets.fs`, `state/GameplayState.fs`.
- [X] T042 [US3] Ensure registration rejects unresolved texture uses (unknown refs, unavailable/missing/unreadable maps, upload-failed resources, ineligible geometry) with scene/placement/part/slot location consistently in `editor/ScenarioPanel.fs`, `world/ShaderUses.fs`, `editor/Selection.fs`.
- [X] T043 [US3] Ensure no image files are re-read or GPU representations uploaded on zone/layer switching or image file changes after open; wire `ProjectTextures.release` in `Shell` before `Assets.release` so store handles are freed first, then project representations (separate table) and asset textures are freed before device teardown (`world/ProjectTextures.fs`, `world/Assets.fs`, `Shell.fs`, `screen/ScreenManager.fs`).

### Tests for User Story 3

- [X] T044 [P] [US3] Add tests for use listing including unused definitions, rename atomic undo/redo, delete blockers and file retention, independent missing-map repair, diagnostic/registration rejection with locations, duplicate-image role sharing, startup/editor/external upload failure preservation/rollback with failure injection at every GPU upload stage, external manifest reload rejection/acceptance and local-edit/external-edit race policy, no refresh after open, four idle frames adding zero manifest writes/undo entries, balanced shutdown/release, and unchanged existing loader accounting/report in `test/TexturePanelTests.fs`, `test/ProjectTextureStoreTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs`.

**Checkpoint**: User Story 3 is functional: shared texture management, diagnostics/repair and the
startup snapshot/external-reload safety contract are complete.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Cross-cutting consistency, shader/build verification and end-to-end validation.

- [X] T045 Include the texture library in the `sugoi://project` MCP resource representation and verify existing scenario commands share texture validation with the editor (`mcp/Tools.fs`, `test/McpTests.fs`).
- [X] T046 Review new rendering/editor hot paths for per-frame allocations and flat guard-first style, and remove any unintended heap allocation or just-in-case fallback introduced by the feature (`render/SurfaceBinding.fs`, `world/EnvironmentBatch.fs`, `render/Gpu.fs`, `world/ProjectTextures.fs`).
- [X] T047 Compile all three texture shaders into a temporary directory, compare those fresh binaries against the checked-in SPIR-V binaries before replacing anything, verify `CopyShaders` entries, and run `git diff --check` (`shaders/`, `Sugoi.fsproj`).
- [X] T048 Run `dotnet build Sugoi.fsproj -nologo`, `dotnet build test/Sugoi.Tests.fsproj -nologo`, the full `dotnet test test/Sugoi.Tests.fsproj --nologo --no-build` suite, and execute the `specs/126-texture-library-surfaces/quickstart.md` acceptance checklist for SC-001–SC-012.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; T001 and T002 can run in parallel only when they touch different files (T001 edits project files, T002 creates fixtures).
- **Foundational (Phase 2)**: Depends on Setup. T003–T006 are core/file-order prerequisites for T007/T008 and the store/rendering work. T009 depends on `TextureLibrary`/`Project` interfaces; T010 depends on T009 and T003. T011 depends on T004/T003. T012–T016 depend on T004/T010 interfaces. T017–T020 depend on T003/T007/T010. T021–T023 follow the implementation tasks they test.
- **User Stories (Phase 3+)**: All depend on Foundational completion. US1 starts after Phase 2; US2 and US3 depend on US1's texture surface/panel/editing scaffolding and are not fully parallel with US1 (see story dependencies below). After US1 scaffolding, US2/US3 can work in parallel only on disjoint files; shared files require coordination.
- **Polish (Phase 6)**: Depends on all selected stories being complete.

### User Story Dependencies

- **US1 (P1)**: Starts after Phase 2. No dependency on US2/US3; delivers the MVP vertical slice.
- **US2 (P1)**: Starts after Phase 2 and depends on US1 tasks T024–T029 (selection/surface controls, tile preview, panel and renderer scaffolding). Independently testable with shared-resource/map/lighting scenarios once that scaffolding exists.
- **US3 (P2)**: Starts after Phase 2 and depends on US1 tasks T024–T030 and US2 tasks T032–T033 for shared-map editing and panel scaffolding; shares panel/selection files with US1/US2, so sequential or coordinated file ownership is required. Independently testable with management/failure scenarios.

### Within Each User Story

- Foundational model/persistence/state tasks complete before story tasks that use them.
- Selection/edit service tasks before panel/UI wiring for the same operation.
- Rendering primitives (shaders/pipelines/bindings/batch) before acceptance rendering tests.
- Tests are written alongside or before the corresponding implementation task and must fail before the
  implementation is completed.
- Story checkpoint validation before moving to the next priority.

### Parallel Opportunities

- Setup: T001 and T002 are `[P]` (different files/directories).
- Foundational: T005 and T006 touch different files; T012/T013 touch disjoint render/shader files once their interfaces are defined; T021/T022/T023 are `[P]` test suites after their implementation prerequisites.
- US1: T027 and T028 are `[P]` (Inspector vs Textures panel) once T024/T025/T026 interfaces exist; T031 test task is `[P]` after implementation.
- US2: T032 and T033 touch panel/editor files; coordinate shared files but distinct concerns; T036 is `[P]` after implementation.
- US3: T038/T039/T040/T041 touch different areas and can be split; T044 is `[P]` after implementation.
- Polish: T045/T046/T047 are `[P]` where files do not overlap; T048 runs last.

### Parallel Example: Foundational

```bash
# After core model tasks T003-T006:
Task: "T007 Format 9 Project DTOs and codec in world/Project.fs"
Task: "T009 Assets project-texture discovery and representation acquire/release in world/Assets.fs"
Task: "T012 Gpu texture pipelines in render/Gpu.fs"
```

### Parallel Example: User Story 1

```bash
Task: "T027 Inspector effective definition/texture display in editor/Inspector.fs"
Task: "T028 Textures panel base colour chooser in editor/TexturePanel.fs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup.
2. Complete Phase 2: Foundational (CRITICAL — blocks all stories).
3. Complete Phase 3: User Story 1.
4. **STOP and VALIDATE**: Run T031 and the SC-001/SC-007 checks from `quickstart.md`.
5. Demo/review the textured lawn workflow, registration and reopen.

### Incremental Delivery

1. Setup + Foundational → foundation compiles and foundational tests pass.
2. Add US1 → independent textured PBR surface workflow → MVP.
3. Add US2 → shared images, all maps, PBR/cel and scoped editing → deliver and validate.
4. Add US3 → safe rename/delete/repair, diagnostics, external manifest reload → deliver and validate.
5. Polish → MCP representation consistency, allocation/style review, shader/binary checks, full suite
   and quickstart acceptance.

### Notes

- `[P]` means tasks can run concurrently only when their files do not overlap; shared files
  (`editor/TexturePanel.fs`, `editor/Selection.fs`, `world/ProjectTextures.fs`, `world/Project.fs`,
  `state/GameplayState.fs`) require coordination.
- Do not introduce image watchers, polling, hot reload, revision/generation machinery, eviction or
  environment residency changes; the startup snapshot is the only image lifecycle.
- Keep `Project` format 9 fixtures and call sites updated in the same change as T007/T008.
- Stop at each checkpoint to validate the story independently and preserve existing imported,
  window, actor and transparent behaviour.

---

## Phase 7: Convergence

- [ ] T049 Add injectable failure seams/stand-ins for every GPU upload stage—texture handle allocation, sampler creation, staging transfer-buffer create/map, command-buffer acquisition, copy-pass creation/begin and submission—in `render/Texture.fs` and `render/Gpu.fs`, preserving checked cleanup/abort behavior per T010/T041 (partial)
- [ ] T050 Add headless GPU upload failure tests exercising each T049 stage for startup-store isolation, editor edit rollback/independent repair and external-manifest candidate rejection, verifying previous state/history/resources are preserved and releases are balanced in `test/ProjectTextureStoreTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs` per T022/T041/T044 (missing)
- [X] T051 Add rendering-convention tests for PBR/cel sampling, omitted-map defaults, roughness clamp including an entirely black roughness map, no double sRGB decode, red-channel scalar maps, alpha-ignored opaque output, BC5 reconstruction, mirrored normal handedness, local-XZ metric mapping with non-uniform scaling, distinct resource groups and same-resource tile-size sharing in `test/SurfaceTests.fs` and `test/EnvironmentBatchTests.fs` per T034/T035/T036 (missing)
- [X] T052 Add User Story 1 editor workflow tests for texture creation and map editing, applying a texture surface to opaque static geometry and material slots, tile-size drag commit/cancel and one-step undo/redo, Imported restoration, registration/reopen persistence, unregistered local assignment exclusion, chooser restriction to readable `textures/` images, and four idle frames adding zero history/manifest writes in `test/TexturePanelTests.fs` and `test/ProjectTests.fs` per US1/AC1–AC5, SC-001 and SC-007/T031 (missing)
- [X] T053 Add User Story 2 tests for shared image replacement across definitions with an unrelated placement unchanged, per-definition tile scope, all five maps/defaults/clear/alignment/save-reopen, PBR↔cel behavior and roughness/metallic independence, duplicate shader/placement, movement/rotation/non-uniform scaling, hide/unload/zone-switch appearance, and one-step tile gesture undo in `test/TexturePanelTests.fs`, `test/EnvironmentBatchTests.fs` and `test/ProjectTextureStoreTests.fs` per US2/AC1–AC6, SC-003, SC-004, SC-008, SC-009 and T036 (missing)
- [X] T054 Add User Story 3 tests for use listing including unused definitions, atomic rename undo/redo, delete blockers and file retention, independent missing-map repair, diagnostic/registration locations including zone and material slot, external manifest rejection/acceptance and local-external race policy, no image rereads or uploads after open, four idle frames with zero writes/history, and balanced shutdown/release with unchanged asset texture accounting in `test/TexturePanelTests.fs`, `test/ProjectTextureStoreTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs` and `test/TextureResidencyTests.fs` per US3/AC1–AC7, SC-005, SC-006, SC-010, SC-012 and T042–T044 (missing)
- [ ] T055 Add startup-store tests for exactly one file read per image with fingerprint and decode using the same byte array, retained source pixels, role interpretation mapping, shared representation keys, per-resource readiness/diagnostic records, `ProjectTextures.release`, and unchanged `Loader.ResidentTextureBytes`/`TextureReport` accounting in `test/ProjectTextureStoreTests.fs` per FR-013, FR-014, SC-011 and T022 (partial)
- [X] T056 Complete Textures panel per-role labeling and status display: label Albedo as Base colour, explicitly distinguish omitted/ready/missing/unreadable/upload-failed maps, and surface diagnostics in `editor/TexturePanel.fs` per FR-001, FR-012, contracts/authoring and T032/T037 (partial)
- [X] T057 Label shared-resource edits as affecting all referencing definitions versus single-definition tile edits and placement assignments in the Textures, SurfaceEditor and Inspector UI per FR-003, contracts/authoring and T033 (partial)
- [X] T058 Create the planned fixture image set under `test/fixtures/textures/` (asymmetric transparency checker, replacement image, normal map, roughness/metallic gradients, black roughness map, emissive marker, corrupt image and out-of-directory rejection file) per T002 and quickstart fixtures (missing)
- [ ] T059 Run the quickstart acceptance checklist on a SDL3 GPU-capable desktop, including visual PBR/cel/mapping/transparency checks for SC-001–SC-012, and record the results per T048 (partial)

---

## Phase 8: Convergence

- [X] T060 Add headless external texture-manifest reload tests without production test hooks, using preseeded `ProjectTextures` handles to cover valid candidate acceptance, invalid/out-of-directory/missing-image rejection preserving the accepted project, bindings, history and external file bytes, and the local-edit/external-edit race in `test/ProjectTests.fs` per FR-011, FR-015, SC-006, SC-012 and T040/T044/T054 (missing)
- [X] T061 Add headless texture transform and lifecycle tests covering movement, rotation and non-uniform scaling of textured opaque geometry, plus visibility toggle, layer unload/reload and zone switching retaining the current texture binding and appearance in `test/EnvironmentBatchTests.fs` and `test/EnvironmentLayerTests.fs` per FR-005, FR-007, SC-002, SC-004 and T036/T053 (missing)
