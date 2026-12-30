# Tasks: Actors in the Project Shader Library

**Input**: [Spec 125](spec.md), [plan](plan.md), [research](research.md), [data model](data-model.md), [authoring contract](contracts/authoring.md), [rendering contract](contracts/rendering.md), [MCP contract](contracts/mcp.md) and [quickstart](quickstart.md).

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/` and `quickstart.md` are complete.

**Tests**: Acceptance checks are included because the spec's success criteria and quickstart define required validation evidence. Write them before the corresponding implementation tasks where they are listed first.

**Organization**: Tasks are grouped by user story so each story can be implemented and validated independently. Paths start at the Sugoi repository root. Follow `AGENTS.md` compile order, allocation rules and flat guard-first style. Keep evidence in `specs/125-integrate-actor-shaders/validation.md`. Preserve existing static shader behaviour and checked-in SPIR-V binaries unless a task explicitly says otherwise.

**Safety ordering**: Reference integrity, rename/delete/conversion protection, history safety and external reload policy are foundational (Phase 2), before actor assignment is exposed in the MVP. They must not wait for US3's management/usage UI.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: User story label (US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project: F# modules live under `core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, with tests under `test/`. The compile order is in `Sugoi.fsproj` and the test order in `test/Sugoi.Tests.fsproj`.

## Phase 1: Setup

**Purpose** — Establish baseline evidence and shared test fixtures before changing actor or manifest data.

