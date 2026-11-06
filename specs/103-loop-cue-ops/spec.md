# Feature Specification: Loop Cue Ops

**Feature Branch**: `103-loop-cue-ops`

**Created**: 2026-11-06

**Status**: Draft

**Input**: User description: "Add loop ops to the cue grammar. Reference the cue grammar in the neighbouring projects. Decisions: (1) `Until` stops when the advent is set; (2) a loop holds one nested cue as its body, which is more idiomatic to our cue implementation; (3) accept the risk of an infinite spin; (4) add an `igDragInt` widget for the iteration count."

## Context

The cue vocabulary has structure (`Sequence`, `Parallel`, `Fork`), a branch (`If`), a wait for a milestone (`Await`), and leaves that perform an effect. It has no way to repeat a body. Authors who need a repeated action must duplicate the steps by hand, and a loop whose length depends on a milestone cannot be expressed at all.

The reference grammar in `My Game 2` expresses repetition as one `Loop` op carrying a condition — `Always`, `Until of Advent`, or `Times of int` — and a body of steps. `My Game 3` and the Odin project have no loop cue op; their only `Loop` is an animation-playback setting. This feature adds the control-flow loop to Sugoi's cue vocabulary.

## Clarifications

### Session 2026-11-06

- Q: Should a loop row offer Add Child, or should the author select its nested body? -> A: The loop row offers no Add Child; the author selects the empty sequence body and adds steps there.
- Q: When a loop's only body is removed, should the loop remain with an empty body or be removed? -> A: The loop remains with an empty body rather than being removed; its condition is kept.
- Q: What upper bound should the Times integer drag control enforce? -> A: 0 to 1,000,000, clamped by the drag control.
- Q: After a loop's body is removed, what should the replacement empty body be? -> A: A Fin body; the author changes the body's kind to a sequence before adding steps. Unlike the other containers, the loop itself remains rather than collapsing to Fin.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Repeat a body a fixed number of times (Priority: P1)

An author wants a short action — a line of dialogue, a camera move, a light change — to happen exactly three times without copying it three times. They add a `Loop` node, choose `Times`, set the count to 3, and put the action in the loop's body.

**Why this priority**: Fixed repetition is the simplest and most common form of looping, and it proves the whole feature: the vocabulary, the runtime expansion, the editor control, and persistence.

**Independent Test**: Build a cue containing a `Times 3` loop whose body shows a line. Run it and confirm the line is shown three times and the cue finishes; repeat with `Times 0` and confirm the body never runs.

**Acceptance Scenarios**:

1. **Given** a cue with a `Loop` set to `Times 3` and a body that performs an instantaneous effect, **When** the cue is advanced, **Then** the body is performed exactly three times and the loop finishes in the same step.
2. **Given** a cue with a `Loop` set to `Times 0`, **When** the cue is advanced, **Then** the body is never performed and the cue continues past the loop.
3. **Given** a `Times` loop whose body contains a delay, **When** the cue is advanced once, **Then** the first iteration begins and the loop does not block the rest of the cue until that iteration has finished.

---

### User Story 2 - Repeat until a milestone is reached (Priority: P1)

An author wants a body to repeat until a named milestone is set — for example, keep a character pacing until the player has spoken to her. They add a `Loop`, choose `Until`, pick the milestone, and put the repeated actions in the body.

**Why this priority**: Milestone-driven repetition is the form that cannot be authored today by duplicating steps. It is the main reason to add loops at all.

**Independent Test**: Run a `Until "SpokeToAiko"` loop with a delay in its body, set the milestone between ticks, and confirm the loop finishes on the next iteration boundary without running the body again.

**Acceptance Scenarios**:

1. **Given** an `Until` loop whose milestone is not set, **When** the cue advances through several body iterations, **Then** each iteration runs and the loop remains active.
2. **Given** an `Until` loop whose milestone is set while the body is in flight, **When** the current iteration completes, **Then** the loop finishes before starting another iteration.
3. **Given** an `Until` loop whose milestone is already set when the loop is first reached, **When** the cue advances, **Then** the body runs zero times and the cue continues immediately.

---

### User Story 3 - Repeat forever (Priority: P2)

An author wants a background action that never stops on its own — an idle animation, a recurring environmental effect — until the cue is replaced or another part of the cue ends the run. They add a `Loop` and choose `Always`.

**Why this priority**: `Always` is the third condition in the reference grammar and is straightforward once `Times` and `Until` work. It is lower priority because most authored loops have a stopping condition.

**Independent Test**: Run an `Always` loop whose body contains a delay and confirm a new iteration begins after each delay and the cue never reaches `Fin` on its own.

**Acceptance Scenarios**:

1. **Given** an `Always` loop with a delaying body, **When** the cue advances past the delay, **Then** a new iteration begins and the loop remains active.
2. **Given** an `Always` loop whose body never delays, **When** the cue advances, **Then** the loop does not yield; this is an accepted authoring hazard, not a supported pattern.

---

### User Story 4 - Author, edit, undo, and persist loops (Priority: P2)

An author adds a loop in the cue panel or a trigger's inline cue editor, changes its condition and count or milestone, adds and edits the body, and saves the project. The loop is visible as a container with its body beneath it, each edit is one undoable step, and the loop survives a save and reload.

**Why this priority**: The vocabulary and runtime are only useful if the loop can be authored and persisted through the existing cue surfaces. This story also covers both the screen cue and trigger cues, so it must use the shared cue control rather than a new editor.

**Independent Test**: Add a `Times 2` loop, add one body step, edit the count to 3, undo and redo the edit, save the project, reload it, and confirm the loop and its body are unchanged.

**Acceptance Scenarios**:

1. **Given** the cue editor is open, **When** the author chooses `Loop` as a node's kind, **Then** a loop appears with an empty sequence body and `Always` selected by default.
2. **Given** a selected loop, **When** the author changes the condition between `Always`, `Times`, and `Until`, **Then** the loop keeps its body and shows the matching control: an integer count for `Times`, and a milestone chooser for `Until`.
3. **Given** a loop's body is an empty sequence, **When** the author selects the body and adds a child, **Then** the new step appears inside the loop and the loop row remains above it.
4. **Given** a loop is being edited, **When** the author changes its condition, count, milestone, or body, **Then** the edit is one step on the one undo history and can be undone and redone.
5. **Given** a cue containing `Always`, `Times`, and `Until` loops, **When** the project is saved and reloaded, **Then** every loop condition and body is preserved.
6. **Given** a project created before loops existed, **When** it is loaded, **Then** it loads unchanged and its cues have no loop nodes.

### Edge Cases

- **`Times` count of zero or less**: the body runs zero times and the loop finishes immediately. The editor's integer control does not produce a negative count; a negative count arriving from a project file behaves as zero.
- **`Until` milestone already set at loop entry**: the body runs zero times and the loop finishes immediately, matching `Await`'s "already satisfied" behaviour.
- **A milestone set and then cleared between iterations**: the condition is read at each iteration boundary, so a set-then-cleared milestone does not stop the loop if it is clear when the boundary is reached; a clear-then-set milestone does stop it.
- **A delaying body**: the loop spans ticks and resumes at the correct iteration; an idle tick while the body is waiting must not allocate per frame.
- **Instant body**: a finite loop with only instantaneous steps consumes all iterations in one advance, including 200,000 iterations, without growing the call stack.
- **Nested loops and other control flow**: a loop body may contain another loop, an `If`, a `Fork`, an `Await`, a scenario fork, or any leaf.
- **Loop inside a sequence**: when the loop finishes, the next step in the surrounding sequence runs in the same advance.
- **Loop in a parallel or forked branch**: the loop runs independently of the other side.
- **`Always` with a non-delaying body**: the advance does not yield. This is accepted as an authoring hazard; the feature does not detect or refuse it.
- **Milestone name empty**: the loop does not finish because the empty name is never in the milestone set, matching `Await` with an empty name.
- **Removing the loop's body**: the loop itself remains with a `Fin` body rather than the loop being removed. Its condition is preserved, and the author must change the `Fin` body's kind to a sequence before adding steps. This is the loop-specific exception to the default container rebuild rule: the other containers collapse to `Fin` when their last child is removed, while the loop keeps its condition and a `Fin` body. Running that loop follows its condition (a finite `Times` loop consumes its count; `Always` or an unset `Until` is the accepted non-blocking hazard).

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The cue vocabulary MUST gain one loop control-flow form with three conditions: repeat forever (`Always`), repeat a fixed number of times (`Times`), and repeat until a named milestone is set (`Until`).
- **FR-002**: A loop MUST hold exactly one body cue. The body may be any cue, including a sequence, another loop, a branch, a fork, or a leaf.
- **FR-003**: `Times n` MUST run the body exactly `n` times in sequence. A count of zero or less MUST run the body zero times and finish immediately.
- **FR-004**: `Until milestone` MUST stop when the milestone is present in the milestone set. The condition MUST be checked before each iteration, so a milestone already set at loop entry runs the body zero times, and a milestone set during an iteration stops the loop before the next iteration.
- **FR-005**: `Always` MUST run the body repeatedly with no automatic stopping condition.
- **FR-006**: A loop with only instantaneous body steps MUST complete all of a finite loop's iterations in one advance. A loop whose body contains a delaying step MUST span advances and resume at the correct iteration.
- **FR-007**: Loops MUST nest and compose with every existing cue form: sequence, parallel, fork, branch, await, scenario fork, and every effect op.
- **FR-008**: When a loop finishes inside a sequence, the surrounding sequence MUST continue to its next step in the same advance.
- **FR-009**: The cue editor MUST offer `Loop` as a node kind. Choosing it MUST create a loop with an `Always` condition and an empty sequence body.
- **FR-010**: The loop's property editor MUST offer a condition choice between `Always`, `Times`, and `Until`; `Times` MUST offer an integer count control bounded from 0 to 1,000,000, starting at 3 when chosen; `Until` MUST offer the existing milestone chooser over current milestones with a typed fallback, starting with an empty milestone when chosen.
- **FR-011**: Changing the loop's condition, count, or milestone MUST preserve the loop's body, and changing the body MUST preserve the condition. Changing the condition MUST replace the previous condition; a `Times` count is not retained across a condition change.
- **FR-012**: The cue tree MUST show the loop as a container row whose label reflects the condition and whose body is indented beneath it. The body MUST be selectable and editable as its own cue. The loop row MUST NOT offer Add Child; the author selects the body row to add steps. Removing the body MUST leave the loop in place with a `Fin` body.
- **FR-013**: Any accepted loop edit — condition, count, milestone, body addition, body removal, or replacement — MUST be one step on the one undo history, for both the screen cue and a trigger's inline cue.
- **FR-014**: Every loop condition and body shape MUST round-trip through the project file. Projects written before this feature MUST still load.
- **FR-015**: A finite loop with an instantaneous body MUST complete 200,000 iterations without growing the call stack.
- **FR-016**: An advance in which a loop is waiting in its body MUST allocate zero bytes per frame, preserving the existing idle-cue property.

