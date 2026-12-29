# Feature Specification: Trigger Event Cues

**Feature Branch**: `121-trigger-event-cues`

**Created**: 2026-12-28

**Status**: Draft

**Input**: User description: "Expand triggers so each one carries a cue per event — entering, exiting, and interacting — so a trigger can run one cue when the player enters and a different cue when they leave. Use the existing empty/no-op cue (Fin) for an unset event, leave the option type out, and do not worry about compatibility with old projects."

## Clarifications

### Session 2026-12-28

- Q: What is the cue model for a trigger? → A: Three independently authored cues per trigger: an **enter** cue, an **exit** cue, and an **interact** cue. Each is a cue value, with the existing empty/no-op cue (`Fin`) meaning "nothing for this event"; no option wrapper around cues.
- Q: Is compatibility with legacy single-cue trigger data required? → A: No. There are no legacy projects, so the single trigger cue is replaced outright with no migration or backward-compatibility path.
- Q: Should interactability be a separate trigger flag? → A: No. A trigger is interactable exactly when its interact cue is non-empty (not `Fin`); clearing the interact cue to `Fin` removes interactability. The interact cue editor is always visible and editable alongside enter and exit, and there is no separate interactable checkbox. Enter and exit cues are independent events and fire for any enabled trigger that has one authored.
- Q: What counts as exiting a trigger? → A: A real departure: an enabled trigger that contained the live designated player on the previous play update no longer contains them. Disabling a trigger, losing/changing the player designation, stopping play, or switching zones clears occupancy silently and does not fire the exit cue.
- Q: Is door or environment-part animation part of this feature? → A: No. This feature changes only *when* a trigger runs a cue; what the cue does is existing cue behaviour.
- Q: How should the Inspector present the trigger's enter, exit, and interact cue editors? → A: All three labelled cue editors are stacked and visible at once in the trigger Inspector.
- Q: How should the editor automation interface address a trigger's individual event cue? → A: Its trigger cue read and write operations take a required event selector (`enter`, `exit`, or `interact`).

## User Scenarios & Testing *(mandatory)*

### User Story 1 - A trigger runs distinct cues on entry and exit (Priority: P1)

A designer places a trigger and gives it one cue for entering and a different cue for leaving — for example, one action when the player walks in and another when they walk away. While the player stands inside, neither cue re-fires; walking out runs the exit cue once; walking back in runs the enter cue again. Cues run beside whatever is already running rather than replacing it.

**Why this priority**: This is the capability the feature exists for. The current single cue fires only on entry (or interaction), so there is no way to author a distinct exit action such as closing or undoing something.

**Independent Test**: Give a trigger an enter cue and an exit cue, step the play update with the player outside, inside, staying inside, outside again, and inside again, and assert the correct cue forks on each edge and never in between — headless, with no window or GPU.

**Acceptance Scenarios**:

1. **Given** an enabled trigger with enter and exit cues and the player outside, **When** the player enters the volume, **Then** the enter cue is forked beside the running cue and the exit cue does not fire.
2. **Given** the player now inside that trigger, **When** further updates occur with the player still inside, **Then** neither cue fires again.
3. **Given** the player inside that trigger, **When** the player leaves the volume, **Then** the exit cue is forked beside the running cue once and the enter cue does not fire.
4. **Given** the player has left, **When** they enter and leave again, **Then** the enter and exit cues each fire once for the new cycle.
5. **Given** a trigger with an empty enter cue and an authored exit cue, **When** the player enters and then leaves, **Then** nothing fires on entry and the exit cue fires on departure.
6. **Given** a cue already part-way through a wait, **When** a trigger's enter or exit cue fires, **Then** the running cue keeps its remaining progress and the event cue runs beside it.
7. **Given** a trigger with an empty exit cue, **When** the player leaves, **Then** nothing is forked and no failure occurs.

---

### User Story 2 - Author all three event cues on a trigger (Priority: P1)

A designer selects a trigger in the editor and sees three clearly labelled cue editors stacked together: on enter, on exit, and on interact. They can build, retune, or clear each cue independently; each accepted edit is one undoable and redoable step, and editing one event never changes the other two. Moving selection between triggers or events never applies a node selection or typed text to the wrong cue.

**Why this priority**: A trigger cannot be given different enter and exit behaviour without an authoring surface for each event. The existing inline cue editor shows only one cue.

