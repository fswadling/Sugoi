# Contract: Editor Authoring and Automation

**Feature**: `122-part-motion` · **Date**: 2026-12-29

This contract covers the Inspector motion-definition controls, the cue editor additions,
MCP automation, and the undo/rename/duplicate rules.

## Inspector — motion definition on an environment part

Shown for a selected environment part (`EntityKind.Part`).

| Control | Behaviour |
|---|---|
| Kind | Combo: None (static) / Slide / Swing. Changing kind commits one definition using defaults: Slide `offset = (1, 0, 0)`, Swing `axis = (0, 1, 0)`, `degrees = 90`. Choosing None removes the map entry. Re-choosing the current kind does not reset values. |
| Slide fields | Drag float X/Y/Z for `offset`; each accepted drag commits one `PartMotionDefinition.Slide`. |
| Swing fields | Drag float X/Y/Z for `axis`, and Degrees for signed angle; each accepted drag commits one `PartMotionDefinition.Swing`. |
| Loaded requirement | Controls appear only when the owning layer is `Active`; otherwise show a read-only note (e.g. "Motion: (layer not loaded)"). |
| Linked layers | Authoring is **allowed** on a loaded part in a linked layer without making the layer editable or changing the source asset. This is a deliberate exception to `Selection.partEditAllowed`, which continues to guard name/transform/delete/duplicate edits. |
| Validation | Non-finite values, zero slide offset, zero swing axis, zero swing degrees, or `|degrees| >= 180` are refused with a visible diagnostic; the previously committed definition remains. Authoring is also refused with a diagnostic when the target part's name matches more than one live part in the layer, because a name-keyed definition could never execute unambiguously (matching runtime target resolution). |
| Undo | Every accepted change is exactly one `PartMotionSet` step on the one undo history; undo/redo restore the previous/next map entry. No-op commits record nothing. |
| Runtime separation | Editing a definition never moves a part or runs a cue in edit mode. An active motion keeps its captured start/target; future motions use the new definition. |

`Selection.setPartMotion`:

```text
setPartMotion(shared, &state, ref, definition option) : Result<bool, string>
```

- Requires the ref to be a live part in an active/resident layer.
- Requires the part's exact name to match exactly one live part in its layer; an ambiguous
  live name returns `Error` (diagnostic), because the name-keyed definition could never
  resolve at runtime.
- `None` removes `layer.PartMotions[partName]`; `Some def` validates via
  `PartMotion.validate` before committing.
- Writes `PartMotionSet(zone, layer.Id, partName, before, after)` through `Undo.commit`.
- Returns changed=false when the map entry already equals the requested value.
- Invalid/missing/ambiguous targets return `Error` and record no command; the Inspector and
  MCP report the message through Diagnostics or an error outcome.

## Undo — rename and duplicate

- **Rename validation**: renaming an editable-layer part is refused with a diagnostic and
  records no `Rename` step when the proposed name matches any other live part name in the
  same layer **or** any retained `PartMotions` key in that layer (even an unresolved one).
  This closes the overwrite/undo-restore gap in the existing name-only `Rename` payload and
  preserves unambiguous name targeting.
- **Rename result**: `Selection.renameRef` returns `Result<bool, string>` (following the
  `Selection.setPartMotion` convention): `Ok true` when the rename commits, `Ok false` when
  the trimmed name already equals the current name (no-op); `Error message` for a blank
  name, missing ref, non-editable, unloaded, or linked layer, or name collision (live part or
  retained definition), recording no `Rename` step; the existing linked/unloaded diagnostics are
  still reported for those refusals. `mcp/Tools.fs` `renameEntity` propagates `Error` as an
  error outcome instead of assuming success and returning the requested name, and returns
  `changed = false` only for `Ok false`. The Inspector reports failures. This supersedes
  the unit-returning `Selection.renameRef` contract and `invalidOp` blank-name behaviour in
  `specs/027-entity-rename`; update its call sites/tests when implementing this feature.
- **Rename**: a free-name rename (`Selection.renameRef` → existing `Rename` command →
  `Zone.setName`) also moves `PartMotions[oldName]` to `PartMotions[newName]` in the same
  `Rename` step. Undo moves it back. The old name no longer resolves. Because colliding
  names are refused before the command, the map move cannot clobber another definition.
- **Unique duplicate names**: `Spawning.duplicate` of an environment part generates a
  unique name within the layer, considering live part names and retained `PartMotions`
  keys (e.g. `name (copy)`, `name (copy 2)`, ... until free). The copy uses that name even
  when the caller proposed a colliding name; the command records the copy's actual name.
