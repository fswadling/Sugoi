# Research: Trigger Event Cues

**Feature**: `121-trigger-event-cues` · **Date**: 2026-12-28

All decisions below are resolved; no `NEEDS CLARIFICATION` remains.

## D1 — Trigger event cue shape and removal of the interactable flag

**Decision**: Replace `TriggerState.Cue` and `TriggerState.Interactable` with a single
`Cues : TriggerCues` field. `TriggerCues` is a `[<Struct>]` record with three `Cue.Cue` fields:
`Enter`, `Exit`, and `Interact`. `TriggerCues.noTriggerCues` (all `Cue.Fin`) is the default for a
newly spawned trigger. There is no `Cue option` wrapper and no separate interactable flag.
Add a `TriggerEvent = Enter | Exit | Interact` discriminable union and pure helpers to select or
replace one cue (`cueForEvent`, `withEventCue`) plus `isTriggerInteractable` (true exactly when
`Cues.Interact` is not `Fin`), in `world/Entity.fs`.

**Rationale**: The spec and its 2026-12-28 clarifications settle the model: `Fin` is already the
project's empty/no-op cue, every cue-bearing authored value uses it (`TriggerState.Cue`,
`ScenarioContents.Cue`, `Cue` ops), and `CueTree` already draws `Fin` as an empty tree. A separate
option type would add a second representation of "no cue" and force option unwrapping through the
trigger system, editor and persistence for no semantic gain. Removing `Interactable` makes the
interact cue itself the single source of truth for prompt tracking, interaction eligibility and
the E-key fire; no derived authored state can disagree with the cue.

**Alternatives considered**:
- `Cue option` per event: rejected in clarification; `Fin` is the canonical empty cue and avoids
  `Some Fin` versus `None` ambiguity.
- Keep `Interactable : bool` and add `ExitCue`: rejected in clarification; a separate flag can
  disagree with the authored interact cue and adds an authoring control with no independent
  meaning.
- Rename/retain a single `Cue` field as an alias for one event: rejected; explicit per-event names
  are the point of the feature and old projects need no compatibility path.

## D2 — Event firing semantics and the real-departure rule

**Decision**: `Systems.updateTriggers` computes a trigger's `inside` state as: the trigger is
enabled, a live designated player exists, and the cylinder contains the player's entity position.
`Trigger.Triggered` becomes the occupancy bit (the state on the previous play update).

- **Enter**: fire `Cues.Enter` on the rising edge (`not wasTriggered && inside`), for any enabled
  trigger regardless of whether it has an interact cue. One entry, one fire; remaining inside does
  not re-fire; leaving and re-entering fires again.
- **Exit**: fire `Cues.Exit` on a real departure — `wasTriggered` was true, a live player exists,
  the trigger is still enabled, and the player is now outside the cylinder. Disabling, no live
  player, a changed/lost designation, stopping play, or switching the active zone clears occupancy
  silently and never fires an exit cue.
- **Interact**: the tracked nearest trigger is chosen only among enabled triggers containing the
  player whose `Interact` cue is non-empty (`isTriggerInteractable`). The interact key forks that
  trigger's `Interact` cue once per press; entering alone never fires it. Prompt derivation in
  `GameplayScreen.promptText` is unchanged: it reads the tracked ref and the trigger's authored
  prompt text (empty prompt still shows nothing).
- Every event fires through one `forkCue` helper that skips `Fin` and otherwise uses
  `Cue.forkInto` to run beside the running cue; the running cue's remaining progress is undisturbed.
  Overlapping triggers fire independently in slot order; rapid re-entry forks without cancelling an
  earlier event cue (existing cue immutability/fork rule).

**Rationale**: Reuses the existing containment rule, play-chain ordering, nearest-interactable
tracking and `forkInto` semantics from specs 029/058. Separating the "player moved out" condition
from the existing `_` branch avoids the current conflation of leaving with disable/no-player. The
exit condition is evaluated from the same sampled player position as entry, preserving the existing
once-per-update semantics.

**Alternatives considered**:
- Fire `Exit` whenever `Triggered` transitions true to false (including disable/no-player): would
  emit spurious exit cues on author actions, player removal and session boundaries.
- Keep `Interactable` gating entry cues: rejected by the explicit-event clarification; enter and
  exit are independent events and interactability is derived from the interact cue.
- Evaluate trigger edges from a physics overlap or continuous sweep: unnecessary; triggers are
  dimensionless sensors and existing detection is a sampled cylinder containment check, with no
  physics participation.

## D3 — Occupancy reset and player-designation changes

**Decision**: Keep occupancy in `Trigger.Triggered`, and add a runtime-only
`TriggerPlayer : Handle voption` field to `Zone` (initialised to `ValueNone` in `Zone.create` and
cleared when a zone is restored). `Systems.updateTriggers` compares `zone.Player` with
`zone.TriggerPlayer` at the start of each update. If the designation changed, it treats every
trigger as having been outside (`wasInside = false`) before evaluating the new player, so no exit
cue fires for the previous designation; if the new live player is inside an enabled trigger, it
counts as a fresh entry and fires `Enter`.