**Independent Test**: Select a trigger, author distinct nodes in each of the three event cues through the shared cue control, and assert each edit changes only its own cue as exactly one undo step; switch trigger and event and assert transient selections and text do not leak.

**Acceptance Scenarios**:

1. **Given** a selected trigger, **When** the Inspector draws, **Then** it shows the enter, exit, and interact cues as separate labelled cue editors stacked and visible at once, with an empty cue shown as empty/`Fin`.
2. **Given** a selected trigger's enter cue node, **When** the author re-kinds it, retunes a number, edits its text, adds a child, or removes a node, **Then** only the enter cue changes as one undoable and redoable step; the exit and interact cues are unchanged.
3. **Given** the same actions performed on the exit cue, **Then** only the exit cue changes as one step; the enter and interact cues are unchanged.
4. **Given** a cue edit is committed on a trigger whose previous cue has already been forked into the running cue, **When** the edit is committed, **Then** the running copy is undisturbed.
5. **Given** the selected trigger changes from one trigger to another, or the author switches between the enter, exit, and interact editors, **When** the Inspector draws, **Then** the node selection and pending text are kept per trigger and event, so text typed for one cue is never applied to another.
6. **Given** a trigger whose cues are set, **When** the project is saved and reopened, **Then** all three cues return unchanged; the same holds through scenario capture, forking, restaging, zone deletion/restoration, trigger duplication, and undo/redo.
7. **Given** a trigger whose event cue is being edited (not playing), **When** the Inspector draws, **Then** nothing runs or fires from the cue.

---

### User Story 3 - An interact cue makes a trigger interactable (Priority: P2)

A trigger is interactable exactly when its interact cue is non-empty. An interactable trigger still shows its prompt while it is the nearest interactable trigger the player is inside, and pressing the interact key runs its interact cue once per press. Entering it runs its enter cue if authored, leaving it runs its exit cue if authored, and the prompt still disappears on leaving. Clearing a trigger's interact cue to `Fin` removes prompt tracking and interaction without preventing its enter/exit cues from firing.

**Why this priority**: Interaction is existing behaviour that must remain intact while the cue model becomes explicit per event. It ranks below the enter/exit split because it is largely a preservation and clarification of today's behaviour.

**Independent Test**: Place a trigger with interact, enter, and exit cues; enter it, press and hold the interact key, leave it, and assert prompt tracking, single-per-press interaction, enter/exit edges, and prompt clearing; repeat with a trigger whose interact cue is empty (`Fin`) to confirm no prompt or interaction.

**Acceptance Scenarios**:

1. **Given** a trigger with non-empty enter, exit, and interact cues and the player outside, **When** the player enters, **Then** the enter cue fires, the interact cue does not fire, and the prompt is shown while it is the tracked interactable trigger.
2. **Given** that state, **When** the interact key is pressed, **Then** the interact cue is forked once and holding the key across frames does not re-fire it.
3. **Given** the player leaves that interactable trigger, **Then** the exit cue fires once and the prompt clears; if another trigger with a non-empty interact cue still contains the player, the prompt switches to the nearest remaining interactable trigger without firing the left trigger's exit again.
4. **Given** a trigger with an empty interact cue (`Fin`) and enter/exit cues, **When** the player enters, moves inside, presses the interact key, and leaves, **Then** no prompt or interact cue occurs, while enter and exit cues fire on their edges.
5. **Given** a trigger with a non-empty interact cue, **When** the player enters without pressing the interact key, **Then** the interact cue does not fire.
6. **Given** two overlapping triggers with non-empty interact cues, **When** the player is inside both and presses the interact key, **Then** only the nearer one's interact cue fires, as before; each trigger's own inside/exit state remains independent.

---

### Edge Cases

