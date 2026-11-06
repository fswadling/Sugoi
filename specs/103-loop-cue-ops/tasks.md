# Tasks: Loop Cue Ops

**Input**: Design documents from `/specs/103-loop-cue-ops/`

**Prerequisites**: [plan.md](./plan.md), [spec.md](./spec.md), [research.md](./research.md), [data-model.md](./data-model.md), [contracts/loop-cue.md](./contracts/loop-cue.md)

**Tests**: Included. The spec's success criteria include iteration counts, stack safety, zero-allocation idle ticks, undo, and persistence, all of which are only verifiable through the headless suite; the editor's integer widget and authoring flow are covered by the walkthrough. The shared condition semantics live in Foundational, so US1–US3 test tasks are acceptance checks for those semantics plus the story-specific editor control; do not withhold the foundational semantics to force a failing test.

**Organization**: Tasks are grouped by user story so each increment is independently testable.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1, US2, US3, US4)
- Exact project-relative file paths are included in every task.

## Path Conventions

Single-project F# solution: source under `world/`, `state/`, `render/`, `editor/`; tests under `test/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Establish a green baseline and confirm the native/widget prerequisite.

- [X] T001 [P] Run `dotnet build` and `dotnet test` from the repo root to establish a green baseline; record any pre-existing failures in `Sugoi.fsproj` / `test/Sugoi.Tests.fsproj`.
- [X] T002 [P] Confirm cimgui exports `igDragInt` and capture its signature from `native/cimgui/generator/output/definitions.lua` for the `render/ImGui.fs` binding.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The vocabulary, runtime expansion, editor derivations, and integer widget that every user story depends on.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T003 Add `LoopCondition` (`Always`, `Times of count: int`, `Until of advent: string`) and `| Loop of condition: LoopCondition * body: Cue` at the end of the `Cue` union in `world/Cue.fs`; update the module header doc to explain the sequence expansion and why there is no `LoopState`.
- [X] T004 [P] Add the `igDragInt` `DllImport` beside `dragFloat` in `render/ImGui.fs`; target cimgui's `igDragInt` directly (no native shim). Depends on T002.
- [X] T005 Add `nextLoop` (condition checks plus the next `Loop` value) to `state/CueEngine.fs`; do not add a body-vacuity check. Depends on T003.
- [X] T006 Add `Loop` handling to `advance` and the explicit `stepSequenceNext` expansion in `state/CueEngine.fs`: expand in place when the loop is a sequence tail, isolate the iteration when an outer remainder exists, and keep the expansion calls in tail position. Depends on T005.
- [X] T007 [P] Add the Loop derivations to `editor/CueTree.fs`: `executing` (false), `label`, `children` (one body), `withChildren` (`[body]` and `[] -> Loop(condition, Fin)`), `kinds` (`"Loop"` in Structure), `kindName`, and `defaultOfKind` (`Always` with an empty sequence body). Depends on T003.
- [X] T008 Add `withLoopCondition` and the `Loop` branch in `drawEditor` in `editor/CueTree.fs`: condition combo over `Always`/`Times`/`Until`, preserving the body. Leave the `Times` count and `Until` milestone controls to US1/US2. Depends on T007.
- [X] T009 [P] Add the `Loop` case to `describe` in `test/TestSupport.fs`, showing the condition and body so a loop in a running sequence can be asserted. Depends on T003.
- [X] T010 Run `dotnet build` and fix any incomplete-match or type errors from the closed-vocabulary addition; files: `world/Cue.fs`, `state/CueEngine.fs`, `editor/CueTree.fs`, `test/TestSupport.fs`. Depends on T003–T009.

**Checkpoint**: The vocabulary, engine expansion, editor skeleton, and `igDragInt` binding compile. User story work can begin.

---

## Phase 3: User Story 1 — Repeat a body a fixed number of times (Priority: P1) 🎯 MVP