- **Duplicate**: `Spawning.duplicate` of a part that has a definition first creates the
  uniquely named copy, **then directly applies the copied definition to the new part**
  (`Zone.setPartMotion` for the new name), because `Spawning` creation is already applied
  before its undo record is pushed (`commit` records the reverse of an applied creation).
  It then records one step: `Batch [ PartCreate(...); PartMotionSet(... None -> Some def) ]`.
  Recording the batch alone would not apply the initial definition; applying first makes
  the initial duplicate carry the definition, undo remove both the copy and its entry, and
  redo restore both. Tests MUST assert initial duplicate, undo, and redo independently. A
  source without a definition keeps the existing single `PartCreate` step.
- **Delete**: deleting a part does not delete its definition entry; the entry stays and is
  reported unresolved when the layer is next materialised, and reapplies if a part of that
  name returns (including undo of the delete). Because rename refuses collision with a
  retained definition key, a present part cannot take over that name.

## Cue editor

`CueTree.kinds` adds the group `"Parts"` with the authored kinds `"Open part"`,
`"Close part"`, `"Set part openness"`.

| Kind | Default | Editable fields |
|---|---|---|
| Open part | `OpenPart(defaultPlace, "", "", 1.0)` | Place combo (existing), layer chooser, part chooser, Duration |
| Close part | `ClosePart(defaultPlace, "", "", 1.0)` | Place combo, layer chooser, part chooser, Duration |
| Set part openness | `SetPartOpenness(defaultPlace, "", "", 0.5, 1.0)` | Place combo, layer chooser, part chooser, Openness (bounded 0–1), Duration |

- Place is the existing `CueTree.placeOf` / `withPlace` combo.
- Layer chooser lists the selected zone's layer names and allows typed names
  (`filteredNameCombo`); Part chooser lists live part names in the chosen loaded layer and
  allows typed names. `CueTree.withLayer`/`withPart` write the names.
- Duration uses the shared drag-number control (commit on gesture end, one step).
  Openness uses a bounded drag (0–1) with the same commit rule.
- Labels show the op and target (e.g. `Open part Midori School/door01_1.001 0.5`);
  `children` are empty for these leaves.
- `PartMotionState` is executing (`CueTree.executing = true`), read-only in the control,
  `kindName`/label show its op label, and `children` are none. The editor never offers it
  as an authored kind.
- `CueTree.defaultOfKind`, `kindName`, `label`, `executing`, `children`, `placeOf`, and
  `drawEditor` handle all new cases exhaustively.

## MCP automation

- `get_entity` / `get_zone` part JSON gains a `"motion"` field:
  - static → `null`
  - slide → `{ "kind": "Slide", "offset": { "x": …, "y": …, "z": … } }`
  - swing → `{ "kind": "Swing", "axis": { "x": …, "y": …, "z": … }, "degrees": … }`
- `layerJson` may include `"partMotionCount"` (the number of stored definitions) for
  diagnostics; the authoritative per-part value is on the part.
- New tool `set_part_motion`:

```text
{ "zone": string, "ref": string, "kind": "None" | "Slide" | "Swing",
  "offset"?: { "x": number, "y": number, "z": number },
  "axis"?: { "x": number, "y": number, "z": number },
  "degrees"?: number }
```

  - `zone` must be active; `ref` must be a live environment part whose exact name is unique
  among live parts in its layer.
  - `kind = "None"` clears the definition (other fields ignored).
  - `kind = "Slide"` requires a valid `offset`; `kind = "Swing"` requires a valid `axis` and
    `degrees`.
  - Validation failures and ambiguous live part names return an error outcome and record no
    step. Success calls `Selection.setPartMotion` (one `PartMotionSet` step; linked layers
    allowed when resident) and returns `changed`, `persisted: false`, and the updated
    `entity`.
- `rename_entity` reports a refused rename (name collision with a live part or retained
  definition, linked layer, etc.) as an error outcome rather than success.
- `get_cue` / `set_cue` / `set_trigger_cue` use the existing Prime cue codec. The authored
  forms are:

```text
[OpenPart "zone" "layer" "part" duration]
[ClosePart "zone" "layer" "part" duration]
[SetPartOpenness "zone" "layer" "part" openness duration]
```

  `CueTree.executing` makes `PartMotionState` un-authorable; `set_cue` and
  `set_trigger_cue` reject cues containing it with the existing run-state error.
- `cueReference` documents these three authored forms and adds `PartMotionState` to the
  run-state forms list.

## Editor authoring of cue text

The shared cue editor keeps its existing id/selection/text isolation rules. No new
`EditorState` buffers are required: layer/part choosers use the existing combo filter
buffer and numeric fields commit on release; switching selection or kind cannot leak a
typed value into another cue.
