module Entity

// Entity vocabulary: kinds, references, and the shared base composed by
// specialised entities. Math uses System.Numerics (value types, no GC).

open System
open System.Numerics
open SlotMap

[<Struct>]
type Transform =
    { mutable Position : Vector3
      mutable Rotation : Quaternion
      mutable Scale : Vector3 }

// Identity transform: at the origin, no rotation, unit scale.
let transformIdentity : Transform =
    { Position = Vector3.Zero
      Rotation = Quaternion.Identity
      Scale = Vector3.One }

// Compose a model matrix from a transform. System.Numerics is row-vector
// (`v * M`), so TRS is `S * R * T` (scale, rotate, translate). Applying `T`
// only sets the translation row, so it is written directly instead of composed
// with a full multiply (this runs per entity per frame).
let modelMatrix (t: Transform) : Matrix4x4 =
    let mutable m = Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation)
    m.M41 <- t.Position.X
    m.M42 <- t.Position.Y
    m.M43 <- t.Position.Z
    m

// Compose a local transform under a parent placement (row-vector: local then parent).
let composeTransform (parent: Transform) (local: Transform) : Transform =
    let mutable scale = Vector3.One
    let mutable rotation = Quaternion.Identity
    let mutable translation = Vector3.Zero
    let matrix = modelMatrix local * modelMatrix parent
    if Matrix4x4.Decompose(matrix, &scale, &rotation, &translation) then
        { Position = translation; Rotation = rotation; Scale = scale }
    else
        invalidOp "composeTransform: the composed matrix cannot be decomposed into TRS"

// ── Part motion (spec 122) ──

/// One environment part's authored motion, relative to its closed pose in layer space.
[<Struct>]
type PartMotionDefinition =
    | Slide of offset: Vector3
    | Swing of axis: Vector3 * degrees: float32

/// Live play-time pose overlay for an environment part; never authored or persisted.
[<Struct>]
type PartRuntimePose =
    { mutable HasPose : bool
      mutable Pose : Transform }

let noPartRuntimePose : PartRuntimePose =
    { HasPose = false; Pose = transformIdentity }

// Convert a rotation quaternion to ZYX Euler angles in degrees (for display).
let eulerDegrees (q: Quaternion) : Vector3 =
    let x, y, z, w = q.X, q.Y, q.Z, q.W
    let roll = MathF.Atan2(2.0f * (w * x + y * z), 1.0f - 2.0f * (x * x + y * y))
    let pitch = MathF.Asin(Math.Clamp(2.0f * (w * y - z * x), -1.0f, 1.0f))
    let yaw = MathF.Atan2(2.0f * (w * z + x * y), 1.0f - 2.0f * (y * y + z * z))
    let deg = 180.0f / MathF.PI
    Vector3(roll * deg, pitch * deg, yaw * deg)

// The inverse of `eulerDegrees`: compose the X/Y/Z axis rotations from angles in degrees.
// `Quaternion.CreateFromYawPitchRoll` applies its axes in a different order, so it cannot be used directly.
let quaternionFromEulerDegrees (euler: Vector3) : Quaternion =
    let deg = MathF.PI / 180.0f
    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, euler.Z * deg)
    * Quaternion.CreateFromAxisAngle(Vector3.UnitY, euler.Y * deg)
    * Quaternion.CreateFromAxisAngle(Vector3.UnitX, euler.X * deg)

// Editor-only handles. These aren't hot-path data (systems scan slot maps
// directly), so plain reference types are fine here.
type EntityKind =
    | Actor
    | Environment
    | Prop
    | Part
    | Waypoint
    | Trigger

// A lightweight handle to an entity: kind, slot-map index, and the slot's
// generation. The generation makes a delete-then-reuse fail a lookup instead of
// aliasing the new occupant. `Epoch` scopes a Part ref to the environment that
// produced it (0 for other kinds), so a same-index part in another environment
// can't resolve. Absence is `EntityRef option`; a value type keeps the per-frame
// selection check allocation-free.
[<Struct>]
type EntityRef =
    { Kind : EntityKind
      Index : uint32
      Generation : uint32
      Epoch : uint32 }