**Goal**: A `Times n` loop runs its body exactly `n` times; zero/negative runs it zero times; an instant body completes in one advance; the editor offers a bounded integer count.

**Independent Test**: Build `Loop(Times 3, Wait 1.0)`, advance through three delays, and confirm three iterations and `Fin`; build `Loop(Times 0, ...)` and confirm the body never runs; author a `Times` loop in the editor and change its count with the integer control.

### Tests for User Story 1

- [X] T011 [P] [US1] Add `Times` engine tests to `test/CueTests.fs`: three iterations with a delaying body; `Times 0` and a negative count run zero iterations; an instant body completes in one advance; a `Times 200000` instant body completes in one tick without stack overflow; `Times` loops nested in a sequence, another loop, an `If`, a `Fork`, and a `Parallel`, and a `Times` loop whose body contains `Await` (with its milestone set), an effect leaf, and a no-op `ForkScenario`, all behave as the top-level form; an idle tick while the body is waiting allocates 0 bytes; no history step is recorded.
- [X] T012 [P] [US1] Add `Times` tree tests to `test/CuePanelTests.fs`: the `Loop x3` label, one-child `children`, `defaultOfKind` shape, `withAt` preserving the condition while replacing the body, and the loop row not being appendable.
- [X] T013 [P] [US1] Add a `Times` round-trip case to `test/ProjectTests.fs` using `cueRoundTrip`, including a body that is a sequence.

### Implementation for User Story 1

- [X] T014 [US1] Add `dragIntValue` beside `dragNumber` in `editor/CueTree.fs`, and draw the `Times` count control in `drawEditor`'s `Loop` branch with bounds `0..1_000_000`, speed `0.1`, format `"%d"`, starting at 3 when the condition is switched to `Times`, committing on deactivation when the value changed. Depends on T004, T008.
- [X] T015 [US1] Run `dotnet test --filter "FullyQualifiedName~CueTests"`, the `test/CuePanelTests.fs`/`test/ProjectTests.fs` loop tests, and `dotnet build`; fix any `Times` semantics or editor-control defects. Depends on T011–T014.

**Checkpoint**: US1 is fully functional and testable independently. This is the MVP.

---

## Phase 4: User Story 2 — Repeat until a milestone is reached (Priority: P1)

**Goal**: `Until advent` repeats while the milestone is clear, stops before the next iteration once it is set, and runs zero iterations when it is already set; the editor offers the milestone chooser.

**Independent Test**: Run `Loop(Until "stop", Wait 1.0)` through several delays, set `"stop"` between ticks, and confirm the current iteration completes and the loop finishes; run it again with `"stop"` already set and confirm the body never runs.

### Tests for User Story 2

- [X] T016 [P] [US2] Add `Until` engine tests to `test/CueTests.fs`: iterations while the milestone is clear; setting it during the body stops before the next iteration; already-set runs zero iterations; clearing it between iterations leaves the loop running; no history step is recorded.
- [X] T017 [P] [US2] Add `Until` tree tests to `test/CuePanelTests.fs`: the `Loop until: <name>` and unnamed `Loop until` labels, one-child `children`, and `withAt` preserving the condition while replacing the body.
- [X] T018 [P] [US2] Add an `Until` round-trip case to `test/ProjectTests.fs` using `cueRoundTrip`, including a named milestone and a nested body.

### Implementation for User Story 2

- [X] T019 [US2] Draw the `Until` milestone chooser in `drawEditor`'s `Loop` branch in `editor/CueTree.fs` using `CueTree.filteredNameCombo` over `advents` with its typed fallback, writing `withLoopCondition (Until name)` and starting with an empty milestone when the condition is switched to `Until`. Depends on T008.
- [X] T020 [US2] Run the focused `test/CueTests.fs`, `test/CuePanelTests.fs`, and `test/ProjectTests.fs` loop tests and `dotnet build`; fix any `Until` boundary or chooser defects. Depends on T016–T019.

