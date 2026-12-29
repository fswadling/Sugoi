# Contract: Trigger event runtime

**Feature**: `121-trigger-event-cues`

## Model

```fsharp
[<Struct>]
type TriggerCues =
    { Enter : Cue.Cue
      Exit : Cue.Cue
      Interact : Cue.Cue }

type TriggerEvent = Enter | Exit | Interact
```

- `Fin` is the empty/no-op cue for an event. No options or per-event enabled flags.
- `isTriggerInteractable` = `Cues.Interact` is not `Fin`; prompt tracking, interaction and the
  interact cue all derive from it.
- `Trigger.Triggered` = runtime occupancy from the previous play update.

## Containment and player

- A trigger contains the player when the player's entity position is within `Radius` horizontally
  and between the trigger base and base + `Height` vertically, inclusively at all boundaries.
  Rotation and scale are ignored (existing spec-029 rule).
- Only the active zone's bound live designated player is considered. With no live player no
  trigger contains anything and no cue fires.
- Triggers take no part in physics and their cues require no device or graphics context.

## Event firing rules

`Systems.updateTriggers` runs in the play chain before `CueEngine.tick`, after
`Systems.syncActors`, as today.

| Event | Fire condition | Not fired when |
|---|---|---|
| `Enter` | Enabled trigger transitions from not containing the live player to containing them on this update | Remaining inside; disabled; no live player; player designation change where the new player was already inside is treated as a fresh entry (may fire `Enter`) |
| `Exit` | The trigger contained the live player on the previous play update, is still enabled, a live player exists, and the player is now outside the cylinder | Disabled, no live player, changed/lost player designation, stopping play, switching the active zone, or leaving while already cleared |
| `Interact` | The interact key is pressed this frame while this trigger is interactable and is the nearest interactable trigger containing the player; once per press | On entry alone; on held key; while disabled; when `Cues.Interact = Fin`; when a nearer interactable trigger is tracked |

- `Enter` and `Exit` fire for interactable and non-interactable triggers alike; the interact cue
  does not gate them.
- All event cues fork beside the running cue via `Cue.forkInto`; `Fin` forks nothing; the running
  cue's remaining progress is undisturbed. An authored cue is immutable, so editing it never
  changes a copy already running.
- Overlapping triggers are independent; multiple triggers may enter/exit in the same update and
  all their event cues fork without suppressing one another. Processing order is trigger slot order.
- Leaving and re-entering while an earlier event cue is still running forks the new event cue
  beside the old one; event cues are not cancelled or replaced by later trigger events.

## Occupancy, reset and designation changes

- `Trigger.Triggered` is written in place by `updateTriggers`; it is never authored, captured,
  persisted or put on the undo history.
- **Real departure** only: the exit branch requires `wasOccupied`, a live player, the trigger still
  enabled, and the player outside the volume.
- **Disable/re-enable**: a disabled trigger contains nothing and fires no cue; disabling clears
  occupancy without firing `Exit`; re-enabling with the player still inside counts as a fresh
  entry, so `Enter` may fire if authored.
- **Player designation change**: `Zone.TriggerPlayer` (runtime-only) records the last designation
  seen; when `zone.Player` differs on an update, all triggers start from unoccupied for that
  update, so no `Exit` fires for the previous designation. A new live player inside a trigger
  counts as a fresh entry (`Enter` may fire).
- **Stopping play / zone switch**: `Systems.resetTriggers zone` clears every `Triggered` flag and
  syncs `TriggerPlayer = zone.Player` without firing cues. `GameplayScreen.update` calls it when
  `state.Editing` toggles (capturing `wasEditing` before `Editor.update`) and clears
  `state.InteractableTrigger`; `GameplayState.swapZone` calls it for outgoing and incoming zones
  and clears `InteractableTrigger`.
- **Starting/resuming play**: the active zone's occupancy is cleared on the transition, so the
  first play update counts a player inside an enabled trigger as a fresh entry and may fork
  `Enter`.
- **Empty interact cue**: a trigger with `Cues.Interact = Fin` is never tracked, never prompts and
  never fires an interact cue, while its enter/exit cues still fire.

## Reference algorithm (`world/Systems.fs`)

The update preserves the single pass over `zone.Triggers.Slots` and adds no closures or managed
allocations:

```text
designationChanged = (zone.TriggerPlayer <> zone.Player)
zone.TriggerPlayer <- zone.Player
closest <- ValueNone
for each alive trigger (slot order):
    wasOccupied = not designationChanged && trigger.Triggered
    liveInside =
        match live player position with
        | Some p -> trigger.Base.Enabled && contains trigger p
        | None -> false
    if liveInside:
        trigger.Triggered <- true
        if not wasOccupied: fork cue (Cues.Enter)
        if isTriggerInteractable trigger: update nearest closest by centre distance
    else:
        trigger.Triggered <- false
        if wasOccupied && trigger.Base.Enabled && live player exists:
            fork cue (Cues.Exit)
```

`fork cue` matches `Fin -> ()` and otherwise forks beside the running cue. The interact key path
uses the same forking rule on `Cues.Interact` for the tracked ref.

## Prompt and interaction

- `GameplayState.InteractableTrigger` remains the tracked nearest interactable ref; prompt text is
  read from that trigger's authored `Prompt` in `GameplayScreen.promptText` (empty prompt renders
  nothing).
- Interaction key press is still the play chain's E key; it forks the tracked trigger's
  `Cues.Interact` once per press, not per frame.
- No cue runs or fires while editing; the editor is passive during play.

## Acceptance mapping

- US1 scenarios 1–7: enter/exit edges, stationary repeat suppression, re-entry, empty cues,
  fork-beside-running, empty exit no-op.
- US2 scenarios 1–7: per-event cues and independent editor/undo/persistence.
- US3 scenarios 1–6: derived interactability, prompt tracking, interact once per press,
  non-interactable trigger no prompt/interaction, enter/exit independent of interact cue.
- Edge cases: boundaries, disabled, no player, stop/resume, zone switch, overlap, same-frame
  events, rapid re-entry, empty cues, sampled boundary jumps, edit-mode passivity, duplicate/undo.