- **Containment boundaries**: entering and exiting use the existing cylindrical containment rules, inclusive at the radius, base, and top; exit fires only once the player is outside the volume.
- **Stationary player**: remaining inside across any number of updates never re-fires enter or exit; remaining outside never fires exit.
- **Disabled trigger**: a disabled trigger never detects the player and fires no event cue. Disabling while the player is inside clears occupancy without firing the exit cue; re-enabling while the player is still inside detects them as a fresh entry and fires the enter cue if authored.
- **No live designated player**: every trigger clears occupancy without firing an event cue; with no player, no cue fires. A later player entering an enabled trigger fires its enter cue as a fresh entry.
- **Player designation change**: changing or losing the designated player clears occupancy without firing an exit cue for the previous player. If the newly designated live player is inside an enabled trigger on that update, it counts as a fresh entry and fires the enter cue if authored.
- **Stopping or resuming play**: stopping play clears trigger occupancy without firing exit cues. Starting or resuming play with the player inside an enabled trigger counts as a fresh entry and fires its enter cue if authored; no exit cue was fired for the stop.
- **Zone switching**: switching the active zone away clears the outgoing zone's trigger occupancy silently (no exit cue); inactive zones never update or fire. Returning to a zone with the player inside an enabled trigger treats it as a fresh entry.
- **Player moves out while another trigger still contains them**: each trigger's occupancy is independent; the trigger the player actually left fires its exit cue, and the other does not.
- **Overlapping triggers and same-frame events**: each trigger fires its own enter/exit/interact cue independently; when several triggers change state in the same play update, their cues all fork beside the running cue without suppressing one another.
- **Rapid re-entry**: leaving and re-entering before an earlier event cue finishes still forks the new event cue beside the still-running one; no event cue is cancelled by a later trigger event.
- **Empty/`Fin` cues**: an empty cue fires nothing and reports no error; clearing an authored cue back to `Fin` behaves identically to leaving it empty.
- **Empty interact cue**: a trigger whose interact cue is `Fin` is not interactable; it is never tracked, shows no prompt, and the interact key fires nothing, while its enter and exit cues still fire on their edges. Authoring any non-`Fin` interact cue makes the trigger interactable.
- **Trigger boundary jump**: state is sampled once per play update, so a player who crosses a whole volume between updates is only observed at the sampled positions, the same as existing trigger detection.
- **Editing while not playing**: cues never run in edit mode; editing a trigger's cues while play is stopped changes nothing until play runs.
- **Authored cue containing run-state forms**: the authoring controls continue to reject run-state cue forms in event cues, exactly as for the existing trigger cue.
- **Copy/duplicate/undo**: copying a trigger carries all three cues; undoing a cue edit restores the prior value of that event cue only.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A trigger MUST carry three independently authored event cues: enter, exit, and interact. Each MUST hold a cue value, with the existing empty/no-op cue (`Fin`) meaning "no cue for this event"; events need no separate enabled/disabled flag.
- **FR-002**: While playing in the active zone with a live designated player, the enter cue MUST fire exactly once when an enabled trigger transitions from not containing the player to containing them. Remaining inside MUST NOT re-fire it; leaving and re-entering MUST fire it again. The enter event MUST fire regardless of whether the trigger has an interact cue.
- **FR-003**: The exit cue MUST fire exactly once when an enabled trigger that contained the live player on the previous play update no longer contains them. Disabling a trigger, re-enabling it, losing or changing the player designation, stopping play, or switching the active zone away MUST NOT fire the exit cue; those clear occupancy silently. Re-enabling a trigger with the player still inside MUST detect a fresh entry and fire the enter cue if authored. After a player designation change, the new live player is evaluated normally: if they are inside an enabled trigger on that update, it counts as a fresh entry and fires the enter cue if authored.
- **FR-004**: A trigger MUST be interactable exactly when its interact cue is non-empty (`Fin` means not interactable), with no separate interactable flag. The interact cue MUST fire once per interact-key press when the trigger is interactable and is the nearest interactable trigger the player is inside, preserving existing interaction rules. Entering alone MUST NOT fire the interact cue, and holding the key MUST NOT fire it repeatedly. A non-empty interact cue MUST control prompt tracking and display; enter and exit cues MUST fire regardless of whether an interact cue is present.
- **FR-005**: Every fired event cue MUST be forked beside the currently running cue rather than replacing it or disturbing its progress. Firing an event with an empty (`Fin`) cue MUST do nothing. A disabled trigger and the absence of a live designated player MUST produce no event cues.
- **FR-006**: Overlapping triggers MUST each track and fire their own events independently, with no exclusivity. Multiple events in the same play update MUST all fork without suppressing one another.
- **FR-007**: The Inspector MUST present the trigger's enter, exit, and interact cues as three separate labelled cue editors, all stacked and visible at once in the trigger Inspector, with the interact cue editor being the sole control for interactability (no separate interactable checkbox). Each accepted edit MUST be exactly one undoable and redoable step on the one history and MUST change only its own event cue.
- **FR-008**: Trigger cue editing MUST keep node selection and text-edit state per selected trigger and per event, so changing the selected trigger or event never applies a selection or typed text to a different cue.
- **FR-009**: All three event cues MUST persist unchanged through project save and reopen, scenario capture, forking, restaging, zone deletion/restoration, trigger duplication, and undo/redo. No compatibility or migration path for legacy single-cue trigger data is required.
- **FR-010**: Trigger detection and cue firing MUST remain device-free and headless-testable, MUST continue to use only the active zone's bound live designated player and the existing cylindrical containment rules, and MUST remain allocation-free in the per-frame trigger update.
- **FR-011**: Cue firing for triggers MUST remain a play-mode-only runtime effect: no event cue runs or fires in edit mode, and trigger occupancy state MUST never be authored or persisted.
- **FR-012**: The editor's automation interface MUST expose and update each trigger event cue individually through a required event selector (`enter`, `exit`, or `interact`), with each update forming one undoable step; existing screen-cue operations MUST remain unchanged.