Add `Systems.resetTriggers (zone: Zone.Zone) : unit` to clear every live trigger's `Triggered` flag
and synchronise `TriggerPlayer` with the current `Player`, emitting no cues. Call it:

- In `screen/GameplayScreen.fs` when the edit/play toggle changes `state.Editing` (capture
  `wasEditing` before `Editor.update`; on any transition reset the active zone's triggers and clear
  `state.InteractableTrigger`). This implements "stopping play clears occupancy; starting/resuming
  play with the player inside counts as a fresh entry."
- In `state/GameplayState.swapZone` for both outgoing and incoming zones, and clear
  `state.InteractableTrigger <- ValueNone`. Outgoing occupancy clears silently; the incoming zone
  starts fresh when it becomes active.
- `Zone.occupyZoneWith` resets `TriggerPlayer <- ValueNone` (the triggers it occupies already start
  with `Triggered = false`); `replaceZones` already clears `InteractableTrigger`.

**Rationale**: Player designation is written from several places (`Selection.setPlayer`, the
`SetPlayer` command's apply/undo, `Zone.occupyZoneWith` restore, and the `EnablePlayer` /
`DisablePlayer` cue ops). Patching every writer would be fragile and miss undo/cue paths. Reading
the designation at the one update site and comparing it with a runtime bit in the zone catches all
of them with no authoring changes. Per-zone storage means inactive zones do not carry stale
cross-zone state, and resetting on the play-mode transition makes play state fresh without
special-casing every editor path that can move an actor while paused.

**Alternatives considered**:
- Reset at every `zone.Player <-` assignment site: touches command/undo/cue/selection internals
  and is easy to miss; the trigger system already owns the occupancy semantics.
- Track the previous player in `GameplayState` instead of `Zone`: only the active zone is updated,
  so a per-zone field is the natural owner and keeps `GameplayState` free of trigger-specific
  runtime.
- Keep occupancy across stop/start or zone switches: would make a resumed session fire a stale
  exit cue or skip a fresh entry, contradicting the clarified boundary rule.

## D4 — Derived interactability and interaction flow

**Decision**: `Entity.isTriggerInteractable` (or an equivalent small helper) is true exactly when
`TriggerState.Cues.Interact` is not `Cue.Fin`. `Systems.updateTriggers` uses it to decide whether a
containing trigger participates in nearest-trigger tracking (`closest` out-parameter). The
`InteractableTrigger` field on `GameplayState` keeps its meaning (the tracked nearest interactable
trigger) but is now populated only for triggers with a non-empty interact cue. The E-key call in
`GameplayScreen.fs` goes through the renamed/generalised `Systems.forkTriggerInteractCue`, which
resolves the ref and forks `Cues.Interact` (skipping `Fin`/missing/stale refs). The trigger
Inspector no longer draws an `Interactable` checkbox; the interact cue editor is the control.

**Rationale**: Preserves spec 029's prompt and interaction behaviour with one derived rule; an
interact cue that is `Fin` can never be tracked, prompted or fired, while setting any non-`Fin`
cue makes the trigger interactable. The prompt text is still authored `Prompt`; an empty prompt
still shows nothing.

**Alternatives considered**:
- Keep an `Interactable` flag for prompt tracking and infer only cue firing: duplicates state and
  creates the contradiction the clarification resolved.
- Require a prompt or a particular cue kind to be interactable: `Fin` is the only agreed empty
  marker; an authored interaction cue is the natural opt-in.

## D5 — Editor layout and per-event transient state

**Decision**: The trigger Inspector section keeps Radius, Height, Prompt and Enabled, removes the
`Interactable` checkbox, and draws three stacked cue editors labelled "On enter", "On exit" and
"On interact". All three are visible simultaneously. `CueEditor.drawTrigger` is generalized to
draw one supplied event cue at a time using the trigger's `TriggerCues` and `Entity.withEventCue`;
it is called for all three events with distinct id prefixes (e.g. `triggerenter`,
`triggerexit`, `triggerinteract`). The editor-state fields that used to be a single set
(`TriggerCueRef`, `TriggerCueSelection`, two text buffers/paths/editing flags) become
`TriggerCueRef : EntityRef option` plus `TriggerCueEdits : TriggerCueEdit array` of length 3
(indexed by `TriggerEvent`), where `TriggerCueEdit` holds one event's selection, two reused text
buffers and paths/editing flags. `resetTriggerEditor` runs when the selected trigger ref changes
and clears all three event states while keeping the buffers allocated; within the same trigger,
each event's state is independent. Each accepted edit commits through the existing
`Selection.updateTriggerRef` with `{ t with Cues = withEventCue event cue t.Cues }` — one
`TriggerSet` step, no-op edits record nothing. Editing one event leaves the other two cues
untouched; cue values are authored (not executing), so no lock is needed.

**Rationale**: Matches the clarified stacked layout; avoids a second AI/selection/text state leak
between events; reuses the existing `CueTree.drawTree`/`drawEditor` control, `CueDraw` result and
`TriggerSet` command; the existing `resetTriggerEditor` headless test can be extended per event.

