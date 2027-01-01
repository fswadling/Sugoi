module ZoneTests

// Zone-level `EntityRef` semantics: each kind's entities live in their own slot map
// (actors, placed props, each environment layer's parts), so a ref names a specific
// slot incarnation — a deleted entity is rejected even after another reuses its
// index, and undo revives the original ref. A part ref carries its owning layer's
// `PartEpoch`, so a ref from a previous layer or layout cannot resolve against a
// same-index part in the current one.
//
// Early tests drive the slot maps directly; the layer-lifecycle tests drive the real
// `Zone.installLayer`/`removeLayer`/`reconcileLayers` through a headless asset manager
// so body teardown and slot retention are covered for real.

open Xunit
open System
open System.Collections.Generic
open System.Numerics
open Command
open Cue
open CueEngine
open Entity
open EnvironmentAsset
open TestSupport
open Gltf
open Physics
open SlotMap
open Zone

// A layer owning `parts`, installed directly (loading one needs assets).
// The part epoch scopes its part refs; tests assign it explicitly.
let private environment (epoch: uint32) (parts: SlotMap<Prop>) : EnvironmentLayer =
    { Id = epoch
      Name = "room"
      AssetId = "room"
      Placement = transformIdentity
      Settings = TestSupport.testLayerSettings
      Link = Editable
      PartEpoch = epoch
      Parts = parts
      PartMotions = Map.empty
      SourceRevision = 0UL
      State = Active
      Wanted = EnvironmentLayer.initialWanted TestSupport.testLayerSettings
      ProximityDwellSeconds = 0.0f }

let private setEnvironment (zone: Zone) (layer: EnvironmentLayer) : unit =
    zone.Layers <- [| layer |]
    zone.LayerCount <- 1
    zone.NextEpoch <- max zone.NextEpoch (max layer.Id layer.PartEpoch)

// ── Headless asset fixture ──
//
// `Zone.installLayer`/`reconcileLayers` build real Jolt bodies and per-part
// renderers, but the prop/part render path (`EnvironmentRender.create`) and the
// collider path never touch the GPU device. A hand-built manager with a zero
// `Device` therefore drives the whole lifecycle for real: only the fields the
// code reads are populated (submesh positions/indices for physics, part ranges).

// A device-free manager: safe because the prop/part paths never dereference Device.
let private headlessAssets (environments: (string * EnvironmentAsset.EnvironmentAsset) list) : Assets.AssetManager =
    managerWith [] [] environments

// A one-triangle room whose single part covers submesh 0.
let private roomAssets () : Assets.AssetManager =
    managerWith [] [] [ "room", roomAsset () ]

// Two assets with different part counts for multi-layer tests.
let private multiLayerAssets () : Assets.AssetManager =
    let partAt (name: string) (index: int) (x: float32) : EnvironmentPart =
        { environmentPart name index 1 with World = Matrix4x4.CreateTranslation(Vector3(x, 0.0f, 0.0f)) }
    managerWith [] []
        [ "room", roomAsset ()
          "twin", residentAsset "twin" [| triangleSubmesh (); triangleSubmesh () |] [| partAt "left" 0 -1.0f; partAt "right" 1 1.0f |] ]

// A device-free shared state owning `assets` (for undoable layer command tests).
let private sharedWith (assets: Assets.AssetManager) : SharedState.SharedState =
    headlessSharedWith assets

// A device-free manager carrying one whole-model prop asset (`crate`), so
// `Zone.spawnProp` can build a mesh collider + body without a GPU.
let private propAssets () : Assets.AssetManager =
    managerWith [] [ "crate", crateAsset () ] []

// The body attached to a live prop ref (spawned through the real mesh-body path).
let private propBody (zone: Zone) (ref: EntityRef) : BodyId =
    (zone.Props.Get { Index = ref.Index; Generation = ref.Generation }).Physics.Value.Body

// A device-free manager carrying one fabricated actor asset, so `Zone.spawnActor` builds a real
// capsule body without a GPU.
let private actorAssets () : Assets.AssetManager =
    managerWith [ "aiko", actorAsset "aiko" ] [] []

// The body attached to a live actor ref (spawned through the real capsule path).
let private actorBody (zone: Zone) (ref: EntityRef) : BodyId =
    (zone.Actors.Get { Index = ref.Index; Generation = ref.Generation }).Physics.Value.Body

// ── Placed prop refs (through the real remove path) ──

[<Fact>]
let ``a live prop ref resolves to its entity`` () =
    let zone = TestSupport.newZone ()
    let handle = zone.Props.Add(prop "crate")
    let ref = propRef handle.Index handle.Generation
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal("crate", (Zone.tryEntityAt zone ref).Value.Name)

[<Fact>]
let ``removing a prop makes its ref stale`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let handle = zone.Props.Add(prop "crate")
    let ref = propRef handle.Index handle.Generation

    Zone.removeProp zone world ref

    Assert.False(Zone.isAlive zone ref)
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

[<Fact>]
let ``a stale prop ref does not alias the prop that reuses its slot`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let handle = zone.Props.Add(prop "first")
    let ref = propRef handle.Index handle.Generation

    Zone.removeProp zone world ref

    // The freed index is reused, so same index but a fresh generation...
    let handle2 = zone.Props.Add(prop "second")
    Assert.Equal(handle.Index, handle2.Index)
    Assert.NotEqual(handle.Generation, handle2.Generation)

    // ...and the stale ref resolves to neither the old nor the new entity.
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))
    let ref2 = propRef handle2.Index handle2.Generation
    Assert.Equal("second", (Zone.tryEntityAt zone ref2).Value.Name)

[<Fact>]
let ``undo restores the recorded generation and redo removes it again`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let original = prop "crate"
    let handle = zone.Props.Add(original)
    let ref = propRef handle.Index handle.Generation

    Zone.removeProp zone world ref
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

    // Undo re-occupies the freed slot, restoring the generation the ref recorded.
    zone.Props.Occupy(handleOf ref, original)
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal("crate", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Equal(1u, zone.Props.Count)

    // Redo deletes it once more; the ref goes stale again.
    Zone.removeProp zone world ref
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

[<Fact>]
let ``setTransform updates a placed prop in place and keeps its ref valid`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let handle = zone.Props.Add(prop "crate")
    let ref = propRef handle.Index handle.Generation

    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    Zone.setTransform zone world ref moved

    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(moved.Position, (Zone.tryEntityAt zone ref).Value.Transform.Position)

// ── Waypoint refs ──

[<Fact>]
let ``a spawned waypoint resolves to its base entity's transform`` () =
    let zone = TestSupport.newZone ()
    let transform =
        { transformIdentity with
            Position = Vector3(4.0f, 5.0f, 6.0f)
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.5f) }
    let ref = Zone.spawnWaypoint zone { entity "start" with Transform = transform }

    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(transform, (Zone.tryEntityAt zone ref).Value.Transform)

[<Fact>]
let ``setTransform moves and rotates a waypoint in place and keeps its ref valid`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let moved =
        { transformIdentity with
            Position = Vector3(1.0f, 2.0f, 3.0f)
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f) }

    Zone.setTransform zone world ref moved

    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(moved, (Zone.tryEntityAt zone ref).Value.Transform)

[<Fact>]
let ``removing a waypoint makes its ref stale`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnWaypoint zone (entity "start")

    Zone.removeWaypoint zone ref

    Assert.False(Zone.isAlive zone ref)
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

[<Fact>]
let ``a stale waypoint ref does not alias the waypoint that reuses its slot`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnWaypoint zone (entity "first")

    Zone.removeWaypoint zone ref

    // The freed index is reused, so same index but a fresh generation...
    let ref2 = Zone.spawnWaypoint zone (entity "second")
    Assert.Equal(ref.Index, ref2.Index)
    Assert.NotEqual(ref.Generation, ref2.Generation)

    // ...and the stale ref resolves to neither the old nor the new waypoint.
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))
    Assert.Equal("second", (Zone.tryEntityAt zone ref2).Value.Name)

[<Fact>]
let ``waypoints live in their own slot map, not the prop map`` () =
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")

    Assert.Equal(EntityKind.Waypoint, ref.Kind)
    Assert.Equal(1u, zone.Waypoints.Count)
    Assert.Equal(0u, zone.Props.Count)

// ── Names ──

[<Fact>]
let ``setName renames each stored kind in place`` () =
    let zone = TestSupport.newZone ()
    let actorHandle = zone.Actors.Add(actor "hero")
    let actorRef = actorRef actorHandle.Index actorHandle.Generation
    let propHandle = zone.Props.Add(prop "crate")
    let propRef = propRef propHandle.Index propHandle.Generation
    let waypointRef = Zone.spawnWaypoint zone (entity "start")
    let parts = SlotMap<Prop>(4u)
    let partHandle = parts.Add(part "wall")
    setEnvironment zone (environment 1u parts)
    let partRef = partRef 1u partHandle.Index partHandle.Generation

    do Zone.setName zone actorRef "villain"
    do Zone.setName zone propRef "loot"
    do Zone.setName zone partRef "floor"
    do Zone.setName zone waypointRef "exit"

    Assert.Equal("villain", (Zone.tryEntityAt zone actorRef).Value.Name)
    Assert.Equal("loot", (Zone.tryEntityAt zone propRef).Value.Name)
    Assert.Equal("floor", (Zone.tryEntityAt zone partRef).Value.Name)
    Assert.Equal("exit", (Zone.tryEntityAt zone waypointRef).Value.Name)

[<Fact>]
let ``a rename leaves the transform, body, and binding untouched`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let before = (Zone.tryEntityAt zone ref).Value.Transform
    let body = propBody zone ref

    Zone.setName zone ref "loot"

    Assert.Equal("loot", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Equal(before, (Zone.tryEntityAt zone ref).Value.Transform)
    Assert.Equal<BodyId>(body, propBody zone ref)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[body])
    Assert.Equal(Some "crate", (Zone.captureProp zone ref).AssetId)
    Assert.True(Zone.isAlive zone ref)

[<Fact>]
let ``a rename addressed to a stale or unstored ref changes nothing`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnWaypoint zone (entity "start")

    Zone.removeWaypoint zone ref

    do Zone.setName zone ref "ghost"
    do Zone.setName zone { Kind = EntityKind.Environment; Index = 0u; Generation = 0u; Epoch = 0u } "ghost"
    do Zone.setName zone { Kind = EntityKind.Trigger; Index = 0u; Generation = 0u; Epoch = 0u } "ghost"

    // Nothing is resurrected and nothing is created: the freed slot stays free.
    Assert.Equal(0u, zone.Waypoints.Count)
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

[<Fact>]
let ``two entities may share a name and still resolve separately`` () =
    let zone = TestSupport.newZone ()
    let first = Zone.spawnWaypoint zone (entity "start")
    let second = Zone.spawnWaypoint zone (entity "finish")

    Zone.setName zone second "start"

    Assert.Equal("start", (Zone.tryEntityAt zone first).Value.Name)
    Assert.Equal("start", (Zone.tryEntityAt zone second).Value.Name)
    Assert.NotEqual<EntityRef>(first, second)

    // Renaming one leaves the other alone, despite the shared name.
    Zone.setName zone first "renamed"
    Assert.Equal("renamed", (Zone.tryEntityAt zone first).Value.Name)
    Assert.Equal("start", (Zone.tryEntityAt zone second).Value.Name)

[<Fact>]
let ``repeated renames add no bodies and no slots`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let body = propBody zone ref
    let bodies = zone.BodyToEntity.Count

    for i in 0 .. 99 do
        Zone.setName zone ref (sprintf "crate-%d" i)

    // A rename is a label change: no body is created or destroyed, no slot moves, and
    // no renderer is touched (so there is nothing to leak).
    Assert.Equal(bodies, zone.BodyToEntity.Count)
    Assert.Equal(1u, zone.Props.Count)
    Assert.Equal<BodyId>(body, propBody zone ref)
    Assert.Equal("crate-99", (Zone.tryEntityAt zone ref).Value.Name)

// ── Chain links ──

[<Fact>]
let ``a link resolves to its target and clears when broken`` () =
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")

    do Zone.setWaypointNext zone a (Some b)
    Assert.Equal(Some b, Zone.waypointNext zone a)
    Assert.True(Option.isNone (Zone.waypointNext zone b))

    do Zone.setWaypointNext zone a None
    Assert.True(Option.isNone (Zone.waypointNext zone a))

[<Fact>]
let ``a chain reads in the order it was linked`` () =
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let c = Zone.spawnWaypoint zone (entity "c")

    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some c)

    // Walk the links. Nothing in the app walks a chain yet, so the walk lives here.
    let rec chain (ref: EntityRef) (acc: EntityRef list) =
        match Zone.waypointNext zone ref with
        | Some next -> chain next (next :: acc)
        | None -> List.rev acc

    Assert.Equal<EntityRef list>([ b; c ], chain a [])

[<Fact>]
let ``a waypoint cannot be its own next`` () =
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    do Zone.setWaypointNext zone a (Some b)

    let mutable message = ""
    try
        Zone.setWaypointNext zone a (Some a)
    with ex ->
        message <- ex.Message

    Assert.Contains("cannot be its own next", message)
    Assert.Equal(Some b, Zone.waypointNext zone a)

