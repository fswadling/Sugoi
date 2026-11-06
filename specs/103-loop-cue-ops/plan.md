# Implementation Plan: Loop Cue Ops

**Branch**: `103-loop-cue-ops` | **Date**: 2026-11-06 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/103-loop-cue-ops/spec.md`

## Summary

Add one control-flow cue form — `Loop` — carrying a condition (`Always`, `Times`, or `Until`) and exactly one
body cue. `Times n` repeats the body `n` times; `Until advent` repeats until the milestone is present;
`Always` repeats forever. The loop is authored as one node, is not a new in-flight state, and is expanded into
the existing sequence structure when the run reaches it.

The editor gains `Loop` as a kind, a condition chooser, an `igDragInt` count field, and the existing milestone
chooser for `Until`. A loop's body is a single nested cue; a new loop starts with an empty sequence body, the
author selects that body to add steps, and removing the body leaves the loop in place with a `Fin` body. All
loop edits flow through the one cue edit/undo path and persist through the existing project manifest.

## Technical Context

**Language/Version**: F# on .NET 10 (`net10.0`)

**Primary Dependencies**: none new. The engine reuses `Prime.FDeque`, the cue's existing sequence walk, and
the existing `OSet` milestone set. The editor reuses `CueTree.filteredCombo` / `filteredNameCombo` and adds one
`igDragInt` `DllImport` beside the existing `igDragFloat` binding. cimgui already exports `igDragInt`.

**Storage**: `project.manifest` — Prime symbolic-expression text (s-syntax). No format version bump: `Loop` is
appended to the closed cue union and `LoopCondition` is a plain union, both handled by `scvalue`/`prettyPrintValue`.

**Testing**: xUnit headless tests in `test/CueTests.fs`, `test/CuePanelTests.fs`, and `test/ProjectTests.fs`;
device walkthrough for the editor control and `igDragInt`.

**Target Platform**: Linux desktop (SDL3 + ImGui)

**Project Type**: single-project desktop game with an in-engine editor

**Performance Goals**: an idle advance while a loop body is waiting allocates 0 bytes; a finite loop with an
instantaneous body consumes all iterations in one advance without growing the call stack; no per-frame work is
added beyond the existing cue tick.

**Constraints**:
- `LoopCondition` is exactly `Always`, `Times of int`, and `Until of string`.
- A loop holds exactly one body cue; the body is not a separate queue.
- `Until` stops when the milestone is set, checked before each iteration; an already-set milestone runs the
  body zero times.
- `Times` is bounded by the editor to `0..1_000_000`; a negative value from a project file behaves as zero.
- An `Always` loop whose body never blocks does not yield; this is an accepted authoring hazard, including an
  empty body. The engine does not special-case an empty body.
- No new persisted command, history stack, `SharedState` field, source module, or `.fsproj` entry.

**Scale/Scope**: one condition union, one cue case, one engine expansion helper, one ImGui binding, the
exhaustive-match updates in the cue tree/editor, and tests. The hot path remains the existing cue tick.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Check | Result |
|-----------|-------|--------|
| I. Minimalism | One cue case and one small condition union; one engine special-case; one reused editor path; no new module, palette, or state value | PASS |
| II. Fail Loudly | `withChildren` rejects an impossible child count; an infinite `Always` is the author’s explicit loop semantics, documented as an accepted hazard rather than silently defaulted; no new silent default is introduced | PASS |
| III. Spec-First | `specs/103-loop-cue-ops/spec.md` is ratified as Draft before code | PASS |
| IV. Data-Oriented Architecture | `LoopCondition` is a small DU; `Loop` carries a `Cue`; the body is an `FDeque`/cue value, with no object graph or mutation | PASS |
| V. Minimise GC Pressure | An idle loop waiting in its body allocates nothing; a loop's body is the existing sequence walk; instant iterations allocate like a sequence's completed ops | PASS |
| N-III. Closed Vocabulary | The case is added in the one shared place (`world/Cue.fs`) and every exhaustive match is updated; the compiler enumerates the work | PASS |
| N-V. Testing is the Authoring Tool | Not engaged — the narrative subsystem is untouched | PASS |

No violations. The one deliberate complexity is the loop expansion in `stepSequenceNext` (see Complexity Tracking).

**Post-Phase 1 re-check**: PASS. The design adds no new module, dependency, state case, history command, or per-frame allocation. The expansion's isolation is a constant-time wrapping of the body and next loop, and there is no structural body scan. The integer binding is a direct cimgui call and changes no native build.

## Project Structure

### Documentation (this feature)

```text
specs/103-loop-cue-ops/
├── plan.md                  # This file
├── research.md              # Phase 0 output
├── data-model.md            # Phase 1 output
├── quickstart.md            # Phase 1 output
├── contracts/
│   └── loop-cue.md          # Phase 1 output — grammar, runtime, editor, persistence
├── checklists/
│   └── requirements.md      # Specification quality checklist (already written)
└── tasks.md                 # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
world/
├── Cue.fs               # CHANGED: `LoopCondition` and `| Loop of condition * body: Cue`;
│                        #   the module doc explains the expansion and why there is no `…State`
└── Project.fs           # UNCHANGED: the cue is serialized whole; add only a round-trip test