**Alternatives considered**:
- One shared transient state for all three stacked trees: co-visible editors would overwrite each
  other's selection/text paths and risk applying text to the wrong cue; rejected.
- Tabs or collapsible sections: not chosen (clarified all visible at once); this keeps the
  Inspector implementation to three labelled editors and the existing draw helper.
- Editing via MCP only or a new panel: Inspector is the existing inline authoring surface (spec
  058), and the feature needs both editor and automation parity.

## D6 — Project/cue persistence

**Decision**: Replace `TriggerDto`'s `Interactable : bool` and `Cue : Cue.Cue` with
`Cues : TriggerCuesDto`, where `TriggerCuesDto` is a `[<SymbolicExpansion>]` record with
`Enter`, `Exit`, and `Interact : Cue.Cue`. `toTriggerDto`/`ofTriggerDto` map directly between
`TriggerCues` and `TriggerCuesDto`; `noTriggerCues` is the default. Bump `projectVersion` to `4`:
the DTO shape changes incompatibly, and the specification states there are no legacy projects and
no compatibility/migration path is required. Update the repository's `project.manifest` version
line to `4` (it contains no triggers, so only the version changes). `ScenarioZone` captures
`TriggerState` arrays unchanged; `TriggerSet`,
`Zone.captureTrigger`/`occupyTrigger`/`setTrigger` and `TriggerCreate`/`TriggerDelete` carry the
whole new state automatically.

**Rationale**: Mirrors the authored record exactly, keeps the project-as-single-file model and
scenario capture/fork/restage/undo/duplicate behaviour automatic, and follows the clarified
no-legacy decision. Bumping the version makes the incompatible trigger format explicit and lets a
v3 file carrying triggers fail loudly as unsupported, instead of decoding under a version number
that claims the old shape is still valid; updating the trigger-free repository manifest is a
one-line change.

**Alternatives considered**:
- Keep `projectVersion = 3` with the new incompatible shape: rejected as a version/format
  inconsistency; old v3 files with triggers would fail with the same version number.
- Optional/legacy `Cue` field fallback or a legacy trigger DTO: explicitly out of scope per the
  clarified no-legacy decision.
- Store trigger cues in a sidecar or separate scenario field: breaks single-file project and
  scenario staging consistency.

## D7 — Editor automation interface

**Decision**: The editor automation tools (MCP) address trigger cues by event:

- `get_cue` with a trigger `ref` requires an `event` argument with one of the exact values
  `enter`, `exit`, or `interact`; it returns `{ cue: "<s-syntax>", executing }` for that event.
  `get_cue` with no arguments still reads the screen cue and ignores/refuses an event selector.
- `set_trigger_cue` requires `event` in addition to `zone`, `ref` and `cue`; it validates the cue
  as authored, writes only that event via one `TriggerSet` step, and returns `changed: false` with
  no undo step for an identical cue, matching the existing spec 108 contract.
- `set_trigger` loses its `interactable` argument; shape/prompt edits carry `Cues` unchanged.
- `triggerJson` replaces `interactable` and `cue` with a `cues` object containing encoded
  `enter`, `exit`, and `interact` strings.
- `containsExecutingCue` checks all three trigger cues rather than one; the cue reference and
  `docs/MCP.md` tool tables/descriptions are updated to document the event selector and the
  removed interactable flag. Invalid/missing event names return a structured tool failure naming
  the accepted values.

**Rationale**: Matches the clarification that the automation interface addresses a trigger's
individual event cue through a required event selector; one event per read/write maps directly to
the one-step undo rule and avoids ambiguous bulk writes. No backward-compatibility promise is
required, so the old single-cue tool shape can be replaced cleanly.

**Alternatives considered**:
- Bulk read/write of all three cues in one call: would not express the clarified per-event
  addressing and makes partial edits less explicit.
- Separate tools per event: more tool-surface duplication without adding capability; an event
  selector on the existing read/write operations is the established schema style.

## D8 — Scope, structure and verification

**Decision**: No new source module, command variant, dependency or cue op. Types and pure helpers
stay in `world/Entity.fs`; runtime logic stays in `world/Systems.fs` with small hooks in `Zone.fs`,
`state/GameplayState.fs`, `screen/GameplayScreen.fs`; editor work stays in `editor/CueEditor.fs` /
`Inspector.fs` / `state/EditorState.fs`; persistence in `world/Project.fs`; automation in
`mcp/Wire.fs`/`mcp/Tools.fs`; docs in `docs/ARCHITECTURE.md` and `docs/MCP.md`. Headless xUnit
covers event edges, reset boundaries, derived interactability, editor state isolation, project
round-trips and MCP error/one-step rules. Trigger update remains a direct slot-map scan with no
closures or managed allocations. Door/environment animation and any new cue ops remain out of
scope per the spec.

**Rationale**: Fits the project's flat cluster layout and minimalism constitution; reuses the
existing `CueTree`, `forkInto`, `TriggerSet` undo, scenario capture and project codec paths.
