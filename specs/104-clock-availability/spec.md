# Feature Specification: Game Clock and Availability Windows

**Feature Branch**: `104-clock-availability`

**Created**: 2026-11-06

**Status**: Draft

**Input**: User description: "The game progresses in days and periods, with actions consuming a period. Add a game clock (day, period, and day of week derived from the day number), cue ops to advance and wait on time, and availability windows on actors and triggers so interactions and character placements only apply on the right days and at the right periods. Props and waypoints are out of scope for now."

**Scope**: this spec extends the cue vocabulary defined by `specs/046-cue-core` and `specs/103-loop-cue-ops`, the trigger system defined by `specs/029-triggers` and `specs/058-trigger-cue`, the actor entity defined by `specs/064-actor-cue-ops`, the gameplay state boundary defined by `specs/069-state-ownership-boundary`, and the project persistence defined by `specs/095-scenario-persistence`. It adds a runtime game clock, three time-aware cue ops, and an authored availability window on actors and triggers. It does not add availability to props or waypoints, does not persist the clock or player save state, does not introduce a scheduling system beyond the cue ops, does not add scenario/thread authoring, and does not arbitrate conflicting schedules or scenes.

## Clarifications

### Session 2026-11-06

- Q: Which authored kinds carry availability now? → A: Actors and triggers. Props are deferred; waypoints are not scheduled at all.
- Q: Is day of week stored on the clock? → A: No. The clock stores the day number and the period; the day of week is derived from the day number, with day 1 a Monday.
- Q: How can one character be in different places at different times? → A: An actor entity is a **placement**, not a character. The same character in two places at different times is two actor placements carrying disjoint availability windows.
- Q: How do time gating and story gating compose? → A: `Enabled` remains the story gate (toggled by cues); availability is the timetable. They are independent and both must allow an interaction.
- Q: Who resolves two interactions or placements being available at once? → A: The author. The engine does not arbitrate, prioritise, or warn about conflicting windows.
- Q: Does a scenario fork undo itself when its cue finishes? → A: No. Content cleanup stays manual, as it is today.
- Q: Which time does a cue wait on? → A: The narrative clock, not play time. `Wait`, fades and animation continue to use play time.
- Q: Do a trigger and its actor share an availability window? → A: No. Their windows are independent; the author keeps them aligned. A trigger may be available while the actor it refers to is absent.
- Q: What happens when an actor's window closes while a cue is using her? → A: Availability always wins. She leaves immediately; there is no pin and no deferral. A scene must stay inside its actor's window.
- Q: What happens when the player's actor is outside her availability window? → A: She is absent like any other actor: player input and camera follow do nothing, exactly as when the player has been disabled. The engine does not enforce, exempt or report it; keeping the player available when control is needed is an authoring responsibility.
- Q: Are out-of-window trigger volumes visible in edit mode? → A: Yes. Trigger volumes remain visible and selectable in edit mode regardless of availability; availability filters triggers only while playing.
- Q: Is the clock readout available during play? → A: No. It is the editor's Miscellaneous-panel readout; a play-mode HUD is out of scope for this feature.
- Q: What day range can `AwaitClock` target? → A: A day from 1 upward; the editor's day control is bounded to 1..1,000,000. A hand-authored day below 1 is a reported no-op.
- Q: What happens when “Always available” is turned off? → A: All periods and weekdays start checked; a full restriction is stored as `Always`. A loaded full restriction is displayed as always available.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Advance the school day (Priority: P1)

An author makes an action consume a period. When the player performs it, the clock moves from morning to lunch, or lunch to afternoon, and so on. When evening ends, the clock rolls over to the next day's morning, and the day of week follows. The clock starts at day 1, morning, on a Monday.

**Why this priority**: this is the game's core loop. Without a clock that advances, no other time-dependent feature can be exercised.

**Independent Test**: run four period advances from day 1, morning. Confirm the clock passes through lunch, afternoon and evening, then reaches day 2, morning, with Tuesday as the derived weekday. Confirm the clock does not appear on the undo history.

**Acceptance Scenarios**:

1. **Given** the clock is at day 1, morning, **When** one period advance is performed, **Then** the clock is at day 1, lunch.
2. **Given** the clock is at day 1, evening, **When** one period advance is performed, **Then** the clock is at day 2, morning.
3. **Given** the clock is at day 1, evening, **When** it rolls to day 2, **Then** the derived weekday is Monday on day 1 and Tuesday on day 2.
4. **Given** any clock change, **When** the author undoes or redoes another action, **Then** the clock is unaffected.

---

### User Story 2 - Make a story beat happen at the right time (Priority: P1)

An author wants a cue to hold until the game reaches a particular time: the next lunch, the next afternoon, or a specific day's afternoon. The cue stays blocked while the clock is elsewhere and resumes on the first play tick the time matches.

**Why this priority**: story pacing depends on time-gated cues. Without a blocking wait, a thread cannot wait for a day or period without polling flags.

**Independent Test**: build a cue that waits for lunch while the clock is at morning, advance to lunch, and confirm the cue resumes. Build a cue that waits for day 2 afternoon, advance through day 1 and day 2 morning, and confirm the cue resumes only at day 2 afternoon. Confirm a wait whose time already matches completes immediately.

**Acceptance Scenarios**:

1. **Given** a cue waiting for a period and the clock elsewhere, **When** the cue is ticked, **Then** it stays in its waiting form.
2. **Given** a cue waiting for a period, **When** the clock reaches that period, **Then** the cue resumes on the first play tick after the change.
3. **Given** a cue waiting for a named day and period, **When** the clock is at that period on that day or a later day, **Then** the cue resumes.
4. **Given** a cue waiting for a named day and period, **When** the named day has passed but the clock is not at the named period, **Then** the cue waits for the next occurrence of that period.
5. **Given** a wait whose condition already holds when it is reached, **When** the cue is ticked, **Then** the wait completes immediately and the cue continues in the same tick.
6. **Given** a cue waiting for lunch and a tick that skips from morning to afternoon, **When** the tick completes, **Then** the lunch wait does not fire; it waits for the next lunch.

---

### User Story 3 - Offer an interaction only at the right time (Priority: P1)

An author places an interaction trigger that should only be usable on certain days and at certain periods — a club only after school on Tuesdays and Thursdays, a shop only in the morning. Outside that window the prompt does not appear and the trigger does not fire. Inside the window it behaves exactly as it does today.

**Why this priority**: the timetable is the main authoring tool for making the school feel alive. Without per-trigger availability, every schedule needs a cue to enable and disable triggers, which fights with story gating.

**Independent Test**: create an interactable trigger available Monday only. On Monday, stand inside it and confirm the prompt and the interaction. Advance to Tuesday and confirm neither. Repeat with a non-interactable trigger and confirm it fires on entry on Monday and not on Tuesday.

**Acceptance Scenarios**:

1. **Given** a trigger whose availability excludes the current weekday or period, **When** the player is inside it, **Then** no prompt is shown and it does not fire.
2. **Given** a trigger whose availability includes the current weekday and period, **When** the player is inside it, **Then** it behaves exactly as an always-available trigger does.
3. **Given** a non-interactable trigger whose window opens while the player is already inside, **When** the window opens, **Then** it fires once on the rising edge.
4. **Given** a trigger whose window closes while the player is inside, **When** the window closes, **Then** the prompt disappears and the inside state resets, so reopening the window fires again.
5. **Given** a trigger restricted to a set of weekdays and a set of periods, **When** the clock matches both sets, **Then** it is available; matching only one is not enough.

---

### User Story 4 - Put a character in different places at different times (Priority: P2)

An author wants Akane in the hall in the morning and on the roof after school. They author two placements of Akane, each with its own position, interaction trigger, and availability. At any moment only the placement whose window matches the clock is visible, collidable and addressable.

**Why this priority**: a school sim's characters move through the day. Without scheduled placements, every move needs a cue that removes and re-adds actors, and the engine has no cross-place move.

**Independent Test**: author a hall placement available in the morning and a roof placement available in the afternoon. At morning, confirm the hall actor is visible, collidable and resolvable by name, and the roof actor is not. Advance to the afternoon and confirm the swap, including collision and name resolution.

**Acceptance Scenarios**:

1. **Given** an actor placement outside its window, **When** the clock is in another period, **Then** the actor is not drawn or posed while playing.
2. **Given** an actor placement outside its window, **When** the player walks through her position, **Then** there is no collision.
3. **Given** an actor placement outside its window, **When** a cue addresses an actor by that name in that place, **Then** she is not resolved.
4. **Given** an actor placement whose window opens, **When** the next play tick runs, **Then** she becomes visible, collidable and addressable at her current transform.
5. **Given** an actor placement whose window closes, **When** the next play tick runs, **Then** she stops being visible, collidable and addressable, and her runtime state is preserved for when she returns.
6. **Given** edit mode, **When** the clock excludes a placement, **Then** the placement is still visible, selectable and editable.
7. **Given** the player's actor, **When** her availability excludes the current time, **Then** she is absent like any other actor and player input and camera follow do nothing, exactly as when the player has been disabled.

---

### User Story 5 - Author and persist availability (Priority: P2)

An author sets availability on an actor or a trigger in the editor. The edit is undoable like every other authored field. Registering a scenario captures the windows, forking restores them, and saving and reloading the project preserves them. A project written before this feature loads unchanged, with everything always available.

**Why this priority**: the runtime behaviour is only useful if the author can express and keep the windows. It also protects existing projects.

**Independent Test**: set different weekday and period windows on an actor and a trigger; undo and redo; register a scenario; fork it; save the project; reload it. Confirm every window survives. Load a pre-feature project and confirm every actor and trigger behaves as always available.

**Acceptance Scenarios**:

1. **Given** an actor or trigger is selected, **When** the author opens its properties, **Then** it offers an always-available default and a way to restrict it to a set of weekdays and a set of periods.
2. **Given** an availability edit, **When** the author undoes and redoes it, **Then** the before and after values are restored exactly.
3. **Given** a scenario containing scheduled actors or triggers, **When** it is registered, forked or cleared, **Then** the availability values travel with it.
4. **Given** a project with scheduled actors and triggers, **When** it is saved and reloaded, **Then** every window is preserved.
5. **Given** a project written before this feature, **When** it is loaded, **Then** every actor and trigger is always available.
6. **Given** props and waypoints, **When** the feature ships, **Then** they have no availability and are unaffected.

---

### User Story 6 - See the current time (Priority: P3)

An author or developer can see the current day, derived weekday and period while editing, and can advance the clock by hand to exercise scheduled content without playing through the day.

**Why this priority**: time-dependent content is hard to test without a readout and a debug advance. This is not needed for the game to ship, but it removes guesswork from authoring.

**Independent Test**: open the editor, read the current day, weekday and period, press the debug advance control four times, and confirm the readout rolls into the next day with the weekday advanced. Confirm the debug control records no undo step.

**Acceptance Scenarios**:

1. **Given** the gameplay screen, **When** the author opens the clock readout, **Then** it shows the day number, derived weekday and period.
2. **Given** the editor, **When** the author uses the debug advance control, **Then** the clock advances one period with no undo step.
3. **Given** a clock change from any source, **When** the readout is drawn, **Then** it reflects the current value.

---

### Edge Cases

