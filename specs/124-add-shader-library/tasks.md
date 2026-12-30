# Tasks: Project Shader Library

**Input**: [Spec 124](spec.md), [plan](plan.md), [research](research.md), [data model](data-model.md), [authoring contract](contracts/authoring.md), [rendering contract](contracts/rendering.md) and [quickstart](quickstart.md).

## Format and path conventions

Paths start at the Sugoi repository root. `[P]` marks work that can run concurrently in the waves below. Story labels identify acceptance ownership. Use the existing F# compile order, flat guards and allocation rules in `AGENTS.md`. Keep evidence in `specs/124-add-shader-library/validation.md`. The Spec 123 shader sources and SPIR-V binaries remain unchanged; the missing-shader presentation uses the existing static pipeline with a fixed diagnostic material.

## Phase 1: Setup

**Purpose** — Establish baseline evidence and the new pure/editor module places in the build.

- [X] T001 Record the current Spec 123 build/test result, format 6 manifest baseline, 196 fade tuples, per-layer/part counts (including the 4,518 environment parts) and standalone-prop inventory in `specs/124-add-shader-library/validation.md` before changing data or resolution.
- [X] T002 [P] Create `core/ShaderLibrary.fs` as an empty module stub and register it immediately after `core/Surface.fs` in `Sugoi.fsproj`; do not add test-file entries until T014 creates `test/ShaderLibraryTests.fs` and T029 creates `test/ShaderPanelTests.fs`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose** — Define the library/reference/inheritance model, resolution, persistence, uses/validation and shared editor foundation needed by all stories.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T003 Replace inline composition assignment types in `core/Surface.fs` with reference-based `ParameterOverrides`, `ShaderAssignment`, `SlotAssignment`, `Assignments` and `PartSurface` values (optional parent-inherited selections supported), add the engine-owned missing-shader `Technique` variant, parameter substitution and assignment/parameter validation helpers.
- [X] T004 Implement `core/ShaderLibrary.fs`: `ShaderDefinition`, `ShaderLibrary`, trimmed case-sensitive unique names, four supported static compositions with no definition references, create/add/duplicate/rename/edit/remove operations, assignment reference/override resolution helpers, reference rewriting and `requiredPrograms` returning every technique a composition can resolve to (PBR fade → `StaticWindowPbr` + `StaticPbr`; cel fade → `StaticWindowCel` + `StaticCel`).
- [X] T005 Update `world/Entity.fs`, `world/EnvironmentLayer.fs`, `world/EnvironmentRender.fs`, `world/ZoneTemplate.fs` and `test/TestSupport.fs` for reference-based assignments and required `LayerSettings.Shader`, PropState/part defaults, unselected/missing diagnostics, part lookup and assignment lookup hooks; compile affected record literals.
- [X] T006 Update `world/SurfaceResolver.fs` to take the current `ShaderLibrary`, resolve layer → part → slot and prop → slot definition inheritance plus nearest parameter override precedence, validate references/parameters and evaluate fade eligibility across the effective assignment scope (mixed scope eligible when at least one covered submesh supports the fade; opaque/masked submeshes retain lighting; independently overridden children excluded from parent eligibility; entirely opaque/masked known scope rejects the fade), and construct existing slices or the engine diagnostic technique only when no valid definition resolves after inheritance.
- [X] T007 Update `render/SurfaceBinding.fs`, `render/Gpu.fs` and `render/StaticMesh.fs` for the engine-owned diagnostic missing-shader presentation: map the diagnostic technique to the existing static pipeline with a conspicuous fixed diagnostic material override (never `StaticPbr`/imported PBR appearance), only for unresolved selections after inheritance/unknown references; keep actor/window/valid-inheritance paths unchanged; T015 asserts the diagnostic technique/material mapping and T037 records the visual check.
- [X] T008 Thread the shader library and layer inheritance through `world/Zone.fs`, `state/Command.fs`, `state/GameplayState.fs`, `editor/Selection.fs`, `editor/Spawning.fs`, `editor/Inspector.fs` (minimum compile adaptation) and affected tests/helpers for creation, attachment, restore, duplicate, edit, source replacement, streaming and undo; refresh affected slices/batches on any assignment/library change.
- [X] T009 Implement `world/ShaderUses.fs`: reference/use discovery and diagnostics across live layers/props/parts/slots and registered scenarios (including unresolved/missing/ambiguous targets and unloaded layers/scenarios), definition value comparison and reference rewriting; register it in `Sugoi.fsproj` after `world/ScenarioRegistry.fs` and before `world/Project.fs`.
- [X] T010 Implement shared-definition change validation in `world/SurfaceResolver.fs`, `world/Zone.fs` and `world/ShaderUses.fs`: refuse edits invalidating explicit overrides or known/resident targets (live + registered), defer unavailable target eligibility until layout resolution, enforce layer/part/slot switch/clear override preservation/removal and layer-scope eligibility/child-exclusion rules, retain prior state on refusal and emit definition/scenario/zone/owner/scope/expression diagnostics.
- [X] T011 Extract the recursive composition editor, expression validation and shared controls from `editor/Inspector.fs` into `editor/SurfaceEditor.fs` (registered in `Sugoi.fsproj` after `editor/CueEditor.fs` and before `editor/Inspector.fs`) and adapt `editor/Inspector.fs` to consume it, preserving Spec 123 surface behavior for both Inspector and Shaders panel.
- [X] T012 Implement format 7 in `world/Project.fs`: top-level `Shaders`, required layer `Shader` selection, reference-based prop/part/slot assignments and optional inside overrides preserving omitted vs explicit values, whole-project validation (names, compositions, references, parameters, unselected layer/prop, old versions rejected) and structural scenario-fragment encode/decode preserving references.
- [X] T013 Split project persistence in `world/Project.fs` and wire `screen/GameplayScreen.fs`, `state/GameplayState.fs`, `state/Undo.fs` and `state/EditorState.fs`: library edits and undo/redo persist the combined document immediately from registered scenarios, local edits remain live until registration, and external reload is atomic (read → decode → validate project → validate live/registered uses → accept or reject → only then advance persistence tracking); reject invalid/live-invalidating reloads without changing the open project, persistence tracker or the external file (so subsequent frames never overwrite the external edit); on success replace library/scenarios, refresh live uses/diagnostics and clear undo/redo history and editor edit state.
- [X] T014 Create and register `test/ShaderLibraryTests.fs` after `test/TestSupport.fs` in `test/Sugoi.Tests.fsproj`; add foundational tests there and in `test/SurfaceTests.fs` for library/definition validation, duplicate/blank/unknown references, parameter precedence for layer/part/slot/prop inheritance, explicit-equal-to-inherited retention, reset/clear behavior, layer-scope fade eligibility including mixed/opaque/independent-child cases, `requiredPrograms` including fading-only libraries returning window+base techniques, and `requiredPrograms` invariance.
- [X] T015 Add foundational tests in `test/EnvironmentLayerTests.fs`, `test/EnvironmentBatchTests.fs` and `test/ProjectTests.fs` for layer/part/slot resolution and layer inheritance, missing-shader diagnostic technique/material presentation only for unresolvable-after-inheritance or unknown references (validly inheriting parts/slots and parameter-only overrides resolve normally; never StaticPbr fallback), layer/part/slot mixed-alpha eligibility, format 7 decode/rejection and invalid reference contexts.

