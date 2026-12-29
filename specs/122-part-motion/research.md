# Research: Part-Authored Motion

**Feature**: `122-part-motion` · **Date**: 2026-12-29

All decisions resolve the spec's clarifications and the 2026-12-28 code review of the
previous cue-owned door attempt. No external research is required; the decisions are
grounded in the existing `world/Zone.fs`, `state/CueEngine.fs`, `world/Project.fs`,
`physics/Physics.fs`, `editor/CueTree.fs` and `editor/Inspector.fs` patterns.

## D1 — Motion definitions live on the layer, keyed by part name

**Decision**: Add `PartMotionDefinition` to `world/Entity.fs` and a `PartMotions :
Map<string, PartMotionDefinition>` field to `EnvironmentLayer` (and its authored mirror
`ZoneTemplate.LayerTemplate`). A definition is absent = static; present = `Slide of offset:
Vector3` or `Swing of axis: Vector3 * degrees: float32`. The definition is authored data;
the runtime pose is not.

`LayerTemplate.layerTemplateOf` always emits the map, including for linked layers. The
definition survives unload/reload, source rematerialisation, `Reset to Source`, link
changes, zone capture/restore, and scenario capture/fork/restage because those paths copy
the layer record or replace only `Parts`. A definition whose part name is not present is
retained and reported by the same mechanism as `EnvironmentLayer.unresolvedPanes`.

**Rationale**: Midori School's layers are all `Linked`. Storing the definition on
`PropState` would require making a layer editable before doors could move, and
rematerialisation would erase it. A layer-level name-keyed map is exactly the existing
pane-selection precedent (`SelectedPane array` keyed by names/submeshes), supports
unresolved reporting, and matches the clarified requirement that definitions survive
reset/link changes. Keying by name also satisfies exact-name targeting and rename carry
(`Zone.setName` moves the entry when an editable part is renamed).

**Alternatives considered**:
- *In the cue (old design)*: rejected by the review — every trigger repeats geometry and
  the motion machinery cannot be shared.
- *In the linked glTF source asset*: rejected — asset files are shared/read-only and
  moving a door is scenario data, not geometry.
- *On each `PropState`*: rejected — linked layers materialise from source and have no
  authored part states; also requires making a linked layer editable to author motion.

## D2 — Zone-owned active motions with complete start/target poses

**Decision**: Each `Zone` owns a small compact array (`ActiveMotions : ActivePartMotion
array`, `ActiveMotionCount`). An `ActivePartMotion` carries `Token : uint64`,
`Part : EntityRef`, complete `StartPose`, complete `TargetPose`, `StartTime`, `Duration`.
Tokens come from one session-wide monotonically increasing `uint64` counter on
`GameplayState` (`NextPartMotionToken`) and are passed into `Zone.beginPartMotion`; a cue
waiting on a motion stores only `(place, token)` and asks `Zone.hasActiveMotion zone token`
on each tick.

Operations live in `Zone.fs` (with pose math in the new `world/PartMotion.fs`):
- resolve target (layer name, unique part name, definition);
- `beginPartMotion` (supersede existing motion, settle immediately or allocate);
- `advancePartMotions` (interpolate, write runtime pose, update collider, complete);
- `hasActiveMotion`, `partMotionActiveForRef`;
- `clearZonePartMotions`, `clearLayerPartMotions`, `dropMotionForPart`.

**Rationale**: This is the architecture recommended by the review and the core of the
spec. Complete start/target transforms make reversal and cross-type interruption
continuous; one owner means completion/cancellation/collision restoration cannot be
forgotten by a cue. Only moving parts are stored (Midori has ~1,533 static parts), so
per-frame work scales with active motions. A session-wide token avoids a stale waiting cue
matching a new motion when a zone is deleted and recreated under the same name; it stays
the minimal handshake that lets a cue observe completion, supersession, and cancellation
without retaining the motion data itself.

**Alternatives considered**:
- *Cue-owned `SlidePartState`/`SwingPartState`*: the review's source of the stationary
  sensor and lost-sensor defects; rejected.
