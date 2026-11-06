# Phase 1 — Data Model: Loop Cue Ops

One condition union and one `Cue` case. The loop has no separate authored/run split and no new in-flight
state; a running loop is expressed with the existing sequence shape. No existing type's fields change.

## The grammar

```fsharp
// world/Cue.fs
type LoopCondition =
    | Always
    | Times of count: int
    | Until of advent: string

type Cue =
    | ...
    | Loop of condition: LoopCondition * body: Cue   // appended after PlaySound
```

- **`Always`** carries nothing.
- **`Times count`** carries a whole-number count. `count <= 0` means no iterations.
- **`Until advent`** carries a milestone name (a plain string, like the advent ops, spec 082).
- **`body`** is one cue. It may be `Fin`, a `Sequence`, another `Loop`, a `Fork`, an `If`, a `Parallel`, an
  `Await`, a scenario fork, or any leaf.
- **No `LoopState`.** The run form is a `Sequence`: the body is the current step and the next `Loop` value is
  in the remainder. The loop's progress is therefore already in the sequence, and the `…State` convention
  (a state case only where the run holds something the authored form does not) does not apply.

## Runtime semantics

| Condition | Iteration rule | Finishing rule |
|-----------|----------------|----------------|
| `Times n` | Run the body, then replace the next loop with `Times (n - 1)` | `n <= 0` at entry: run the body zero times and finish |
| `Until advent` | Run the body, then re-check the milestone at the next entry | The milestone is present at entry: finish without running the body again |
| `Always` | Run the body, then start another iteration | No automatic stop |

Common rules:

- **Check before each iteration.** `Until` reads `SharedState.Advents` at the loop entry, the same set
  `Await` and the advent ops use. A milestone set during the body stops the loop before the next iteration.
  An already-set milestone runs the body zero times.
- **Instant iterations collapse into one advance.** A finite loop whose body has only instantaneous steps is
  consumed by one `advance`, including 200,000 iterations. A body that blocks (a `Wait`, `Await`, `ExpositWait`,
  a blend/move/fade, etc.) leaves the loop as a sequence with the body's state as the current step; the loop
  resumes from the correct iteration on the next tick.
- **A non-blocking `Always` body does not yield.** This is accepted by the spec (FR-005/SC-010); the feature
  does not detect or refuse it. This includes an empty body: the engine does not special-case it.
- **No history and no authored state.** The loop is a cue value; executing it does not write `SharedState`,
  an undo step, or a project field. Only the editor's authored cue edit records a step, through the existing
  `SetCue`/`TriggerSet` path.

### Runtime shape examples

| Authored cue | After the first advance (body instant) | After the first advance (body waits) |
|--------------|-----------------------------------------|--------------------------------------|
| `Loop(Times 3, Exposit("x"))` | `Fin` | — |
| `Loop(Times 3, Wait 1.0)` | `Sequence(WaitState(1.0, endsAt), [Loop(Times 2, Wait 1.0)])` | same |
| `Sequence(Loop(Until "stop", Wait 1.0), Print "after")` | `Sequence(Sequence(WaitState(...), [Loop(Until "stop", Wait 1.0)]), [Print "after"])` | same, with the outer `Print` outside the loop's sequence |

The outer-sequence row is the isolation described in research D3: the loop's next iteration stays inside the
loop's own sequence, and the outer remainder (`Print "after"` above) stays outside it.

## Editor derivations

`editor/CueTree.fs` derives the loop's row and controls from the value; nothing is stored in editor state.

| Surface | Value |
|---------|-------|
| `executing` | `false` — a `Loop` is authored control flow and expands when reached |
| `label` | `"Loop"` for `Always`; `"Loop x<n>"` for `Times`; `"Loop until"` / `"Loop until: <advent>"` for `Until` |
| `children` | `[ body ]` |
| `withChildren` | `[ body ] -> Loop(condition, body)`; `[] -> Loop(condition, Fin)`; anything else raises |
| `kindName` | `"Loop"` |
| `defaultOfKind` | `Loop(Always, Sequence(Fin, []))` |
| `kinds` | `"Loop"` in the `Structure` group, after `"Fork"` |
| `placeOf` | `ValueNone` |
| `canAppend` / `withAppendedChild` | false / unavailable on the loop row; the body sequence is the appendable row |
| condition control | combo over `Always` / `Times` / `Until`; switching replaces the condition and preserves only the body |
| `Times` control | `igDragInt`, bounds `0..1_000_000`, speed `0.1`, format `"%d"`, starting at 3 when chosen |
| `Until` control | the existing advent chooser (filtered combo over `advents`, typed fallback), starting with an empty milestone when chosen |
| `textOf` / `textOf2` | `ValueNone`; a loop has no text fields of its own |

Body removal follows the clarified rule: removing the body row leaves the loop with a `Fin` body. The `Fin`
body row is selectable; the author changes its kind to `Sequence` to add steps again. A **new** loop already
has an empty sequence body, so the normal authoring flow is select body → Add Child.

## Persistence

- The whole `Cue.Cue` is serialized by `world/Project.fs` through Prime's symbolic serializer
  (`encode`/`decode`, `Project.fs:263-268`). `Loop` and `LoopCondition` need no DTO.
- `Loop` is appended to the `Cue` union; existing cases keep their order.
- No project version bump. Old manifests without `Loop` decode unchanged; a manifest written with `Loop` is
  readable by this build.
- Round-trip cases: `Loop(Always, Fin)`, `Loop(Times 3, Exposit("hi", Dialogue.Kind.Dialogue))`,
  `Loop(Until "MetAiko", Sequence(Wait 1.0, [Exposit("hi", ...)]))`, and a nested loop body.

## Validation and edge rules

- **Negative `Times` in a project file**: behaves as zero (no iterations). The editor's bounded widget cannot
  author a negative count.
- **`Times 0`**: no iterations; the loop finishes at the step it is reached.
- **`Until` with an empty milestone name**: does not finish (the empty name is never in the milestone set),
  matching `Await ""`.
- **Milestone set then cleared between iterations**: the condition is read at the boundary, so the loop
  continues if the milestone is clear at the boundary.
- **Unreachable child count in `withChildren`**: raises `invalidOp`, the container rule.
- **A `Loop` in an executing cue**: it is not locked as a `Loop` because it expands to a `Sequence` when
  reached; the editor is not drawn in play mode, and the cue tree's rows are derived from the stopped cue.