// Constructors for the common ref kinds, so call sites can't forget the epoch.
let actorRef (index: uint32) (generation: uint32) : EntityRef =
    { Kind = EntityKind.Actor; Index = index; Generation = generation; Epoch = 0u }

let propRef (index: uint32) (generation: uint32) : EntityRef =
    { Kind = EntityKind.Prop; Index = index; Generation = generation; Epoch = 0u }

let partRef (epoch: uint32) (index: uint32) (generation: uint32) : EntityRef =
    { Kind = EntityKind.Part; Index = index; Generation = generation; Epoch = epoch }

let waypointRef (index: uint32) (generation: uint32) : EntityRef =
    { Kind = EntityKind.Waypoint; Index = index; Generation = generation; Epoch = 0u }

let triggerRef (index: uint32) (generation: uint32) : EntityRef =
    { Kind = EntityKind.Trigger; Index = index; Generation = generation; Epoch = 0u }

// The slot-map handle a ref names. The ref's kind/epoch select which map it resolves
// against; the handle itself is only the index + generation.
let handleOf (ref: EntityRef) : Handle =
    { Index = ref.Index; Generation = ref.Generation }

[<Struct>]
type Entity =
    { Name : string
      mutable Transform : Transform
      Enabled : bool
      Visible : bool
      Selectable : bool
      Draggable : bool }

/// The four authored base flags every entity carries, as one value for an undo step (spec 108).
[<Struct>]
type EntityFlags =
    { Enabled : bool
      Visible : bool
      Selectable : bool
      Draggable : bool }

// The base entity every spawned entity starts from: a name, a transform, and the four editor flags the
// panels author. `Spawning.baseEntity`, `Outliner.newEntity` and the cue's actor ops all build from here,
// so the literal exists once (spec 064).
let baseEntity (name: string) (transform: Transform) : Entity =
    { Name = name
      Transform = transform
      Enabled = true
      Visible = true
      Selectable = true
      Draggable = true }

// Collider shape data kept on an entity so a transform change can rebuild the
// body without re-reading the asset. Props/environment parts always collide as
// mesh geometry and actors always as a capsule, so each entity stores only its
// own shape, optionally (None = no collider).

// Prop/environment-part geometry: node-local flat vertex positions (xyz
// triplets) and triangle indices, unscaled; the body build bakes the entity
// scale into the vertices.
[<Struct>]
type MeshCollider =
    { Positions : float32 array
      Indices : int array }

// Actor capsule: horizontal radius and vertical half-height.
[<Struct>]
type CapsuleCollider =
    { Radius : float32
      HalfHeight : float32 }

/// The offset from an entity's feet position to its capsule body's centre (the cylinder's
/// half-height plus the top hemisphere's radius).
let capsuleOffset (collider: CapsuleCollider) : Vector3 =
    Vector3(0.0f, collider.HalfHeight + collider.Radius, 0.0f)

// An entity's physics attachment: the collider shape plus the body built from
// it, held together so a body can never exist without its collider. `None`
// means no collider.
[<Struct>]
type PhysicsAttachment<'Collider> =
    { Collider : 'Collider
      Body : Physics.BodyId }

// Specialised entities compose the base via a nested field (no struct
// inheritance in F#). Actor/Environment/Prop share the base; Waypoint/Trigger
// are standalone.

// The asset binding carried by undo commands: which model to (re)create — an
// actor id, a prop id, or `None` for an environment part — and, for parts, the
// submesh range to draw.
[<Struct>]
type AssetBinding =
    { AssetId : string option
      SubmeshIndex : int
      SubmeshCount : int }

// What the editor authors for an actor: everything a command must carry, and nothing an
// engine rebuilds.

/// How an actor's body responds to the world. `Dynamic` and `Kinematic` mirror Jolt's
/// motion types; `NoPhysics` is an actor with no body at all.
[<Struct>]
type ActorMobility =
    | Dynamic
    | Kinematic
    | NoPhysics

/// The authored physics of a placed actor. The four numeric properties only affect the
/// body built from this value; the collider shape remains the asset-derived capsule.
[<Struct>]
type ActorPhysics =
    { Mobility : ActorMobility
      Mass : float32
      Friction : float32
      Restitution : float32
      GravityFactor : float32 }