- *Store motion on `Prop` including token*: pushes ownership back into parts and
  fragments collision restoration; rejected.
- *Scan all parts per frame*: unnecessary O(1,533) work; rejected.
- *Pause/resume motion across edit mode*: leaves cues and motions straddling a reset
  boundary and was the review's repro path; rejected (edit mode cancels and clears).

## D3 — Openness and target pose formulas

**Decision**: The authored transform (`PropState.Base.Transform`) is the closed pose
(openness 0). For openness `a` clamped to [0,1]:
- **Slide**: `target.Position = closed.Position + offset * a`; rotation and scale remain
  `closed.Rotation`, `closed.Scale`.
- **Swing**: `target.Rotation = Quaternion.CreateFromAxisAngle(normalize axis,
  degrees * a * pi/180) * closed.Rotation`; position and scale remain authored. (The
  pre-multiplication is the convention proven by the old Midori fixture; the axis-angle
  form generalizes the yaw-only `UnitY` case.)
- Compose the target local pose with `layer.Placement` at every world-pose consumer
  (`Entity.composeTransform`).

`OpenPart` requests 1.0, `ClosePart` 0.0, `SetPartOpenness` the authored amount (bounded
to [0,1]). `PartMotion.validate` rejects non-finite values, zero slide offsets, zero swing
axes, zero swing angles, and `|degrees| >= 180`; the open `(-180, 180)` range keeps the
authored signed turn and shortest-path Slerp consistent. Cue durations must be finite; a
non-finite duration is a diagnostic no-op before any motion starts. `PartMotion.interpolate`
Lerps position, Slerps rotation and uses the target/start scale (scale never changes from
motion). At the deadline write the exact target, never a rounded interpolation.

**Rationale**: Absolute targets relative to the authored closed pose make repeated cycles
drift-free and make idempotence a pose comparison. Openness is a natural authored fraction
for later partial-open objects and makes `OpenPart`/`ClosePart` conveniences over one
mechanism. The slide offset and swing axis/degrees live on the part, so cues carry no
geometry.

**Alternatives considered**:
- *Cue-carried signed distance/yaw (old `SlidePart`/`SwingPart`)*: rejected by the spec
  and review; repeats geometry and cannot be shared.
- *Accumulated relative deltas*: drift and overshoot; rejected.
- *Only 0/1 (no openness)*: rejected — the spec explicitly requires `SetPartOpenness`.
- *Arbitrary full-circle swing angles*: rejected — Slerp takes the shortest path, so 270°
  would animate through -90° and 360° would appear stationary; restrict to (-180, 180).

## D4 — Runtime pose overlay on `Prop`; effective transform everywhere

**Decision**: Add a compact `[<Struct>]` runtime overlay to `Prop`:
`PartRuntimePose = { mutable HasPose : bool; mutable Pose : Transform }`, with
`Entity.effectiveTransform (p: Prop)` returning `p.Runtime.Pose` when set, otherwise
`p.State.Base.Transform`. A settled pose equal to the authored closed pose clears
`HasPose`; any other settled pose keeps the overlay. `clearPartAttachments` and reset
boundaries reset the overlay.

All world-pose consumers switch from `p.State.Base.Transform` to
`Entity.effectiveTransform p` for environment parts: `EnvironmentBatch` (visibility,
`countRetained`, `fillRetained`, pane fade world matrix), `Viewport` (selection wireframe
and picking bounds), `Selection.setPaneFade` and `Zone` world-transform computation for
bodies. `EnvironmentBatch.markDirty` is called on every runtime pose write/clear; the
existing full environment refresh is accepted for this version.

**Rationale**: The overlay is a derived, per-part value like `Physics`/`Renderer`; an
inline struct flag makes `effectiveTransform` free in the per-part gather/culling loops
that already scan every slot, whereas a zone map lookup would add hashing to the hot
path. The authored transform never changes during motion, preserving saves, undo,
scenarios, and Inspector reads. All consumers must agree on one effective pose — the
review's rendering/culling/picking requirement.

