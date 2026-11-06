# Phase 0 — Research: Loop Cue Ops

Decisions settled before design. Each is a choice with its rationale and the alternatives weighed.

## D1 — The grammar: one loop with three conditions and one body cue

**Decision**: add a condition union and one cue case to `world/Cue.fs`:

```fsharp
type LoopCondition =
    | Always
    | Times of count: int
    | Until of advent: string

type Cue =
    | ...
    | Loop of condition: LoopCondition * body: Cue
```

The case is appended to the `Cue` union so earlier cases keep their declaration order for decoding. The body
is one `Cue`, not an `FDeque` of steps.

**Rationale**: the reference loop grammar is in `My Game 2` (`Cue.fs:27-30`, `:96`): one `Loop` op with
`Always | Until of Advent | Times of int` and a body deque. `My Game 3` (`Cue.fs:75-82`) and the Odin project
have no loop cue op; their only `Loop` is animation playback. Sugoi's cue is a recursive union whose containers
already hold `Cue` children (`Fork`, `If`, `Parallel`), so a single `Cue` body is the idiomatic form here. It
also makes the editor's tree a loop row with one body row, exactly like a `Fork` with one branch.

**Alternatives considered**: a body `Cue FDeque` (closer to `My Game 2` but unlike every other Sugoi container,
and it would need a second appendable container beside `Sequence`); three separate `Loop`/`Repeat`/`While`
cases (duplicates the condition data across three constructors); a `Times`-only op plus `Await` composition
(cannot stop an already-running cycle on a milestone without a loop).

## D2 — `Until` means "stop once the milestone is set"

**Decision**: `Until advent` checks the named milestone at each iteration boundary and finishes when it is
present. An already-set milestone at loop entry runs the body zero times.

**Rationale**: this is the inverse of `Await` and the natural reading of "until". The reference handler in
`My Game 2/ZoneDispatcher.fs:105-109` repeats while the milestone is present and stops when it is absent — the
opposite of its name; that is treated as a reference bug, not copied. Checking before each iteration makes the
already-set case cost no time, matching `Await`'s already-satisfied rule.

**Alternatives considered**: check after the body (a do-until loop, running at least once); copy the reference
handler exactly (would make `Until` mean "while", surprising and inconsistent with `Await`).

## D3 — The runtime expansion: a loop is sequence-shaped, with no new state case

**Decision**: a running loop expands into the existing `Sequence` form. `advance` handles `Loop` by walking it
through `stepSequenceNext`; the loop does not get a `LoopState`. The expansion is special-cased so that:

- when the loop is the tail of a sequence, the iteration expands in place;
- when an outer remainder exists, the iteration is isolated in `Sequence(body, [nextLoop])` and the outer
  remainder stays outside it.

The `Times` count is decremented in the next loop value placed after the body; `Always`/`Until` reuse the
same loop value.