**Checkpoint**: US1 and US2 work independently; together they cover the two milestone/ count-driven loop forms.

---

## Phase 5: User Story 3 — Repeat forever (Priority: P2)

**Goal**: `Always` repeats its body indefinitely when the body blocks; the editor defaults a new loop to `Always` and offers no extra count/milestone control; a body that never delays does not yield, and the engine does not special-case any body shape.

**Independent Test**: Run `Loop(Always, Wait 1.0)` past several delays and confirm new iterations keep starting and the cue never reaches `Fin`.

### Tests for User Story 3

- [X] T021 [P] [US3] Add `Always` engine tests to `test/CueTests.fs`: a delaying body keeps iterating and never reaches `Fin`; a nested `Always` with a delaying body behaves as the top-level form. A non-blocking `Always` body is the accepted hazard and is not asserted to finish.
- [X] T022 [P] [US3] Add `Always` tree tests to `test/CuePanelTests.fs`: the `Loop` label, the default condition from `defaultOfKind "Loop"`, and the one-child `children`.
- [X] T023 [P] [US3] Add an `Always` round-trip case to `test/ProjectTests.fs` using `cueRoundTrip`.

### Implementation for User Story 3

- [X] T024 [US3] Verify the `Always` condition draws no count or milestone control in `editor/CueTree.fs`, and that `defaultOfKind "Loop"` produces `Loop(Always, Sequence(Fin, []))`; adjust only if T022 exposes a gap. Depends on T007, T008.
- [X] T025 [US3] Run the focused `test/CueTests.fs`, `test/CuePanelTests.fs`, and `test/ProjectTests.fs` loop tests and `dotnet build`; fix any `Always` issues. Depends on T021–T024.

**Checkpoint**: All three loop conditions work independently.

---

## Phase 6: User Story 4 — Author, edit, undo, and persist loops (Priority: P2)

**Goal**: A loop is authored through the shared cue control, its body is added/removed correctly, every accepted edit is one undo step, and all conditions round-trip through the project file.

**Independent Test**: Add a loop, add a body step, change the condition/count/milestone, remove the body, change the body kind back to a sequence, undo/redo, save/reload, and confirm the tree and project manifest match.

### Tests for User Story 4

- [X] T026 [P] [US4] Add editor-flow tests to `test/CuePanelTests.fs`: a new loop has an empty sequence body; Add Child is available on the body and not on the loop; removing the body leaves `Loop(condition, Fin)`; changing the `Fin` body to `Sequence` restores Add Child; `executing` is false and `placeOf` is `ValueNone`.
- [X] T027 [US4] Add undo/redo tests to `test/CuePanelTests.fs`: a loop condition/count edit, and separate body addition, removal, and replacement edits, committed through `CueEditor.commit` are each one `SetCue` step; a loop condition/count/body edit through `Selection.updateTriggerRef` in the trigger inline editor is one `TriggerSet` step; undo/redo restores the before/after cue in each case. Depends on T026 (same test file).
- [X] T028 [P] [US4] Add full persistence tests to `test/ProjectTests.fs`: every condition, a nested loop body, a trigger cue carrying a loop, and an old manifest without `Loop` still decoding.

### Implementation for User Story 4

- [X] T029 [US4] Confirm `editor/CueEditor.fs` needs no change: a `Loop` falls through `drawNodeText` to the generic empty fields, and `CueTree.textOf Loop` is `ValueNone`; adjust `CueTree` if the text path reveals a gap. Depends on T007, T008.
- [X] T030 [US4] Run the full headless suite and the focused `test/CuePanelTests.fs`/`test/ProjectTests.fs` tests; fix any authoring, undo, or round-trip defect. Depends on T026–T029.

**Checkpoint**: All four stories are independently functional and the feature is authorable and persistent.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, full validation, and drift checks.

