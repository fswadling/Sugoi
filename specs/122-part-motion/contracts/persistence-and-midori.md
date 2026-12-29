# Contract: Persistence and Midori School Fixture

**Feature**: `122-part-motion` · **Date**: 2026-12-29

## Project format

`world/Project.fs`:

- `projectVersion` becomes **5** (was 4). `ofProject` accepts version 1 (existing legacy
  conversion) and version 5 only; version 4 is deliberately rejected (no compatibility path
  per the spec clarification). The shipped root `project.manifest` is updated to version 5.
- New DTO:

```fsharp
[<SymbolicExpansion>]
type PartMotionDto =
    | Slide of Offset : Vec3Dto
    | Swing of Axis : Vec3Dto * Degrees : float32
```

- `LayerDto` gains `PartMotions : Map<string, PartMotionDto> option` (None when empty).
- `toLayerDto` / `ofLayerDto` map `ZoneTemplate.LayerTemplate.PartMotions` to/from the DTO;
  decoded definitions are validated with `PartMotion.validate` (invalid stored data fails
  decode loudly). `ofLayerDto` defaults `None` to `Map.empty`; `ofLegacyTemplate` also uses
  `Map.empty`.
- Cue cases (`OpenPart`, `ClosePart`, `SetPartOpenness`, `PartMotionState`) serialize through
  Prime's existing `Cue.Cue` mapping; no cue DTO change is needed.

## Round-trip matrix

| Path | Where `PartMotions` is carried | Result |
|---|---|---|
| Project save/read | `LayerDto.PartMotions` ↔ `LayerTemplate.PartMotions` ↔ `EnvironmentLayer.PartMotions` | definitions and authored cues preserved exactly |
| Scenario capture | `ZoneTemplate.layerTemplateOf` (linked and editable both copy the map) | preserved |
| Scenario fork / restage | `GameplayState.applyStaging` copies `template.PartMotions` into the new layer | preserved |
| Zone delete / restore | `EnvironmentLayer` record captured/restored; `occupyZoneWith` preserves field | preserved |
| Undo/redo of definition edit | `PartMotionSet` before/after map entry | exact |
| Layer reset to source | `buildResetLayer` copies `before` with new `Parts`/epoch, leaving `PartMotions` | preserved |
| Layer link change | `LayerLinkSet` copies layer with new `Link` | preserved |
| Layer unload/reload / source rematerialisation | linked/editable reconcile replaces `Parts`, keeps layer record | restored onto rebuilt parts |
| Unresolved definition | keys checked against live part names when layer becomes Active | retained and reported |
| Part rename / duplicate | `Zone.setName` moves map key; `Spawning.duplicate` batches `PartMotionSet` | preserved as one step |

## Midori School fixture (FR-018 / SC-001)

The root `project.manifest` carries one `Midori School` scenario with zone `start` and the
`Midori School` layer. Add `PartMotions` entries for all 20 leaves to that layer and 12
approach/leave triggers to the zone's `Triggers`. All swing axes are layer-local `(0,1,0)`;
all slide offsets are layer-local X `(±0.92, 0, 0)`.

**The five sliding pairs are overlapping bypass doors.** Moving both leaves of a pair swaps
them into each other's closed positions and leaves the doorway blocked once collision returns
solid. Keep the definition on both leaves in the table (all 20 definitions remain authored),
but each sliding pair's trigger operates only **one** leaf; the other leaf stays static. Only
genuinely hinged double doors operate both leaves.

### Part motion definitions (20 leaves)

| Door / trigger | Leaf part | Definition |
|---|---|---|
| Art room near X -20 | `door02_door1_2.001` | Slide (-0.92, 0, 0) — **operated leaf** |
| Art room near X -20 | `door02_door2_2.001` | Slide (+0.92, 0, 0) — retained, static |
| Art room near X -24.75 | `door02_door1_1.001` | Slide (-0.92, 0, 0) — **operated leaf** |
| Art room near X -24.75 | `door02_door2_1.001` | Slide (+0.92, 0, 0) — retained, static |
| Art room near X -8.25 | `door02_door1.001` | Slide (-0.92, 0, 0) — **operated leaf** |
| Art room near X -8.25 | `door02_door2.001` | Slide (+0.92, 0, 0) — retained, static |
| Classroom near X 2 | `door01_1.001` | Slide (+0.92, 0, 0) — **operated leaf** |
| Classroom near X 2 | `door01_2.001` | Slide (-0.92, 0, 0) — retained, static |
| Classroom near X 9 | `door01_1_1.001` | Slide (+0.92, 0, 0) — **operated leaf** |
| Classroom near X 9 | `door01_2_1.001` | Slide (-0.92, 0, 0) — retained, static |
| Gym | `door04_door1.001` | Swing (0,1,0), +90° |
| Gym | `door04_door2.001` | Swing (0,1,0), -90° |
| Infirmary near X -12.5 | `door01_door.001` | Swing (0,1,0), +90° |
| Infirmary near X -20 | `door01_door1.001` | Swing (0,1,0), +90° |
| Infirmary near X -20 | `door01_door2.001` | Swing (0,1,0), -90° |
| Library | `door1.005` | Swing (0,1,0), -90° |
| Library | `door2.005` | Swing (0,1,0), +90° |
| Pool clubhouse | `door01_door_4.001` | Swing (0,1,0), +90° |
| Restrooms near X 14.75 | `door01_1_door.001` | Swing (0,1,0), +90° |
| Restrooms near X 18.25 | `door01_2_door.001` | Swing (0,1,0), -90° |

