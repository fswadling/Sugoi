# Contract: Part-Motion Runtime

**Feature**: `122-part-motion` · **Date**: 2026-12-29

This contract fixes the observable runtime behaviour of authored motion definitions,
active motions, and the three part-motion cue operations: targeting, pose formulas,
timing/interruption, runtime-pose lifecycle, cue waiting, and collision state.

## Authored operations

```text
OpenPart(place, layer, part, duration)                 // openness 1
ClosePart(place, layer, part, duration)                // openness 0
SetPartOpenness(place, layer, part, openness, duration) // 0 <= openness <= 1
```

- `place`: zone name.
- `layer`: environment layer name; first exact ordinal match in `zone.Layers` order wins.
- `part`: exact ordinal `Base.Name`; must match exactly one live part in that layer.
- `openness`: fraction of the part's authored motion definition; values outside [0,1] are
  confined to the range; non-finite values are a diagnostic no-op.
- `duration`: seconds; it must be finite (a non-finite value is a diagnostic no-op before any motion starts); zero or negative settles immediately with no active motion.

A part's motion definition (`Slide(offset)` or `Swing(axis, degrees)`) is authored on
`EnvironmentLayer.PartMotions` keyed by part name. No geometry is carried by a cue. Swing
degrees must satisfy `0 < |degrees| < 180` (see validation below).

## Target resolution and no-ops

At the tick that reaches the authored op, in order:

1. Zone `place` must be present in `state.Zones`.
2. Find the first layer with exact ordinal name equal to `layer`.
3. Require `layer.State = Active` (resident); other states are no-ops.
4. Scan live parts in `layer.Parts` for exact ordinal `Base.Name = part`:
   - exactly one match → resolved;
   - none → no-op;
   - more than one → ambiguous no-op.
5. `layer.PartMotions.TryFind part` must be `Some definition`; absent means static/no-op.
6. Require finite `duration`; a non-finite duration is a diagnostic no-op. For
   `SetPartOpenness`, require finite openness; clamp to [0,1].

A no-op reports `Diagnostics.reportf` naming the op and target (`place/layer/part`),
does nothing to the part or zone, returns `Fin` for that cue node, and the containing
sequence continues. A non-active present zone with a resident layer is targetable.

## Pose formulas and validation

Let `closed = prop.State.Base.Transform` (the authored closed pose), `a = clamp01 openness`.

- `Slide offset`:
  - `target.Position = closed.Position + offset * a`
  - `target.Rotation = closed.Rotation`
  - `target.Scale = closed.Scale`
- `Swing (axis, degrees)`:
  - `n = normalize axis`
  - `target.Rotation = Quaternion.CreateFromAxisAngle(n, degrees * a * pi / 180) * closed.Rotation`
  - `target.Position = closed.Position`
  - `target.Scale = closed.Scale`
- World pose at consumers and bodies is
  `Entity.composeTransform layer.Placement target`.
- `a = 0` yields `closed` exactly; `a = 1` yields the full target exactly.

`PartMotion.validate` rejects: non-finite slide offset or axis components, zero slide
offset, zero swing axis, non-finite degrees, zero degrees, and `|degrees| >= 180`.
Validation is applied on authoring and on project decode. Restricting swings to the open
`(-180, 180)` interval keeps the signed authored angle and the shortest-path quaternion
Slerp in agreement (a 270° swing cannot silently animate through -90°, and 360° cannot
appear stationary). All current Midori swing doors are ±90°.

Motion target equality uses exact full `Transform` field equality. Since all targets are
computed absolutely from the authored closed pose, repeated requests at the same openness
produce identical transforms and settle immediately.

## Timing, waiting, and interruption

At the start of every `CueEngine.tick(shared, &state, now)`:

1. For each present zone with `ActiveMotionCount > 0`, call
   `Zone.advancePartMotions zone state.Physics now`. This advances motions in active and
   inactive present zones against play time, writes effective poses, updates collider
   transforms, and completes motions whose deadline `now >= StartTime + Duration`.
2. Advance the cue at `now`.

Motion tokens are allocated from one **session-wide** monotonically increasing `uint64`
counter owned by `GameplayState` (`NextPartMotionToken`) and passed into
`Zone.beginPartMotion`; zones do not keep their own token counters. A cue waiting on
`(place, token)` therefore cannot match a new motion after a zone is deleted and
recreated with the same name.

Authored op behaviour:

- **Resolve failure / non-finite openness**: diagnostic no-op, return `Fin`.
- **Duration <= 0**: cancel any existing motion for that part; compute target; write the
  settled runtime pose (clear overlay when target equals authored closed) and solid
  collision; mark the batch dirty; return `Fin` (sequence continues same tick).
- **Target equals current effective pose**: cancel any existing motion for the part (if it
  was moving, restore solid collision at the current effective pose); if stationary, touch
  nothing; return `Fin`. A closed door given `ClosePart` stays solid throughout.
- **Positive duration, target differs**:
  - Supersede any existing motion for the same part from the current effective pose (old
    token invalidated; its waiting cue will finish next tick).
  - Capture `StartPose = effectiveTransform part`, `TargetPose = target`.
  - Allocate fresh session-wide token (`GameplayState.NextPartMotionToken`), append
    `ActivePartMotion` to the zone's compact array.
  - Mark the part's collider sensor (if it exists) at its effective world pose.
  - Return `PartMotionState(opLabel, place, token)`.

While waiting:

- `PartMotionState(op, place, token)`:
  - zone present and `Zone.hasActiveMotion zone token` → `ValueNone` (still waiting);
  - otherwise (`Fin` returned) → completion, supersession, cancellation, or zone removal
    ends the cue node.
- A `Sequence` therefore advances in the same tick the motion completes; `Parallel` leaves
  wait independently; `Fork`/`Loop`/`If` behave unchanged.

At each intermediate step (`now < deadline`):

- `t = (now - StartTime) / Duration`
- runtime pose = `interpolate StartPose TargetPose t` (position Lerp, rotation Slerp,
  scale Lerp); mark batch dirty; update collider transform to the composed world pose
  (sensor stays true).
- No target is ever accumulated; each step is computed from the captured `StartPose` and
  absolute `TargetPose`.

At the deadline (`now >= deadline`):

- runtime pose = exact `TargetPose` (if equal to the authored closed transform, clear the
  overlay instead of storing it);
- update collider to exact target world pose and clear sensor (solid);
- remove the motion from the active array; mark batch dirty.

Supersession: a new motion on the same part removes the old record (no intermediate sensor
reset is needed because the new motion keeps the part moving); the old token is gone, so
its waiting cue finishes promptly without further effect. Different parts move
concurrently and independently. Because tokens are session-wide, an old waiting cue whose
zone was deleted and recreated still sees a missing token and cannot wait on an unrelated
motion.

## Runtime pose lifecycle

`Prop.Runtime` (`PartRuntimePose`) holds only live play state; `Entity.effectiveTransform`
overrides authored `State.Base.Transform`. Rendering, culling, picking, pane fade, and
body transforms use the effective pose.

| Boundary | Runtime poses | Active motions | Collider / batch |
|---|---|---|---|
| Stop/start play or edit↔play transition | cleared in all zones | cleared in all zones | bodies restored to authored local poses, sensors cleared; batch marked dirty where changed |
| Switch active zone (outgoing) | cleared in outgoing zone | cleared in outgoing zone | bodies restored to authored poses/solid before deactivation; incoming retained; `activatePhysics` re-syncs bodies from effective poses |
| Layer unload/reset/replace/remove/rematerialise | cleared on that layer's parts | dropped for that layer epoch | bodies destroyed by the existing teardown; batch reset |
| Layer link change | cleared on that layer | dropped for that layer | bodies set to authored pose/solid; batch dirty |
| Layer placement change | kept | kept | recomposed effective world pose; rebuild only on an authored part/layer scale change; sensor preserved; translation/rotation keeps body identity |
| Layer collision toggle | kept | kept | enable builds bodies at effective pose with sensor iff motion active; disable destroys |
| Part delete | removed with slot | dropped for that part ref | body destroyed |
| Zone delete/restore/staging rebuild | new parts have no runtime | none for new zone/layers | bodies built from authored poses |
| Cue removed/replaced | unchanged | zone continues to completion or explicit reset | collision restored by zone lifecycle |
| Definition edited while playing | unchanged | active motion keeps captured start/target | unchanged; future motions use new definition |

## Collision contract

- `Physics` exposes `setBodySensor world body bool` and `isBodySensor world body` wrapping
  Jolt `BodyInterface.SetIsSensor/IsSensor`.
- A part with a positive-duration motion in progress has a **sensor** body at its effective
  world pose: it does not obstruct, sweep, push, or stop actors.
- A part with no motion is solid when the layer's collision setting is on and its collider
  exists; a moving part's sensor is cleared only at motion completion, cancellation, or
  reset. A stationary closed door has no sensor period.
- Translation and rotation motions reuse the same Jolt body and update its transform.
  A change of part or layer scale rebuilds the body at the effective pose and re-applies
  the sensor flag if the part has an active motion. Scale change MUST be determined directly
  from the authored part scale (`Vector3`, component-wise; part scales may be non-uniform)
  and the layer placement scale (validated positive uniform), never by comparing decomposed
  `Entity.composeTransform` world transforms: matrix decomposition introduces floating-point
  noise, so exact world-scale equality would spuriously rebuild a body during a pure
  rotation. Translation/rotation must keep the same `BodyId` across every intermediate
  motion frame, including a 90° swing under an actual Midori door transform.
- Turning layer collision off destroys bodies; turning it back on creates bodies at the
  effective pose with sensor state determined by whether the part has an active motion.
  Completing a motion with no body leaves no sensor to restore; enabling collision later
  builds a solid body at the settled effective pose.
- `clearZonePartMotions`/`clearLayerPartMotions` restore every affected body to the
  authored pose with sensor cleared (unless the part is being destroyed); after any
  completion/cancellation/reset sequence, no part remains a sensor.
- The environment batch is marked dirty on each runtime pose write/clear. Full batch
  rebuild during motion is accepted for this version; incremental transform-only updates
  are deferred pending measurement.
- **Closing on an overlapping actor**: when a motion completes at a solid target pose that
  overlaps an actor, collision returns solid immediately; the existing physics world
  resolves the overlap. Automatic obstruction detection (stopping/reversing before the
  actor is overlapped) is deferred for this version, but a headless test MUST place an
  actor overlapping a closing leaf, step physics, and assert finite transforms with no
  permanently trapped actor before deciding whether obstruction handling is needed.
- **Sliding bypass doors**: two overlapping bypass leaves are two independent parts; a
  trigger operates only one leaf. Once that leaf finishes and returns solid at its open
  pose, the opening MUST be traversable by a player/capsule; moving both leaves would swap
  them into each other's positions and leave the doorway blocked. This traversal is an
  explicit acceptance test.