**Checkpoint** — Library model, layer inheritance resolution, diagnostic presentation, format 7, reload validation and shared editor foundation compile and pass foundational tests.

---

## Phase 3: User Story 1 — Share one shader across the school (Priority: P1) 🎯 MVP

**Goal** — Define one shared school-glass definition, select ordinary definitions at layer/prop scope, reference SchoolGlass from the 196 converted panes and propagate shared edits without losing local directions.

**Independent Test** — Open the converted format 7 Midori School manifest; verify every environment layer and standalone prop has an explicit selection, every original pane target/direction is an explicit assignment/override, layer-inheriting ordinary parts resolve to the layer definition, and editing shared lighting updates all eligible uses while directions and unrelated scenery remain unchanged.

### Acceptance checks

- [X] T016 [P] [US1] Update `test/ProjectTests.fs` and `test/ScenarioForkTests.fs` for format 7: shared library, required layer shader selections, standalone prop selections, 196 window assignments/overrides against `test/fixtures/midori-fades.txt`, ordinary environment parts inheriting layers, unused definitions preserved, two-cycle round trips, old-version/unknown-reference/duplicate-name rejection and explicit/inherited preservation.
- [X] T017 [P] [US1] Add `test/SurfaceTests.fs`, `test/EnvironmentLayerTests.fs` and `test/ZoneTests.fs` coverage for shared definition lighting changes across layer/part/slot uses, layer default selection and part/slot inheritance, shared default direction changes affecting only inheriting values, whole/slot/part clearing to parent, layer mixed-scope eligibility and independent-child exclusion, entirely opaque layer/part rejection, mixed alpha eligibility, missing material slots and temporarily missing targets.