let minMass = 1.0f
let maxMass = 500.0f
let minFriction = 0.0f
let maxFriction = 2.0f
let minRestitution = 0.0f
let maxRestitution = 1.0f
let minGravityFactor = 0.0f
let maxGravityFactor = 4.0f

let dynamicPhysics =
    { Mobility = Dynamic
      Mass = 75.0f
      Friction = 0.5f
      Restitution = 0.0f
      GravityFactor = 1.0f }

let kinematicPhysics =
    { dynamicPhysics with Mobility = Kinematic }

[<Struct>]
type ActorState =
    { Base : Entity
      AssetId : string
      ShowCollider : bool
      Physics : ActorPhysics
      Shader : Surface.ActorShaderReference option }

// An actor is its authored state plus the resources derived from it. They are different
// types, so nothing recorded can hold a body or a renderer, and which half a site is
// touching is visible in the spelling: `State` is what a command records, and the two
// mutable fields beside it are what a restore rebuilds.
[<Struct>]
type Actor =
    { State : ActorState
      mutable Physics : PhysicsAttachment<CapsuleCollider> option
      mutable Renderer : ActorRender.ActorRender }

module ActorEntity =
    // Release an actor's renderer GPU buffers.
    let releaseRenderer (a: Actor) : unit = ActorRender.release a.Renderer

// A placed prop asset (`AssetId = Some id`, whole model) or an environment part
// (`AssetId = None`, the part's submesh range in the zone's environment). `Surfaces` is owned by
// standalone props and is always empty on part snapshots; a layer owns its parts' assignments.
[<Struct>]
type PropState =
    { Base : Entity
      AssetId : string option
      SubmeshIndex : int
      SubmeshCount : int
      Surfaces : Surface.Assignments
      Paints : SplatMap.PaintSet }

// A prop is its authored state plus the resources derived from it, the same split an
// actor has: a command carries the state, a restore rebuilds the rest.
[<Struct>]
type Prop =
    { State : PropState
      mutable Physics : PhysicsAttachment<MeshCollider> option
      mutable Renderer : EnvironmentRender.EnvironmentRender
      mutable Runtime : PartRuntimePose }

/// The pose consumers and physics use: the live runtime overlay when present, otherwise the authored closed pose.
let effectiveTransform (p : Prop) : Transform =
    if p.Runtime.HasPose then p.Runtime.Pose else p.State.Base.Transform

/// A Proximity layer's authored streaming thresholds (spec 118): margins beyond its world AABB and the time
/// outside the unload margin before it stops being wanted.
[<Struct>]
type LayerProximity =
    { LoadDistance : float32
      UnloadDistance : float32
      DwellSeconds : float32 }

/// A layer's authored streaming mode (spec 118): manual toggle or proximity driven.
type LayerStreaming =
    | Manual of Loaded : bool
    | Proximity of LayerProximity

/// One environment layer's independent settings (spec 114 FR-004; streaming mode spec 118;
/// composable surfaces spec 123).
[<Struct>]
type LayerSettings =
    { Visible : bool           // render, viewport selection and rendering/culling part statistics
      Collision : bool         // physics bodies exist for the layer's active parts
      Streaming : LayerStreaming   // authored residency intent: manual or proximity
      Shader : Surface.StaticAssignment // required explicit layer shader selection (spec 124)
      PartSurfaces : Surface.PartSurface array // authored assignments for this layer's parts
      PartPaints : SplatMap.PartPaint array } // placement-owned environment-part paint (spec 127)

let defaultLayerSettings : LayerSettings =
    { Visible = true; Collision = true; Streaming = Manual true; Shader = Surface.emptyStaticAssignment; PartSurfaces = [||]; PartPaints = [||] }

let defaultLayerProximity : LayerProximity =
    { LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }

/// Whether a layer's parts come from its source asset or are authored locally (spec 114 FR-005).
type LayerLink =
    | Linked
    | Editable

/// A layer's coarse runtime state (spec 114 FR-012). `Active` is the resident state and is
/// displayed as "Resident" in the editor.
type LayerState =
    | Unloaded
    | Loading
    | Active
    | Failed of Reason : string
    | Incompatible of Reason : string