[<Fact>]
let ``a link to a deleted waypoint stops the chain`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let c = Zone.spawnWaypoint zone (entity "c")
    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some c)

    Zone.removeWaypoint zone b

    // The chain stops at the link that named b; b's own link is inert, not dangling.
    Assert.True(Option.isNone (Zone.waypointNext zone a))
    Assert.True(Option.isNone (Zone.waypointNext zone b))
    Assert.True(Zone.isAlive zone c)

[<Fact>]
let ``a waypoint reusing a deleted waypoint's slot is not aliased`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let c = Zone.spawnWaypoint zone (entity "c")
    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some c)

    Zone.removeWaypoint zone b

    // The freed index is reused, so same index but a fresh generation...
    let newcomer = Zone.spawnWaypoint zone (entity "newcomer")
    Assert.Equal(b.Index, newcomer.Index)
    Assert.NotEqual(b.Generation, newcomer.Generation)

    // ...and neither stale link resolves, not even to the replacement, which ends its
    // own chain.
    Assert.True(Option.isNone (Zone.waypointNext zone a))
    Assert.True(Option.isNone (Zone.waypointNext zone newcomer))

[<Fact>]
let ``chains live with their zone`` () =
    let first = TestSupport.newZone ()
    let second = TestSupport.newZone ()
    let a = Zone.spawnWaypoint first (entity "a")
    let b = Zone.spawnWaypoint first (entity "b")
    do Zone.setWaypointNext first a (Some b)

    Assert.Equal(Some b, Zone.waypointNext first a)
    // The other zone holds no waypoints at all, so none can resolve there.
    Assert.True(Option.isNone (Zone.waypointNext second a))
    Assert.Equal(0u, second.Waypoints.Count)

// ── Triggers ──

[<Fact>]
let ``a spawned trigger resolves with the default shape and no binding`` () =
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnTrigger zone (entity "area")

    Assert.Equal(EntityKind.Trigger, ref.Kind)
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal("area", (Zone.tryEntityAt zone ref).Value.Name)
    let trigger = (Zone.tryTriggerAt zone ref).Value
    Assert.Equal(1.0f, trigger.State.Radius)
    Assert.Equal(2.0f, trigger.State.Height)
    Assert.False(isTriggerInteractable trigger.State.Cues)
    Assert.False(trigger.Triggered)

[<Fact>]
let ``tryTriggerByName finds the first live trigger with a matching name`` () =
    let zone = TestSupport.newZone ()
    let first = Zone.spawnTrigger zone (entity "area")
    let second = Zone.spawnTrigger zone (entity "area")
    let other = Zone.spawnTrigger zone (entity "hall")

    Assert.Equal<EntityRef option>(Some first, Zone.tryTriggerByName zone "area") // first match wins
    Assert.Equal<EntityRef option>(Some other, Zone.tryTriggerByName zone "hall")
    Assert.Equal<EntityRef option>(None, Zone.tryTriggerByName zone "ghost")

    // a removed trigger is no longer found; the next with that name is
    Zone.removeTrigger zone first
    Assert.Equal<EntityRef option>(Some second, Zone.tryTriggerByName zone "area")

[<Fact>]
let ``setTrigger, setName and setTransform all work on a trigger`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone ref

    do Zone.setTrigger zone ref { payload with Radius = 3.5f; Prompt = "Open"; Cues = { payload.Cues with Interact = Cue.Wait 1.0 } }
    do Zone.setName zone ref "hallway"
    do Zone.setTransform zone world ref { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }

    let updated = (Zone.tryTriggerAt zone ref).Value
    Assert.Equal(3.5f, updated.State.Radius)
    Assert.Equal("Open", updated.State.Prompt)
    Assert.True(isTriggerInteractable updated.State.Cues)
    Assert.Equal("hallway", updated.State.Base.Name)
    Assert.Equal(Vector3(1.0f, 2.0f, 3.0f), updated.State.Base.Transform.Position)
    Assert.True(Zone.isAlive zone ref)

[<Fact>]
let ``setTrigger refuses a ref of another kind`` () =
    let zone = TestSupport.newZone ()
    let waypoint = Zone.spawnWaypoint zone (entity "start")
    let payload =
        { Base = entity "area"
          Radius = 1.0f
          Height = 1.0f
          Prompt = ""
          Cues = noTriggerCues }

    let mutable message = ""
    try
        Zone.setTrigger zone waypoint payload
    with ex ->
        message <- ex.Message

    Assert.Contains("is not a trigger", message)

[<Fact>]
let ``removing a trigger makes its ref stale and a reused slot is not aliased`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let ref = Zone.spawnTrigger zone (entity "first")

    Zone.removeTrigger zone ref
    Assert.True(ValueOption.isNone (Zone.tryTriggerAt zone ref))

    // The freed index is reused, so same index but a fresh generation...
    let second = Zone.spawnTrigger zone (entity "second")
    Assert.Equal(ref.Index, second.Index)
    Assert.NotEqual(ref.Generation, second.Generation)

    // ...and the stale ref resolves to neither the old nor the new trigger.
    Assert.True(ValueOption.isNone (Zone.tryTriggerAt zone ref))
    Assert.Equal("second", (Zone.tryTriggerAt zone second).Value.State.Base.Name)

// ── Mesh-body transforms: in place on a move, rebuilt only on a scale change ──

[<Fact>]
let ``moving a prop updates its body in place instead of rebuilding`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let body = propBody zone ref

    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    Zone.setTransform zone world ref moved

    // Same body (never destroyed/rebuilt), now at the new position.
    Assert.Equal<BodyId>(body, propBody zone ref)
    let struct (position, _) = Physics.getBodyTransform world body
    Assert.Equal(moved.Position, position)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[body])
    Assert.Equal(moved.Position, (Zone.tryEntityAt zone ref).Value.Transform.Position)

[<Fact>]
let ``rotating a prop updates its body in place instead of rebuilding`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let body = propBody zone ref

    let rotated = { transformIdentity with Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f) }
    Zone.setTransform zone world ref rotated

    Assert.Equal<BodyId>(body, propBody zone ref)
    let struct (_, rotation) = Physics.getBodyTransform world body
    Assert.True(MathF.Abs(Quaternion.Dot(rotated.Rotation, rotation)) > 0.9999f, sprintf "expected %A, got %A" rotated.Rotation rotation)

[<Fact>]
let ``scaling a prop rebuilds its body to match`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let before = propBody zone ref

    // Non-uniform, so a change on any axis must still invalidate the shape.
    let scaled = { transformIdentity with Scale = Vector3(2.0f, 3.0f, 4.0f) }
    Zone.setTransform zone world ref scaled

    let after = propBody zone ref
    Assert.NotEqual<BodyId>(before, after)
    Assert.False(zone.BodyToEntity.ContainsKey(before))
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[after])
    Assert.Equal(scaled.Scale, (Zone.tryEntityAt zone ref).Value.Transform.Scale)

[<Fact>]
let ``a move, scale, move sequence keeps the body mapping consistent`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"

    // Move: same body, still one mapping.
    let moved = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    Zone.setTransform zone world ref moved
    let afterMove = propBody zone ref
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[afterMove])

    // Scale: a fresh body replaces it; the old body's mapping is gone.
    let scaled = { moved with Scale = Vector3(2.0f, 2.0f, 2.0f) }
    Zone.setTransform zone world ref scaled
    let afterScale = propBody zone ref
    Assert.NotEqual<BodyId>(afterMove, afterScale)
    Assert.False(zone.BodyToEntity.ContainsKey(afterMove))
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[afterScale])

    // Move again: the rebuilt body is updated in place.
    let movedAgain = { scaled with Position = Vector3(2.0f, 0.0f, 2.0f) }
    Zone.setTransform zone world ref movedAgain
    Assert.Equal<BodyId>(afterScale, propBody zone ref)
    Assert.Equal(1, zone.BodyToEntity.Count)

// ── Actor bodies: capsular, in place on a move, rebuilt only on a scale change (F-06) ──

[<Fact>]
let ``moving an actor updates its capsule body in place instead of rebuilding`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = actorAssets ()
    let ref = Zone.spawnActor zone world assets { Base = entity "aiko"; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None }
    let body = actorBody zone ref

    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    Zone.setTransform zone world ref moved

    // Same body (never destroyed/rebuilt), now at the new feet position plus the capsule offset.
    Assert.Equal<BodyId>(body, actorBody zone ref)
    let struct (position, _) = Physics.getBodyTransform world body
    Assert.Equal(Zone.capsuleCenter moved (Zone.capsuleCollider assets.Actors.["aiko"].Bounds), position)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[body])
    Assert.Equal(moved.Position, (Zone.tryEntityAt zone ref).Value.Transform.Position)

[<Fact>]
let ``rotating an actor updates its capsule body in place instead of rebuilding`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = actorAssets ()
    let ref = Zone.spawnActor zone world assets { Base = entity "aiko"; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None }
    let body = actorBody zone ref

    let rotated = { transformIdentity with Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f) }
    Zone.setTransform zone world ref rotated

    Assert.Equal<BodyId>(body, actorBody zone ref)
    let struct (_, rotation) = Physics.getBodyTransform world body
    Assert.True(abs (Quaternion.Dot(rotated.Rotation, rotation)) > 0.9999f, sprintf "expected %A, got %A" rotated.Rotation rotation)

[<Fact>]
let ``scaling an actor rebuilds its body to match`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = actorAssets ()
    let ref = Zone.spawnActor zone world assets { Base = entity "aiko"; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None }
    let before = actorBody zone ref

    let scaled = { transformIdentity with Scale = Vector3(2.0f, 3.0f, 4.0f) }
    Zone.setTransform zone world ref scaled

    let after = actorBody zone ref
    Assert.NotEqual<BodyId>(before, after)
    Assert.False(zone.BodyToEntity.ContainsKey before)
    Assert.Equal<EntityRef>(ref, zone.BodyToEntity.[after])
    Assert.Equal(scaled.Scale, (Zone.tryEntityAt zone ref).Value.Transform.Scale)

// ── Environment parts (their own map, scoped by epoch) ──

[<Fact>]
let ``environment parts use their own slot map, not the placed-prop map`` () =
    let zone = TestSupport.newZone ()
    let placedHandle = zone.Props.Add(prop "crate")          // index 0 in Props
    let parts = SlotMap<Prop>(8u)
    let partHandle = parts.Add(part "wall")                  // index 0 in Parts too
    setEnvironment zone (environment 1u parts)

    // The same index in two maps; both refs are live and resolve independently, so
    // an environment load can never take a placed prop's slot.
    Assert.Equal(placedHandle.Index, partHandle.Index)
    let placedRef = propRef placedHandle.Index placedHandle.Generation
    let wallRef = partRef 1u partHandle.Index partHandle.Generation
    Assert.True(Zone.isAlive zone placedRef)
    Assert.True(Zone.isAlive zone wallRef)
    Assert.Equal("crate", (Zone.tryEntityAt zone placedRef).Value.Name)
    Assert.Equal("wall", (Zone.tryEntityAt zone wallRef).Value.Name)

[<Fact>]
let ``a part ref from one environment does not resolve in another`` () =
    let zone = TestSupport.newZone ()
    let partsA = SlotMap<Prop>(8u)
    let handleA = partsA.Add(part "wall-a")
    setEnvironment zone (environment 1u partsA)
    let refA = partRef 1u handleA.Index handleA.Generation

    // Swap in a different environment whose part occupies the same index with the
    // same slot generation. The ref from the first must not alias it.
    let partsB = SlotMap<Prop>(8u)
    let handleB = partsB.Add(part "wall-b")
    setEnvironment zone (environment 2u partsB)
    Assert.Equal(handleA.Index, handleB.Index)
    Assert.Equal(handleA.Generation, handleB.Generation)

    Assert.False(Zone.isAlive zone refA)
    Assert.True(Option.isNone (Zone.tryEntityAt zone refA))
    let refB = partRef 2u handleB.Index handleB.Generation
    Assert.Equal("wall-b", (Zone.tryEntityAt zone refB).Value.Name)

[<Fact>]
let ``a part ref is not alive when no environment is loaded`` () =
    let zone = TestSupport.newZone ()
    let ref = partRef 1u 0u 0u
    Assert.False(Zone.isAlive zone ref)
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))

[<Fact>]
let ``removing a part frees its slot without disturbing placed props`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let placedHandle = zone.Props.Add(prop "placed")
    let parts = SlotMap<Prop>(8u)
    let partHandle = parts.Add(part "wall")
    setEnvironment zone (environment 1u parts)
    let wallRef = partRef 1u partHandle.Index partHandle.Generation

    Zone.removePart zone world wallRef

    Assert.False(Zone.isAlive zone wallRef)
    // The placed prop and its map are untouched.
    let placedRef = propRef placedHandle.Index placedHandle.Generation
    Assert.True(Zone.isAlive zone placedRef)
    Assert.Equal(1u, zone.Props.Count)

[<Fact>]
let ``removing a foreign part ref leaves the owning layer's part intact`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let partsA = SlotMap<Prop>(8u)
    let handleA = partsA.Add(part "wall-a")
    setEnvironment zone (environment 1u partsA)
    let refA = partRef 1u handleA.Index handleA.Generation

    let partsB = SlotMap<Prop>(8u)
    let handleB = partsB.Add(part "wall-b")
    setEnvironment zone (environment 2u partsB)
    let refB = partRef 2u handleB.Index handleB.Generation

    // A ref naming environment A is a no-op while B is loaded, even though B has a
    // live part at the same index/generation.
    Zone.removePart zone world refA

    Assert.True(Zone.isAlive zone refB)
    Assert.Equal(1u, partsB.Count)