**Implementation for User Story 1**

- [X] T018 [US1] Convert `project.manifest` directly to format 7: create ordinary imported-PBR and shared SchoolGlass definitions, select the ordinary definition explicitly on every environment layer and standalone prop, convert the 196 original pane assignments to SchoolGlass with explicit parameter overrides, leave ordinary environment parts inheriting their layer, and preserve all scenarios, cues, motions, transforms and unrelated staging.
- [X] T019 [US1] Implement live shared-definition and layer-selection edit propagation through `state/Command.fs`, `state/Undo.fs`, `world/Zone.fs` and `state/GameplayState.fs`: update every live use (including layer-inheriting parts and accepted external reloads) on the next frame, refresh affected resolved slices/batch registrations, apply inherited-default and layer selection changes only to inheriting scopes, and persist library edits/undo without registering scenarios.
- [X] T020 [US1] Add `test/ZoneTests.fs` and `test/GameplayStateTests.fs` coverage for live library/layer edit/undo/persistence, converted 196-use propagation, no registration leakage of local scene edits, atomic accepted external reload refreshing live resolutions, invalid/live-invalidating reload keeping the open project intact with persistence tracking and external file untouched across subsequent frames and stale undo history cleared only on success, and recovery across layer hide/unload/reload/source replacement.

**Checkpoint** — US1 is independently functional from the converted manifest through layer inheritance, live shared edits and persistence/reload behavior.

---

## Phase 4: User Story 2 — Choose a shader and adjust a placement (Priority: P2)

**Goal** — Let the Inspector show the effective definition, inheritance source and editable local values for layers, props, parts and slots while preserving shared references and independent overrides.

**Independent Test** — Assign definitions at layer/prop/part/slot scopes, inspect inheritance sources, edit/flip/reset inside overrides, switch/clear with inline incompatible-override warnings, drag parameter values with live preview, duplicate a placement, undo/redo and verify registration persistence.

### Acceptance checks

- [X] T021 [P] [US2] Add `test/SelectionTests.fs` coverage for layer/part/prop/slot shader selection and inheritance precedence, parameter-only override following compatible parent changes vs explicit slot-selection independence and reset/clear behavior, local inside edit/flip/reset, explicit-equal-to-inherited retention, duplicate sharing with independent overrides, incompatible-override switch/clear as one undo step, live local drag intermediate rendering, and local edits entering persistence only on registration.
- [X] T022 [P] [US2] Add `test/SpawningTests.fs` and `test/ZoneTests.fs` coverage for duplicating placements/layers with shared references and independent parameter overrides, layer inheritance/part/slot overrides, local switch preservation and eligibility refusals on opaque targets/missing slots.

### Implementation for User Story 2