**Alternatives considered**:
- *Zone-owned `EntityRef -> Transform` dictionary*: O(1) average but hashing in every part
  scan and more places to pass the zone; rejected.
- *Mutating `PropState.Base.Transform` during play and restoring on stop*: loses authored
  truth, contaminates saves/undo; rejected.
- *Separate render-only transform*: would leave physics/culling/picking inconsistent;
  rejected.

## D5 — Collision ownership and sensor semantics

**Decision**: `Physics` gains sensor support wrapping Jolt's
`BodyInterface.SetIsSensor` (and `IsSensor` for headless assertions):
`setBodySensor`, `isBodySensor`. A moving part's body stays at its effective world pose and
is marked a sensor for the duration of a positive-duration motion. On completion,
cancellation, or reset, the body is restored to solid (`sensor = false`) at the effective
or authored pose according to `LayerSettings.Collision`. Body reuse remains: translation
and rotation update the existing body transform; a real scale change (part or layer
placement) destroys and rebuilds the body, immediately re-applying the sensor state if
that part has an active motion. The rebuild decision is made directly from the authored part scale
(`Vector3`, component-wise; part scales may be non-uniform) and the layer placement scale
(validated positive uniform), never from exact equality of decomposed
`Entity.composeTransform` world scales: matrix decomposition adds floating-point noise, so
a pure rotation could spuriously rebuild the body. A headless test asserts the
same `BodyId` across every intermediate frame of a 90° swing under an actual Midori door
transform. Toggling layer collision off/on destroys/recreates bodies
at the effective pose and `Zone.partMotionActiveForRef` decides the sensor flag.

A target already equal to the effective pose returns immediately without touching the
sensor flag; a zero/negative duration writes the target and restores solid collision with
no active motion. `Zone.advancePartMotions` writes exact targets at the deadline and then
clears the sensor. Reset boundaries clear runtime poses/motions and restore bodies to
authored transforms and solid. If a closing leaf reaches its solid destination while an
actor overlaps that pose, immediate solid restoration is retained for this version; a
headless test explicitly steps physics for an overlapping actor and asserts stable finite
transforms before obstruction detection is considered (no additional abstraction is added).

**Rationale**: Matches the review's accepted collision model (moving part is an updated
obstacle that never blocks or pushes actors; stationary closed parts stay solid) and
eliminates the two high-severity review defects by construction: collision restoration is
owned by the zone's motion lifecycle rather than the cue. Extending the existing body
rather than adding a separate physics representation keeps to minimalism.

**Alternatives considered**:
- *Keep the moving body solid and let Jolt push/stop actors*: actors would be blocked/pushed
  by moving doors and kinematic sweeps would be needed; rejected by spec/review.
- *Remove the body during motion*: loses the collider pose and cannot preserve sensor state
  across body recreation; sensor flag is simpler.
- *Restore collision by a deferred cue-owned release list (old `PendingSensorReleases`)*:
  the source of stuck sensors when the cue disappears; rejected.

## D6 — Cue vocabulary and tick ordering