- **Day rollover**: evening advances to the next day's morning; Sunday rolls to Monday.
- **Derived weekday**: day 1 is Monday, day 7 is Sunday, day 8 is Monday again; the value is always consistent with the day number.
- **Empty window**: an availability restricted to no weekdays or no periods matches never. Only the always-available value means every time.
- **Overlapping windows**: two interactions or two placements may match the same time. The engine does not choose, warn, or arbitrate; the author is responsible.
- **Duplicate character names**: placements of the same character may share a name. Resolution is per place and only among currently available placements.
- **Independent trigger and actor windows**: a trigger may be available while the actor it refers to is absent. The trigger still prompts and its cue still runs; keeping the two windows aligned is the author's responsibility.
- **Window opens on the player's position**: the actor becomes solid where the player is standing; resolving the overlap is the physics engine's job and the author's placement concern.
- **Window closes mid-cue**: the actor leaves immediately, even while a dialogue or cutscene is running. There is no pin or deferral; a scene must finish inside its actor's window.
- **Edit mode**: all actor placements and trigger volumes remain visible, selectable and editable regardless of availability. Filtering applies only while playing.
- **Trigger cue already fired**: the forked cue continues when the trigger's window closes. Availability gates new firings only.
- **Player scheduled out**: treated like any other absent actor. Player input and camera follow do nothing, exactly as when the player has been disabled. The engine neither enforces nor reports it; the author is responsible for keeping the player available when control is needed.
- **Skipped periods**: a wait for a period that is skipped by chained advances does not fire; it waits for the next occurrence.
- **Already-current wait**: a wait whose condition already holds completes immediately, so a loop containing such a wait must move the clock before its next iteration.
- **Clock and play time**: waits and time gates use the narrative clock; animation, fades and `Wait` continue to use play time.
- **Same tick**: a clock change made by a cue is seen by trigger and actor presence checks on the next play tick; the one-frame delay is expected.
- **Old project files**: missing availability loads as always available.
- **Zone and scenario operations**: switching, adding, removing or clearing zones does not change the clock.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The gameplay state MUST hold a narrative clock with a whole-number day starting at 1 and a period from the fixed set Morning, Lunch, Afternoon and Evening.
- **FR-002**: The clock MUST NOT store the day of week. The weekday MUST be derived from the day number, with day 1 a Monday, day 7 a Sunday and day 8 a Monday.
- **FR-003**: Advancing one period MUST move Morning to Lunch, Lunch to Afternoon and Afternoon to Evening. Advancing from Evening MUST move to the next day's Morning.
- **FR-004**: A cue op MUST advance the clock by one period. It MUST perform at the point the cue reaches it and MUST NOT block the cue.
- **FR-005**: A cue op MUST wait until the clock is at a named period, on any day.
- **FR-006**: A cue op MUST wait until the clock is at a named period on a named day or any later day.
- **FR-007**: Both waiting ops MUST block the cue branch until their condition holds, and MUST resume on the first play tick after it holds.
- **FR-008**: A waiting op whose condition already holds when reached MUST complete immediately and let the cue continue in the same advance.
- **FR-009**: The clock MUST be runtime gameplay state only. It MUST NOT be authored, persisted, captured by a scenario, or placed on the undo history, and no zone or scenario operation may reset it.
- **FR-010**: The clock MUST be independent of play time: waits, fades, animations and `Wait` MUST continue to use play time.
- **FR-011**: Actors and triggers MUST each carry an authored availability that is either always available or restricted to a set of weekdays and a set of periods.
- **FR-012**: An availability restricted to an empty weekday set or an empty period set MUST match never. Only the always-available value MUST match every time.
- **FR-013**: A trigger outside its availability MUST NOT be tracked as the current interaction, MUST NOT show a prompt and MUST NOT fire, whether it is interactable or automatic.
- **FR-014**: A non-interactable trigger whose window opens while the player is already inside MUST fire once on the rising edge; a window that closes MUST reset the inside state so a reopened window fires again.
- **FR-015**: An actor outside its availability MUST NOT be drawn or posed while playing, MUST NOT have a collision body, and MUST NOT be resolved by a cue op that addresses actors by name in that place.
- **FR-016**: An actor entering its availability MUST become visible, collidable and addressable at her current transform; an actor leaving it MUST stop being so while preserving her runtime state.
- **FR-017**: All actor placements MUST remain visible, selectable and editable in edit mode regardless of availability.
- **FR-018**: A newly created or newly loaded actor or trigger with no recorded availability MUST be always available.
- **FR-019**: Availability MUST round-trip through scenario capture and fork and through the project file. A project written before this feature MUST load with every actor and trigger always available.
- **FR-020**: The editor MUST offer an always-available option plus weekday and period restrictions for actors and triggers. Each accepted edit MUST be one step on the one undo history.
- **FR-021**: The player's actor MUST be treated like any other actor for availability. When her placement is unavailable, player input and camera follow MUST perform nothing, exactly as when the player has been disabled. The engine MUST NOT exempt the player, enforce that she stays available, or report the condition.
- **FR-022**: Props and waypoints MUST NOT gain availability in this feature, and MUST behave exactly as they do today.
- **FR-023**: The gameplay screen MUST expose the current day, derived weekday and period to the editor's readout while editing, and MUST offer a debug control that advances the clock without recording history.
- **FR-024**: Two or more interactions or placements may match the same time; the engine MUST NOT arbitrate, prioritise or report a conflict beyond the existing nearest-interactable rule.
- **FR-025**: Trigger availability MUST be independent of actor availability. The engine MUST NOT suppress a trigger because an actor it refers to is unavailable; aligning the two windows is an authoring responsibility.
- **FR-026**: When an actor's availability window closes during a running cue, the actor MUST become absent immediately. The engine MUST NOT pin or defer an actor's presence for the duration of a cue.
- **FR-027**: Trigger volumes MUST remain visible and selectable in edit mode regardless of availability. Availability MUST filter triggers only while playing.
- **FR-028**: A trigger cue that has already fired MUST continue when the trigger's window closes. Availability MUST gate new firings only.
- **FR-029**: An `AwaitClock` target day below 1 MUST be treated as an authoring error: the op MUST report and perform nothing, whether it arrives from a project file or an authored cue.

