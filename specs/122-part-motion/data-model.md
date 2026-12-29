# Data Model: Part-Authored Motion

**Feature**: `122-part-motion` · **Date**: 2026-12-29

The model separates **authored** data (saved and undoable) from **runtime** data (never
saved/undone). All new types are value types or small cold-path data, matching Sugoi's
data-oriented conventions.

## 1. Authored types (`world/Entity.fs`)

```fsharp
[<Struct>]
type PartMotionDefinition =
    | Slide of offset: Vector3
    | Swing of axis: Vector3 * degrees: float32

[<Struct>]
type EnvironmentLayer =
    { Id : uint32
      Name : string
      AssetId : string
      Placement : Transform
      Settings : LayerSettings
      Link : LayerLink
      PartEpoch : uint32
      Parts : SlotMap<Prop>
      PartMotions : Map<string, PartMotionDefinition>   // new; empty = no part moves
      SourceRevision : uint64
      mutable State : LayerState
      mutable Wanted : bool
      mutable ProximityDwellSeconds : float32 }
```

`ZoneTemplate.LayerTemplate` mirrors the new authored field:

```fsharp
type LayerTemplate =
    { Name : string
      AssetId : string
      Placement : Transform
      Settings : LayerSettings
      Link : LayerLink
      Parts : PropState array
      PartMotions : Map<string, PartMotionDefinition> }   // new
```

### Motion definition rules

| Rule | Validation / behaviour |
|---|---|
| Key | Exact part name (`Base.Name`) in the owning layer, ordinal equality. Empty/missing entry = static. Authoring a definition on an existing part requires that name to be unique among live parts in the layer; an ambiguous live name is refused with a diagnostic/`Error` and records no step, since a name-keyed definition could never execute unambiguously (matching runtime resolution). |
| Slide | All offset components finite and the offset non-zero. |
| Swing | All axis components finite and the axis non-zero; degrees finite and `0 < |degrees| < 180`. Axis is normalized for pose math. The open interval keeps the authored signed turn and shortest-path quaternion Slerp in agreement. |
| Persistence | Authored layer data; serialized in `LayerDto`; captured in `LayerTemplate` for scenarios/zone copies. |
| Lifecycle | Survives `Reset to Source`, link changes, unload/reload, source rematerialisation, zone restore, scenario capture/fork/restage. Absent part names are retained and reported unresolved. |
| Rename | Editable-layer part rename moves the entry from old name to new name in the same `Rename` undo step. A rename is refused (diagnostic, no step) when the new name matches another live part in the layer or any retained `PartMotions` key (even an unresolved one), so the name-only `Rename` payload can safely move the map entry on apply/undo. `Selection.renameRef` returns `Result<bool, string>` so refusals propagate as errors (including through MCP). |
| Duplicate | Editable-layer part duplication assigns a unique name within the layer (considering live part names and retained `PartMotions` keys, e.g. `name (copy)`, `name (copy 2)`, ...) and copies the definition to that new name in one step. Because creation is already applied, the copied definition is applied directly to the new part before the `Batch [ PartCreate; PartMotionSet ]` undo step is recorded; initial duplicate, undo, and redo are tested independently. |
| Unresolved | `EnvironmentLayer.unresolvedMotions` (or `PartMotion.unresolved`) checks keys against alive part names; `Zone.reportUnresolvedMotions` reports like `reportUnresolvedPanes` when a layer becomes Active. |

## 2. Runtime overlay and motion (`world/Entity.fs`, `world/PartMotion.fs`, `world/Zone.fs`)

```fsharp
[<Struct>]
type PartRuntimePose =
    { mutable HasPose : bool
      mutable Pose : Transform }

let noPartRuntimePose : PartRuntimePose = { HasPose = false; Pose = transformIdentity }

[<Struct>]
type Prop =
    { State : PropState
      mutable Physics : PhysicsAttachment<MeshCollider> option
      mutable Renderer : EnvironmentRender.EnvironmentRender
      mutable Runtime : PartRuntimePose }     // new; always default for placed props

let effectiveTransform (p : Prop) : Transform =
    if p.Runtime.HasPose then p.Runtime.Pose else p.State.Base.Transform
```