**Decision**: Add three authored `Cue` cases:
`OpenPart(place, layer, part, duration)`,
`ClosePart(place, layer, part, duration)`,
`SetPartOpenness(place, layer, part, openness, duration)`,
plus one run-state case `PartMotionState(op, place, token)`. In `CueEngine.tick`, before
advancing the cue at `now`, call `Zone.advancePartMotions` on every present zone with
active motions (so an inactive zone's motion still advances against play time). Then
advance the cue:
- an authored part op resolves its targets, calls `Zone.beginPartMotion`, and returns
  `PartMotionState` (wait) or `Fin` (no-op / zero duration / target-equal-effective);
- a waiting `PartMotionState` returns `ValueNone` while `Zone.hasActiveMotion zone token`
  is true, otherwise `ValueSome Fin`, so a sequence continues in the same tick the motion
  completes.

Target resolution: exact ordinal zone name, first layer in `zone.Layers` order with exact
name, unique alive part with exact name, a `PartMotions` entry for that name. Failure is a
`Diagnostics.reportf` no-op returning `Fin` with the cue continuing.

`CueTree.executing` returns true for `PartMotionState`, so the shared cue control locks
it and `set_cue`/`set_trigger_cue` reject authoring run-state forms. `CueTree` and
`CueEditor` gain the three authored kinds, layer/part choosers, duration/openness
controls, labels and helpers (`withLayer`, `withPart`, `placeOf`, `defaultOfKind`).

**Rationale**: Zone-owned motion plus a cue that only waits keeps cue sequencing semantics
(`Sequence` waits, `Parallel` branches run independently, `Fork`/`Loop`/`If` unchanged)
without duplicating interpolation. Advancing motions at the start of `tick` gives exact
deadline continuation in the same frame; `beginPartMotion` writes the start pose/collision
at t=0 so no frame is lost at start. Target structure is the existing zone/layer/part
name convention from the spec.

**Alternatives considered**:
- *Separate motion system after cue in `GameplayScreen.update`*: introduces a one-frame
  lag in completion and sequence continuation; needs extra ordering coordination.
- *New `PartMotionState` carrying full `Transform` pairs in the cue*: duplicates the zone
  ownership and prevents a cue from observing supersession cleanly; rejected.

## D7 — Reset boundaries hook table

**Decision**:
- Play/edit transition (`GameplayScreen.applyModeTransition`): clear runtime poses and
  active motions for **all** present zones, restore bodies to authored poses/solid, mark
  batches dirty; keep the existing trigger reset.
- Active zone switch (`GameplayState.swapZone`): clear the outgoing zone only before
  deactivating physics; incoming retained; `Zone.activatePhysics` re-syncs posed part
  bodies/sensor state.
- Layer teardown (`Zone.destroyLayerParts`): clear runtime poses (`clearPartAttachments`)
  and drop active motions by layer epoch.
- Layer link change (`Zone.setLayerLink`): take `Physics.World`, clear that layer's runtime
  poses/motions and restore bodies/collision; no part rebuild.
- Layer reset/replace/remove/install/staging: existing lifecycle paths call teardown or
  `clearPartAttachments`; `buildResetLayer` preserves `PartMotions`; `applyStaging` copies
  `template.PartMotions` into new layers.
- Part delete: `Zone.removePart` drops any motion for that ref; part definition entry stays
  in the layer map and is reported unresolved if a rebuild occurs.
- Zone delete/release: release bodies; restore paths create fresh parts with no runtime.
- Layer placement change: keeps motion/runtime; recomposes effective world pose and
  rebuilds body on scale change preserving sensor state.
- Layer collision toggle: keeps motion/runtime; creates/destroys bodies using effective
  pose and active-motion sensor state.

**Rationale**: Every boundary listed in the spec has a concrete existing hook; this
centralizes restoration in `Zone` instead of cue completion and eliminates the review's
"cue replaced → permanently passable" path.

**Alternatives considered**: Patching only cue cancellation (old design) misses edit-mode,
zone switch, layer reload, and deleted zones; rejected.

## D8 — Persistence version 5 and DTO mapping

**Decision**: Bump `Project.projectVersion` from 4 to 5. Add `PartMotionDto` (`Slide of
Offset : Vec3Dto | Swing of Axis : Vec3Dto * Degrees : float32`) and
`LayerDto.PartMotions : Map<string, PartMotionDto> option` (None when empty).
`toLayerDto`/`ofLayerDto` convert, validating decoded definitions with
`PartMotion.validate`; `ofLayerDto` defaults absent to `Map.empty`; the legacy v1 path
still loads with empty motion maps. Because version validation accepts only v1 and the
current version, v4 files are rejected as a breaking change; the shipped root
`project.manifest` is updated to version 5 with the Midori definitions/triggers. New cue
forms serialize/deserialize automatically because `Project` carries `Cue.Cue` through
Prime; `CueTree.executing` provides the run-state rejection check. `ProjectTests` version
expectations update to 5.

**Rationale**: Matches the clarified breaking-change decision and the project's established
schema-change convention (`LayerSettingsDto` changed 2→3, trigger cues 3→4). The DTO map is
the same shape already used for `ContentsDto.Zones`; an `option` keeps files without
motion definitions readable and compact.

**Alternatives considered**:
- *Keep version 4 / accept v4*: rejected by clarification and by loader's strict version
  check; would require a migration path with no users.
- *Store definitions inside `PropDto`*: rejected — linked layers' `Parts` are empty; a
  layer-level map matches the storage decision and unresolved handling.

## D9 — Authoring, undo commands, and automation

**Decision**:
- New undoable command `PartMotionSet of ZoneId : string * LayerId : uint32 * Part : string
  * Before : PartMotionDefinition option * After : PartMotionDefinition option`, with
  `placeOf = Some place`; `Command.apply`/`undo` call `Zone.setPartMotion` (validates and
  updates `layer.PartMotions`; no runtime/collision work).
- `Selection.setPartMotion` validates and commits one `PartMotionSet`; it requires the
  part's layer to be resident/active but **does not** require `Link = Editable` (clarified
  linked-layer authoring). The target part's exact name must be unique among live parts in
  its layer; an ambiguous live name returns `Error`/diagnostic because a name-keyed
  definition could never execute unambiguously. Invalid definitions/missing/ambiguous
  targets report diagnostics and record nothing.