### Key Entities *(include if feature involves data)*

- **Loop**: A control-flow cue containing a condition and exactly one body cue. It is authored as one node and runs as a repetition of its body.
- **Loop condition**: One of `Always`, `Times` with a whole-number count, or `Until` with a milestone name. `Times` and `Until` are evaluated at iteration boundaries.
- **Loop body**: The single cue repeated by the loop. It may be an empty sequence, a sequence of steps, or any other cue form.
- **Milestone set**: The named flags read by `Until`, shared with the existing `Await` and milestone ops.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An author can add a loop, choose each of the three conditions, add body steps, save the project, reload it, and run it without any other authoring surface.
- **SC-002**: A `Times 3` loop performs its body exactly three times; a `Times 0` loop performs it zero times; both finish in one advance when the body is instantaneous.
- **SC-003**: An `Until` loop performs zero iterations when its milestone is already set, and stops within one iteration boundary after the milestone becomes set.
- **SC-004**: An `Always` loop with a delaying body keeps starting new iterations and never finishes on its own.
- **SC-005**: A loop nested in a sequence, another loop, a branch, or a fork behaves the same as it does at the top level.
- **SC-006**: Every loop condition and body round-trips through save and reload with no loss, and pre-loop projects load unchanged.
- **SC-007**: Each loop edit is one undo step and one redo step on the existing history.
- **SC-008**: A `Times 200000` loop with an instantaneous body completes in a single advance with no stack overflow.
- **SC-009**: An idle advance while a loop body is waiting measures zero bytes allocated.
- **SC-010**: An `Always` loop whose body never delays does not yield; this is recorded as an accepted authoring hazard rather than a defect.

## Assumptions

- The reference for the loop vocabulary is the cue grammar in `My Game 2`; `My Game 3` and the Odin project have no loop cue op, only animation playback looping.
- The loop body is one nested cue rather than a separate body queue. Authors normally use a sequence as the body; the editor therefore creates an empty sequence body for a new loop, and the author selects that body row to add steps.
- `Until` uses the same named milestone set as `Await`, and "until" means "stop once the milestone is set", not the reference implementation's inverted "repeat while set" behaviour.
- A negative `Times` count is treated as zero. The editor's integer control prevents negative input; project files are the only source of a negative count.
- The infinite-spin risk of an `Always` loop with a non-delaying body is accepted. The feature documents it and does not add detection, a watchdog, or a runtime refusal.
- The iteration count is edited with an integer drag control bounded from 0 to 1,000,000 rather than a text field or a float control.
- The loop adds no new persisted command type, no new history stack, and no new in-flight state case; it reuses the existing cue edit and sequence mechanisms.
- The existing cue editor remains the single shared control for the screen cue and trigger cues, so both surfaces gain loops together.
