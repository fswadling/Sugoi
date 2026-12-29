# Contract: Editor authoring

**Feature**: `121-trigger-event-cues`

## Inspector (trigger selection)

When the selected entity is a `Trigger`:

- Existing controls remain: `Radius`, `Height`, `Prompt`, `Enabled` (the shared entity flag).
- The `Interactable` checkbox is removed; there is no separate interactable flag on a trigger.
- Below those controls, draw three cue editors stacked and visible at once, labelled:
  1. `On enter`
  2. `On exit`
  3. `On interact`
- All three cue editors are always shown and editable, including when the interact cue is `Fin`.
  Authoring any non-`Fin` interact cue makes the trigger interactable; clearing it to `Fin` makes
  it non-interactable. There is no other interactability control.
- An empty cue is drawn by the shared cue tree as empty/`Fin`; choosing `Fin`/removing nodes until
  empty leaves `Fin` authored (the canonical empty cue).
- Each accepted edit (re-kind, retune, text edit, add/remove child, etc.) is committed through
  `Selection.updateTriggerRef` as exactly one `TriggerSet` before/after step; an unchanged edit
  records nothing. Undo and redo restore the prior authored `TriggerState`, including all cues.
- Editing one event cue leaves the other two unchanged.

## Editor transient state (`state/EditorState.fs`)

Replace the single-set transient fields with per-event state:

```fsharp
[<Struct>]
type TriggerCueEdit =
    { Selection : int list option
      TextBuffer : byte[]
      TextPath : int list option
      Editing : bool
      TextBuffer2 : byte[]
      TextPath2 : int list option
      TextEditing2 : bool }
```

`EditorState` holds:

- `TriggerCueRef : EntityRef option` — the trigger the per-event fields belong to.
- `TriggerCueEdits : TriggerCueEdit array` — length 3, indexed by `TriggerEvent` order
  (`Enter`, `Exit`, `Interact`), each with its own selection, text paths/editing flags and two
  reused text buffers.

Rules:

- When the selected trigger ref differs from `TriggerCueRef`, `CueEditor.resetTriggerEditor`
  re-points `TriggerCueRef` and clears selection/text path/editing state for all three event
  entries while retaining their allocated buffers. It emits no undo step.
- Within the same trigger, each event's selection and text-edit state is independent. Switching
  between the three co-visible editors never moves a node selection or typed text to another
  event; editing one cue commits to that event only.
- The screen Cue panel and the trigger inline editors keep separate selection/text storage; the
  trigger editor no longer shares one buffer across events.

## `editor/CueEditor.fs`

- Generalise the inline trigger editor to draw one event cue at a time from
  `trigger.State.Cues` using `Entity.cueForEvent`/`Entity.withEventCue` (or a small event-aware
  wrapper around the existing `drawCue` result), committing `{ t with Cues = withEventCue event
  cue t.Cues }` via `Selection.updateTriggerRef`.
- Call it for all three events from `Inspector.fs` with distinct ImGui id prefixes (for example
  `triggerenter`, `triggerexit`, `triggerinteract`) so co-visible trees do not collide.
- Keep `drawCue`'s existing rules: all authored cue edits allowed (an authored trigger cue is
  never executing), run-state forms rejected as before, text edits composed with structural edits
  in the same frame, no drawing/editing while not playing? — drawing remains editor-only; cues
  never run while editing.

## Undo, copy and scenario paths

- `TriggerSet` already carries the whole `TriggerState` before/after; no command variant change.
- `Spawning` trigger creation/duplication uses `Zone.captureTrigger`/`Zone.setTrigger`, so all
  three cues copy and restore automatically; `Triggered` remains runtime-only (`occupyTrigger`
  starts clear).
- `Selection.updateTriggerRef` remains the one commit helper: validates liveness, no-op on
  unchanged value, records one `TriggerSet` step; undo/redo applies before/after state.
- No new panel, window, keybinding or command is added.

## Headless editor checks

- `CuePanelTests` (or a neighbouring trigger-editor test section) exercises:
  - `resetTriggerEditor` resets all three event states when the selected trigger changes and
    leaves them untouched when the same trigger is re-selected;
  - per-event selection/text storage is independent (writing an enter buffer/selection does not
    affect exit or interact, and none affects the screen Cue panel);
  - an edit to one event cue commits one `TriggerSet` and leaves the other two cues untouched;
  - undo/redo restores the edited event cue;
  - clearing an event to `Fin` removes behaviour for that event only.
- Existing trigger Inspector labels/tests updated for the removed `Interactable` control and the
  three stacked sections.