- [ ] T001 Run the baseline build and test suite, record the current manifest version, actor default composition, test counts and fixture inventory in `specs/125-integrate-actor-shaders/validation.md`, and capture baseline actor reference images before implementation for SC-002 comparisons under front, side, back and vertical sunlight with matched camera, pose and expression.
- [X] T002 [P] Add shared actor-shader test fixtures/helpers in `test/TestSupport.fs` for compatible cel definitions, incompatible PBR/fade definitions, face/outline settings groups, default actor shader values, assigned/unassigned actors, repeated actor names and format-8 snapshots.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose** — Add the shared definition, actor reference, default, uses/validation, format-8 persistence, reference-integrity operations, explicit history outcomes, reload policy and runtime appearance foundations required by every user story. This phase prevents the MVP from exposing actor assignment before existing rename/delete/conversion/history/reload operations understand actors.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T003 [P] Implement actor compatibility and definition settings in `core/Surface.fs` and `core/ShaderLibrary.fs`: add the imported-cel/no-fade `isActorEligible` predicate, the optional `ActorSettings` group (present with enabled defaults only on compatible cel definitions, absent on PBR/fade), definition validation/creation/duplication/edit/rename handling including rejection of any supplied group on incompatible compositions and compatible→PBR/fade removal, actor/default reference resolution helpers, and the extended `requiredPrograms` projection (`ActorCel`, conditional `ActorOutline`).
- [X] T004 [P] Add the optional actor shader reference to `ActorState` in `world/Entity.fs`, the project default actor shader field to `state/GameplayState.fs`/`state/EditorState.fs`, and compile-adapt every actor state literal/copy path in `world/Zone.fs`, `state/CueEngine.fs`, `editor/Spawning.fs`, `world/Project.fs` and affected tests; unassigned actors default to `None`.
- [X] T005 Extend `world/ShaderUses.fs`, `editor/ShaderPanel.fs` and `state/EditorState.fs` for actor/default uses and minimum presentation: discover live and saved actor references with placement identity for repeated names, include the project default as a project-origin use, validate actor/default references and settings across live zones, registered scenarios and library changes, and rewrite live/saved actor references plus the default on rename; add the minimum project-origin formatting branch and usage-cache invalidation for default changes so opening a default definition cannot produce an incomplete match before US3's richer management UI.
- [X] T006 Move project persistence to format 8 in `world/Project.fs`, `screen/GameplayScreen.fs`, `screen/ScreenManager.fs` and `state/GameplayState.fs`: add the optional definition `ActorSettings` group (present only on compatible cel, reject any supplied group on incompatible regardless of values), optional `DefaultActorShader`, optional actor `Shader` DTO fields, omit/default decoding (compatible cel settings enabled, no default, unassigned actor), whole-project validation/rejection of invalid defaults/actors/settings and old versions, store snapshot/persist/poll threading for the default, startup transfer of the loaded default alongside library/scenarios in `ScreenManager.init`, and convert `project.manifest` plus maintained fixtures (add a compatible cel default without changing Midori School's layout).
- [X] T007 Integrate actor appearance into rendering/lifecycle in `world/ActorRender.fs`, `render/Mesh.fs`, `render/SurfaceBinding.fs`, `world/Assets.fs`, `world/Zone.fs`, `state/GameplayState.fs`, `state/Undo.fs`, `state/FrameStats.fs` and `screen/GameplayScreen.fs`: resolve compatible/unassigned/diagnostic appearance, apply it on spawn/occupy/restore, add the engine diagnostic material/white binding plus fixed diagnostic lighting (scene-independent) on the existing actor cel pipeline, expose face-lighting/outline draw flags, refresh affected live actors on library/assignment/rename/reload changes without rebuilding renderers or resetting animation, expression, pose, physics or selection, and make actor submission statistics count one pass for outlines-off/diagnostic actors and two only when outlines are enabled.
- [X] T008 Integrate actor/default reference integrity into existing operations in `editor/Selection.fs`, `editor/SurfaceEditor.fs`, `state/Command.fs`, `state/Undo.fs`, `world/Zone.fs` and `state/GameplayState.fs`: atomic actor/default reference rewriting on rename, deletion refusal reporting actor/default contexts, default validation helpers and conversion refusal when actor/default uses exist, affected actor refresh on rewrite/undo, and inline warning/refusal on the existing `SurfaceEditor` composition conversion controls so authors are warned before actor settings can be discarded. This warning and integrity behavior land in Phase 2 alongside conversion handling, before US2 exposes editable settings; US3 later adds only usage/management UI.
- [X] T009 Implement explicit history outcomes and pre-validation in `state/Undo.fs`, `editor/Editor.fs` and `mcp/Tools.fs`: add `tryUndoHistory`/`tryRedoHistory` returning distinct success, empty-history and refusal outcomes, retain thin unit-returning `undoHistory`/`redoHistory` convenience wrappers so existing callers and tests need no mass migration or ignored-result warnings, and validate the candidate library/default/actor-reference state against current live actors (including cue/gameplay-created actors), the default and saved uses before mutating; refuse invalidating steps with an actionable diagnostic while preserving the scene and both history stacks; propagate refusal through the MCP `undo`/`redo` tools so `changed: true` is reported only on success, empty history reports `changed: false`, and refusal returns an error without stack changes.
- [X] T010 Extend external reload validation/acceptance in `state/GameplayState.fs`, `screen/GameplayScreen.fs`, `world/ShaderUses.fs` and `world/Project.fs`: validate incoming default/saved actors/live assigned actors before acceptance, keep the open project/tracker/external file untouched on rejection, refresh affected live actors and clear stale history/drafts on acceptance, and skip static surface resolution for settings-only/default/actor-reference-only reloads when no static preview or draft requires restoration; preserve the existing preview-cancellation behavior by refreshing/restoring static surfaces when a local/shared shader preview or draft is active.
- [X] T011 [P] Add foundational library tests in `test/ShaderLibraryTests.fs` for actor compatibility, optional `ActorSettings` group presence/defaults/validation/round-trip, rejection of any settings group on incompatible compositions, duplicate/edit/conversion rules, actor/default resolution and required programs across all composition/settings combinations and invariance cases.
- [X] T012 [P] Add foundational persistence tests in `test/ProjectTests.fs` for format-8 round trips, omitted/default compatible settings and default fields, absent settings group on PBR/window-fade, rejection of any supplied settings group on incompatible definitions, old-version rejection, invalid settings/default/actor rejection as a whole, scenario-fragment actor reference preservation, store snapshot default handling and a startup regression proving a saved default survives `ScreenManager`/project load and subsequent idle persistence frames.
- [X] T013 [P] Add foundational reference-integrity, panel and reload tests in `test/ZoneTests.fs`, `test/SelectionTests.fs` and `test/ShaderPanelTests.fs` for live/saved actor use discovery with repeated-name placement identity, project-default use reporting/formatting/cache invalidation, rename rewriting, deletion/conversion refusal, conversion warning/refusal at existing composition controls, history refusal when gameplay-created actors reference a definition the step would remove/invalidate, and settings-only reload skipping static resolution unless a preview/draft requires cancellation.
- [X] T014 [P] Add foundational MCP history tests in `test/McpTests.fs` for explicit undo/redo outcomes: success reports `changed: true`, empty history reports `changed: false`, refusal reports an error with no scene/history change, and a refused undo/redo is never reported as successfully changed.

**Checkpoint** — The actor settings/reference/default model, format-8 codec, use validation, reference integrity, explicit history outcomes, reload policy, runtime appearance/diagnostic path and foundational tests compile and pass.

---

## Phase 3: User Story 1 — Give a placed actor a named shader (Priority: P1) 🎯 MVP

**Goal** — Every actor can select one compatible project definition, receives the configured default on creation when one exists, remains editable when unassigned, and preserves its selection through duplication, registration, reopen, undo and MCP authoring. Existing rename/delete/conversion/history/reload operations are already actor-aware from Phase 2.

**Independent Test** — Place an actor with a configured default, place another with an explicit alternative through MCP, assign/reassign through the Inspector, duplicate, register, reopen and switch zones; verify each retains its own selection, unassigned actors show the diagnostic material and block registration, and rejected explicit choices make no scene/history changes.

### Acceptance checks

- [X] T015 [P] [US1] Add headless actor-assignment coverage in `test/ActorTests.fs`, `test/SpawningTests.fs`, `test/SelectionTests.fs` and `test/ShaderPanelTests.fs` for default-aware spawn, the minimal Shaders-panel default selector/switching (default A to B with existing actors unchanged), no-default unassigned diagnostic (including visibility under dark scene lighting), explicit override, reassignment, undo/redo, duplication/reference preservation, restore/zone-switch preservation, shared-library refresh, registration refusal and invalid reference rejection.
- [X] T016 [P] [US1] Add MCP acceptance coverage in `test/McpTests.fs` for `list_actor_shaders` compatibility filtering/default reporting, `spawn_actor` omitted/default/explicit/invalid shader behaviour, actor JSON shader/null inspection, `set_actor_shader` validation/undo/local persistence and side-effect-free rejection.

### Implementation for User Story 1

- [X] T017 [US1] Add the state-level actor shader/default commands, selection paths and minimal Shaders-panel default selector in `state/Command.fs`, `state/Undo.fs`, `world/Zone.fs`, `state/GameplayState.fs`, `editor/Selection.fs` and `editor/ShaderPanel.fs`: `ActorShaderSet`/`SetDefaultActorShader` before/after values, a compatible-definition default selector (including none) for author default switching, validation before mutation, one undo step, local assignment until registration, default persistence and appearance refresh.
- [X] T018 [US1] Wire default-aware actor creation and preservation in `editor/Spawning.fs`, `state/CueEngine.fs`, `world/Zone.fs` and `state/GameplayState.fs`: new actors receive an explicit default only when one is set, explicit choices override it, duplicates copy the source reference, cue-created actors follow the default or remain unassigned, and restore/occupy applies appearance.
- [X] T019 [P] [US1] Add the Actor Inspector shader section in `editor/Inspector.fs`: show selected definition or unassigned state, list only compatible alternatives for placement assignment, provide "Open in Shaders" focus, distinguish local assignment from shared editing, and leave unchanged selections as no-ops.
- [X] T020 [P] [US1] Implement MCP actor tools in `mcp/Tools.fs` and `mcp/Wire.fs`: add `list_actor_shaders`, optional `shader` on `spawn_actor`, actor `shader` JSON field, and `set_actor_shader` with validation-before-mutation, one undo step, no fallback/default on invalid explicit choice and registration/fragment actor validation.
- [X] T021 [P] [US1] Ensure scenario capture/registration and fork/restore paths preserve actor shader references and refuse unassigned or invalid actors in `editor/ScenarioPanel.fs`, `world/ScenarioZone.fs`, `state/ScenarioFork.fs` and `state/CueEngine.fs`, with diagnostics identifying zone and actor placement.

**Checkpoint** — US1 is independently functional and safe to deliver: actors have named assignments, default-aware creation, Inspector/MCP authoring, diagnostic unassigned state, and existing rename/delete/conversion/history/reload operations already preserve or refuse references correctly.

---

## Phase 4: User Story 2 — Adjust face lighting and outlines in the live scene (Priority: P1)

**Goal** — On compatible cel definitions, authors independently toggle face lighting and outlines from the Shaders panel; all actors sharing the definition update live without restarting animation/expression or changing static cel surfaces.

**Independent Test** — With two actors sharing a definition, one independently assigned actor and a static cel prop, toggle both settings under changing sun direction; verify all four combinations, live updates only to sharing actors, preserved clips/expressions/poses, unchanged static prop and undo/redo/persistence.

### Acceptance checks

- [X] T022 [P] [US2] Add face/outline acceptance coverage in `test/ActorTests.fs`, `test/CelTests.fs`, `test/ShaderLibraryTests.fs` and `test/ShaderPanelTests.fs` for all four combinations, face-on/off lighting and outline on/off draw selection, an actor with no recognised face region using body lighting everywhere with outline still independent, static cel invariance, animation/expression/pose preservation, required-program changes, shared setting toggle/undo/persistence, frame-stat pass counts and idle-frame stability.

### Implementation for User Story 2

- [X] T023 [US2] Add definition actor-setting controls and effective display in `editor/ShaderPanel.fs`, `editor/SurfaceEditor.fs`, `editor/Inspector.fs`, `state/EditorState.fs` and `editor/Selection.fs`: independent Face lighting/Outlines checkboxes only on compatible definitions, one shared undoable/persisted edit per change, effective settings/source shown in the Actor Inspector, and no commit for unchanged values.
- [X] T024 [US2] Implement selective live settings refresh and guard idle/perf behaviour in `world/ShaderUses.fs`, `world/Zone.fs`, `state/GameplayState.fs` and `editor/ShaderPanel.fs`: distinguish settings-only changes from composition changes, update only matching live actors and no static slices, preserve runtime state, and keep unchanged controls inert.
- [X] T025 [US2] Add native ImGui interaction coverage in `test/ShaderPanelTests.fs` for face/outline toggles, unchanged-control idle frames, undo/redo, live sharing and no manifest writes.

**Checkpoint** — US2 is independently functional: independent actor settings update the live scene by the next displayed frame, leave static rendering unchanged and produce no idle edits/writes.

---

## Phase 5: User Story 3 — Manage references safely across the project (Priority: P2)

**Goal** — Complete the author-facing usage/management surface for actors and the project default: show live/saved/default uses with repeated-name identities, extend the US1 default selector and foundational conversion warning/refusal into richer Shaders panel management, and verify management workflows. Reference integrity, rename/delete/conversion/history/reload safety is already foundational from Phase 2.

**Independent Test** — Use one definition across two scenarios/zones (one unloaded), including live/saved actors and the default; inspect Shaders panel usage/default management and verify the already-enforced rename/delete/conversion warning/refusal behavior and reopen/reload outcomes; verify the management UI matches the foundational safety rules with zero stale references and zero partial changes.

### Acceptance checks

- [X] T026 [P] [US3] Add Shaders-panel management/usage acceptance coverage in `test/ShaderPanelTests.fs` and `test/SelectionTests.fs` for selecting an actor and focusing its definition with the Shaders usage listing, live/saved/project-default usage lines with repeated actor identity, verification of the existing conversion warning/refusal presentation naming uses/settings removal, default rename/delete display and unchanged-control idle behavior.

### Implementation for User Story 3

- [X] T027 [US3] Complete Shaders panel actor/default usage management in `editor/ShaderPanel.fs`, `editor/SurfaceEditor.fs` and `editor/Inspector.fs`: reuse the US1 minimal compatible default selector and the Phase 2 conversion warning/validation path, add project-default/actor usage lines including placement identity and richer management presentation, and keep default/conversion changes persisted and one-step undoable.

**Checkpoint** — US3 completes the management/usage presentation over the foundational safety rules; all actor/default references are discoverable and safe across live and saved content.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose** — Documentation, performance/statistics verification and end-to-end quickstart evidence.

- [X] T028 [P] Update `docs/ARCHITECTURE.md`, `docs/PROJECT_STRUCTURE.md`, `docs/EDITOR_DESIGN.md` and `docs/RENDERING_NOTES.md` for actor references/default, definition actor settings, format 8, face/outline rendering, diagnostic presentation/lighting, required programs, startup/reload/registration rules, explicit history outcomes and actor pass statistics.
- [X] T029 [P] Add/verify performance, statistics and native interaction regression coverage in `test/FrameStatsTests.fs` and `test/ShaderPanelTests.fs` for no per-frame actor library resolution, appearance-only refresh without renderer rebuilds/uploads, unchanged camera/pose allocation checks, actor submission counts for outlines-on/off and diagnostic actors, and idle actor/default/face/outline controls.
- [X] T030 Run the full `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build/test suites, `git diff --check`, format-8 fixture checks and relevant performance checks; record results and any discrepancies in `specs/125-integrate-actor-shaders/validation.md`.
- [X] T031 Execute the headless checks and manual/editor scenarios in `specs/125-integrate-actor-shaders/quickstart.md`; reproduce the T001 baseline camera/pose/expression captures under front, side, back and vertical sunlight for SC-002, record SC-001–SC-007 evidence, native ImGui results, GPU/visual results or pending visual checks and any discrepancies in `specs/125-integrate-actor-shaders/validation.md`.

**Checkpoint** — Documentation, performance/statistics evidence, full-suite results, SC-002 baseline comparisons and quickstart validation are complete before convergence.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; start with T001 (baseline evidence and reference captures), then T002.
- **Foundational (Phase 2)**: Depends on Setup. T003/T004 can run in parallel; T005 depends on T003/T004; T006 depends on T003/T004/T005; T007 depends on T003/T004/T005/T006; T008 depends on T005/T006/T007; T009 depends on T008 and T007; T010 depends on T007/T008/T009; T011 depends on T003; T012 depends on T006; T013 depends on T005/T008/T009/T010; T014 depends on T009/T010. Blocks all user stories.
- **User Story 1 (Phase 3)**: Depends on Foundational, including reference integrity (T008), explicit history outcomes (T009), reload policy (T010) and their tests. T015/T016 are acceptance tests; T017 follows T008/T009; T018 follows T017; T019/T020/T021 follow T018/T005 and can run in parallel once those are complete.
- **User Story 2 (Phase 4)**: Depends on Foundational (definition settings and appearance refresh from T003/T007). T022 first; T023→T024→T025 are sequential because they touch panel/editor/refresh paths and native interaction tests.
- **User Story 3 (Phase 5)**: Depends on Foundational safety, US1's Actor Inspector "Open in Shaders" focus (T019) and US2's panel controls. T026 first; T027 follows.
- **Polish (Phase 6)**: Depends on all desired user stories. T028/T029 can run in parallel; T030/T031 follow.

### User Story Dependencies

- **US1 (P1)**: Starts after Phase 2; safe because rename/delete/conversion/history/reload already include actor/default references. Provides actor assignment, default-aware creation, Inspector/MCP authoring and reference preservation. No dependency on US2/US3.
- **US2 (P1)**: Starts after Phase 2; uses definition settings and runtime appearance from Phase 2; independently exposes live face/outline controls and validation. May integrate with US1's Inspector section.
- **US3 (P2)**: Starts after Phase 2 safety, US1's Actor Inspector "Open in Shaders" focus (T019) and US2's Shaders panel controls; retains only usage/default/management UI and its acceptance coverage.

### Within Each User Story

- Acceptance tests before implementation when listed first.
- Core state/commands before UI/tools.
- Rendering/runtime refresh before authoring surfaces that depend on it.
- Validate each story checkpoint before moving to the next priority.
- Keep tasks touching the same file sequential unless explicitly marked [P] with disjoint files.

### Parallel Opportunities

- Phase 1: T002 only after baseline T001.
- Phase 2: T003 and T004 can run together; after T003/T004, T011 can run alongside the T005–T010 chain; after T006/T007/T008/T009/T010, T012/T013/T014 can run together (distinct test files) once their prerequisites exist.
- US1: T015 and T016 (separate test files) can be prepared together; after T018, T019/T020/T021 touch separate implementation files and can run together.
- US2: T022 is the acceptance test task; T023→T024→T025 are sequential.
- US3: T026 acceptance coverage first; T027 follows.
- Polish: T028 and T029 touch disjoint docs/test files and can run in parallel; T030/T031 follow.

### Parallel Example: User Story 1

```text
Task: Add actor-assignment headless tests in test/ActorTests.fs, test/SpawningTests.fs and test/SelectionTests.fs (T015)
Task: Add MCP actor-shader tests in test/McpTests.fs (T016)

Task: Add Actor Inspector shader section in editor/Inspector.fs (T019)
Task: Implement MCP actor tools in mcp/Tools.fs and mcp/Wire.fs (T020)
Task: Wire scenario capture/registration actor preservation in editor/ScenarioPanel.fs and world/ScenarioZone.fs (T021)
```

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 Setup (including SC-002 baseline captures) and Phase 2 foundational model, format-8 persistence, use validation, reference integrity, explicit history outcomes, reload policy and runtime appearance/diagnostic work.
2. Complete Phase 3 US1: actor assignment/default creation, Inspector/MCP authoring, registration preservation and diagnostics.
3. **STOP and VALIDATE**: run the actor/spawn/selection/MCP tests and the US1 quickstart checks (SC-001/SC-007 portions).
4. Deliver the named-actor MVP only after Phase 2 makes existing rename/delete/conversion/history/reload operations safe for actor references; US3 remains richer usage/default management presentation.

### Incremental Delivery

1. Setup + Foundational → actor settings/reference/default model, format 8, uses/validation, reference integrity, history outcomes, reload policy, runtime appearance/diagnostic and required-program query are ready.
2. Add US1 → actors select named definitions and creation/authoring paths preserve references; existing project operations are already safe.
3. Add US2 → face lighting and outlines are independently editable on shared cel definitions with live, state-preserving updates.
4. Add US3 → richer usage/default management UI completes the author-facing Shaders panel over the Phase 2 conversion warning/validation path.
5. Polish → docs, performance/statistics/native tests, full-suite evidence, SC-002 baseline image comparisons and quickstart validation.

## Notes

- `[P]` tasks touch different files/modules or independent test files and have no incomplete-task dependency.
- `[US1]`, `[US2]`, `[US3]` map directly to the three user stories in `spec.md`.
- Keep task IDs sequential; preserve `specs/125-integrate-actor-shaders/validation.md` evidence as tasks complete.
- Do not add runtime shader compilation, new SPIR-V binaries/effects, per-actor parameter overrides, per-material actor assignments, implicit fallback/default or MCP definition/default management. The actor diagnostic presentation is fixed infrastructure, not a library definition or required program.
- Do not mark tasks [P] when they share a file; sequence tasks that edit `state/GameplayState.fs`, `state/Undo.fs`, `mcp/Tools.fs`, `editor/ShaderPanel.fs` or `test/TestSupport.fs`.
- Reference integrity and history safety are Phase 2 blockers; never defer them to US3 or expose actor assignment before they pass.

## Phase 7: Convergence

- [ ] T032 Capture the pre-implementation SC-002 baseline actor images (front, side, back and vertical sunlight at matched camera, pose and expression) and reproduce GPU visual comparisons for all four face/outline combinations, hair/eye cutouts and static-prop invariance; record results and any discrepancies in `specs/125-integrate-actor-shaders/validation.md` per SC-002 (partial)
- [ ] T033 Execute the remaining SDL3 GPU/editor quickstart checks (startup/manual editor, live face/outline sharing, dark-scene diagnostic visibility, external reload and MCP parity) and record native/GPU evidence or discrepancies in `specs/125-integrate-actor-shaders/validation.md` per SC-003 (partial)