**Rationale**: the cue is both the authored value and the run, and the `…State` convention is for leaves that
hold something the authored form does not. A loop's progress is already expressed by the sequence it expands
into (the body's own in-flight state and the next loop in the remainder), so a `LoopState` would duplicate
that. The special-case is needed for two properties:

1. **Fork semantics.** If the outer sequence's remainder were placed directly after the body in the same
   sequence, a `Fork` that is the loop body would see the outer remainder as "the rest of my sequence" and run
   it beside the fork, before the loop finishes. Isolating the iteration keeps the body's sequence rest to the
   loop tail only.
2. **Stack safety.** The in-place expansion is a tail call in `stepSequenceNext`, so a `Times 200000` loop with
   an instant body consumes all iterations without accumulating one stack frame per iteration. A naive nested
   `advance` would not.

**Alternatives considered**: a `LoopState of condition * body * current` (simple and stack-flat, but a new
in-flight case that the spec's assumption excludes, and it would need its own tree/row/describe handling);
returning the expanded sequence without running it (defers the first iteration by a tick and breaks FR-006);
a naive `Sequence(body, [next])` in the outer sequence (the Fork/outer-remainder bug and stack growth described
above).

## D4 — No empty-body special case

**Decision**: the engine does not inspect the loop body for vacuity and does not add an `isVacuous` check.
`nextLoop` evaluates only the condition, so an `Always` loop over an empty body, a `Times n` loop over an
empty body (which consumes `n` no-op iterations), and an unset `Until` over an empty body all follow the
normal expansion. A non-blocking `Always` body is the accepted authoring hazard, whether it is empty or not.

**Rationale**: the cue is authored data the user controls. If an author writes a loop that never yields, that
is their loop; the engine's job is to run the condition and the body, not to infer that an empty body means
"stop" and silently override the authored structure. This also keeps the runtime minimal: no recursive
structural scan, no second meaning for an empty body, and no divergence between a `Fin` body and an
empty-sequence body.

**Alternatives considered**: `isVacuous` (rejected — it special-cases author error and was not part of the cue's
semantics); rejecting an empty `Always` at author time (rejected — the same value can arrive from a project
file, and the engine does not normally validate authored cue shape); treating `Times n` over an empty body as
zero iterations (rejected — `Times` means run the body n times, and n no-op iterations is the literal result).

## D5 — Editor shape: a loop row with one selected body

**Decision**: `Loop` is a `Structure` kind. `children` is the one body; `withChildren` rebuilds
`Loop(condition, body)`, and removing the body yields `Loop(condition, Fin)`. `canAppend`/`withAppendedChild`
do not accept a loop row. A new loop is `Loop(Always, Sequence(Fin, []))`; the author selects the body row and
uses Add Child there. The condition editor is a combo over `Always`/`Times`/`Until`; `Times` uses the new
`igDragInt` control bounded to `0..1_000_000`; `Until` uses the existing milestone chooser with its typed
fallback.

**Rationale**: this follows the clarified answers: no Add Child on the loop row, the loop survives body
removal, and the replacement body is `Fin` so the author changes its kind to a sequence before adding steps
(the default container rebuild rule). It keeps the single-body model consistent with `Fork`/`If`, reuses the
existing filtered combo/name combo, and adds no new editor surface.

**Alternatives considered**: making the loop row appendable by wrapping a non-sequence body (rejected — it
would special-case the single-child model and change the body kind unexpectedly); a separate body queue
(rejected in D1); an `igDragFloat` count with rounding (rejected — the user selected a true integer widget);
a new condition sub-editor module (rejected — the control is three cases and reuses the existing combos).

## D6 — Persistence: append the union case, no version bump

**Decision**: add `Loop` at the end of the `Cue` union and `LoopCondition` as a plain union. Change no
`world/Project.fs` code and no project version. Add round-trip tests for every condition and a nested body.

**Rationale**: `Project` serialises the whole `Cue.Cue` through Prime's symbolic serializer
(`Project.fs:263-268`), which already handles `Sequence`/`FDeque` and simple unions. Appending the case keeps
old manifests decoding unchanged. A project file written by this feature will not load in an older build that
lacks `Loop`, which is the normal forward-compatibility expectation; no version bump is needed for the
backward direction the spec requires.

**Alternatives considered**: a new cue DTO mirroring every case (would duplicate the entire vocabulary for one
new case); a version bump (unnecessary for an additive case and would make old files require migration).

## D7 — Testing: headless semantics plus a device walkthrough

**Decision**: `test/CueTests.fs` exercises the engine with delaying bodies (so iteration boundaries are
observable) and with instant bodies (so completion-in-one-tick and stack safety are observable). `TestSupport.describe`
gains `Loop`. `test/CuePanelTests.fs` exercises the tree derivations and the body-removal rule.
`test/ProjectTests.fs` exercises persistence. The `igDragInt` control and the authoring flow are validated by
the device walkthrough in `quickstart.md`.

**Rationale**: the engine's effects are headless; a delaying body lets a test assert exactly how many
iterations ran and when the loop stopped, without inventing a counter op. The 200,000-instant-body test mirrors
the existing sequence stack test. The editor's integer widget cannot be asserted without an ImGui frame, so it
is walked through manually, as the existing editor controls are.

**Alternatives considered**: a `Print`-capturing test (console capture is brittle and does not prove iteration
count); a new test-only effect op (violates the closed vocabulary and minimalism); an image/UI test (the project
has no such harness and the suite is headless).