/// One placement of an environment asset in a zone (spec 114). It owns its parts slot map
/// (one prop per mesh-bearing glTF node), so layer churn never touches the zone's placed-prop or
/// actor maps. `PartEpoch` scopes its part refs and is never reused within the zone.
[<Struct>]
type EnvironmentLayer =
    { Id : uint32                 // stable layer identity within the zone, never reused
      Name : string
      AssetId : string
      Placement : Transform       // translation, rotation, positive uniform scale about asset origin
      Settings : LayerSettings
      Link : LayerLink
      PartEpoch : uint32          // scopes this layer's part refs; never reused
      Parts : SlotMap<Prop>
      PartMotions : Map<string, PartMotionDefinition>
      // The source load revision the layer's parts/layout were built from (0 before materialising).
      SourceRevision : uint64
      mutable State : LayerState
      // Runtime residency intent derived from the authored streaming mode (spec 118); never authored.
      mutable Wanted : bool
      // Accumulated time outside the unload margin while wanted (spec 118); never authored.
      mutable ProximityDwellSeconds : float32 }

// A point of interest placed in a zone: where to stand (the base transform's
// position) and which way to face (its rotation). Composes the shared base entity
// — name, transform, and editor flags — like actors and props, so the editor can
// select, drag, and rotate it, but carries no renderer, collider, or asset binding.
// `Next` is the waypoint this one's chain continues at, in this zone: authored state,
// so it is carried by whichever operation records the waypoint and dies with it.
// `None` ends a chain.
[<Struct>]
type Waypoint =
    { Base : Entity
      Next : EntityRef option }

// The three cues a trigger can fork for its events (spec 121). `Fin` is the canonical
// empty/no-op cue for any event. Interactability is derived: a trigger is interactable
// exactly when `Interact` is not `Fin`; there is no separate flag.
[<Struct>]
type TriggerCues =
    { Enter : Cue.Cue
      Exit : Cue.Cue
      Interact : Cue.Cue }

let noTriggerCues : TriggerCues =
    { Enter = Cue.Fin
      Exit = Cue.Fin
      Interact = Cue.Fin }

/// Which event cue of a trigger an author or automation operation addresses.
type TriggerEvent =
    | Enter
    | Exit
    | Interact

/// Select one event cue from a trigger's cues.
let cueForEvent (event: TriggerEvent) (cues: TriggerCues) : Cue.Cue =
    match event with
    | Enter -> cues.Enter
    | Exit -> cues.Exit
    | Interact -> cues.Interact

/// Replace one event cue, preserving the others.
let withEventCue (event: TriggerEvent) (cue: Cue.Cue) (cues: TriggerCues) : TriggerCues =
    match event with
    | Enter -> { cues with Enter = cue }
    | Exit -> { cues with Exit = cue }
    | Interact -> { cues with Interact = cue }

/// A trigger is interactable exactly when its interact cue is authored (non-`Fin`).
let isTriggerInteractable (cues: TriggerCues) : bool =
    match cues.Interact with
    | Cue.Fin -> false
    | _ -> true

// A cylindrical volume that detects the player. The base transform's position is the
// centre of the cylinder's base, `Height` extends up from it, and `Radius` is its
// cross-section; the rotation exists so the volume can be aimed like any entity, but
// containment is radially symmetric and the scale is not the volume's size. Composes
// the shared base entity like actors, props and waypoints, and carries no renderer,
// collider, or asset binding. `Base.Enabled` is the trigger's disabled flag. `Cues`
// holds the authored enter, exit and interact cues forked into the screen's running
// cue on their events (spec 121); `Fin` means that event does nothing. Interactability
// is derived from a non-`Fin` interact cue.
[<Struct>]
type TriggerState =
    { Base : Entity
      Radius : float32
      Height : float32
      Prompt : string
      Cues : TriggerCues }

// A trigger is its authored shape plus its runtime occupancy flag, which is neither
// authored nor derived: it records whether an enabled trigger contained the live
// designated player on the previous play update, is recomputed in place by the trigger
// system, and is never recorded.
[<Struct>]
type Trigger =
    { State : TriggerState
      mutable Triggered : bool }