[<Fact>]
let ``setTransform updates an environment part in place`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let parts = SlotMap<Prop>(8u)
    let handle = parts.Add(part "wall")
    setEnvironment zone (environment 1u parts)
    let ref = partRef 1u handle.Index handle.Generation

    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    Zone.setTransform zone world ref moved

    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(moved.Position, (Zone.tryEntityAt zone ref).Value.Transform.Position)

[<Fact>]
let ``a captured part carries its submesh range`` () =
    let zone = TestSupport.newZone ()
    let parts = SlotMap<Prop>(8u)
    let wall = part "wall"
    let handle = parts.Add({ wall with State.SubmeshIndex = 2; State.SubmeshCount = 3 })
    setEnvironment zone (environment 1u parts)
    let ref = partRef 1u handle.Index handle.Generation

    let record = Zone.capturePart zone ref

    Assert.Equal(None, record.AssetId)
    Assert.Equal(2, record.SubmeshIndex)
    Assert.Equal(3, record.SubmeshCount)

// ── Actor refs (slot map, to avoid the renderer release) ──

[<Fact>]
let ``a stale actor ref does not alias the actor that reuses its slot`` () =
    let zone = TestSupport.newZone ()
    let handle = zone.Actors.Add(actor "first")
    let ref = actorRef handle.Index handle.Generation

    zone.Actors.Free(handle)

    let handle2 = zone.Actors.Add(actor "second")
    Assert.Equal(handle.Index, handle2.Index)
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))
    let ref2 = actorRef handle2.Index handle2.Generation
    Assert.Equal("second", (Zone.tryEntityAt zone ref2).Value.Name)

// ── Environment lifecycle (headless assets, real bodies) ──

[<Fact>]
let ``installing a linked layer attaches a body per part mapped to its part ref`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value

    Assert.Equal(1u, layer.Parts.Count)
    Assert.True((layer.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    let body = (layer.Parts.Get { Index = 0u; Generation = 0u }).Physics.Value.Body
    Assert.True(zone.BodyToEntity.ContainsKey(body))
    Assert.Equal<EntityRef>(partRef layer.PartEpoch 0u 0u, zone.BodyToEntity.[body])

[<Fact>]
let ``two layers keep independent parts and epochs`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "room" "second"
    let first = (Zone.tryLayer zone firstId).Value
    let second = (Zone.tryLayer zone secondId).Value
    Assert.NotEqual<uint32>(first.Id, second.Id)
    Assert.NotEqual<uint32>(first.PartEpoch, second.PartEpoch)
    let firstRef = partRef first.PartEpoch 0u 0u
    let secondRef = partRef second.PartEpoch 0u 0u
    Assert.True(Zone.isAlive zone firstRef)
    Assert.True(Zone.isAlive zone secondRef)
    Assert.Equal(first.Id, (Zone.tryLayerForPart zone firstRef).Value.Id)
    Assert.Equal(second.Id, (Zone.tryLayerForPart zone secondRef).Value.Id)
    Assert.Equal("wall", (Zone.tryEntityAt zone firstRef).Value.Name)

[<Fact>]
let ``removing a layer tears down only its own bodies and keeps the other layer`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "room" "second"
    let first = (Zone.tryLayer zone firstId).Value
    let second = (Zone.tryLayer zone secondId).Value
    let firstRef = partRef first.PartEpoch 0u 0u
    let secondRef = partRef second.PartEpoch 0u 0u
    let removed = Zone.removeLayer zone world firstId
    Assert.True(Option.isSome removed)
    Assert.False(Zone.isAlive zone firstRef)
    Assert.True(Zone.isAlive zone secondRef)
    Assert.Equal(1, zone.LayerCount)
    Assert.Equal(second.Id, zone.Layers.[0].Id)
    // re-adding the recorded layer restores identity and its part ref
    do Zone.installLayer zone world assets removed.Value
    Assert.True(Zone.isAlive zone firstRef)
    Assert.Equal(2, zone.LayerCount)

[<Fact>]
let ``a part transform is inert for a stale layer epoch`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let first = (Zone.tryLayer zone firstId).Value
    let firstRef = partRef first.PartEpoch 0u 0u
    let secondId = installLinked zone world assets "room" "second"
    let second = (Zone.tryLayer zone secondId).Value

    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    Zone.setTransform zone world firstRef moved
    // firstRef still belongs to first layer (both remain live), so it edits first only
    Assert.Equal(moved.Position, ((Zone.tryLayer zone firstId).Value.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform.Position)
    Assert.Equal(Vector3.Zero, ((Zone.tryLayer zone secondId).Value.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform.Position)
    do Zone.removeLayer zone world firstId |> ignore
    Assert.False(Zone.isAlive zone firstRef)
    Assert.True(Zone.isAlive zone (partRef second.PartEpoch 0u 0u))

[<Fact>]
let ``install and remove preserve layer identity and part refs across undo`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layer = Zone.createLayer zone "room" "room"
    do Zone.installLayer zone world assets layer
    let installed = (Zone.tryLayer zone layer.Id).Value
    let reference = partRef installed.PartEpoch 0u 0u
    Assert.True(Zone.isAlive zone reference)
    let removed = Zone.removeLayer zone world layer.Id
    Assert.True(Option.isSome removed)
    Assert.Equal(0, zone.LayerCount)
    Assert.False(Zone.isAlive zone reference)
    do Zone.installLayer zone world assets removed.Value
    Assert.True(Zone.isAlive zone reference)
    Assert.Equal(layer.Id, zone.Layers.[0].Id)

// ── Multiple layers, placement, settings and capture (spec 114 US1/US3) ──

[<Fact>]
let ``multiple layers keep authored order mixed assets and independent part maps`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "twin" "second"
    let thirdId = installLinked zone world assets "room" "third"

    Assert.Equal(3, zone.LayerCount)
    Assert.Equal<string list>([ "first"; "second"; "third" ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Name ])
    Assert.Equal<string list>([ "room"; "twin"; "room" ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].AssetId ])
    Assert.Equal([ 1u; 2u; 1u ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Parts.Count ])
    let maps = [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Parts ]
    Assert.False(obj.ReferenceEquals(maps.[0], maps.[2]))
    Assert.Equal(512u, maps.[0].Capacity)
    Assert.NotEqual<uint32>(zone.Layers.[0].Id, zone.Layers.[1].Id)
    Assert.NotEqual<uint32>(zone.Layers.[1].Id, zone.Layers.[2].Id)
    Assert.NotEqual<uint32>(zone.Layers.[0].PartEpoch, zone.Layers.[1].PartEpoch)
    Assert.NotEqual<uint32>(zone.Layers.[1].PartEpoch, zone.Layers.[2].PartEpoch)
    let firstRef = partRef zone.Layers.[0].PartEpoch 0u 0u
    let secondRef = partRef zone.Layers.[1].PartEpoch 1u 0u
    let thirdRef = partRef zone.Layers.[2].PartEpoch 0u 0u
    Assert.Equal((Zone.tryLayerForPart zone firstRef).Value.Id, firstId)
    Assert.Equal((Zone.tryLayerForPart zone secondRef).Value.Id, secondId)
    Assert.Equal((Zone.tryLayerForPart zone thirdRef).Value.Id, thirdId)
    Assert.Equal("left", (Zone.tryEntityAt zone (partRef zone.Layers.[1].PartEpoch 0u 0u)).Value.Name)
    Assert.Equal("right", (Zone.tryEntityAt zone secondRef).Value.Name)

[<Fact>]
let ``createLayer allocates fresh ids and epochs without adding the layer`` () =
    let zone = TestSupport.newZone ()
    let first = Zone.createLayer zone "room" "one"
    let second = Zone.createLayer zone "room" "two"
    Assert.Equal(0, zone.LayerCount)
    Assert.NotEqual<uint32>(first.Id, second.Id)
    Assert.NotEqual<uint32>(first.PartEpoch, second.PartEpoch)
    Assert.Equal(second.Id, second.PartEpoch)
    Assert.Equal(second.Id, zone.NextEpoch)
    Assert.Equal(Linked, first.Link)
    Assert.Equal(Entity.defaultLayerSettings, first.Settings)
    Assert.Equal(transformIdentity, first.Placement)

[<Fact>]
let ``layer placement moves only that layer's bodies and rejects invalid scales`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "twin" "second"
    let firstLayer = (Zone.tryLayer zone firstId).Value
    let secondLayer = (Zone.tryLayer zone secondId).Value
    let firstBody = (firstLayer.Parts.Get { Index = 0u; Generation = 0u }).Physics.Value.Body
    let secondBody = (secondLayer.Parts.Get { Index = 0u; Generation = 0u }).Physics.Value.Body
    let beforeInvalid = firstLayer.Placement

    Assert.Throws<InvalidOperationException>(fun () ->
        Zone.setLayerPlacement zone world assets firstId { transformIdentity with Scale = Vector3(1.0f, 2.0f, 1.0f) }) |> ignore
    Assert.Equal(beforeInvalid, (Zone.tryLayer zone firstId).Value.Placement)
    let struct (beforePos, _) = Physics.getBodyTransform world firstBody
    Assert.Equal(0.0f, beforePos.X)

    let moved = { Position = Vector3(10.0f, 0.0f, 0.0f); Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    do Zone.setLayerPlacement zone world assets firstId moved
    let rebuiltFirst = (Zone.tryLayer zone firstId).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.Value.Body
    let struct (firstPos, _) = Physics.getBodyTransform world rebuiltFirst
    let struct (secondPos, _) = Physics.getBodyTransform world secondBody
    assertVec3 0.001f moved.Position firstPos
    let secondLocal = (secondLayer.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform.Position
    assertVec3 0.001f secondLocal secondPos
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(3, zone.BodyToEntity.Count)
    Assert.Equal(moved, (Zone.tryLayer zone firstId).Value.Placement)
    Assert.Equal(transformIdentity, (Zone.tryLayer zone secondId).Value.Placement)

[<Fact>]
let ``collision toggling creates and destroys only that layer's bodies while visibility survives`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "twin" "second"
    let first = (Zone.tryLayer zone firstId).Value
    let firstRef = partRef first.PartEpoch 0u 0u
    Assert.Equal(3, zone.BodyToEntity.Count)

    let off = { TestSupport.testLayerSettings with Collision = false }
    do Zone.setLayerSettings zone world assets firstId off
    Assert.Equal(1u, (Zone.tryLayer zone firstId).Value.Parts.Count)
    Assert.True((Zone.tryLayer zone firstId).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.IsNone)
    Assert.Equal(2, zone.BodyToEntity.Count)
    Assert.Equal(2u, zone.Layers.[1].Parts.Count)

    let hidden = { TestSupport.testLayerSettings with Visible = false }
    do Zone.setLayerSettings zone world assets firstId hidden
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(hidden, (Zone.tryLayer zone firstId).Value.Settings)

    do Zone.setLayerSettings zone world assets firstId TestSupport.testLayerSettings
    Assert.True((Zone.tryLayer zone firstId).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.IsSome)
    Assert.True(Zone.isAlive zone firstRef)
    Assert.Equal(3, zone.BodyToEntity.Count)

[<Fact>]
let ``removing the last layer leaves standalone entities and the zone's light and sky usable`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = managerWith [ "aiko", actorAsset "aiko" ] [ "crate", crateAsset () ] [ "room", roomAsset () ]
    let layerId = installLinked zone world assets "room" "room"
    let propsBefore = Zone.spawnProp zone world assets (entity "crate") "crate"
    let actorBefore = Zone.spawnActor zone world assets { Base = entity "hero"; AssetId = "aiko"; ShowCollider = false; Physics = kinematicPhysics; Shader = None }
    let waypointBefore = Zone.spawnWaypoint zone (entity "wp")
    let triggerBefore = Zone.spawnTrigger zone (entity "area")
    zone.Light <- { zone.Light with Pitch = 60.0f }
    zone.Skydome <- { zone.Skydome with Mode = Skydome.Disabled }
    let lightBefore = zone.Light
    let skyBefore = zone.Skydome

    do Zone.removeLayer zone world layerId |> ignore
    Assert.Equal(0, zone.LayerCount)
    Assert.Equal(2, zone.BodyToEntity.Count) // prop + actor bodies survive
    Assert.True(Zone.isAlive zone propsBefore)
    Assert.True(Zone.isAlive zone actorBefore)
    Assert.True(Zone.isAlive zone waypointBefore)
    Assert.True(Zone.isAlive zone triggerBefore)
    Assert.Equal(lightBefore, zone.Light)
    Assert.Equal(skyBefore, zone.Skydome)
    Assert.Equal("crate", (Zone.tryEntityAt zone propsBefore).Value.Name)

[<Fact>]
let ``captureZone and occupyZone restore layer order ids epochs placements settings and parts`` () =
    let source = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    do installLinked source world assets "room" "first" |> ignore
    let secondId = installLinked source world assets "twin" "second"
    let placed = { transformIdentity with Position = Vector3(3.0f, 4.0f, 5.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    do Zone.setLayerPlacement source world assets secondId placed
    let settings = { TestSupport.testLayerSettings with Visible = false }
    do Zone.setLayerSettings source world assets secondId settings
    let second = (Zone.tryLayer source secondId).Value
    let secondRef = partRef second.PartEpoch 0u 0u
    do Zone.setName source secondRef "renamed-left"
    let taken = Zone.captureZone source

    let target = TestSupport.newZone ()
    do Zone.occupyZone target world assets taken
    Assert.Equal(2, target.LayerCount)
    Assert.Equal<string list>([ "first"; "second" ], [ for i in 0 .. target.LayerCount - 1 -> target.Layers.[i].Name ])
    Assert.Equal(source.Layers.[0].Id, target.Layers.[0].Id)
    Assert.Equal(source.Layers.[1].Id, target.Layers.[1].Id)
    Assert.Equal(source.Layers.[0].PartEpoch, target.Layers.[0].PartEpoch)
    Assert.Equal(source.Layers.[1].PartEpoch, target.Layers.[1].PartEpoch)
    Assert.Equal(placed, target.Layers.[1].Placement)
    Assert.Equal(settings, target.Layers.[1].Settings)
    Assert.Equal(2u, target.Layers.[1].Parts.Count)
    Assert.Equal("renamed-left", (Zone.tryEntityAt target secondRef).Value.Name)
    Assert.True(Zone.isAlive target (partRef source.Layers.[0].PartEpoch 0u 0u))
    Assert.True((target.Layers.[1].Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)

[<Fact>]
let ``a linked layer template keeps placement and settings but omits its parts`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let placed = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    do Zone.setLayerPlacement zone world assets layerId placed
    let settings = { TestSupport.testLayerSettings with Collision = false }
    do Zone.setLayerSettings zone world assets layerId settings
    let template = ZoneTemplate.layerTemplateOf (Zone.tryLayer zone layerId).Value
    Assert.Equal("room", template.AssetId)
    Assert.Equal("room", template.Name)
    Assert.Equal(placed, template.Placement)
    Assert.Equal(settings, template.Settings)
    Assert.Equal(Linked, template.Link)
    Assert.Empty(template.Parts)

[<Fact>]
let ``making an active linked layer editable keeps its parts and undo restores the link`` () =
    let zone = TestSupport.newZone ()
    let assets = roomAssets ()
    let shared = sharedWith assets
    let mutable state = stateWithZone zone
    let world = state.Physics
    let layerId = installLinked zone world assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    let partRefValue = partRef layer.PartEpoch 0u 0u

    do Undo.apply shared &state (LayerLinkSet (GameplayState.startZone, layerId, Linked, Editable))
    let editable = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Editable, editable.Link)
    Assert.Equal(1u, editable.Parts.Count)
    Assert.True(Zone.isAlive zone partRefValue)

    do Undo.undo shared &state (LayerLinkSet (GameplayState.startZone, layerId, Linked, Editable))
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Linked, restored.Link)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.True(Zone.isAlive zone partRefValue)

[<Fact>]
let ``an editable layer with a missing part lookup becomes incompatible without resources and emits one diagnostic`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let liveId = installLinked zone world assets "room" "live"
    let baseLayer = Zone.createLayer zone "room" "edited"
    let parts = SlotMap<Prop>(4u)
    let ghost = { part "ghost" with State = { (part "ghost").State with SubmeshIndex = 5; SubmeshCount = 1 } }
    do parts.Add ghost |> ignore
    let editable = { baseLayer with Link = Editable; Parts = parts }
    let before = Diagnostics.errorCount()
    try
        do Zone.installLayerNamed "start" zone world assets editable
        let stored = (Zone.tryLayer zone editable.Id).Value
        match stored.State with
        | Incompatible reason ->
            Assert.Contains("ghost", reason)
            Assert.Contains("room", reason)
        | other -> Assert.Fail(sprintf "expected Incompatible, got %A" other)
        Assert.Equal(1u, stored.Parts.Count)
        let ghostValue = stored.Parts.Get { Index = 0u; Generation = 0u }
        Assert.True(ghostValue.Physics.IsNone)
        Assert.Equal(Active, (Zone.tryLayer zone liveId).Value.State)
        Assert.Equal(before + 1, Diagnostics.errorCount())
        let message = Diagnostics.lastMessage()
        Assert.Contains("start", message)
        Assert.Contains("edited", message)
        Assert.Contains("room", message)
        Assert.Contains("ghost", message)
    finally
        Diagnostics.clear ()

[<Fact>]
let ``reset to source rebuilds the source layout at the same placement bumps the epoch and undo restores the old arrangement`` () =
    let zone = TestSupport.newZone ()
    let assets = roomAssets ()
    let shared = sharedWith assets
    let mutable state = stateWithZone zone
    let world = state.Physics
    let baseLayer = Zone.createLayer zone "room" "edited"
    let parts = SlotMap<Prop>(4u)
    let ghost = { part "ghost" with State = { (part "ghost").State with SubmeshIndex = 5; SubmeshCount = 1 } }
    do parts.Add ghost |> ignore
    let placements = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }
    let settings = TestSupport.testLayerSettings
    let editable = { baseLayer with Link = Editable; Parts = parts; Placement = placements; Settings = settings }
    do Zone.installLayerNamed "start" zone world assets editable
    let before = (Zone.tryLayer zone editable.Id).Value
    let oldRef = partRef before.PartEpoch 0u 0u
    Assert.True(Zone.isAlive zone oldRef)

    do Selection.resetLayer shared &state editable.Id
    let reset = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(before.Id, reset.Id)
    Assert.NotEqual<uint32>(before.PartEpoch, reset.PartEpoch)
    Assert.Equal(placements, reset.Placement)
    Assert.Equal(settings, reset.Settings)
    Assert.Equal(Editable, reset.Link)
    Assert.Equal(1u, reset.Parts.Count)
    Assert.Equal(Active, reset.State)
    Assert.Equal("wall", (Zone.tryEntityAt zone (partRef reset.PartEpoch 0u 0u)).Value.Name)
    Assert.False(Zone.isAlive zone oldRef)

    do Undo.undoHistory shared &state
    let undone = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(before.PartEpoch, undone.PartEpoch)
    Assert.Equal(1u, undone.Parts.Count)
    Assert.True(Zone.isAlive zone oldRef)
    match undone.State with
    | Incompatible _ -> ()
    | other -> Assert.Fail(sprintf "expected the incompatible arrangement back, got %A" other)

    do Undo.redoHistory shared &state
    let redone = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(reset.PartEpoch, redone.PartEpoch)
    Assert.Equal(Active, redone.State)
    Assert.False(Zone.isAlive zone oldRef)

[<Fact>]
let ``an editable layer whose parts were all deleted stays empty and active`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layer = Zone.createLayer zone "room" "empty"
    let editable = { layer with Link = Editable; Parts = SlotMap<Prop>(4u) }
    do Zone.installLayerNamed "start" zone world assets editable
    let stored = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(Active, stored.State)
    Assert.Equal(0u, stored.Parts.Count)
    Assert.Empty((ZoneTemplate.layerTemplateOf stored).Parts)

// ── Linked vs editable materialisation ──

[<Fact>]
let ``a linked layer materialises the asset's parts`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(1u, layer.Parts.Count)
    Assert.True(Zone.isAlive zone (partRef layer.PartEpoch 0u 0u))

[<Fact>]
let ``an editable layer's parts are never filled from the asset`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layer = Zone.createLayer zone "room" "room"
    let editable = { layer with Link = Editable; Parts = SlotMap<Prop>(4u) }
    do Zone.installLayer zone world assets editable
    let stored = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(0u, stored.Parts.Count)
    Assert.Equal(Editable, stored.Link)

// ── Recorded state: what a command carries ──

[<Fact>]
let ``a capture is a snapshot of the authored value, not a handle to the live entity`` () =
    // SC-001, behaviourally: reading the authored state leaves the live resources in place, and a
    // later edit to the live entity does not reach the recorded value.
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"

    let recorded = Zone.captureProp zone ref
    Assert.True((zone.Props.Get(handleOf ref)).Physics.IsSome) // capturing detached nothing

    let moved = { recorded.Base.Transform with Position = Vector3(1.0f, 2.0f, 3.0f) }
    do Zone.setTransform zone world ref moved
    Assert.Equal(recorded, Zone.captureProp zone ref |> fun now -> { now with Base = { now.Base with Transform = recorded.Base.Transform } })
    Assert.NotEqual(recorded.Base.Transform, (Zone.captureProp zone ref).Base.Transform)

[<Fact>]
let ``a captured prop carries its authored fields and no body`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"

    // Live, the prop has a body. What a command records is the authored value, a type that
    // cannot hold one: the body and renderer are the restore's to rebuild.
    Assert.True(Option.isSome (zone.Props.Get(handleOf ref)).Physics)
    let captured = Zone.captureProp zone ref
    Assert.Equal(Some "crate", captured.AssetId)
    Assert.Equal("crate", captured.Base.Name)

[<Fact>]
let ``a captured trigger carries its shape and never its runtime flag`` () =
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone ref
    do Zone.setTrigger zone ref { payload with Radius = 4.0f; Prompt = "Open"; Cues = { payload.Cues with Interact = Cue.Wait 1.0 } }
    // The flag is the trigger system's; nothing authors it through a command, so it is set
    // here straight on the slot.
    let slot = &zone.Triggers.Get(handleOf ref)
    slot.Triggered <- true

    let captured = Zone.captureTrigger zone ref

    Assert.Equal(4.0f, captured.Radius)
    Assert.Equal("Open", captured.Prompt)
    Assert.True(isTriggerInteractable captured.Cues)
    // Recording reads the authored value, so the runtime flag is left exactly where it was.
    Assert.True(slot.Triggered)

[<Fact>]
let ``a captured waypoint carries its link`` () =
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    do Zone.setWaypointNext zone b (Some a)

    // The link is authored state, so the record carries it - and a fresh waypoint's
    // absence of one is carried just as faithfully.
    Assert.Equal(Some a, (Zone.captureWaypoint zone b).Next)
    Assert.True(Option.isNone (Zone.captureWaypoint zone a).Next)

[<Fact>]
let ``delete and undo restore a prop exactly`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let live = (zone.Props.Get(handleOf ref)).State
    let recorded = Zone.captureProp zone ref

    // Recording is a read: what a command carries is the live authored value, whole.
    Assert.Equal(live, recorded)

    let cmd = PropDelete (GameplayState.startZone, ref, recorded)

    do apply zone world assets cmd
    Assert.False(Zone.isAlive zone ref)

    do Command.undo zone world assets cmd
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(live, (zone.Props.Get(handleOf ref)).State)
    Assert.Equal("crate", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Equal(Some "crate", (zone.Props.Get(handleOf ref)).State.AssetId)
    // The body is rebuilt rather than reused: the recorded one was destroyed.
    Assert.True(Option.isSome (zone.Props.Get(handleOf ref)).Physics)

    do Command.apply zone world assets cmd
    Assert.False(Zone.isAlive zone ref)

[<Fact>]
let ``delete and undo restore an environment part exactly`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    let ref = partRef layer.PartEpoch 0u 0u
    let live = (layer.Parts.Get(handleOf ref)).State
    let recorded = Zone.capturePart zone ref
    Assert.Equal(live, recorded)

    let cmd = PartDelete (GameplayState.startZone, ref, recorded, None, None)

    do apply zone world assets cmd
    Assert.False(Zone.isAlive zone ref)

    do Command.undo zone world assets cmd
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(live, (layer.Parts.Get(handleOf ref)).State)
    Assert.Equal("wall", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.True(Option.isSome (layer.Parts.Get(handleOf ref)).Physics)

[<Fact>]
let ``delete and undo restore a trigger exactly, without its runtime flag`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone ref
    do Zone.setTrigger zone ref
        { payload with
            Radius = 2.5f
            Height = 3.0f
            Prompt = "Open"
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    let live = (zone.Triggers.Get(handleOf ref)).State
    let recorded = Zone.captureTrigger zone ref
    Assert.Equal(live, recorded)
    Assert.Equal("Wait 1", describe live.Cues.Enter)
    Assert.Equal("Print(exit)", describe live.Cues.Exit)
    Assert.Equal("Wait 2", describe live.Cues.Interact)

    let cmd = TriggerDelete (GameplayState.startZone, ref, recorded)

    do apply zone world assets cmd
    Assert.False(Zone.isAlive zone ref)

    do Command.undo zone world assets cmd
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal(live, (zone.Triggers.Get(handleOf ref)).State)
    Assert.Equal("Wait 1", describe (zone.Triggers.Get(handleOf ref)).State.Cues.Enter)
    Assert.Equal("Print(exit)", describe (zone.Triggers.Get(handleOf ref)).State.Cues.Exit)
    Assert.Equal("Wait 2", describe (zone.Triggers.Get(handleOf ref)).State.Cues.Interact)
    // The runtime flag is the trigger system's to recompute, never a restore's to put back.
    Assert.False((zone.Triggers.Get(handleOf ref)).Triggered)

[<Fact>]
let ``repeated delete and undo cycles leave no body behind`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let ref = Zone.spawnProp zone world assets (entity "crate") "crate"
    let baseline = zone.BodyToEntity.Count

    for _ in 1 .. 50 do
        let cmd = PropDelete (GameplayState.startZone, ref, Zone.captureProp zone ref)
        do apply zone world assets cmd
        // Undo rebuilds the body. A leaked one would still be attached to the world and
        // would keep its entry in the body map.
        do Command.undo zone world assets cmd

    Assert.Equal(baseline, zone.BodyToEntity.Count)
    Assert.Equal(1u, zone.Props.Count)
    Assert.True(Zone.isAlive zone ref)

// ── A registered zone, loaded back (spec 034) ──
//
// The record of an environment is taken from the live parts map and loaded through the same path an
// asset takes, so these assert the claim the registry rests on: what a registration records is enough
// to put the zone back.

// A three-part hall, so a record can be taken after one part has moved, one has been renamed, one has
// been deleted and one has been duplicated — the arrangements a registration exists to keep.
let private hallAssets () : Assets.AssetManager =
    let partAt (name: string) (index: int) (x: float32) : EnvironmentPart =
        { environmentPart name index 1 with World = Matrix4x4.CreateTranslation(Vector3(x, 0.0f, 0.0f)) }
    managerWith [] []
        [ "hall",
          residentAsset "hall" [| triangleSubmesh (); triangleSubmesh (); triangleSubmesh () |] [| partAt "north" 0 0.0f; partAt "east" 1 1.0f; partAt "south" 2 2.0f |] ]

[<Fact>]
let ``an editable layer template captures moves, renames, deletions and duplicates`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = hallAssets ()
    let layerId = installLinked zone world assets "hall" "hall"
    do Zone.setLayerLink zone world layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(3u, layer.Parts.Count)
    let north = partRef layer.PartEpoch 0u 0u
    let east = partRef layer.PartEpoch 1u 0u
    let south = partRef layer.PartEpoch 2u 0u
    do Zone.setTransform zone world north { transformIdentity with Position = Vector3(5.0f, 0.0f, 0.0f) }
    do Zone.setName zone east "east wing"
    do apply zone world assets (PartDelete (GameplayState.startZone, south, Zone.capturePart zone south, None, None))
    let source = (layer.Parts.Get(handleOf north)).State
    let binding : AssetBinding = { AssetId = source.AssetId; SubmeshIndex = source.SubmeshIndex; SubmeshCount = source.SubmeshCount }
    let copied = { entity "north copy" with Transform = { transformIdentity with Position = Vector3(9.0f, 0.0f, 0.0f) } }
    do Zone.spawnPartBinding zone world assets layer.PartEpoch copied binding |> ignore
    let captured = (Zone.tryLayer zone layerId).Value
    Assert.Equal(3u, captured.Parts.Count)
    let template = ZoneTemplate.layerTemplateOf captured
    Assert.Equal("hall", template.AssetId)
    Assert.Equal("hall", template.Name)
    Assert.Equal(3, template.Parts.Length)
    Assert.Equal<string list>(
        [ "east wing"; "north"; "north copy" ],
        template.Parts |> Array.map (fun (part: PropState) -> part.Base.Name) |> Array.toList |> List.sort)
    let northPart : PropState = Array.find (fun p -> p.Base.Name = "north") template.Parts
    Assert.Equal(Vector3(5.0f, 0.0f, 0.0f), northPart.Base.Transform.Position)
    let copy : PropState = Array.find (fun p -> p.Base.Name = "north copy") template.Parts
    Assert.Equal(Vector3(9.0f, 0.0f, 0.0f), copy.Base.Transform.Position)
    Assert.Equal(northPart.SubmeshIndex, copy.SubmeshIndex)
    Assert.Equal(northPart.SubmeshCount, copy.SubmeshCount)
    Assert.DoesNotContain("south", template.Parts |> Array.map (fun part -> part.Base.Name))

    // Reinstall the template into a fresh zone as an editable layer; it comes back live with bodies.
    let fresh = TestSupport.newZone ()
    let baseLayer = Zone.createLayer fresh template.AssetId template.Name
    let reinstatedLayer =
        { baseLayer with
            Placement = template.Placement
            Settings = template.Settings
            Link = template.Link
            Parts = ZoneTemplate.layerPartsFromTemplate template.Parts }
    do Zone.installLayer fresh world assets reinstatedLayer
    let reinstated = (Zone.tryLayer fresh reinstatedLayer.Id).Value
    Assert.Equal(3u, reinstated.Parts.Count)
    for i in 0 .. template.Parts.Length - 1 do
        let handle : Handle = { Index = uint32 i; Generation = 0u }
        Assert.True((reinstated.Parts.Get handle).Physics.IsSome)
        Assert.True(Zone.isAlive fresh (partRef reinstated.PartEpoch handle.Index handle.Generation))

// ── What a record takes from a zone's props (spec 035) ──

let private hallAndCrateAssets () : Assets.AssetManager =
    { hallAssets () with Props = (propAssets ()).Props }

[<Fact>]
let ``a record carries the zone's props as the author left them`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = hallAndCrateAssets ()
    do installLinked zone world assets "hall" "hall" |> ignore
    let lectern = Zone.spawnProp zone world assets (entity "lectern") "crate"
    let books = Zone.spawnProp zone world assets (entity "books") "crate"
    let chair = Zone.spawnProp zone world assets (entity "chair") "crate"
    do Zone.setTransform zone world lectern { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    do Zone.setName zone books "book stack"
    do apply zone world assets (PropDelete (GameplayState.startZone, chair, Zone.captureProp zone chair))
    do Zone.spawnPropBinding zone world assets (entity "lectern copy") { AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 0 } |> ignore
    let props = Zone.captureProps zone |> Array.map snd
    Assert.Equal(3, props.Length)
    Assert.Equal<string list>(
        [ "book stack"; "lectern"; "lectern copy" ],
        props |> Array.map (fun (prop: PropState) -> prop.Base.Name) |> Array.toList |> List.sort)
    let carried : PropState = Array.find (fun p -> p.Base.Name = "lectern") props
    Assert.Equal(Vector3(1.0f, 2.0f, 3.0f), carried.Base.Transform.Position)
    for prop in props do Assert.True(prop.AssetId.IsSome)
    let layer = (Zone.tryLayer zone zone.Layers.[0].Id).Value
    let template = ZoneTemplate.layerTemplateOf layer
    for part in template.Parts do Assert.True(part.AssetId.IsNone)

[<Fact>]
let ``capturing a zone is a copy, and a zone with no props is a complete entry`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = hallAndCrateAssets ()
    do installLinked zone world assets "hall" "hall" |> ignore
    let crate = Zone.spawnProp zone world assets (entity "crate") "crate"
    let taken = Zone.captureZone zone
    Assert.Equal(1, taken.Props.Length)
    do Zone.setName zone crate "crate moved on"
    Assert.Equal(1, taken.Props.Length)
    Assert.Equal("crate", (snd taken.Props.[0]).Base.Name)
    let bare = TestSupport.newZone ()
    do installLinked bare world assets "hall" "hall" |> ignore
    Assert.Empty((Zone.captureZone bare).Props)

[<Fact>]
let ``the zone's light is set by the command and put back by its undo`` () =
    // The light is zone-level, so the command touches no entity and needs no asset but the argument
    // `apply` takes (spec 043 FR-006).
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = headlessAssets []

    let before = zone.Light
    let after = { before with Pitch = 20.0f; Yaw = 200.0f; Color = Vector3(0.9f, 0.8f, 0.7f); Ambient = 0.9f }
    let cmd = SetLight (GameplayState.startZone, before, after)

    do apply zone world assets cmd
    Assert.Equal(after, zone.Light)

    do Command.undo zone world assets cmd
    Assert.Equal(before, zone.Light)

    do Command.apply zone world assets cmd
    Assert.Equal(after, zone.Light)

[<Fact>]
let ``the player designation is set by the command and put back by its undo`` () =
    // The designation is zone-level and holds a handle into the zone's own actors, so it needs a zone
    // with actors but no assets beyond the argument `apply` takes (spec 045 FR-001 to FR-003).
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = headlessAssets []

    let b = zone.Actors.Add(actor "b")
    let c = zone.Actors.Add(actor "c")

    // A first designation undoes to no player at all — `ValueNone` is a real state, not a hole.
    let cmd = SetPlayer (GameplayState.startZone, ValueNone, ValueSome b)
    do apply zone world assets cmd
    Assert.Equal(ValueSome b, zone.Player)

    do Command.undo zone world assets cmd
    Assert.True(ValueOption.isNone zone.Player)

    do Command.apply zone world assets cmd
    Assert.Equal(ValueSome b, zone.Player)

    // A re-designation puts the *previous actor* back, which is what the payload's `Previous` carries.
    let recmd = SetPlayer (GameplayState.startZone, ValueSome b, ValueSome c)
    do apply zone world assets recmd
    Assert.Equal(ValueSome c, zone.Player)

    do Command.undo zone world assets recmd
    Assert.Equal(ValueSome b, zone.Player)

[<Fact>]
let ``a zone capture records its light`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    do installLinked zone world assets "room" "room" |> ignore
    let authored = { Texture.defaultLight with Pitch = 20.0f; Yaw = 200.0f; Ambient = 0.9f }
    zone.Light <- authored
    Assert.Equal(authored, (Zone.captureZone zone).Light)

// ── Layer unloading (spec 117 US1) ──

[<Fact>]
let ``an unloaded layer tears down its parts and re-enable restores linked and editable layers`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let firstId = installLinked zone world assets "room" "first"
    let secondId = installLinked zone world assets "twin" "second"
    let firstBefore = (Zone.tryLayer zone firstId).Value
    Assert.Equal(3, zone.BodyToEntity.Count)
    let revisionBefore = zone.LayersRevision

    do Zone.setLayerSettings zone world assets firstId { TestSupport.testLayerSettings with Visible = false }
    Assert.Equal(revisionBefore, zone.LayersRevision)
    let off = { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.setLayerSettings zone world assets firstId off
    Assert.Equal(revisionBefore + 1UL, zone.LayersRevision)
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let unloaded = (Zone.tryLayer zone firstId).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(1u, unloaded.Parts.Count)
    Assert.True((unloaded.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
    Assert.Equal(2, zone.BodyToEntity.Count)
    Assert.Equal(1, Zone.unloadedLayerCount zone)
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone secondId).Value.State)

    do Zone.setLayerSettings zone world assets firstId TestSupport.testLayerSettings
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let restored = (Zone.tryLayer zone firstId).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(firstBefore.PartEpoch, restored.PartEpoch)
    Assert.Equal(firstBefore.Id, restored.Id)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.Equal(3, zone.BodyToEntity.Count)
    Assert.Equal(0, Zone.unloadedLayerCount zone)

[<Fact>]
let ``an editable unloaded layer keeps its edits and settings across source eviction and re-enable`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let loadedAsset =
        match assets.Environments.["room"].Residency with
        | Resident loaded -> loaded
        | _ -> failwith "room fixture is not resident"
    do Zone.setLayerLink zone world layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let partReference = partRef layer.PartEpoch 0u 0u
    do Zone.setName zone partReference "renamed-wall"
    let hidden = { TestSupport.testLayerSettings with Visible = false; Collision = false; Streaming = Manual false }
    do Zone.setLayerSettings zone world assets layerId hidden
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let unloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(1u, unloaded.Parts.Count)
    Assert.Equal("renamed-wall", (Zone.tryEntityAt zone partReference).Value.Name)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.Equal(hidden, unloaded.Settings)
    Assert.Equal(transformIdentity, unloaded.Placement)

    assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    let reenabled = { hidden with Streaming = Manual true }
    do Zone.setLayerSettings zone world assets layerId reenabled
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layerId).Value.State)
    assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loadedAsset
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.Equal("renamed-wall", (Zone.tryEntityAt zone partReference).Value.Name)
    Assert.Equal(reenabled, restored.Settings)
    Assert.Equal(layer.PartEpoch, restored.PartEpoch)
    Assert.Equal(0, zone.BodyToEntity.Count)

    do Zone.setLayerSettings zone world assets layerId TestSupport.testLayerSettings
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let collidable = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, collidable.State)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.True((collidable.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)

// ── Unloaded layers through capture, reset and status (spec 117 US3) ──

[<Fact>]
let ``captureZone and occupyZone preserve unloaded settings with order ids epochs parts and placement`` () =
    let source = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    do installLinked source world assets "room" "first" |> ignore
    let secondId = installLinked source world assets "twin" "second"
    let placed = { transformIdentity with Position = Vector3(3.0f, 4.0f, 5.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let off = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false; Collision = false }
    do Zone.setLayerPlacement source world assets secondId placed
    do Zone.setLayerSettings source world assets secondId off
    do Zone.reconcileLayers GameplayState.startZone source world assets
    let second = (Zone.tryLayer source secondId).Value
    Assert.Equal(LayerState.Unloaded, second.State)
    Assert.Equal(2u, second.Parts.Count)
    let taken = Zone.captureZone source
    Assert.Equal(Manual false, taken.Layers.[1].Settings.Streaming)
    Assert.Equal(off, taken.Layers.[1].Settings)

    let target = TestSupport.newZone ()
    do Zone.occupyZone target world assets taken
    Assert.Equal(2, target.LayerCount)
    Assert.Equal<string list>([ "first"; "second" ], [ for i in 0 .. target.LayerCount - 1 -> target.Layers.[i].Name ])
    Assert.Equal(source.Layers.[0].Id, target.Layers.[0].Id)
    Assert.Equal(source.Layers.[1].Id, target.Layers.[1].Id)
    Assert.Equal(source.Layers.[0].PartEpoch, target.Layers.[0].PartEpoch)
    Assert.Equal(source.Layers.[1].PartEpoch, target.Layers.[1].PartEpoch)
    Assert.Equal(placed, target.Layers.[1].Placement)
    Assert.Equal(TestSupport.testLayerSettings, target.Layers.[0].Settings)
    Assert.Equal(off, target.Layers.[1].Settings)
    Assert.Equal(2u, target.Layers.[1].Parts.Count)
    Assert.Equal(LayerState.Unloaded, target.Layers.[1].State)
    Assert.Equal(LayerState.Active, target.Layers.[0].State)
    Assert.Equal(1, target.BodyToEntity.Count)
    Assert.True((target.Layers.[1].Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
    Assert.True(Zone.isAlive target (partRef target.Layers.[0].PartEpoch 0u 0u))

[<Fact>]
let ``reset to source on an editable unloaded layer preserves Loaded and settings and undo restores`` () =
    let zone = TestSupport.newZone ()
    let assets = roomAssets ()
    let shared = sharedWith assets
    let mutable state = stateWithZone zone
    let world = state.Physics
    let baseLayer = Zone.createLayer zone "room" "edited"
    let parts = SlotMap<Prop>(4u)
    let ghost = { part "ghost" with State = { (part "ghost").State with SubmeshIndex = 5; SubmeshCount = 1 } }
    do parts.Add ghost |> ignore
    let placements = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }
    let settings = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false; Collision = false }
    let editable = { baseLayer with Link = Editable; Parts = parts; Placement = placements; Settings = settings }
    do Zone.installLayerNamed "start" zone world assets editable
    let before = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(LayerState.Unloaded, before.State)

    let pair = Zone.buildResetLayer zone assets editable.Id
    Assert.True(pair.IsSome)
    match pair with
    | Some (old, next) ->
        Assert.Equal(settings, next.Settings)
        Assert.Equal(Manual false, next.Settings.Streaming)
        Assert.Equal(placements, next.Placement)
        Assert.Equal(Editable, next.Link)
        Assert.NotEqual<uint32>(old.PartEpoch, next.PartEpoch)
    | None -> ()

    do Selection.resetLayer shared &state editable.Id
    let reset = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(before.Id, reset.Id)
    Assert.NotEqual<uint32>(before.PartEpoch, reset.PartEpoch)
    Assert.Equal(placements, reset.Placement)
    Assert.Equal(settings, reset.Settings)
    Assert.Equal(Editable, reset.Link)
    Assert.Equal(LayerState.Unloaded, reset.State)
    Assert.Equal(1u, reset.Parts.Count)
    Assert.Equal("wall", (Zone.tryEntityAt zone (partRef reset.PartEpoch 0u 0u)).Value.Name)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True(assets.Pool.IsNone)

    do Undo.undoHistory shared &state
    let undone = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(before.PartEpoch, undone.PartEpoch)
    Assert.Equal(settings, undone.Settings)
    Assert.Equal(LayerState.Unloaded, undone.State)
    Assert.Equal("ghost", (Zone.tryEntityAt zone (partRef undone.PartEpoch 0u 0u)).Value.Name)
    Assert.True(assets.Pool.IsNone)

    do Undo.redoHistory shared &state
    let redone = (Zone.tryLayer zone editable.Id).Value
    Assert.Equal(reset.PartEpoch, redone.PartEpoch)
    Assert.Equal(settings, redone.Settings)
    Assert.Equal(LayerState.Unloaded, redone.State)
    Assert.True(assets.Pool.IsNone)

[<Fact>]
let ``environment status is ready with the exact unloaded count for a ready loaded layer plus unloaded layers`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let liveId = installLinked zone world assets "room" "live"
    let off = { TestSupport.testLayerSettings with Streaming = Manual false }
    let parked = { Zone.createLayer zone "missing" "parked" with Settings = off }
    do Zone.installLayer zone world assets parked
    let broken = Zone.createLayer zone "missing" "broken"
    do Zone.installLayer zone world assets broken
    match Zone.environmentStatus GameplayState.startZone zone with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        Assert.Equal("broken", failures.[0].Layer)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed from the loaded broken layer, got %A" other)

    do Zone.setLayerSettings zone world assets broken.Id off
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus GameplayState.startZone zone)
    Assert.Equal(2, Zone.unloadedLayerCount zone)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone liveId).Value.State)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone parked.Id).Value.State)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone broken.Id).Value.State)

// ── Streaming settings sync and revision (spec 118) ──

[<Fact>]
let ``setLayerSettings syncs wanted filters reset dwell and bumps revision only on streaming changes`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = multiLayerAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let proximity = { LoadDistance = 3.0f; UnloadDistance = 6.0f; DwellSeconds = 1.0f }
    let revision0 = zone.LayersRevision

    // Visibility and collision are independent of streaming mode: no Wanted or revision change.
    do Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with Visible = false; Collision = false }
    Assert.Equal(revision0, zone.LayersRevision)
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)

    // Manual false syncs Wanted false and bumps the revision once.
    do Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    Assert.False((Zone.tryLayer zone layerId).Value.Wanted)
    Assert.Equal(revision0 + 1UL, zone.LayersRevision)
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    Assert.Equal(0, zone.BodyToEntity.Count)

    // Manual true syncs Wanted true and bumps the revision once.
    do Zone.setLayerSettings zone world assets layerId TestSupport.testLayerSettings
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)
    Assert.Equal(revision0 + 2UL, zone.LayersRevision)
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layerId).Value.State)

    // A mode change to Proximity carries the current runtime wanted bit and resets dwell.
    let loadedRevision = zone.LayersRevision
    do Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with Streaming = Proximity proximity }
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.True(layer.Wanted)
    Assert.Equal(0.0f, layer.ProximityDwellSeconds)
    Assert.Equal(loadedRevision + 1UL, zone.LayersRevision)

    // Dwell is live runtime state, but changing the payload bumps the revision once and keeps residency.
    zone.Layers.[0] <- { layer with ProximityDwellSeconds = 1.5f }
    let payloadRevision = zone.LayersRevision
    do Zone.setLayerSettings zone world assets layerId { layer.Settings with Streaming = Proximity { proximity with DwellSeconds = 2.0f } }
    Assert.Equal(payloadRevision + 1UL, zone.LayersRevision)
    Assert.Equal(1.5f, (Zone.tryLayer zone layerId).Value.ProximityDwellSeconds)
    // A mode change resets the accumulated dwell.
    do Zone.setLayerSettings zone world assets layerId { layer.Settings with Streaming = Manual false }
    Assert.Equal(0.0f, (Zone.tryLayer zone layerId).Value.ProximityDwellSeconds)

[<Fact>]
let ``buildResetLayer preserves a proximity mode and payload while normalizing runtime state`` () =
    let zone = TestSupport.newZone ()
    let assets = roomAssets ()
    let world = Physics.create ()
    let baseLayer = Zone.createLayer zone "room" "edited"
    let proximity = { LoadDistance = 2.0f; UnloadDistance = 4.0f; DwellSeconds = 0.5f }
    let settings = { TestSupport.testLayerSettings with Streaming = Proximity proximity; Visible = false }
    let editable = { baseLayer with Link = Editable; Settings = settings; Wanted = false; ProximityDwellSeconds = 7.0f }
    do Zone.installLayerNamed GameplayState.startZone zone world assets editable
    match Zone.buildResetLayer zone assets editable.Id with
    | None -> Assert.Fail "expected a reset plan"
    | Some (before, next) ->
        Assert.Equal(settings, next.Settings)
        Assert.Equal(settings, before.Settings)
        Assert.False(next.Wanted)
        Assert.Equal(0.0f, next.ProximityDwellSeconds)
        Assert.Equal(Proximity proximity, next.Settings.Streaming)

// ── Part surface assignments: validation, unresolved diagnostics and integrity (spec 123 US3) ──

let private surfaceSelection (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : Surface.PartSurface =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Assignments =
        { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass"))
          Slots = [||] } }

[<Fact>]
let ``setLayerSettings rejects invalid part surfaces without partially updating settings or collision bodies`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets ()
    let layerId = installLinked zone world assets "room" "room"
    let before = (Zone.tryLayer zone layerId).Value
    let bodyBefore = (before.Parts.Get { Index = 0u; Generation = 0u }).Physics.Value.Body
    let invalid =
        [ [| surfaceSelection "" 0 1 Vector3.UnitZ |]
          [| surfaceSelection "wall" 0 1 Vector3.Zero |]
          [| surfaceSelection "wall" 0 1 Vector3.UnitZ; surfaceSelection "wall" 0 1 Vector3.UnitZ |] ]
    for surfaces in invalid do
        Assert.Throws<InvalidOperationException>(fun () ->
            Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with PartSurfaces = surfaces }) |> ignore
        let after = (Zone.tryLayer zone layerId).Value
        Assert.Equal(before.Settings, after.Settings)
        Assert.Equal(before.Placement, after.Placement)
        Assert.Equal(before.State, after.State)
        Assert.Equal(1u, after.Parts.Count)
        Assert.Equal(bodyBefore, (after.Parts.Get { Index = 0u; Generation = 0u }).Physics.Value.Body)
        Assert.Equal(1, zone.BodyToEntity.Count)

[<Fact>]
let ``unresolved part surfaces are reported on activation and surface edits and are retained`` () =
    do Diagnostics.clear ()
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = roomAssets () // wall part, opaque submesh
    let ghost = surfaceSelection "ghost" 0 1 Vector3.UnitZ
    let wall = surfaceSelection "wall" 0 1 Vector3.UnitZ
    let layer = Zone.createLayer zone "room" "room"
    let layer = { layer with Settings = { TestSupport.testLayerSettings with PartSurfaces = [| ghost; wall |] } }
    do Zone.installLayer zone world assets layer
    let stored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, stored.State)
    Assert.Equal<Surface.PartSurface array>([| ghost; wall |], stored.Settings.PartSurfaces)
    let messages = [ for report in Diagnostics.recent () -> report.Message ]
    Assert.True(messages |> List.exists (fun message -> message.Contains "ghost" && message.Contains "no matching part" && message.Contains "room"))
    Assert.True(messages |> List.exists (fun message -> message.Contains "wall" && message.Contains "blended glass"))

    // Changing surfaces reports unresolved entries again and retains them.
    do Diagnostics.clear ()
    let edited = { TestSupport.testLayerSettings with PartSurfaces = [| ghost |] }
    do Zone.setLayerSettings zone world assets layer.Id edited
    let current = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal<Surface.PartSurface array>([| ghost |], current.Settings.PartSurfaces)
    Assert.True((Diagnostics.lastMessage ()).Contains "ghost")
    Assert.Equal(LayerState.Active, current.State)

// ── Part-authored motion collision, body identity and reset boundaries (spec 122) ──

let private motionDefs () : Map<string, PartMotionDefinition> =
    Map.ofList [
        "left", Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))
        "right", Entity.Swing(Vector3.UnitY, 90.0f) ]

let private motionFixture () =
    let shared = headlessSharedWith (managerWith [] [] [ "room", motionRoomAsset () ])
    let mutable state = headlessState ()
    let layer = installMotionLayer shared &state "room" "room" (motionDefs ())
    shared, state, GameplayState.activeZone state, layer

let private motionBody (zone: Zone) (ref: EntityRef) : BodyId =
    (partAttachment zone ref).Body

let private motionPose (zone: Zone) (ref: EntityRef) : Transform =
    let layer = (Zone.tryLayerForPart zone ref).Value
    Entity.effectiveTransform (layer.Parts.Get { Index = ref.Index; Generation = ref.Generation })

let private playerCapsuleSettings : Physics.CapsuleSettings =
    { Motion = Physics.dynamicMotion
      Friction = 0.5f
      Restitution = 0.0f
      Mass = 75.0f
      GravityFactor = 0.0f
      AllowSleeping = false }

[<Fact>]
let ``a moving part is a sensor and translation reuses its body identity`` () =
    let shared, initial, zone, _layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    let bodyBefore = motionBody zone left
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    Assert.True(Physics.isBodySensor state.Physics bodyBefore)
    tick shared &state 0.5
    Assert.Equal(bodyBefore, motionBody zone left)
    Assert.True(Physics.isBodySensor state.Physics (motionBody zone left))
    tick shared &state 1.0
    Assert.Equal(bodyBefore, motionBody zone left)
    Assert.False(Physics.isBodySensor state.Physics bodyBefore)

[<Fact>]
let ``a ninety degree swing under an actual Midori door transform keeps the body identity every frame`` () =
    // door01_1.001 from assets/environments/MidoriSchool/MidoriSchool.gltf.
    let midoriDoorTransform : Transform =
        { Position = Vector3(1.5397856f, 7.125053e-8f, 0.05420557f)
          Rotation = Quaternion(0.0f, -0.7071069f, 0.70710665f, 3.090862e-8f)
          Scale = Vector3(0.01000054f, 0.01000054f, 0.01000054f) }
    let doorAsset =
        residentAsset "door" [| triangleSubmesh () |]
            [| { environmentPart "door" 0 1 with World = Entity.modelMatrix midoriDoorTransform } |]
    let shared = headlessSharedWith (managerWith [] [] [ "door", doorAsset ])
    let mutable state = headlessState ()
    let definitions : Map<string, PartMotionDefinition> =
        Map.ofList [ "door", Entity.Swing(Vector3.UnitY, 90.0f) ]
    ignore (installMotionLayer shared &state "door" "door" definitions)
    let zone = GameplayState.activeZone state
    let door = motionRef zone "door" "door"
    state.Cue <- OpenPart(GameplayState.startZone, "door", "door", 1.0)
    tick shared &state 0.0
    let bodyId = motionBody zone door
    Assert.True(Physics.isBodySensor state.Physics bodyId)
    for frame in 1 .. 19 do
        tick shared &state (float frame * 0.05)
        Assert.Equal(bodyId, motionBody zone door)
        Assert.True(Physics.isBodySensor state.Physics bodyId)
    tick shared &state 1.0
    Assert.Equal(bodyId, motionBody zone door)
    Assert.False(Physics.isBodySensor state.Physics bodyId)

[<Fact>]
let ``closed sliding door blocks, a moving door does not obstruct and the open doorway is traversable`` () =
    let doorAsset =
        residentAsset "door" [| triangleSubmesh () |] [| environmentPart "door" 0 1 |]
    let shared = headlessSharedWith (managerWith [] [] [ "door", doorAsset ])
    let mutable state = headlessState ()
    let definitions : Map<string, PartMotionDefinition> =
        Map.ofList [ "door", Entity.Slide(Vector3(3.0f, 0.0f, 0.0f)) ]
    let layer = installMotionLayer shared &state "door" "door" definitions
    let zone = GameplayState.activeZone state
    let door = motionRef zone "door" "door"
    let stepBody (position: Vector3) =
        let body = Physics.createCapsuleBody state.Physics position Quaternion.Identity 0.15f 0.35f playerCapsuleSettings
        Physics.setBodyVelocity state.Physics body (Vector3(0.0f, 0.0f, -2.0f))
        body
    let stepFrames body frames =
        for _ in 1 .. frames do Physics.step state.Physics (1.0f / 60.0f)
        let struct (position, _) = Physics.getBodyTransform state.Physics body
        position

    // Closed door blocks the capsule before it reaches z = 0.
    let blocked = stepBody (Vector3(0.5f, 0.5f, 1.0f))
    let blockedPos = stepFrames blocked 60
    Assert.True(blockedPos.Z > 0.0f, sprintf "expected the closed door to block, got %A" blockedPos)
    do Physics.releaseBody state.Physics blocked

    // Moving door is a sensor: the same capsule passes while the slide runs.
    state.Cue <- OpenPart(GameplayState.startZone, "door", "door", 1.0)
    tick shared &state 0.0
    let moving = stepBody (Vector3(0.5f, 0.5f, 1.0f))
    for frame in 1 .. 60 do
        do Physics.step state.Physics (1.0f / 60.0f)
        tick shared &state (float frame / 60.0)
    let struct (movingPos, _) = Physics.getBodyTransform state.Physics moving
    Assert.True(movingPos.Z < -0.5f, sprintf "expected the moving sensor not to obstruct, got %A" movingPos)
    do Physics.releaseBody state.Physics moving
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(Vector3.Distance((motionPose zone door).Position, Vector3(3.0f, 0.0f, 0.0f)) < 1e-3f)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone door))

    // After the animation and solid restoration, the opening is traversable.
    let through = stepBody (Vector3(0.5f, 0.5f, 1.0f))
    let throughPos = stepFrames through 60
    Assert.True(throughPos.Z < -0.5f, sprintf "expected the open doorway to be traversable, got %A" throughPos)
    do Physics.releaseBody state.Physics through
    ignore layer

[<Fact>]
let ``changing a moving part scale updates its runtime pose and motion target`` () =
    let shared, initial, zone, _layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    tick shared &state 0.5
    let oldBody = motionBody zone left
    let authored = (Zone.tryEntityAt zone left).Value.Transform
    let scaled = { authored with Scale = Vector3(2.0f, 2.0f, 2.0f) }
    do Zone.setTransform zone state.Physics left scaled

    Assert.NotEqual(oldBody, motionBody zone left)
    Assert.True(Physics.isBodySensor state.Physics (motionBody zone left))
    Assert.Equal(Vector3(2.0f, 2.0f, 2.0f), (motionPose zone left).Scale)
    Assert.Equal(Vector3(2.0f, 2.0f, 2.0f), zone.ActiveMotions.[0].StartPose.Scale)
    Assert.Equal(Vector3(2.0f, 2.0f, 2.0f), zone.ActiveMotions.[0].TargetPose.Scale)

    tick shared &state 1.0
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone left))
    Assert.Equal(Vector3(2.0f, 2.0f, 2.0f), (motionPose zone left).Scale)
    Assert.Equal(Vector3(2.0f, 2.0f, 2.0f), (Zone.tryEntityAt zone left).Value.Transform.Scale)

[<Fact>]
let ``clearing part motions skips untouched parts but clears an active motion without a runtime pose`` () =
    let shared, initial, zone, _layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"

    // With no runtime pose and no active motion, clearing invalidates nothing.
    zone.Batch.Dirty <- false
    do Zone.clearZonePartMotions zone state.Physics
    Assert.False zone.Batch.Dirty

    // A motion started but not yet stepped has a sensor and no runtime pose; clearing restores solid.
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.True(Physics.isBodySensor state.Physics (motionBody zone left))
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (motionPose zone left))
    do Zone.clearZonePartMotions zone state.Physics
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone left))
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (motionPose zone left))

[<Fact>]
let ``edit play transition clears runtime poses and motions in every zone and restores solid collision`` () =
    let shared, initial, zone, _layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    tick shared &state 0.5
    let second = TestSupport.newZone ()
    let secondLayer = Zone.createLayer second "room" "room"
    let secondLayer = { secondLayer with Link = Linked; PartMotions = motionDefs () }
    do Zone.installLayer second state.Physics shared.Assets secondLayer
    do Zone.setLayerLink second state.Physics secondLayer.Id Editable
    state.Zones.["other"] <- second
    let otherRef = motionRef second "room" "left"
    let closed = (Zone.tryEntityAt second otherRef).Value.Transform
    let target = PartMotion.targetPose closed (Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))) 1.0
    do Zone.beginPartMotion second state.Physics otherRef closed target 0.0 1.0 777UL
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.Equal(1, second.ActiveMotionCount)

    state.Editing <- false
    GameplayScreen.applyModeTransition true &state

    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.Equal(0, second.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (motionPose zone left))
    Assert.True(PartMotion.sameTransform closed (motionPose second otherRef))
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone left))

[<Fact>]
let ``zone switch clears the outgoing zone motions and keeps the incoming zone's active motion`` () =
    let shared, initial, zone, _layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    let other = TestSupport.newZone ()
    let otherLayer = Zone.createLayer other "room" "room"
    let otherLayer = { otherLayer with Link = Linked; PartMotions = motionDefs () }
    do Zone.installLayer other state.Physics shared.Assets otherLayer
    do Zone.setLayerLink other state.Physics otherLayer.Id Editable
    other.Active <- false
    do Zone.deactivatePhysics other state.Physics
    state.Zones.["other"] <- other
    let otherRef = motionRef other "room" "left"
    let closed = (Zone.tryEntityAt other otherRef).Value.Transform
    let target = PartMotion.targetPose closed (Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))) 1.0
    do Zone.beginPartMotion other state.Physics otherRef closed target 0.0 1.0 778UL
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.Equal(1, other.ActiveMotionCount)

    GameplayState.switchZone shared &state "other"
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.Equal(1, other.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (motionPose zone left))
    Assert.True(Physics.isBodySensor state.Physics (motionBody other otherRef))

[<Fact>]
let ``layer unload link change reset and part delete clear runtime motion while retaining definitions`` () =
    let shared, initial, zone, layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    tick shared &state 0.5
    // Unload by streaming mode: runtime and motion clear, definitions stay.
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { layer.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(0, zone.ActiveMotionCount)
    let unloaded = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.True(unloaded.PartMotions.ContainsKey "left")
    // Reload: parts return at the authored pose with no runtime overlay.
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { layer.Settings with Streaming = Manual true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(0, zone.ActiveMotionCount)
    let reloadedRef = motionRef zone "room" "left"
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone reloadedRef).Value.Transform (motionPose zone reloadedRef))

    // Link change clears that layer's runtime/motion.
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 1.0
    Assert.Equal(1, zone.ActiveMotionCount)
    do Zone.setLayerLink zone state.Physics layer.Id Linked
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone reloadedRef))
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left")

    // Part delete drops its motion and removes the slot.
    do Zone.setLayerLink zone state.Physics layer.Id Editable
    let liveRef = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 2.0
    Assert.Equal(1, zone.ActiveMotionCount)
    do Zone.removePart zone state.Physics liveRef
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Zone.isAlive zone liveRef)

[<Fact>]
let ``collision toggle and scale placement rebuild preserve the sensor until completion`` () =
    let shared, initial, zone, layer = motionFixture ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(GameplayState.startZone, "room", "left", 1.0)
    tick shared &state 0.0
    tick shared &state 0.5
    Assert.True(Physics.isBodySensor state.Physics (motionBody zone left))

    // Collision off destroys the body; collision on rebuilds it at the effective pose as a sensor.
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { layer.Settings with Collision = false }
    let disabledPart = (Zone.tryLayerForPart zone left).Value.Parts.Get { Index = left.Index; Generation = left.Generation }
    Assert.True(disabledPart.Physics.IsNone)
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { layer.Settings with Collision = true }
    let rebuilt = motionBody zone left
    Assert.True(Physics.isBodySensor state.Physics rebuilt)
    let struct (bodyPos, _) = Physics.getBodyTransform state.Physics rebuilt
    let expectedWorld = Entity.composeTransform (Zone.tryLayer zone layer.Id).Value.Placement (motionPose zone left)
    Assert.True(Vector3.Distance(bodyPos, expectedWorld.Position) < 1e-3f)

    // Translation keeps the body; a scale change rebuilds it and preserves the sensor.
    let beforeMove = rebuilt
    do Zone.setLayerPlacement zone state.Physics shared.Assets layer.Id
        { (Zone.tryLayer zone layer.Id).Value.Placement with Position = Vector3(1.0f, 0.0f, 0.0f) }
    Assert.Equal(beforeMove, motionBody zone left)
    do Zone.setLayerPlacement zone state.Physics shared.Assets layer.Id
        { (Zone.tryLayer zone layer.Id).Value.Placement with Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let scaled = motionBody zone left
    Assert.NotEqual(beforeMove, scaled)
    Assert.True(Physics.isBodySensor state.Physics scaled)

    tick shared &state 1.0
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone left))

[<Fact>]
let ``a closing leaf overlapping an actor resolves stably and the actor can move clear`` () =
    let doorAsset = residentAsset "door" [| triangleSubmesh () |] [| environmentPart "door" 0 1 |]
    let shared = headlessSharedWith (managerWith [] [] [ "door", doorAsset ])
    let mutable state = headlessState ()
    let definitions : Map<string, PartMotionDefinition> =
        Map.ofList [ "door", Entity.Slide(Vector3(2.0f, 0.0f, 0.0f)) ]
    ignore (installMotionLayer shared &state "door" "door" definitions)
    let zone = GameplayState.activeZone state
    let door = motionRef zone "door" "door"
    let closed = (Zone.tryEntityAt zone door).Value.Transform
    // Open the single leaf immediately, place an actor at the closed destination, then close onto it.
    let openPose = PartMotion.targetPose closed (Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))) 1.0
    do Zone.settlePartMotion zone state.Physics door openPose
    let capsule = Physics.createCapsuleBody state.Physics (Vector3(0.5f, 0.5f, 0.0f)) Quaternion.Identity 0.15f 0.35f playerCapsuleSettings
    state.Cue <- ClosePart(GameplayState.startZone, "door", "door", 0.5)
    tick shared &state 0.0
    tick shared &state 0.5
    for _ in 1 .. 60 do Physics.step state.Physics (1.0f / 60.0f)
    let struct (position, rotation) = Physics.getBodyTransform state.Physics capsule
    let finite (v: Vector3) = Single.IsFinite v.X && Single.IsFinite v.Y && Single.IsFinite v.Z
    let finiteQ (q: Quaternion) = Single.IsFinite q.X && Single.IsFinite q.Y && Single.IsFinite q.Z && Single.IsFinite q.W
    Assert.True(finite position)
    Assert.True(finiteQ rotation)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (motionBody zone door))
    // The overlap resolves and the capsule is not trapped: drive it away from the leaf plane and
    // assert a real displacement with finite transforms.
    let away = if position.Z >= 0.0f then Vector3(0.0f, 0.0f, 2.0f) else Vector3(0.0f, 0.0f, -2.0f)
    do Physics.setBodyVelocity state.Physics capsule away
    for _ in 1 .. 60 do Physics.step state.Physics (1.0f / 60.0f)
    let struct (moved, movedRotation) = Physics.getBodyTransform state.Physics capsule
    Assert.True(finite moved)
    Assert.True(finiteQ movedRotation)
    Assert.True(Vector3.Distance(position, moved) > 0.25f, sprintf "expected the capsule to move clear, stayed at %A" moved)
    do Physics.releaseBody state.Physics capsule

// ── Surface assignment lifecycle (spec 123) ──

let private glassAssets () : Assets.AssetManager =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    managerWith [] [] [ "glass", residentAsset "glass" [| blendSub |] [| environmentPart "pane" 0 1 |] ]

[<Fact>]
let ``part surface assignments survive hide unload return and re-resolve the slice`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = glassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let surface = surfaceSelection "pane" 0 1 Vector3.UnitZ
    let settings = { TestSupport.testLayerSettings with PartSurfaces = [| surface |] }
    do Zone.setLayerSettings zone world assets layerId settings
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Surface.StaticWindowPbr, (layer.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

    do Zone.setLayerSettings zone world assets layerId { settings with Visible = false }
    Assert.Equal<Surface.PartSurface array>([| surface |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    do Zone.setLayerSettings zone world assets layerId settings

    do Zone.setLayerSettings zone world assets layerId { settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let unloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal<Surface.PartSurface array>([| surface |], unloaded.Settings.PartSurfaces)

    do Zone.setLayerSettings zone world assets layerId settings
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let reloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, reloaded.State)
    Assert.Equal<Surface.PartSurface array>([| surface |], reloaded.Settings.PartSurfaces)
    Assert.Equal(Surface.StaticWindowPbr, (reloaded.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

[<Fact>]
let ``clearing and undoing surface assignments on an unloaded layer resolves only after reload`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = glassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let surface = surfaceSelection "pane" 0 1 Vector3.UnitZ
    let initial = (Zone.tryLayer zone layerId).Value.Settings
    let withSurface = { initial with PartSurfaces = [| surface |] }
    do Zone.setLayerSettings zone world assets layerId withSurface
    let unloadedSettings = { withSurface with Streaming = Manual false }
    do Zone.setLayerSettings zone world assets layerId unloadedSettings
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)

    // Clearing the assignment while unloaded must not resolve against torn-down renderers.
    let cleared = { unloadedSettings with PartSurfaces = [||] }
    do Zone.setLayerSettings zone world assets layerId cleared
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

    // Undo while unloaded restores the authored assignment and resolves on the next attach.
    let undoClear = LayerSettingsSet (GameplayState.startZone, layerId, unloadedSettings, cleared)
    do Command.undo zone world assets undoClear
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Unloaded, restored.State)
    Assert.Equal<Surface.PartSurface array>([| surface |], restored.Settings.PartSurfaces)
    do Zone.setLayerSettings zone world assets layerId withSurface
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let reloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, reloaded.State)
    Assert.Equal(Surface.StaticWindowPbr, (reloaded.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

[<Fact>]
let ``standalone prop surface assignments report unresolved material slots`` () =
    do Diagnostics.clear ()
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = propAssets ()
    let assignments : Surface.Assignments =
        { Whole = Some (TestSupport.testAssignment "Standard")
          Slots = [| { Surface.MaterialIndex = 4; Assignment = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass") } |] }
    let state : PropState =
        { Base = entity "styled crate"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 0
          Surfaces = assignments
          Paints = Map.empty }
    do ignore (Zone.spawnPropState zone world assets state)
    Assert.Contains("slot material 4 is not present", Diagnostics.lastMessage ())
    do Diagnostics.clear ()
    let ref = Zone.spawnProp zone world assets (entity "plain crate") "crate"
    do Zone.setPropSurfaces zone ref assignments
    Assert.Contains("slot material 4 is not present", Diagnostics.lastMessage ())

[<Fact>]
let ``partNameAvailable rejects a name already owned by a surface assignment`` () =
    let zone = TestSupport.newZone ()
    let layer = Zone.createLayer zone "glass" "glass"
    let surface = surfaceSelection "pane" 0 1 Vector3.UnitZ
    let withSurface = { layer with Settings = { TestSupport.testLayerSettings with PartSurfaces = [| surface |] } }
    Assert.False(Zone.partNameAvailable withSurface "pane")
    Assert.True(Zone.partNameAvailable withSurface "other")

[<Fact>]
let ``explicit part deletion removes its surface assignment and undo restores both`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = glassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let surface = surfaceSelection "pane" 0 1 Vector3.UnitZ
    do Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with PartSurfaces = [| surface |] }
    let layer = (Zone.tryLayer zone layerId).Value
    let ref = partRef layer.PartEpoch 0u 0u
    let found = Surface.findPart layer.Settings.PartSurfaces "pane" 0 1
    let entry =
        match found with
        | ValueSome entry -> entry
        | ValueNone -> failwith "expected the authored surface entry"
    let cmd = PartDelete (GameplayState.startZone, ref, Zone.capturePart zone ref, Some entry, None)
    do Command.apply zone world assets cmd
    Assert.False(Zone.isAlive zone ref)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    do Command.undo zone world assets cmd
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal<Surface.PartSurface array>([| entry |], restored.Settings.PartSurfaces)
    Assert.Equal(Surface.StaticWindowPbr, (restored.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

[<Fact>]
let private mixedGlassAssets () : Assets.AssetManager =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with MaterialIndex = 0; Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let opaqueSub = { baseSub with MaterialIndex = 1 }
    managerWith [] []
        [ "glass", residentAsset "glass" [| blendSub; opaqueSub |]
                       [| environmentPart "pane" 0 1; environmentPart "wall" 1 1 |] ]

[<Fact>]
let ``layer fade eligibility accepts a mixed scope excludes independent children and rejects opaque`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = mixedGlassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let layer = (Zone.tryLayer zone layerId).Value
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    Assert.Equal(Ok (), SurfaceResolver.validateLayerEligibility zone.Library layer fade)
    let paneOpaque : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.testAssignment "Standard"); Slots = [||] } }
    let withPane = { layer with Settings = { layer.Settings with PartSurfaces = [| paneOpaque |] } }
    match SurfaceResolver.validateLayerEligibility zone.Library withPane fade with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an independently selected blend to be excluded"
    let wallOpaque : Surface.PartSurface =
        { Name = "wall"; SubmeshIndex = 1; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.testAssignment "Standard"); Slots = [||] } }
    let allOwn = { layer with Settings = { layer.Settings with PartSurfaces = [| paneOpaque; wallOpaque |] } }
    Assert.Equal(Ok (), SurfaceResolver.validateLayerEligibility zone.Library allOwn fade)
    let opaqueAssets =
        managerWith [] [] [ "opaque", residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] ]
    let opaqueZone = TestSupport.newZone ()
    let opaqueLayerId = installLinked opaqueZone world opaqueAssets "opaque" "opaque"
    let opaqueLayer = (Zone.tryLayer opaqueZone opaqueLayerId).Value
    match SurfaceResolver.validateLayerEligibility opaqueZone.Library opaqueLayer fade with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an entirely opaque layer to reject the fade"

[<Fact>]
let ``layer fade eligibility excludes parts whose blended slot is independently selected`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = mixedGlassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let layer = (Zone.tryLayer zone layerId).Value
    let slotOnly : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments =
            { Whole = None
              Slots = [| { Surface.MaterialIndex = 0; Assignment = TestSupport.testAssignment "Standard" } |] } }
    let withSlot = { layer with Settings = { layer.Settings with PartSurfaces = [| slotOnly |] } }
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    match SurfaceResolver.validateLayerEligibility zone.Library withSlot fade with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected a slot-only override on the only blended material to be excluded"

[<Fact>]
let ``switching an unloaded layer to a fading shader defers validation without crashing`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = mixedGlassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let shared = headlessSharedWith assets
    let mutable state = stateWithZone zone
    let layer = (Zone.tryLayer zone layerId).Value
    do Zone.setLayerSettings zone world assets layerId { layer.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    let depth = state.Editor.Undo.Applied.Length
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    Selection.setLayerSettings shared &state layerId { layer.Settings with Streaming = Manual false; Shader = fade }
    Assert.Equal(Some fade, Some (Zone.tryLayer zone layerId).Value.Settings.Shader)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    // Shared-definition validation also defers unavailable geometry instead of reading cleared renderers.
    let preview = TestSupport.windowProgram Vector3.UnitX
    Assert.True(Selection.editShaderDefinition shared &state "SchoolGlass" preview)
    Assert.Equal(Some preview, ShaderLibrary.tryFind "SchoolGlass" state.Shaders |> Option.map (fun d -> d.Program))
    // Reloading reattaches the parts and resolves the selected fade.
    do Zone.setLayerSettings zone world assets layerId { (Zone.tryLayer zone layerId).Value.Settings with Streaming = Manual true }
    do Zone.reconcileLayers GameplayState.startZone zone world assets
    let reloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, reloaded.State)
    Assert.Equal(Surface.StaticWindowPbr, (reloaded.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

[<Fact>]
let ``layer preview re-resolves inheriting parts without changing authored settings`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = mixedGlassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let authored =
        { TestSupport.testLayerSettings with
            Shader = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass") }
    do Zone.setLayerSettings zone world assets layerId authored
    let preview = { authored with Shader = TestSupport.withInside Vector3.UnitX (TestSupport.testAssignment "SchoolGlass") }
    do Zone.previewLayerSettings zone layerId preview
    let previewed = (Zone.tryLayer zone layerId).Value
    Assert.Equal(authored, previewed.Settings)
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), (previewed.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)
    Assert.Equal(Surface.StaticPbr, (previewed.Parts.Get { Index = 1u; Generation = 0u }).Renderer.Slice.[0].Technique)
    do Zone.refreshSurfaces zone
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), (restored.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)

[<Fact>]
let ``renaming an editable part moves its surface assignment key atomically`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = glassAssets ()
    let layerId = installLinked zone world assets "glass" "glass"
    let inside = Vector3.UnitZ
    let surface = surfaceSelection "pane" 0 1 inside
    do Zone.setLayerSettings zone world assets layerId { TestSupport.testLayerSettings with PartSurfaces = [| surface |] }
    let layer = (Zone.tryLayer zone layerId).Value
    let ref = partRef layer.PartEpoch 0u 0u
    do Zone.setName zone ref "renamed"
    let updated = (Zone.tryLayer zone layerId).Value
    Assert.True((Surface.findPart updated.Settings.PartSurfaces "pane" 0 1).IsNone)
    let renamed = Surface.findPart updated.Settings.PartSurfaces "renamed" 0 1
    match renamed with
    | ValueSome entry ->
        Assert.Equal(Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass")), entry.Assignments.Whole)
    | ValueNone -> Assert.Fail "expected the surface assignment key to move with the rename"
    Assert.Equal("renamed", (Zone.tryEntityAt zone ref).Value.Name)

[<Fact>]
let ``setting an actor's shader updates its appearance in place without touching physics or transform`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = actorAssets ()
    let authored = { actorStateWithShader "Hero" None with AssetId = "aiko" }
    let ref = Zone.spawnActor zone world assets authored
    let body = actorBody zone ref
    Assert.True((zone.Actors.Get(handleOf ref)).Renderer.Appearance.Diagnostic)
    do Zone.setActorShader zone ref (Some (Surface.ActorShaderReference "Anime"))
    let actor = zone.Actors.Get(handleOf ref)
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), actor.State.Shader)
    Assert.False actor.Renderer.Appearance.Diagnostic
    Assert.True actor.Renderer.Appearance.FaceLighting
    Assert.True actor.Renderer.Appearance.Outlines
    Assert.Equal(body, actorBody zone ref)
    Assert.Equal(authored.Base.Transform, actor.State.Base.Transform)
    Assert.Equal(authored.Physics, actor.State.Physics)
    do Zone.setActorShader zone ref None
    let reset = zone.Actors.Get(handleOf ref)
    Assert.Equal(None, reset.State.Shader)
    Assert.True reset.Renderer.Appearance.Diagnostic
    Assert.Equal(body, actorBody zone ref)

[<Fact>]
let ``assignment preview and refresh preserve stored paint roles and layer resolution`` () =
    let zone = TestSupport.newZone ()
    let world = Physics.create ()
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let independent =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] (Some (SplatMap.ConstantValue 0.5f)) None
    let blend =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Moss" SplatMap.Blend |] (Some (SplatMap.ConstantValue 0.5f)) None
    let library =
        zone.Library
        |> TestSupport.addLayeredDefinition "Ind" (TestSupport.standardProgram independent)
        |> TestSupport.addLayeredDefinition "Blend" (TestSupport.standardProgram blend)
    zone.Library <- library
    let ref = Zone.spawnProp zone world assets (entity "painted") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (TestSupport.testAssignment "Ind"); Slots = [||] }
    let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend
    let map = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] roles
    match Zone.setPropPaint zone ref (Map.ofList [ SplatMap.Primary, SplatMap.Painted map ]) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let previewAssignments : Surface.Assignments = { Whole = Some (TestSupport.testAssignment "Blend"); Slots = [||] }
    do Zone.previewPropAssignments zone ref previewAssignments
    let prop = zone.Props.Get(handleOf ref)
    match Map.tryFind SplatMap.Primary prop.State.Paints with
    | Some (SplatMap.Painted paint) -> Assert.Equal(roles, paint.Roles)
    | _ -> Assert.Fail "preview must not alter stored paint roles"
    Assert.Equal("Blend", prop.Renderer.Slice.[0].LayeredKey)
    Assert.Equal(Some (TestSupport.testAssignment "Ind"), prop.State.Surfaces.Whole)
    do Zone.refreshSurfaces zone
    let refreshed = zone.Props.Get(handleOf ref)
    Assert.Equal("Ind", refreshed.Renderer.Slice.[0].LayeredKey)
    match Map.tryFind SplatMap.Primary refreshed.State.Paints with
    | Some (SplatMap.Painted paint) -> Assert.Equal(roles, paint.Roles)
    | _ -> Assert.Fail "refresh must preserve stored paint roles"
