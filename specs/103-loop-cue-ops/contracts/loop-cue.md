# Contract — Loop Cue Ops

This feature has no external API. The contract is the cue grammar, the engine's observable behaviour, the
editor surfaces, and the persistence compatibility that the rest of the codebase and the project manifest rely
on.

## Grammar contract (`world/Cue.fs`)

```fsharp
type LoopCondition =
    | Always
    | Times of count: int
    | Until of advent: string

type Cue =
    | ...
    | Loop of condition: LoopCondition * body: Cue
```

- `Loop` holds one condition and one body cue.
- `Loop` is appended to the `Cue` union after the existing cases.
- There is no `LoopState`; a running loop is a sequence.

## Runtime contract

| Input | Observable result |
|-------|-------------------|
| `Loop(Times n, body)` with `n > 0` and an instant body | The body runs exactly `n` times; the cue reaches `Fin` in the same advance |
| `Loop(Times 0, body)` or negative | The body runs zero times; the cue reaches `Fin` immediately |
| `Loop(Until advent, body)` with the advent absent | The body runs; the loop re-checks at each iteration boundary |
| `Loop(Until advent, body)` with the advent present | The body runs zero times; the cue reaches `Fin` immediately |
| `Loop(Until advent, body)` with the advent set during the body | The current iteration completes; the loop finishes before another starts |
| `Loop(Always, body)` with a blocking body | New iterations keep starting; the loop has no automatic `Fin` |
| `Loop` as a sequence's current, with a remainder | The loop's iteration is isolated from the outer remainder; the remainder runs after the loop finishes |
| `Loop` inside a `Fork`, `If`, `Parallel`, or another `Loop` | The loop behaves as it does at the top level; the surrounding form keeps its own semantics |
| An idle advance with the loop's body waiting | 0 bytes allocated; the cue value is unchanged |

A non-blocking `Always` body does not yield. This is an accepted authoring hazard (spec FR-005/SC-010), not
a contract violation. This includes an empty body; the engine does not special-case it.

## Editor contract (`editor/CueTree.fs`)

- `Loop` is a `Structure` kind and appears in the kind dropdown.
- A selected loop shows its condition combo; `Times` shows the integer control; `Until` shows the milestone
  chooser. Switching the condition replaces it and preserves only the body; `Times` starts at 3 and `Until`
  starts with an empty milestone.
- A new loop is `Loop(Always, Sequence(Fin, []))`.
- The loop row has no Add Child. The body is the next row; a new loop's body is an empty sequence, and the
  author selects it to add steps.
- Removing the body leaves the loop with a `Fin` body. The loop row and the `Fin` body row remain; the author
  changes the body's kind to `Sequence` to add steps again.
- Every accepted condition, count, milestone, body-replacement, or body-removal edit is one step on the one
  undo history, through the existing cue edit path.
- `executing Loop` is false; `placeOf Loop` is `ValueNone`; `textOf Loop` is `ValueNone`.

## Integer widget contract (`render/ImGui.fs`)

```fsharp
extern bool dragInt(string label, int& v, float32 speed, int min, int max, string format, int flags)
```

- Targets cimgui's `igDragInt` directly; no native shim.
- The count control uses bounds `0..1_000_000`, speed `0.1`, and format `"%d"`.
- The editor commits on `isItemDeactivatedAfterEdit` and only when the value changed, matching `dragNumber`.

## Persistence contract (`world/Project.fs`)

- `Loop` and `LoopCondition` round-trip through `Project.encode`/`Project.decode` with no DTO.
- No project version bump.
- A project written before this feature loads unchanged and has no loop nodes.
- A negative `Times` count from a manifest behaves as zero.

## Explicitly out of scope

- `While` / `DoWhile` / `ForEach` variants, or a loop iterating over a collection.
- Loop break/continue, labels, or a loop-local counter variable.
- A non-blocking `Always` guard or watchdog.
- Loop playback of animations (the existing animation `Playback` setting) and music/sound looping.
- A separate loop editor panel or a new history command.