`PartRuntimePose` is not authored: it is cleared on all reset boundaries, never carried by
undo/scenario/project data, and never read by the Inspector as authored state.

```fsharp
[<Struct>]
type ActivePartMotion =
    { Token : uint64
      Part : EntityRef                 // epoch + slot handle; identifies the part within the zone
      StartPose : Transform            // full local pose at begin
      TargetPose : Transform           // full local pose at openness target
      StartTime : float
      Duration : float }
```

`Zone` gains a compact active-motion list:

```fsharp
type Zone =
    { // existing fields ...
      mutable ActiveMotions : ActivePartMotion array
      mutable ActiveMotionCount : int }

// On GameplayState (session-wide, never reset with a zone):
// mutable NextPartMotionToken : uint64
```

Only moving parts occupy this list. `Token` comes from the session-wide monotonically
increasing `GameplayState.NextPartMotionToken` and is passed into `Zone.beginPartMotion`; it
is never reset on boundary clears or zone recreation, so a stale waiting cue cannot match a
new motion even if its zone name is reused.

### Target pose math (`world/PartMotion.fs`)

Let `closed = prop.State.Base.Transform`, `a = clamp01 openness` (finite; non-finite is
rejected before calling), and the definition be `Slide offset` or `Swing (axis, degrees)`:

- `Slide offset`: `position = closed.Position + offset * a`, `rotation = closed.Rotation`,
  `scale = closed.Scale`.
- `Swing (axis, degrees)`: normalized `n = normalize axis`,
  `rotation = Quaternion.CreateFromAxisAngle(n, degrees * a * pi/180) * closed.Rotation`,
  `position = closed.Position`, `scale = closed.Scale`. `degrees` is validated to
  `0 < |degrees| < 180`, so interpolating from closed to target with Slerp follows the
  authored turn rather than a wrapped shortcut.
- `a = 0` returns the authored closed transform exactly.
- World pose = `Entity.composeTransform layer.Placement localPose` at the consumer/body.
- `interpolate start target t`: `Position = Vector3.Lerp`, `Rotation = Quaternion.Slerp`,
  `Scale = Vector3.Lerp(start.Scale, target.Scale, t)`; at the deadline the target is
  written exactly, never interpolated.
- `sameTransform`: field equality of the full `Transform` used for the stationary-target
  short circuit and settled-pose write.

Pure `PartMotion` functions: `validate`, `defaultSlide`, `defaultSwing`, `clamp01`,
`targetPose`, `interpolate`, `sameTransform`, `unresolved`.

## 3. Cue and command vocabulary

### Cue cases (`world/Cue.fs`)

Authored:

```fsharp
| OpenPart of place: string * layer: string * part: string * duration: float
| ClosePart of place: string * layer: string * part: string * duration: float
| SetPartOpenness of place: string * layer: string * part: string * openness: float * duration: float
```

Runtime wait state (never authored):

```fsharp
| PartMotionState of op: string * place: string * token: uint64
```

- `OpenPart` = openness 1.0; `ClosePart` = 0.0; `SetPartOpenness` = amount confined to
  [0,1] at runtime, non-finite amount is a diagnostic no-op.
- Duration must be finite; a non-finite duration is a diagnostic no-op returning `Fin`.
  Duration ≤ 0 lands on the target immediately, writes the settled pose/collision, creates
  no active motion, and returns `Fin` so the sequence continues in the same tick.
- `PartMotionState` waits while `Zone.hasActiveMotion zone token` is true; when the token
  disappears (completion, supersession, cancellation, zone deletion) it returns `Fin`. The
  token is session-wide, so a recreated zone's new motion cannot reuse the old token.
- No authored geometry is stored in the cue.

### Undo command (`state/Command.fs`)