### Key Entities

- **Trigger**: A named cylindrical volume in a zone with position/orientation, radius, height, enabled flag, prompt text, and three authored event cues (enter, exit, interact). It is interactable exactly when its interact cue is non-empty. Its inside/occupied state is runtime-only.
- **Event cue**: One of enter, exit, or interact on a trigger. It is an authored cue value; the empty `Fin` cue means the trigger does nothing for that event.
- **Trigger occupancy**: Per-trigger runtime state recording whether the enabled trigger currently contains the live designated player as of the last play update. It drives edge detection and is never authored, persisted, or part of undo.
- **Trigger events**: Enter (rising edge of occupancy while playing), Exit (falling edge representing real departure), and Interact (interact-key press on the tracked nearest trigger with a non-empty interact cue).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A designer can independently author, modify, and clear the enter, exit, and interact cues of a trigger, with every accepted edit as exactly one undoable and redoable step (100%).
- **SC-002**: For any player route that enters, stays inside, leaves, and re-enters an enabled trigger, the enter cue fires exactly once per entry and the exit cue exactly once per departure, with zero duplicate fires while stationary inside or outside (100% of tested routes).
- **SC-003**: A disabled trigger, a trigger with no live player, play stop, and zone switch produce zero enter, exit, or interact cue fires; departing events only fire for real departures (0 spurious fires).
- **SC-004**: A trigger with distinct enter and exit cues runs the correct cue for each edge, with zero cross-firing between events, and overlapping triggers fire independently (100%).
- **SC-005**: Editing a trigger's event cues produces zero changes to its other event cues, and switching triggers or events never applies a selection or typed text to the wrong cue (0 cross-applied edits).
- **SC-006**: Saving and reopening, scenario capture/fork/restage, zone delete/restore, trigger duplication, and undo/redo preserve all three event cues exactly, with zero lost or duplicated cues (100%).
- **SC-007**: The existing trigger detection, prompt, interaction, and cue-forking behaviours and the existing test suite continue to pass; repeated trigger event evaluation causes no per-frame allocation churn and no measurable frame-rate regression on the target platform.
- **SC-008**: The editor automation interface reads and writes each trigger event cue by its event selector and respects the one-step undo rule (100%).

## Assumptions

- No legacy projects exist; old stored trigger cues do not need to be read or migrated. The trigger model is replaced outright.
- `Fin` is the canonical empty cue; there is no distinction between an unset cue and an empty `Fin` cue. A newly created trigger starts with all three event cues empty (`Fin`).
- There is no separate interactable flag: a trigger is interactable exactly when its interact cue is non-empty (`Fin` means not interactable). Prompt tracking/display and interact-key handling follow that derived state; enter and exit cues fire regardless.
- Existing trigger containment and interaction rules are unchanged: only the designated live player in the active zone is detected during play; containment is a cylinder inclusive at the radius, base, and top; rotation and scale do not affect containment; triggers take no part in physics.
- Stopping play or switching zones clears runtime occupancy silently; starting or resuming play with the player inside an enabled trigger treats the first update as a fresh entry.
- Trigger event cues are authored cues only; what a cue does (for example, animating an environment part or door) is outside this feature.
- The existing cue editor, cue vocabulary, undo history, scenario and project persistence, and cue-forking behaviour are reused; no new cue operations are introduced.
- The existing editor automation interface is part of the authored trigger surface and is updated for the per-event cues; it makes no legacy compatibility promise either.