state/
└── CueEngine.fs         # CHANGED: `nextLoop`; `advance`'s `Loop` case; the
                         #   `stepSequenceNext` expansion that preserves the outer remainder and stays
                         #   stack-flat

render/
└── ImGui.fs             # CHANGED: `igDragInt` binding beside `igDragFloat`

editor/
├── CueTree.fs           # CHANGED: exhaustive-match updates (`executing`, `label`, `children`,
│                        #   `withChildren`, `kinds`, `kindName`, `defaultOfKind`), `dragIntValue`,
│                        #   `withLoopCondition`, and the Loop condition/count/milestone controls
└── CueEditor.fs         # UNCHANGED: a Loop falls through to the generic (empty) text fields; the
                         #   condition controls live in CueTree's property editor

test/
├── TestSupport.fs       # CHANGED: `describe` gains `Loop`
├── CueTests.fs          # CHANGED: semantics, nesting, stack safety, idle allocation
├── CuePanelTests.fs     # CHANGED: rows, labels, children, default, removal, appendability
└── ProjectTests.fs      # CHANGED: loop-condition and nested-body round trips
```

**Structure Decision**: Keep the existing single-project layout. The vocabulary addition belongs in
`world/Cue.fs`; the runtime expansion belongs in `state/CueEngine.fs`, the only layer that reads
`SharedState.Advents`; the editor controls belong in `editor/CueTree.fs`, the shared cue control used by both
the Cue panel and a trigger's inline cue. `render/ImGui.fs` gains the integer widget. No `.fsproj` change is
needed because the work is confined to existing files, and no new source module is introduced.

## Phase 0: Outline & Research

Research questions extracted from the spec and the current code:

1. How to express repetition in the immutable cue without adding a persisted or in-flight `LoopState`.
2. How `Until` reads the milestone set and when its condition is evaluated.
3. How to keep the loop's body separate from the enclosing sequence's remainder, so a `Fork` inside the
   body still means "beside the rest of *this* body", not beside the outer sequence.
4. How to keep a finite loop with an instantaneous body stack-flat for 200,000 iterations.
5. Whether the engine should special-case an empty body (decision: no; a non-blocking loop is the
   author’s hazard).
6. How to author a single-body loop in the existing tree (Add Child, body removal, condition changes).
7. How to add the integer count control without a native shim.
8. How to persist the new vocabulary without a project version bump.

Findings and decisions are in [research.md](./research.md).

## Phase 1: Design & Contracts

### Data model

The condition union, the cue case, the runtime expansion, the editor derivations, and the persistence rules are
in [data-model.md](./data-model.md).

### Interface surfaces

This feature has no external API. Its cue-grammar and editor contract is in
[contracts/loop-cue.md](./contracts/loop-cue.md):

- `LoopCondition` is `Always | Times of int | Until of string`.
- `Loop` carries one condition and one body cue.
- The engine's condition table and non-blocking `Always` hazard rule.
- The cue tree's row/label/kind/default/children contract and the loop-row append rule.
- The `Times` integer control bounds and the `Until` milestone chooser.
- The project-manifest compatibility rule.

No command contract changes: loop edits flow through the existing cue edit write path (`SetCue` /
`TriggerSet`) and the one undo history.

### Validation guide

Manual and automated validation steps are in [quickstart.md](./quickstart.md).

## Implementation Phases

### Phase A — Grammar and authored model

1. Add `LoopCondition` to `world/Cue.fs`:
   `Always`, `Times of count: int`, `Until of advent: string`.
2. Add `| Loop of condition: LoopCondition * body: Cue` at the **end** of the `Cue` union, preserving the
   declaration order of existing cases for decoding.
3. Update the module header doc: `Loop` is control flow, a running loop expands into the existing sequence
   form, and it therefore has no `LoopState`.
4. No `world/Project.fs` code change. The whole cue is already serialized; the new case and condition union
   are handled by Prime's symbolic serializer. Persistence coverage is a test in Phase E.

### Phase B — Runtime expansion

1. Add `nextLoop shared cue condition body`: return `ValueNone` when the loop is finished (`Times n <= 0`,
   or an `Until` milestone already set); otherwise return `ValueSome` of the next iteration's `Loop` (reuse
   `cue` for `Always`/`Until`; decrement `Times`). There is no body-vacuity check.
2. In `advance`, handle `| Loop _ -> stepSequenceNext shared &state now cue FDeque.ofList [] false`.
3. In `stepSequenceNext`, add an explicit `Loop` case **before** the generic walk:
   - If `nextLoop` says finished, continue with this sequence's remainder (or `Fin`).
   - If the sequence's remainder is empty, expand in place: `stepSequenceNext ... body [next] true`.
   - If an outer remainder exists, isolate the iteration in `Sequence(body, [next])` and walk that as the
     current value with the outer remainder unchanged.
   The isolation keeps the outer remainder outside the loop body, so a `Fork` in the body still sees only the
   body's own remainder (the next iteration) and the loop can finish without leaking the outer sequence.
4. Keep every expansion call in tail position so a large finite loop with an instantaneous body is
   stack-flat. Do not introduce a `LoopState`.
5. Add engine tests in Phase E.

### Phase C — Integer widget

1. Add to `render/ImGui.fs`, beside `dragFloat`:
   `extern bool dragInt(string label, int& v, float32 speed, int min, int max, string format, int flags)`.
2. Confirm no native shim is required: cimgui already exports `igDragInt`; the binding targets it directly, as
   `igDragFloat` does.
3. The editor's count control uses `dragInt` with bounds `0..1_000_000`, speed `0.1`, format `"%d"`, and
   commits on `isItemDeactivatedAfterEdit` when the value changed.

### Phase D — Editor

1. `CueTree.executing`: `Loop _ -> false` (a `Loop` is authored control flow; it expands when reached, so no
   `Loop` value is in flight).
2. `CueTree.label`:
   - `Loop (Always, _)` → `"Loop"`
   - `Loop (Times n, _)` → `"Loop x<n>"` (ASCII, not `×`)
   - `Loop (Until a, _)` → `"Loop until"` or `"Loop until: <a>"`
3. `CueTree.children`: `Loop (_, body) -> [ body ]`.
4. `CueTree.withChildren`:
   - `[ body ]` → `Loop(condition, body)`
   - `[]` → `Loop(condition, Fin)` (the body was removed; the loop stays — the loop-specific exception to the container rebuild rule)
   - any other count → `invalidOp`, as the other containers do.
5. `CueTree.kinds`: add `"Loop"` to the `Structure` group.
6. `CueTree.kindName`: `Loop _ -> "Loop"`.
7. `CueTree.defaultOfKind`: `"Loop" -> Loop(Always, Sequence(Fin, FDeque.ofList []))`.
8. Add `dragIntValue` beside `dragNumber`, and a private `withLoopCondition`:
   `Loop (_, body)` → `Loop(condition, body)`; any other cue → `invalidOp`.
9. In `drawEditor`, add a `Loop (condition, _)` branch before the no-numbers group:
   - a condition combo over `Always` / `Times` / `Until`, preserving the body and replacing the condition;
     switching to `Times` starts the count at 3, and switching to `Until` starts with an empty milestone;
   - for `Times`, the bounded integer control;
   - for `Until`, the existing `filteredNameCombo` over `advents` with its typed fallback, writing
     `Loop(Until name, body)`.
10. Do not add `Loop` to `canAppend` or `withAppendedChild`: a loop row has no Add Child. The body is a
    separate selectable row; a new loop's body is an empty sequence, and the author adds steps there.
11. `editor/CueEditor.fs` needs no change: `drawNodeText`'s wildcard falls to `drawGenericFields`, and
    `textOf Loop` is `ValueNone`.

### Phase E — Tests and persistence

1. `test/TestSupport.fs`: `describe` gains a `Loop` case showing the condition and body, so a loop in a
   running sequence can be asserted.
2. `test/CueTests.fs`:
   - `Times 3` with a delaying body runs three iterations and then finishes; `Times 0` and a negative count
     run zero iterations.
   - `Until` runs while the milestone is clear; setting it during the body stops the loop before the next
     iteration; an already-set milestone runs zero iterations.
   - `Always` with a delaying body keeps iterating and does not finish.
   - a loop nested in a sequence continues to the next op in the same advance;
   - a loop nested in another loop, an `If`, a `Fork`, and a `Parallel`, and a loop body containing `Await`/`ForkScenario`/an effect leaf, behaves as the top-level form;
   - a non-blocking `Always` body (including an empty one) is the accepted hazard and is not asserted to finish;
   - a `Times 200000` instant loop completes in one tick without stack overflow;
   - an idle tick while a loop body is waiting allocates 0 bytes;
   - no loop execution writes the one history.
3. `test/CuePanelTests.fs`:
   - labels for `Always`, `Times`, and `Until` (including an unnamed `Until`);
   - rows show the loop then its body indented;
   - `children` is the one body;
   - `defaultOfKind "Loop"` is `Always` with an empty sequence body;
   - removing the body leaves `Loop(condition, Fin)`;
   - `withAt` replaces the body and keeps the condition;
   - `canAppend` is false on a loop and true on its empty sequence body;
   - `executing` is false and `placeOf` is `ValueNone`;
   - a condition/count edit and separate body addition, removal, and replacement edits are each one `SetCue` step; a trigger-inline condition/count/body edit is one `TriggerSet` step; undo/redo restores the before/after cue.
4. `test/ProjectTests.fs`: `cueRoundTrip` cases for each condition, a nested loop body, and a trigger cue
   carrying a loop; an old manifest without `Loop` still decodes.
5. Run `dotnet build` and `dotnet test`.

### Phase F — Docs and walkthrough

1. Update the control-flow list in `docs/ARCHITECTURE.md` to include `Loop`.
2. Add the feature to the cue section of `docs/ROADMAP.md`.
3. Record the authoring/performance walkthrough in [quickstart.md](./quickstart.md) and run it, including the
   `Times 200000` and idle-allocation checks and the `igDragInt` control.
4. Re-run `dotnet build`, `dotnet test`, and the walkthrough before the final report.

## Dependencies and Ordering

- Phase A is a prerequisite for the engine, editor, and persistence work.
- Phase B depends on Phase A.
- Phase C is independent of the engine but must land before the editor's count control.
- Phase D depends on Phase A (vocabulary) and Phase C (`dragInt`).
- Phase E depends on A–D for the tests it writes; engine tests can be written alongside B, editor tests
  alongside D.
- Phase F follows the implementation it documents and validates.

## Complexity Tracking

No Constitution Check violations. One deliberate complexity is accepted:

| Complexity | Why Needed | Simpler Alternative Rejected Because |
|------------|------------|--------------------------------------|
| The `Loop` special-case in `stepSequenceNext` (expand in place when the loop ends a sequence, isolate it when an outer remainder exists) | It keeps the outer sequence's remainder outside the loop body, so a `Fork` in the body still means "beside the rest of the body", while every expansion call stays in tail position for a stack-flat large finite loop | A `LoopState` carrying the in-flight body would be simpler, but it adds a new in-flight state case and the persisted/run identity split the cue model deliberately avoids; a naive `Sequence(body, [nextLoop])` inside the outer sequence stacks one frame per instant iteration and leaks the outer remainder into a body `Fork` |