```fsharp
| PartMotionSet of ZoneId : string * LayerId : uint32 * Part : string
                * Before : PartMotionDefinition option * After : PartMotionDefinition option
```

`placeOf` returns `Some place`. `Command.apply` writes `After`; `Command.undo` writes
`Before` via `Zone.setPartMotion`. The command does not touch runtime pose, collision, or
the scene batch.

## 4. State transitions

### Per-part lifecycle

| Event | Authored `Base.Transform` | Runtime `PartRuntimePose` | Active motion | Collider |
|---|---|---|---|---|
| Static / idle closed | closed | absent | none | solid (if collision on) |
| Begin positive-duration motion, target ≠ effective | unchanged | start pose (effective) | one record, fresh token | at effective pose, **sensor** |
| Step mid-motion | unchanged | interpolated pose | same token | sensor, transform follows pose |
| Complete (deadline) | unchanged | exact target (cleared if target = closed) | removed | solid at target pose (if collision on); overlapping actor resolved by physics |
| Stationary request (target = effective) | unchanged | unchanged | any existing motion removed; none created | untouched/restored solid; never sensor |
| Zero/negative duration | unchanged | target (cleared if closed) | none | solid at target pose |
| Superseded by new motion | unchanged | new start = old effective pose | old removed, new token | sensor continues for new motion |
| Wait cue sees superseded/completed/cancelled token | unchanged | unchanged | — | cue returns `Fin` |
| Cancelled by reset boundary | unchanged | cleared | removed | authored pose, solid |
| Definition edited while motion active | definition changed | active motion keeps captured start/target | unchanged | unchanged until completion |

### Reset boundary matrix

| Boundary | Code hook | Runtime pose / motion | Bodies / batch |
|---|---|---|---|
| Stop/start play or edit↔play transition | `GameplayScreen.applyModeTransition` (after existing trigger reset) | Clear **all** zones' poses and motions | Bodies to authored transforms, sensors cleared; mark dirty where posed |
| Switch active zone away | `GameplayState.swapZone` outgoing | Clear outgoing zone only | Restore outgoing bodies before `deactivatePhysics`; incoming retained |
| Activate incoming zone | `Zone.activatePhysics` | — | Re-sync part bodies to effective poses, set sensor if motion active |
| Layer unload / rematerialisation / reset / replace / remove | `Zone.destroyLayerParts` + `clearPartAttachments` | Clear layer runtime poses, drop motions by `PartEpoch` | Bodies already destroyed; mark dirty |
| Layer link change | `Zone.setLayerLink` (now receives `Physics.World`) | Clear that layer's poses/motions | Bodies to authored poses, solid; mark dirty |
| Layer placement change | `Zone.setLayerPlacement` | Keep runtime pose/motion | Recompute world pose from effective local; rebuild body only on an authored part/layer scale change (not decomposed world-scale equality), preserve sensor; translation/rotation keeps body identity |
| Layer collision toggle | `Zone.setLayerCollision` | Keep runtime pose/motion | Enable: bodies at effective world pose, sensor iff part motion active; disable: destroy bodies |
| Part delete | `Zone.removePart` | Drop motion for ref | Body destroyed with part |
| Zone delete / restore / staging rebuild | `Zone.release`, `occupyZoneWith`, `applyStaging`, `removeLayer`/`installLayer` | New parts start with no runtime pose; `PartMotions` copied from template/record | Bodies built from authored pose |
| Cue replaced/disappears | — | Zone-owned motion continues until completion or a reset boundary | Collision restored by zone, never by cue |

### Target resolution and diagnostics

Resolution order for every authored part op:

1. `state.Zones.TryGetValue place` — absent → no-op.
2. First layer in `zone.Layers` order with `String.Equals(layer.Name, layerName,
   StringComparison.Ordinal)` — absent or `layer.State <> Active` → no-op.
3. Scan live parts in `layer.Parts` for `Base.Name = partName` (ordinal):
   - one match → resolved; no match → no-op; more than one → ambiguous no-op.