- [X] T023 [US2] Update `editor/Selection.fs`, `state/EditorState.fs` and `state/Command.fs` commit paths for layer/part/prop/slot definition selection, local inside overrides, flip/reset, duplicate values and incompatible-override inline-warning computation; validate references/parameters/eligibility before mutation and record one undo snapshot per gesture.
- [X] T024 [US2] Update `editor/Inspector.fs` for layer/part/prop/slot shader selection controls, effective definition/value source display (definition default, layer/part/whole override, slot override, inherited from parent), local parameter editing/flip/reset, slot/part inheritance controls, inline incompatible-override warning, direct shared-definition access and invalid/missing-shader status; distinguish shared edits from placement edits.
- [X] T025 [US2] Implement local parameter drag transient preview in `state/EditorState.fs`, `editor/Inspector.fs`, `editor/Selection.fs` and `world/Zone.fs`: valid intermediate values update affected resolved slices/batches each frame through the same resolver without history/persistence; release commits one undo step; undo restores original appearance; drafts are scoped to assignment scope/owner/parameter/history and cleared by T013's accepted external reload path.
- [X] T026 [US2] Implement local switch/clear preservation/removal behavior in `editor/Selection.fs`/`editor/Inspector.fs`/`editor/Spawning.fs`: preserve compatible overrides and independently selected shader scopes, remove incompatible overrides with the switch/clear in one undo step, support layer shader switching and part/slot explicit-selection clearing, and keep duplicated placements independent with shared references.
- [X] T027 [US2] Add `test/SelectionTests.fs`/`test/SpawningTests.fs` assertions for intermediate drag preview values (no history/persistence until release, undo restores), accepted external reload clearing an active local parameter draft, across local layer/part/slot parameters, layer-switch inline warnings, and separate explicit-selection vs parameter-only inheritance reset cases.

**Checkpoint** — US2 allows complete layer/placement-local editing and live drag preview without changing sibling scopes or shared definitions.

---

## Phase 5: User Story 3 — Manage shared definitions safely (Priority: P3)

**Goal** — Provide the Shaders panel and library safety rules: create/edit/duplicate/rename/delete definitions with complete use discovery across layers/parts/slots/scenarios, atomic reference updates, validation and persistence.

**Independent Test** — Create a definition, assign it at layer/part/slot/prop scope, duplicate/rename/edit/delete it, inspect uses across loaded/unloaded scenarios and live zones, verify refusal on conflicting edits/deletes and recovery after removing the last use; undo/redo and reopen.

### Acceptance checks

- [X] T028 [P] [US3] Add `test/ProjectTests.fs`, `test/ZoneTests.fs`, `test/ScenarioForkTests.fs` and `test/ShaderLibraryTests.fs` coverage for layer/part/slot/prop use discovery (including unloaded layers, missing/ambiguous targets and saved scenarios), atomic rename across library/layer/part/prop/scenario references with one undo and persistence, deletion refusal/success, unused-definition persistence, canonical `(0, 0, -1)` default for new fades, and scenario registration validation refusing incomplete/unknown-reference scenes without changing the registered scenario or manifest while accepting valid references to temporarily unavailable geometry.
- [X] T029 [P] [US3] Create and register `test/ShaderPanelTests.fs` after `test/TestSupport.fs` in `test/Sugoi.Tests.fsproj`; add headless Shaders-panel/commit tests there and in `test/SelectionTests.fs` for create/edit/duplicate/rename/delete undo/redo, unsupported composition/override-validation refusal, zero partial changes on invalid shared edits, explicit shader-selection independence vs parameter-only inheritance/reset, and shared-definition drag intermediate rendering across layer/part/slot uses with release persistence/undo and accepted external reload clearing an active shared parameter draft.

### Implementation for User Story 3

