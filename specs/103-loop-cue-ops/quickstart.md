# Quickstart: Loop Cue Ops

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md) | **Contract**: [contracts/loop-cue.md](./contracts/loop-cue.md)

How to prove the feature works: the headless suite asserts the loop's *semantics* (iteration counts, `Until`
boundaries, non-blocking hazards, nesting, stack safety, zero-allocation idle ticks, persistence), then a device
walkthrough proves the authoring surfaces — the Loop kind, the condition combo, the integer count field, the
milestone chooser, body add/remove, undo, and reload.

## Prerequisites

- `dotnet build` is clean.
- `dotnet test` is green before starting.
- For the walkthrough: a project with a cue-bearing screen or trigger; the editor is entered with the backtick
  (`` ` ``) key. No asset setup is required — a loop can be authored around any existing op.

## 1. Headless validation (no device)

```bash
dotnet build
dotnet test --filter "FullyQualifiedName~CueTests"
dotnet test --filter "FullyQualifiedName~CuePanelTests"
dotnet test --filter "FullyQualifiedName~ProjectTests"
dotnet test
```

Expected for the new tests:

- `Loop(Times 3, Wait 1.0)` starts a wait, re-enters after each delay, and is `Fin` after the third iteration;
  `Loop(Times 0, ...)` and a negative count run the body zero times.
- `Loop(Until "stop", Wait 1.0)` keeps iterating while the milestone is clear; setting `"stop"` during the
  body finishes the loop before the next iteration; an already-set `"stop"` runs the body zero times.
- `Loop(Always, Wait 1.0)` keeps starting iterations and does not reach `Fin`.
- A loop inside a sequence continues to the sequence's next op when the loop finishes.
- Nested loops and loops inside `If`, `Fork`, and `Parallel` behave as they do at the top level.
- `Loop(Times 3, Fin)` consumes its three no-op iterations and reaches `Fin`. A non-delaying `Always` body,
  including an empty one, is the accepted non-blocking hazard and is not tested as a terminating case.
- `Loop(Times 200000, Exposit("x"))` reaches `Fin` in one advance with no stack overflow.
- An idle tick while a body is waiting (`Loop(Until "stop", Wait 100.0)`) measures 0 bytes allocated.
- `Loop` rows/labels/children/default/removal behave as in `data-model.md`; removing the body leaves
  `Loop(condition, Fin)` and `canAppend` is false on the loop row but true on its empty sequence body.
- Every loop condition and a nested body round-trip through `Project.encode`/`Project.decode`; an old manifest
  without a loop still loads.

The full suite must stay green, including the existing sequence stack and allocation tests.

## 2. Walkthrough A — author a fixed-count loop

```bash
dotnet run
# press ` (backtick) to enter the editor; open the Cue panel (or a trigger's inline cue)
```

1. Select a node and choose **Loop** from the kind list. A `Loop` row appears with an `Always` condition and
   an empty `Sequence` body beneath it.
2. Select the body row and use **Add Child** to add a step (for example `Wait`).
3. Select the `Loop` row, open the condition combo, and choose **Times**. The integer field appears; set it to
   `3`.
4. The loop row reads `Loop x3`; the body remains beneath it.
5. Run the cue. The body runs three times; the cue continues past the loop.
6. Undo once: the count edit is one step and the count returns to its previous value. Redo restores it.
7. Repeat a loop edit through a trigger's inline cue: it is one `TriggerSet` step, and undo/redo restores the
   authored trigger cue.
8. Save/reload (the project manifest is written automatically): the loop, its condition, count, and body are
   unchanged.

## 3. Walkthrough B — loop until a milestone

1. Add or select a milestone in the Advent panel (or type a new name in the chooser).
2. On a `Loop`, choose **Until** and pick the milestone.
3. Put a delaying step in the body (so the loop spans frames) and run the cue.
4. The loop keeps iterating until the milestone is set by another part of the cue; the current iteration
   completes, then the loop finishes without starting another.
5. If the milestone is already set when the loop is reached, the body does not run at all.

## 4. Walkthrough C — body removal and `Always`

1. Select a loop's body row and remove it. The loop row remains with a `Fin` body row.
2. Select the `Fin` body and change its kind to `Sequence`; Add Child is available again.
3. Set the loop to **Always** with a delaying body and run it: iterations continue and the loop does not finish.
   (Do not choose `Always` with a body that never delays; that is the accepted spin hazard.)

## 5. Performance checks

- The headless `Times 200000` test is the stack-safety check; it must complete without a stack overflow.
- The idle-allocation test covers a loop whose body is waiting; it must measure 0 bytes.
- A manual frame-rate check on a cue containing a handful of looping bodies should show no change from the
  existing cue tick; no new per-frame work is added.

## Cleanup

Nothing to clean: the walkthrough edits the cue through the editor and the project manifest is updated
automatically. Revert any deliberate test edits with `git checkout project.manifest` if a clean tree is
required.

## What this does not cover (deferred)

`While`/`DoWhile`/`ForEach`, break/continue, loop labels, a loop-local counter, an `Always` watchdog, and
animation/music/sound looping remain out of scope (spec and contract).
