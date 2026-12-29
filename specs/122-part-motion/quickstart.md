# Quickstart: Part-Authored Motion

**Feature**: `122-part-motion` · **Date**: 2026-12-29

This guide validates the feature end to end without a GPU (headless tests) and in the
editor/play session. Implementation details are in [data-model.md](./data-model.md) and
[contracts/](./contracts/).

## Prerequisites

- .NET SDK (the project targets `net10.0`; use roll-forward if only a newer runtime is
  installed locally).
- Run from the repository root (`Sugoi/`).
- No GPU or window is needed for the test suite; the editor/play manual check needs SDL3/
  ImGui and a display.

## Build and test

```sh
DOTNET_ROLL_FORWARD=Major dotnet build Sugoi.fsproj
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --nologo
```

Expected: all tests pass, including the new part-motion tests and the updated project
version tests. (The previously known unrelated classroom-part count assertion in
`GameplayStateTests.fs` is outside this feature.)

## Headless validation scenarios

1. **Pose and definition math** (`PartMotionTests`):
   - Slide with offset `(0.92, 0, 0)` at openness 1 lands at `closed + offset`; rotation and
     scale unchanged; openness 0 is exactly the authored closed pose.
   - Swing about `(0, 1, 0)` by ±90° rotates from the authored closed rotation; position and
     scale unchanged; opening then closing returns exactly to the closed rotation across
     repeated cycles.
   - `SetPartOpenness` 0.5 lands at half the offset/angle; out-of-range values are confined;
     invalid definitions are rejected, including `|degrees| >= 180` (so Slerp cannot wrap a
     270°/360° turn).
   - `effectiveTransform` returns the runtime pose when set and the authored transform
     otherwise.

2. **Targeting and cue waiting** (`CueTests`):
   - Authored `OpenPart`/`ClosePart`/`SetPartOpenness` resolve zone, first matching layer,
     unique exact part, and definition; missing zone/layer/part, duplicate part, and static
     part each produce a diagnostic no-op and the sequence continues.
   - A sequence waits while the motion is in flight and advances in the same tick the
     deadline is reached; `Parallel` moves two leaves concurrently; duration ≤ 0 and
     stationary targets complete immediately; a non-finite duration is a diagnostic no-op
     before any motion starts.
   - A superseding cue ends the earlier waiting cue without hanging; a cue removed/replaced
     leaves the zone's motion/collision restoration independent of the cue.
   - A cue waiting on an old token cannot match a new motion after its zone is deleted and
     recreated under the same name (session-wide tokens).
   - `PartMotionState` is reported as executing and cannot be authored through
     `set_cue`/`set_trigger_cue`.

3. **Collision lifecycle** (`ZoneTests`/`PartMotionTests`):
   - A closed part with collision blocks an actor/capsule; during a positive-duration
     motion its body is a sensor and does not obstruct; at completion the body is solid at
     the target pose.
   - A 90° swing using an actual Midori door transform keeps the same `BodyId` on every
     intermediate frame (authored-scale comparison, not decomposed world-scale equality);
     translation likewise reuses the body identity.
   - `ClosePart` on a closed part and `OpenPart` on an open part complete immediately and
     remain solid at every sampled instant (never a sensor).
   - Interrupting a motion with a new motion starts from the current effective pose (no
     snap), including a slide interrupted by a swing; reversal settles exactly closed.
   - Stopping play/returning to edit, switching zones, changing layer link, resetting/
     reloading/unloading a layer, deleting a part, and replacing the cue all leave no
     sensor behind; layer collision toggle and scale/placement rebuild preserve the sensor
     state of an in-progress motion.
   - Only active moving parts are stepped (idle parts/zones incur no motion work).
   - **Traversal acceptance**: for a one-leaf sliding bypass pair, after the leaf finishes
     opening and collision returns solid, a capsule/player traverses the doorway (the static
     second leaf has not swapped into the opening).
   - **Closing overlap**: place a capsule/actor overlapping a closing leaf's destination, let
     the leaf finish solid, and step physics; assert finite transforms and no permanently
     trapped actor (obstruction detection remains deferred).

4. **Authoring, persistence, and Midori fixture**:
   - `Selection.setPartMotion` accepts linked-layer parts when resident, records one
     `PartMotionSet` step, rejects invalid values, refuses an ambiguous live part name, and
     survives undo/redo.
   - Renaming an editable part moves its definition to the new name in one step; a rename
     to a live part name or a retained definition name is refused with no undo step and
     returns an error through `Selection.renameRef`/MCP.
     Duplicating a part with a definition gives the copy a unique name and carries its
     definition in one step, with the initial duplicate, undo, and redo each asserted
     independently; reset to source and link changes preserve definitions.
   - Project encode/decode round-trips definitions and the three cue forms; version 5 is
     written; version 1 legacy still loads; the shipped `project.manifest` decodes with the
     Midori definitions and triggers.
   - `get_entity` shows the part's motion; `set_part_motion` updates it as one undo step;
     `cueReference` documents the new forms.

## Manual Midori School validation

1. Run the game from the repository root, so `project.manifest` is loaded:

   ```sh
   DOTNET_ROLL_FORWARD=Major dotnet run --project Sugoi.fsproj
   ```

   (Use the normal play/stop control to leave edit mode.)
2. In the `Midori School` scenario at zone `start`, walk into a sliding bypass doorway:
   - Only the operated leaf slides clear; the other leaf stays static (all 20 leaves keep
     definitions, but moving both sliding leaves would swap them and block the opening).
   - After the animation finishes and collision returns solid, walk through the opening — it
     is traversable.
   - Walk back out before the leaf finishes: it reverses from its current position and
     closes fully. A closed door blocks; while moving it does not push or stop the player.
3. Walk into a hinged double door (Gym, Library, Infirmary near X -20):
   - Both leaves swing in opposite directions together and return together on leaving.
4. Open a door, return to edit mode/stop play, then resume play: the door is closed and
   solid (never left passable).
5. Select a door leaf in the editor and inspect the Motion section: its authored definition
   is shown; edit a value, undo/redo it, and confirm the authored closed transform and
   source link are unchanged. Saving/reopening keeps the definition.
6. Close a door while the player is standing where the leaf becomes solid: note that physics
   resolves the overlap with finite transforms and the player is not permanently trapped
   (obstruction detection is intentionally deferred until this case is reviewed).