4. `layer.PartMotions.TryFind partName` — absent → static no-op.
5. Non-finite duration (all three ops) → no-op. For `SetPartOpenness`, non-finite
   openness → no-op; otherwise clamp to [0,1].

Every no-op reports through `Diagnostics.reportf` naming the op and target, returns `Fin`,
and lets the containing sequence/parallel continue. The same rules apply to a layer in a
present non-active zone if resident.

### Collision edge behaviours

- **Closing on an overlapping actor**: when a motion completes at a solid target pose that
  overlaps an actor, collision is restored solid immediately and the physics world resolves
  the overlap. A headless test must step physics and assert finite transforms with no
  permanently trapped actor; automatic obstruction detection is deferred until that test
  shows it is needed.
- **Sliding bypass traversal**: a bypass pair keeps definitions on both leaves, but one
  trigger operates one leaf. After that leaf completes and returns solid, the opening must
  be traversable; a headless traversal test asserts this before implementation is considered
  complete.
- **Body reuse across rotation**: scale changes are determined directly from the authored
  part scale (`Vector3`, component-wise; part scales may be non-uniform) and the layer
  placement scale (validated positive uniform), never by exact comparison of decomposed
  `Entity.composeTransform` world scales. Matrix decomposition introduces floating-point
  noise, so a pure 90° swing must keep the same `BodyId` on every intermediate frame under
  an actual Midori door transform while only updating the body transform.
- **Session-wide token**: `ActivePartMotion.Token` comes from
  `GameplayState.NextPartMotionToken`; deleting and recreating a zone with the same name
  must not let an old `PartMotionState` match a new motion.

## 5. Persistence DTOs (`world/Project.fs`)

```fsharp
[<SymbolicExpansion>]
type PartMotionDto =
    | Slide of Offset : Vec3Dto
    | Swing of Axis : Vec3Dto * Degrees : float32

[<SymbolicExpansion>]
type LayerDto =
    { Name : string
      AssetId : string
      Placement : TransformDto
      Settings : LayerSettingsDto
      Link : LayerLink
      Parts : PropDto array
      PartMotions : Map<string, PartMotionDto> option }   // new; None when empty

[<Literal>]
let projectVersion = 5   // bumped from 4; breaking change per clarification
```

- `toLayerDto`/`ofLayerDto` map the layer's `PartMotions`; decoded definitions are validated
  with `PartMotion.validate` (invalid stored data fails decode loudly, matching existing
  DTO validation).
- `ofLayerDto` treats `PartMotions = None` as `Map.empty`; legacy v1 conversion also yields
  empty maps.
- `ofProject` accepts version 1 (legacy) and version 5 only; version 4 is rejected by the
  deliberate breaking change. The root `project.manifest` is updated to version 5 with the
  Midori definitions and triggers.
- The new cue cases are carried by Prime's existing `Cue.Cue` mapping; no cue DTO change.
- Scenario capture/fork/restage uses `LayerTemplate.PartMotions`; zone delete/restore uses
  `EnvironmentLayer.PartMotions`; all copy the field unchanged.

## 6. Relationships

```mermaid
graph TD
    SC[Scenario] --> ZS[ScenarioZone staging]
    ZS --> LT[LayerTemplate: Parts, PartMotions]
    Z[Zone] --> EL[EnvironmentLayer: Parts, PartMotions]
    EL --> PM[PartMotions: name -> PartMotionDefinition]
    EL --> PA[Parts: SlotMap<Prop>]
    PA --> PR[Prop: State.Base.Transform + Runtime pose]
    Z --> AM[ActiveMotions: compact array]
    AM --> APM[ActivePartMotion: Part ref, Start/Target, Token, times]
    C[Cue: OpenPart / ClosePart / SetPartOpenness] --> CMS[PartMotionState: place, token]
    CMS -. waits on .-> AM
    AM -. drives .-> PR
```