- Rename of an editable part moves the map entry in `Zone.setName` (same undo step through
  existing `Rename`) and is refused before the command when the new name matches another
  live part or any retained `PartMotions` key in that layer. Because collisions are refused
  up front, the name-only `Rename` payload is sufficient to move the entry on apply/undo
  without losing an overwritten definition. `Selection.renameRef` returns
  `Result<bool, string>` and `mcp/Tools.fs` `renameEntity` propagates refusals as error
  outcomes instead of assuming success.
- Duplication in `Spawning.duplicate` generates a unique part name within the layer
  (considering live parts and retained `PartMotions` keys; e.g. `name (copy)`,
  `name (copy 2)`) even if the caller proposed a colliding name. Because creation has
  already been applied before the undo record is pushed, the copied definition is applied
  directly to the new part first, then `Batch [ PartCreate; PartMotionSet ]` is recorded;
  tests assert the initial duplicate, undo, and redo independently.
- Inspector adds a Motion section for selected environment parts (kind None/Slide/Swing,
  vector/axis/degrees drag controls, defaults Slide `(1,0,0)` and Swing `(0,1,0), 90`,
  commit-on-release one-step undo, visible diagnostic on validation refusal) regardless of
  layer link but only while the layer is active.
- `CueTree`/`CueEditor` add the three kinds under a `Parts` group with layer/part choosers
  (typed fallback), duration and bounded openness (0–1), labels and helpers; existing cue
  control continues to handle lock/selection/text isolation.
- MCP `get_entity` part JSON includes `motion` (null or kind/offset/axis/degrees);
  `get_zone` inherits it via `entityJson`; new `set_part_motion` tool (zone, ref, kind,
  offset/axis/degrees) validates, calls `Selection.setPartMotion`, returns changed/entity;
  `cueReference` documents the three ops and lists `PartMotionState` as run-state.

**Rationale**: Existing command/Selection/Inspector/CueTree/MCP patterns make each
authoring surface one undo step and keep runtime state out of authored history. Allowing
linked-layer motion authoring is required for Midori's linked layers and matches the
clarification; not requiring an editable layer avoids changing the layer link merely to
author door motion. Unique duplicate names and rename-collision refusal eliminate the
overwrite/undo gap in the existing name-only `Rename` payload and prevent ambiguous part
motion targeting. Reusing `Batch` for duplication keeps copy+definition atomic.

**Alternatives considered**:
- *Store definition in `PropState` and reuse `Transform`/`PartCreate` commands*: rejected with
  D1.