- [X] T030 [US3] Implement and register `editor/ShaderPanel.fs` in `Sugoi.fsproj` after `editor/Inspector.fs` and before `editor/Editor.fs`, using `editor/SurfaceEditor.fs` for definition list/create/inspect/edit/duplicate/rename/delete, shared default inside-direction editing/flip, usage display and direct definition selection; wire the Shaders panel into `editor/Editor.fs` and `state/EditorState.fs` without adding an author-visible program list.
- [X] T031 [US3] Implement state-level library commands in `state/Command.fs`, `state/Undo.fs`, `state/GameplayState.fs` and `world/ShaderUses.fs` for create/edit/duplicate/delete and atomic rename that rewrites library keys plus registered-scenario and live layer/part/prop/slot references, validates before mutation, restores exact prior state on undo and persists library edits.
- [X] T032 [US3] Implement shared-definition live drag preview and commit-on-release persistence in `editor/ShaderPanel.fs`, `state/EditorState.fs`, `editor/Selection.fs`, `world/Zone.fs` and `state/GameplayState.fs`: intermediate valid values update every visible affected use each frame without history/persistence; release commits one undo step and persists the library; invalid values leave prior definition/render intact; accepted external reload clears an active shared parameter draft through T013's reload path.
- [X] T033 [US3] Wire the Inspector's existing shared-definition access, usage display and invalid-presentation status (T024) to the Shaders panel selection in `editor/Inspector.fs`/`editor/Editor.fs`, update `editor/ScenarioPanel.fs`/`state/CueEngine.fs`/`state/ScenarioFork.fs` for shader references and contextual diagnostics, validate mandatory live layer/prop selections and references before scenario registration through both `editor/ScenarioPanel.fs` and `mcp/Tools.fs` (refuse incomplete/unknown-reference registration without changing registered scenario or manifest; accept valid unavailable-target references), and ensure library/definition selection is available when layers/props are created.

**Checkpoint** — US3 manages shared definitions safely across layers, props, parts, slots, live zones and saved scenarios with complete use awareness and atomic history.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose** — Documentation, tools, performance validation and integrated evidence.

- [X] T034 [P] Update `docs/ARCHITECTURE.md`, `docs/PROJECT_STRUCTURE.md`, `docs/EDITOR_DESIGN.md` and `docs/RENDERING_NOTES.md` for layer/part/slot inheritance, format 7, Shaders panel, diagnostic presentation, layer-scope eligibility, registration and atomic reload validation, persistence/reload rules, live drag preview and the engine-side required-program query including base techniques.
- [X] T035 [P] Update `mcp/Tools.fs` and `test/McpTests.fs` for format-7 scenario fragment/library reference handling, layer shader selections, scenario-registration validation refusal/reporting and any project/settings APIs that expose assignments, preserving invalid-input diagnostics and existing scenario behavior.
- [X] T036 Run the full `Sugoi.fsproj`/`test/Sugoi.Tests.fsproj` build and suite, confirm unchanged Spec 123 shader binaries/pipeline behavior plus the fixed diagnostic presentation, run warmed 600-frame allocation and clean-gather checks, and record results and any regressions in `specs/124-add-shader-library/validation.md`.
- [X] T037 Execute the headless and manual scenarios in `specs/124-add-shader-library/quickstart.md`; record SC-001–SC-006 evidence, layer inheritance, required-program fading-only checks, registration refusal, atomic external reload conflict/disk-untouched/history clearing, live drag preview, diagnostic presentation vs inheritance, explicit-slot vs parameter-only acceptance, interactive Shaders/Inspector results, deferred visual checks and any discrepancies in `specs/124-add-shader-library/validation.md`.

**Checkpoint** — Documentation, tools, performance and validation evidence are complete for convergence.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies; can start immediately.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories. Includes shared editor extraction (`T011`) and shared-edit validation (`T009`/`T010`) so no story depends on a later story's work.
- **User Story 1 (Phase 3)**: Depends on Foundational; establishes shared definition/layer inheritance behavior and conversion.
- **User Story 2 (Phase 4)**: Depends on Foundational (`T011` shared editor already available); independently tests placement/layer local editing.
- **User Story 3 (Phase 5)**: Depends on Foundational (`T009`/`T010` uses/validation and `T011` editor already available); `T033` Inspector wiring follows US2's `T024`, while the remaining US3 work is independent of US2.
- **Polish (Phase 6)**: Depends on all desired stories and their tests.

### User Story Dependencies