### Key Entities

- **Clock**: The narrative time. A day number and a period; the weekday is derived from the day number. Runtime only.
- **Period**: One of Morning, Lunch, Afternoon, Evening. Advances in that order; Evening rolls into the next day.
- **Weekday**: One of Monday through Sunday, derived from the day number and never stored.
- **Availability**: Either always available, or restricted to a set of weekdays and a set of periods. Carried by both actor placements and triggers.
- **Actor placement**: An actor entity with an availability window. A character may have several placements with disjoint windows; only the placements matching the clock are present (visible, collidable and addressable). Availability does not remove a placement from the zone's slot.
- **Trigger**: An interaction volume with an availability window, an optional prompt and an authored cue.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Four period advances from day 1, morning reach day 2, morning, and the derived weekday changes from Monday to Tuesday.
- **SC-002**: A cue waiting for a period or a day-and-period resumes within one play tick of the condition becoming true, and a wait whose condition already holds completes in the same advance.
- **SC-003**: A trigger restricted to a weekday or period is fully usable inside its window and completely absent — no prompt, no fire — outside it.
- **SC-004**: An actor placement outside its window is not drawn, has no collision and cannot be resolved by name; entering its window restores all three within one play tick.
- **SC-005**: Every project file written before this feature loads and behaves with every actor and trigger always available.
- **SC-006**: Availability edits undo and redo exactly, and scenario register/fork and project save/reload preserve every window.
- **SC-007**: The clock readout shows day, derived weekday and period, and a debug advance changes the clock without adding an undo step.

## Assumptions

- Day 1 is Monday and the story starts on day 1, morning. If a story starts mid-week, the offset is a later authoring concern; the derivation remains the single source.
- The period set is the four named periods. Adding a fifth (for example, night) is a later change to the same ordered set.
- The clock is gameplay-screen runtime state, not shared state. If a journal or save screen later needs it, the state-ownership boundary is revisited then.
- Player save state, including the clock, is out of scope. There is no save/load of narrative time yet.
- The author keeps the player available whenever control is needed. A scheduled-out player is not special-cased; the player systems simply have no live player, exactly as when the player has been disabled.
- Props and waypoints are unaffected; prop availability is a recorded deferral.
- Conflicts between schedules and scenes are the author's responsibility. The engine adds no arbitration, no warning and no lock.
- A character placed in several locations may share a name across placements; resolution is per place and only among available placements.
- Trigger availability and actor availability are independent. A trigger does not inherit or query an actor's window; aligning them is an authoring responsibility.
- Availability is a presence filter, not a storage filter. An unavailable actor or trigger still occupies its zone slot and counts toward zone capacity.
- A placement is present when `Enabled` and its window both allow. `Enabled` is the per-placement story gate (as it is a trigger's), and a disabled placement is treated exactly like one outside its window.
- Scenes are authored to finish inside their actors' availability windows. The engine does not extend presence for a running cue.
- One-off calendar dates and holidays are out of scope. Story gating through `Enabled` or content removal covers them until a calendar is specified.
- The author will not fork the same scenario twice; content cleanup remains manual.
- Loops (spec 103) already exist and are used for recurring content; this feature adds no control flow.
- The one-frame delay between a cue changing the clock and trigger or presence checks seeing it is acceptable and follows the existing systems order.
- An actor's runtime state (animation, physics, renderer) is retained while she is outside her window, so she resumes rather than restarting.