- *Separate undo command for rename/duplication*: breaks one-step rename/copy; `Batch`
  and map move avoid it. (Collision-refused rename means the name-only `Rename` payload is
  enough; no wider command payload is needed.)
- *MCP no motion authoring*: fails the spec's automation acceptance; new tool is small and
  mirrors `set_actor_physics`.

## D10 — Midori School fixture, bypass sliding pairs, and parallel hinged doors

**Decision**: Update the root `project.manifest` (version 5) with all 20 part motion
definitions (10 sliding leaves with layer-local X ±0.92, 10 swinging leaves with Y-axis
±90°) and 12 approach triggers at the old positions/radii. The five sliding pairs are
overlapping bypass doors: keep both definitions, but each sliding pair's trigger operates
only **one** leaf (the previously approved leaf) so the other leaf does not swap into the
opening. Genuinely hinged double doors (Gym, Infirmary near X -20, Library) use `Parallel`
for both leaves; single doors use one leaf. Each trigger's enter cue is `OpenPart` (or
`Parallel (OpenPart ...)` for hinged pairs) and exit is `ClosePart` (or `Parallel`).
Trigger positions/radii and leaf mappings are recorded in
[`contracts/persistence-and-midori.md`](./contracts/persistence-and-midori.md). Acceptance
MUST verify a player can traverse a sliding opening after the one-leaf animation finishes
and collision is restored. No asset files change; glass moves with each leaf.

**Rationale**: The reviewer's geometry check showed the overlapping sliding leaves swap
positions if both are moved, leaving the doorway blocked once collision returns solid;
operating one bypass leaf clears the opening while retaining all 20 definitions. For
genuinely hinged pairs, `Parallel` fixes the old `Sequence` defect so both leaves move and
reverse together. The old trigger placement/radii and leaf directions remain valid.

**Alternatives considered**: Keeping `Sequence` for hinged pairs (review defect); moving
both leaves of a sliding bypass pair (review critical defect — the leaves swap); moving
only one leaf and dropping the other's definition (rejected — all 20 definitions are
retained per the fixture).

## D11 — Headless verification strategy

**Decision**: Add `test/PartMotionTests.fs` (pure math/validation/effective transform and
target resolution) and extend `ZoneTests`, `CueTests`, `ProjectTests`, `GameplayStateTests`,
`SelectionTests`, `SpawningTests`, `EnvironmentBatchTests`, `McpTests` and `CuePanelTests`
for the runtime, reset, authoring, persistence, rendering, and automation paths. Add
`Physics.setBodySensor`/`isBodySensor` and use headless `Physics.create` plus capsule/mesh
bodies (or sensor flags and `castCapsule`/physics stepping) to assert blocking vs passable
without a GPU. Include explicit acceptance tests for (a) traversing a one-leaf sliding
opening after its animation finishes and collision returns solid, (b) a closing leaf
overlapping a capsule/actor resolving stably with finite transforms, (c) session-wide
tokens across zone deletion/recreation, and (d) rename/duplicate collision and uniqueness
rules. All motion/cue tests use `CueEngine.tick`/`Zone.advancePartMotions` with explicit
timestamps.

**Rationale**: The project's test suite is device-free xUnit with headless rigs
(`TestSupport`), and the spec requires fixed-timestamp headless validation. Sensor flag
assertions plus a dynamic capsule crossing test prove the collision contract without a
window.

**Alternatives considered**: GPU/golden tests: not available in the normal suite and not
needed for the contract.

## D12 — Deferred performance work

**Decision**: Keep `EnvironmentBatch.markDirty` on any runtime pose write and accept the
existing full environment refresh for this version. Do not introduce incremental
transform-only batch updates or a separate door renderer. Measure moving-door frame time
in Midori during validation; defer optimisation unless measurement shows it is needed.

**Rationale**: The spec and review explicitly defer this; the active-motion list and
effective-transform reads are already O(active motions) for motion logic, while the render
rewrite is the known deferred cost. Keeping the pipeline unchanged avoids scope creep.