- **US1 (P1)**: Can start after Phase 2; no dependency on US2/US3.
- **US2 (P2)**: Can start after Phase 2; uses `editor/SurfaceEditor.fs` extracted in T011; no dependency on US1 conversion (uses small fixtures).
- **US3 (P3)**: Can start after Phase 2; uses `world/ShaderUses.fs`/validation from T009/T010 and `editor/SurfaceEditor.fs` from T011; `T033` Inspector wiring follows US2's `T024`, but other US3 tasks do not depend on US2 implementation.

### Within Each User Story

- Acceptance tests before implementation tasks, when included.
- Pure models/library before resolver/zone integration.
- Resolver/lifecycle before authoring UI.
- Story implementation complete before its checkpoint; do not start Polish until stories are complete.

### Parallel Opportunities

- Phase 1: `T002` can run alongside `T001` once paths are agreed.
- Phase 2: `T003`→`T004`→`T005`→`T006` form the core model/resolver chain; `T007` renderer diagnostic follows `T003`/`T006`; `T008` integrates domain/editor compile adaptation; `T009`/`T010` uses/validation follow `T008`; `T011` shared editor extraction follows `T008` because both adapt `editor/Inspector.fs`; `T012`/`T013` format/persistence follow shapes; `T014`/`T015` tests follow model/resolver/format.
- US1: `T016` and `T017` can be prepared in parallel; `T018` and `T019` follow; `T020` integrates/validates.
- US2: `T021` and `T022` can be prepared in parallel; `T023` and `T024` follow; `T025`/`T026` integrate; `T027` validates.
- US3: `T028` and `T029` use disjoint test files and can be prepared in parallel; `T030`/`T031` implement panel/commands; `T032` adds live drag/persistence; `T033` integrates.
- Phase 6: `T034` and `T035` can run in parallel; `T036`/`T037` follow completion.

## Parallel Example: User Story 1

```text
Task: Update test/ProjectTests.fs and test/ScenarioForkTests.fs for format 7 layers and 196 overrides (T016)
Task: Add Surface/EnvironmentLayer/Zone tests for shared definitions and inheritance (T017)
Task: Convert project.manifest directly to format 7 (T018)
Task: Implement live shared-definition and layer-selection propagation (T019)
```

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 Setup and Phase 2 foundational foundations (including layer inheritance, diagnostic presentation, uses/validation and shared editor extraction).
2. Complete Phase 3 US1: library/layer conversion, shared definition resolution, live edits and 196-pane conversion tests.
3. **STOP and VALIDATE**: Run focused library/project/resolver/zone/render tests and open the converted manifest.
4. Deliver the shared-library MVP before placement/Inspector authoring or Shaders panel management.

### Incremental Delivery

1. Setup + Foundational → model, layer inheritance, resolver, diagnostic presentation, format-7 persistence and validation foundation are ready.
2. Add US1 → converted shared definitions and layer inheritance work.
3. Add US2 → Inspector layer/placement local selections, inheritance/overrides, live drag preview and undo work.
4. Add US3 → Shaders panel, use discovery, safe rename/delete, shared drag preview and full persistence work.
5. Polish → docs, tools, full validation and convergence evidence.

## Notes

- `[P]` tasks touch different files or independent modules and have no incomplete-task dependency.
- `[US1]`, `[US2]`, `[US3]` map directly to the three user stories in `spec.md`.
- Keep all task IDs sequential; preserve `specs/124-add-shader-library/validation.md` evidence as tasks complete.
- Do not add runtime shader compilation, new project shader binaries/effects, an implicit PBR default, an author-visible program list, or confirmation dialogs for switch warnings. The engine-owned diagnostic presentation is fixed infrastructure, not a library definition.
- T028 and T029 intentionally use disjoint test files; do not mark tasks [P] when they share a file.

## Phase 7: Convergence

- [ ] T038 Run the remaining GPU-backed manual editor and visual checks from `specs/124-add-shader-library/quickstart.md` (items 1–10), record SC-001–SC-006 visual/interactive evidence and refreshed final build/test counts in `validation.md` (replacing the deferred note), and confirm the docked Shaders panel, Open in Shaders focus, bounded usage list and magenta diagnostic presentation per plan: Delivery sequence 5 / T037 / SC-001–SC-006 (partial)