- [X] T031 [P] Add `Loop` to the control-flow list in `docs/ARCHITECTURE.md`.
- [X] T032 [P] Add the loop cue feature to the cue section of `docs/ROADMAP.md`.
- [X] T033 Run `dotnet build` and `dotnet test` across `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj`; fix all errors and new warnings, including any non-exhaustive cue matches.
- [X] T034 Run the validation walkthrough in `specs/103-loop-cue-ops/quickstart.md`, including the `igDragInt` count, `Until` chooser, body add/remove, undo/redo, save/reload, `Times 200000` stack check, and idle-allocation check.
- [X] T035 Compare the implementation against `specs/103-loop-cue-ops/contracts/loop-cue.md` and `data-model.md`; correct any drift in the cue grammar, editor derivations, or persistence contract.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: starts immediately.
- **Foundational (Phase 2)**: depends on Setup; blocks all user stories.
- **User Stories (Phases 3–6)**: depend on Foundational.
- **Polish (Phase 7)**: depends on all desired stories.

### User Story Dependencies

- **US1 (P1)**: after Foundational; no dependency on other stories. This is the MVP.
- **US2 (P1)**: after Foundational; independent of US1, though both share the `Loop` editor branch.
- **US3 (P2)**: after Foundational; independent of US1/US2.
- **US4 (P2)**: after Foundational and after the US1/US2 condition controls it exercises; the full persistence/undo coverage runs last.

### Within Each Story

- Tests first, then the story-specific UI/wiring, then the focused test run.
- `Times` (US1) adds the integer control; `Until` (US2) adds the milestone chooser; `Always` (US3) is the default and needs no extra control; US4 validates the authoring/undo/persistence flow.

### Parallel Opportunities

- Setup tasks T001 and T002 are independent.
- Foundational T004 (ImGui), T007 (CueTree derivations), and T009 (TestSupport) are independent after T003.
- Within a story, the CueTests, CuePanelTests, and ProjectTests tasks are independent files and can run in parallel.
- Across stories, US1–US3 test tasks share `test/CueTests.fs`, `test/CuePanelTests.fs`, and `test/ProjectTests.fs`; coordinate edits to those files or run the story test phases sequentially. The `[P]` markers apply within a story, not across stories. Within US4, T026 and T027 both edit `test/CuePanelTests.fs`, so run them sequentially.
- The two documentation tasks T031/T032 are independent.

---

## Parallel Example: User Story 1

```bash
# After Foundational, run the story's independent test tasks together:
Task: "Add Times engine tests in test/CueTests.fs"
Task: "Add Times tree tests in test/CuePanelTests.fs"
Task: "Add Times round-trip in test/ProjectTests.fs"

# Then wire the integer control and run the focused suite:
Task: "Add dragIntValue and the Times count control in editor/CueTree.fs"
Task: "Run the focused Times tests and fix defects"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup.
2. Complete Phase 2: Foundational.
3. Complete Phase 3: US1 (`Times`).
4. **STOP and VALIDATE**: run the US1 engine/tree/persistence tests and the `Times` editor walkthrough independently.
5. Demo the fixed-count loop.

US2 is also P1 and should follow immediately to deliver the milestone-driven loop; US3 and US4 complete the vocabulary and the authoring/persistence guarantees.

### Incremental Delivery

1. Setup + Foundational → the vocabulary and engine compile.
2. US1 → fixed-count loops (MVP).
3. US2 → milestone-driven loops.
4. US3 → forever loops.
5. US4 → authoring, undo, and persistence coverage.
6. Polish → docs, full suite, walkthrough, and contract drift check.

### Parallel Team Strategy

After Foundational, one developer can take US1 while another takes US2 (they share `editor/CueTree.fs`, so coordinate the `drawEditor` edits), and a third can take US3's tests. US4 should follow the condition controls so its undo/persistence tests exercise all three. The three test files are also shared across US1–US3; serialize test-file edits or partition them by section.