Closed transforms remain the authored source transforms; definitions are relative to them.
The table intentionally lists only definitions and trigger placement; the body-identity
test obtains an actual Midori leaf closed transform from the Midori School source
asset/glTF loader (or records one as a test constant copied from it). Glass moves with its
leaf; frames remain static; no asset file changes.

### Trigger placement and cues

Use the previously approved positions/radii (size under `project.manifest` trigger units):

| Trigger name | Position (X, Y, Z) | Radius | Height | Leaves |
|---|---|---|---|---|
| Art room near X -20 | -20, -0.5, -3.075 | 1.1604 | 4.5 | `door02_door1_2.001` (one leaf) |
| Art room near X -24.75 | -24.75, -0.5, -3.075 | 1.1604 | 4.5 | `door02_door1_1.001` (one leaf) |
| Art room near X -8.25 | -8.25, -0.5, -3.075 | 1.1604 | 4.5 | `door02_door1.001` (one leaf) |
| Classroom near X 2 | 2, -0.5, 0.074 | 1.1604 | 4.5 | `door01_1.001` (one leaf) |
| Classroom near X 9 | 9, -0.5, 0.074 | 1.1604 | 4.5 | `door01_1_1.001` (one leaf) |
| Gym | -13.175, -0.5, -34 | 1.7 | 4.5 | `door04_door1.001`, `door04_door2.001` (hinged pair) |
| Infirmary near X -12.5 | -12.052, -0.5, -0.031 | 1.25 | 4.5 | `door01_door.001` |
| Infirmary near X -20 | -20, -0.5, -0.031 | 1.648 | 4.5 | `door01_door1.001`, `door01_door2.001` (hinged pair) |
| Library | 6.266, -0.5, -3.158 | 1.664 | 4.5 | `door1.005`, `door2.005` (hinged pair) |
| Pool clubhouse | 22.792, -0.5, -33.936 | 1.25 | 4.5 | `door01_door_4.001` |
| Restrooms near X 14.75 | 15.209, -0.5, 0.181 | 1.25 | 4.5 | `door01_1_door.001` |
| Restrooms near X 18.25 | 17.792, -0.5, 0.181 | 1.25 | 4.5 | `door01_2_door.001` |

All triggers: `Prompt = ""`, `Interact = Fin`, `Enabled true`.

- **Single-leaf operation** (all sliding bypass pairs and all single doors):
  - Enter = `OpenPart "start" "Midori School" leaf 0.5`
  - Exit = `ClosePart "start" "Midori School" leaf 0.5`
- **Hinged double-leaf door** (Gym, Infirmary near X -20, Library — operated leaves from
the trigger table):
  - Enter = `Parallel (OpenPart "start" "Midori School" leafA 0.5)
    (OpenPart "start" "Midori School" leafB 0.5)`
  - Exit = `Parallel (ClosePart "start" "Midori School" leafA 0.5)
    (ClosePart "start" "Midori School" leafB 0.5)`

Hinged double doors use `Parallel` (not `Sequence`) so both leaves move together and both
reverse together when the player leaves early. Sliding pairs operate only their listed
leaf; the other leaf keeps its definition and stays static so the bypass leaves never swap
positions. The trigger volumes are unchanged from the old fixture; only the cue
targets/vocabulary and the per-layer motion definitions change.

### Expected manual validation

In the Midori School scenario at `start`:
- Walk into a sliding-pair doorway: the operated leaf slides clear of the opening; the
  other leaf stays static. Continue through the opening after the animation finishes and
  collision returns solid — the doorway is traversable (this is an explicit acceptance test,
  not just a visual check). Walking back out before the leaf finishes reverses it from its
  current position; the closed leaf blocks again once closed.
- Walk into a hinged double door (Gym/Library/Infirmary X -20): both leaves swing in
  opposite directions together and reverse together on leaving.
- Open a door and stop/restart play or switch zones: the door returns to its authored closed
  pose and blocks; no door stays passable.
- Let a closing leaf reach its solid destination while a character overlaps it: physics
  resolves the overlap stably; note the behaviour for the deferred obstruction-detection
  decision.
