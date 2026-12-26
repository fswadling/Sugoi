module GameplayStateTests

// Zone container behaviour: add/select/delete, name validation, physics
// detach/attach across a switch, the one undo history (spec 048) and the cue's steps on
// it (spec 049), and per-zone player designation. Headless: the prop/part render paths
// never touch the GPU device, so a hand-built asset manager drives the real
// `Zone`/`GameplayState` code without a GPU.

open Xunit
open System
open System.Collections.Generic
open System.IO
open Prime
open System.Numerics
open Command
open Entity
open EnvironmentAsset
open Gltf
open Physics
open SlotMap
open TestSupport

// The zones these tests name (spec 079: a zone is a string). `GameplayState.startZone` is where a state begins.
let private mainPlace : string = GameplayState.startZone
let private classroomPlace : string = "ArtRoom Evening"
let private atriumPlace : string = "Island"

// ── Headless fixtures ──

// A device-free manager carrying one whole-model prop asset (`crate`).
let private propAssets () : Assets.AssetManager =
    managerWith [] [ "crate", crateAsset () ] []

let private sharedState (assets: Assets.AssetManager) : SharedState.SharedState =
    headlessSharedWith assets

// A gameplay state seeded with the single `main` zone, as the app starts.
let private newState () : GameplayState.GameplayState =
    headlessState ()

// A device-free manager carrying one environment (`room`) with a single part.
let private roomAssets () : Assets.AssetManager =
    managerWith [] [] [ "room", roomAsset () ]

let private bodyOf (zone: Zone.Zone) (ref: EntityRef) : BodyId =
    (zone.Props.Get(handleOf ref)).Physics.Value.Body

// ── Add / select ──

[<Fact>]
let ``addZone makes an absent place present and active, and refuses one already present`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    Assert.Equal(mainPlace, state.ActiveZone)

    GameplayState.addZone shared &state classroomPlace
    Assert.True(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(classroomPlace, state.ActiveZone)
    Assert.Equal(0u, state.Zones.[classroomPlace].Actors.Count)

    let mutable duplicateRaised = false
    try GameplayState.addZone shared &state classroomPlace with _ -> duplicateRaised <- true
    Assert.True duplicateRaised
    Assert.Equal(2, state.Zones.Count)

[<Fact>]
let ``presentZone makes an absent place present with its template and leaves the active place alone`` () =
    let assets = roomAssets ()
    let shared = sharedState assets
    let mutable state = newState ()
    let activeBefore = state.ActiveZone
    let cameraBefore = state.Camera

    let part : PropState = { Base = entity "wall"; AssetId = None; SubmeshIndex = 0; SubmeshCount = 1 }
    let layerTemplate : ZoneTemplate.LayerTemplate =
        { Name = "room"; AssetId = "room"; Placement = transformIdentity
          Settings = defaultLayerSettings; Link = Editable; Parts = [| part |] }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [| layerTemplate |]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||] }

    GameplayState.presentZone shared &state atriumPlace staging

    Assert.True(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(activeBefore, state.ActiveZone) // an add prepares; it does not enter
    Assert.Equal(cameraBefore, state.Camera)
    let zone = state.Zones.[atriumPlace]
    Assert.Equal(1, zone.LayerCount)
    Assert.Equal("room", zone.Layers.[0].AssetId)
    // The new zone is inactive, so its body was built and then detached: it must not simulate.
    let mutable added = false
    zone.Layers.[0].Parts.IteriAlive (fun _ _ p ->
        match p.Physics with
        | Some physics -> added <- added || Physics.isAdded state.Physics physics.Body
        | None -> ())
    Assert.False added

    // Presenting a place already present is a bug (the cue guards it).
    let mutable raised = false
    try GameplayState.presentZone shared &state atriumPlace ZoneTemplate.empty with _ -> raised <- true
    Assert.True raised

[<Fact>]
let ``switchZone is a no-op for the active place and raises for an absent one`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace

    GameplayState.switchZone shared &state classroomPlace
    Assert.Equal(classroomPlace, state.ActiveZone)

    let mutable raised = false
    try GameplayState.switchZone shared &state atriumPlace with _ -> raised <- true // atriumPlace is absent
    Assert.True raised

[<Fact>]
let ``selectZone makes a zone the Inspector's subject even when it is already active`` () =
    // The Inspector shows the active zone when no entity is selected (spec 043), so a zone row click
    // has to drop the entity it was showing — including on the zone already in use, where a plain
    // `switchZone` is a no-op and the stale selection would otherwise stay on screen.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace

    state.Editor <- { state.Editor with Selection = Some (propRef 0u 0u) }
    GameplayState.selectZone shared &state classroomPlace
    Assert.Equal(classroomPlace, state.ActiveZone)
    Assert.True state.Editor.Selection.IsNone

    // It still switches when the zone is another one, clearing the entity on the way.
    state.Editor <- { state.Editor with Selection = Some (propRef 0u 0u) }
    GameplayState.selectZone shared &state mainPlace
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.True state.Editor.Selection.IsNone

    let mutable raised = false
    try GameplayState.selectZone shared &state atriumPlace with _ -> raised <- true // atriumPlace is absent
    Assert.True raised

// ── Physics isolation ──

[<Fact>]
let ``a switch detaches the outgoing zone's bodies and re-attaches them on return`` () =
    let assets = propAssets ()
    let shared = sharedState assets
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let ref = Zone.spawnProp main state.Physics assets (entity "crate") "crate"
    let body = bodyOf main ref
    Assert.True(Physics.isAdded state.Physics body)

    GameplayState.addZone shared &state classroomPlace
    Assert.False(Physics.isAdded state.Physics body)
    // The entity and its body survive the detach.
    Assert.True(Zone.isAlive main ref)

    GameplayState.switchZone shared &state mainPlace
    Assert.True(Physics.isAdded state.Physics body)

[<Fact>]
let ``loading an environment changes only the active zone`` () =
    let assets = roomAssets ()
    let shared = sharedState assets
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace

    let classroom = GameplayState.activeZone state
    let layerId = installLinked classroom state.Physics assets "room" "room"
    Assert.Equal(1, classroom.LayerCount)
    Assert.Equal(layerId, classroom.Layers.[0].Id)

    let main = state.Zones.[mainPlace]
    Assert.Equal(0, main.LayerCount)
    GameplayState.switchZone shared &state mainPlace
    Assert.Equal(1, classroom.LayerCount)

// ── Delete ──

[<Fact>]
let ``the active place cannot be made absent, so a lone present place cannot be removed`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let mutable raised = false
    try GameplayState.deleteZone shared &state mainPlace with _ -> raised <- true
    Assert.True raised
    Assert.True(state.Zones.ContainsKey mainPlace)

[<Fact>]
let ``deleting an inactive zone releases it and leaves the active zone alone`` () =
    let assets = propAssets ()
    let shared = sharedState assets
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    let ref = Zone.spawnProp classroom state.Physics assets (entity "crate") "crate"
    let body = bodyOf classroom ref

    GameplayState.switchZone shared &state mainPlace
    Assert.False(Physics.isAdded state.Physics body)

    GameplayState.deleteZone shared &state classroomPlace
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(0, classroom.BodyToEntity.Count)

[<Fact>]
let ``the active place cannot be made absent — the author switches first`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace

    // `classroomPlace` is active; removing it is refused (FR-011).
    let mutable raised = false
    try GameplayState.deleteZone shared &state classroomPlace with _ -> raised <- true
    Assert.True raised
    Assert.True(state.Zones.ContainsKey classroomPlace)

    // Switch away, then it can be removed.
    GameplayState.switchZone shared &state mainPlace
    GameplayState.deleteZone shared &state classroomPlace
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

// ── The one undo history (spec 048) ──

[<Fact>]
let ``switching zones leaves the one undo history alone`` () =
    // The per-zone swap is gone: an edit recorded in one zone is still on the history after moving to another,
    // which is what lets it be undone later (see the cross-zone case below).
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace

    let cmd = Command.Transform (state.ActiveZone, actorRef 0u 0u, transformIdentity, { transformIdentity with Position = Vector3.One })
    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo cmd }
    Assert.False(List.isEmpty state.Editor.Undo.Applied)

    GameplayState.switchZone shared &state mainPlace
    Assert.False(List.isEmpty state.Editor.Undo.Applied) // nothing parked, nothing loaded

    GameplayState.switchZone shared &state classroomPlace
    Assert.False(List.isEmpty state.Editor.Undo.Applied)

// ── The cue's steps on the one history (spec 049) ──

[<Fact>]
let ``a play prunes the cue's steps and leaves a zone step undoable`` () =
    // SC-003 / FR-005, FR-010. A `SetCue` step is stale the moment the cue advances, so it goes from the
    // history on the way into play — while a zone step is unaffected and must survive.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let lightBefore = zone.Light
    let lightAfter = { lightBefore with Pitch = 20.0f }

    do Undo.commit shared &state (SetCue (Cue.Fin, Cue.Wait 1.0))
    do Undo.commit shared &state (SetLight (state.ActiveZone, lightBefore, lightAfter))
    Assert.Equal(2, List.length state.Editor.Undo.Applied)
    Assert.Equal(lightAfter, zone.Light)

    do Undo.pruneCueSteps &state

    // The cue contributes no step, and the zone step is still on the history.
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    match state.Editor.Undo.Applied with
    | [ SetLight _ ] -> ()
    | other -> Assert.Fail(sprintf "expected the zone step to survive the prune, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal(lightBefore, zone.Light)

[<Fact>]
let ``a pruned cue step goes from the redo side too`` () =
    // FR-005: both sides. A cue edit taken back is still a cue step, and is dropped all the same.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    do Undo.commit shared &state (SetCue (Cue.Fin, Cue.Wait 1.0))
    do Undo.undoHistory shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Redo) // the cue step, undone

    do Undo.pruneCueSteps &state
    Assert.Equal(0, List.length state.Editor.Undo.Applied)
    Assert.Equal(0, List.length state.Editor.Undo.Redo)

[<Fact>]
let ``pruning a history with no cue steps changes nothing`` () =
    let mutable state = newState ()
    do Undo.pruneCueSteps &state
    Assert.Equal(0, List.length state.Editor.Undo.Applied)
    Assert.Equal(0, List.length state.Editor.Undo.Redo)

[<Fact>]
let ``a play with no cue edits leaves the history exactly as it was`` () =
    // US3/AC2. The prune removes cue steps and nothing else, so a history that holds only zone steps is
    // untouched — in count, in order, and on both sides.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let light = zone.Light

    do Undo.commit shared &state (SetLight (state.ActiveZone, light, { light with Pitch = 10.0f }))
    GameplayState.addZone shared &state classroomPlace // direct here; the editor records a `ZoneAdd`
    do Undo.commit shared &state (ZoneMove (classroomPlace, mainPlace))
    do Undo.undoHistory shared &state // so the redo side is non-empty too

    do Undo.pruneCueSteps &state

    match state.Editor.Undo.Applied, state.Editor.Undo.Redo with
    | [ SetLight _ ], [ ZoneMove (classroomPlace, mainPlace) ] -> ()
    | applied, redo -> Assert.Fail(sprintf "expected the history untouched, got applied %A, redo %A" applied redo)

// ── The runner skips a step it cannot carry out (spec 080, US4) ──

[<Fact>]
let ``undo and redo skip a step whose place a runtime change removed`` () =
    // A play session's cue changes places with no history step, so a recorded step can name a place that is
    // now absent. The runner skips it and reports, rather than ending the run.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace // classroom is active and present
    let cmd = Command.Transform (classroomPlace, actorRef 0u 0u, transformIdentity, { transformIdentity with Position = Vector3.One })
    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo cmd }

    // The effect a cue's `RemoveZone` has: leave the place, then make it absent.
    GameplayState.switchZone shared &state mainPlace
    GameplayState.deleteZone shared &state classroomPlace
    Assert.False(state.Zones.ContainsKey classroomPlace)

    // Both steppers walk past the stale step without throwing.
    do Undo.undoHistory shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Redo)
    do Undo.redoHistory shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

[<Fact>]
let ``undo of a zone move skips when its place is gone`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace
    do Undo.commit shared &state (ZoneMove (classroomPlace, mainPlace)) // now active is main
    GameplayState.deleteZone shared &state classroomPlace

    // Undoing the move would switch back to classroom, which is gone: skip it rather than abort.
    do Undo.undoHistory shared &state
    Assert.Equal(mainPlace, state.ActiveZone)

// ── Per-zone player designation ──

[<Fact>]
let ``a player designation is per zone and never aliases a same-index actor elsewhere`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let mainActor = main.Actors.Add(actor "player")
    main.Player <- ValueSome mainActor
    Assert.True(Systems.isPlayerLive main)

    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    // Same slot index and generation as `main`'s actor, but no designation here.
    let classroomActor = classroom.Actors.Add(actor "other")
    Assert.Equal(mainActor.Index, classroomActor.Index)
    Assert.False(Systems.isPlayerLive classroom)
    Assert.True(Systems.isPlayerLive main)

    classroom.Player <- ValueSome classroomActor
    Assert.True(Systems.isPlayerLive classroom)

[<Fact>]
let ``an edit in one zone is undone after a move, in the order the edits were made`` () =
    // The one history (spec 048): switching zones does not park or discard anything, and the moves themselves
    // are steps — so an edit made before moving away is still reachable afterwards.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()

    // An edit in `main`.
    let main = GameplayState.activeZone state
    let mainActor = main.Actors.Add(actor "player")
    do Undo.commit shared &state (SetPlayer (state.ActiveZone, ValueNone, ValueSome mainActor))
    Assert.Equal(ValueSome mainActor, main.Player)

    // A move to `classroom`, itself a step.
    GameplayState.addZone shared &state classroomPlace
    do Undo.commit shared &state (ZoneMove (mainPlace, classroomPlace))
    let classroom = GameplayState.activeZone state

    // An edit in `classroom`.
    let before = classroom.Light
    do Undo.commit shared &state (SetLight (state.ActiveZone, before, { before with Pitch = 20.0f }))
    Assert.NotEqual(before, classroom.Light)

    // The first undo takes back classroom's edit, with classroom still on screen.
    do Undo.undoHistory shared &state
    Assert.Equal(before, classroom.Light)
    Assert.Equal(classroomPlace, state.ActiveZone)

    // The second steps back over the move, carrying the view to `main` — where the first edit is now reachable,
    // which is the whole point: no edit is stranded by moving away.
    do Undo.undoHistory shared &state
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(ValueSome mainActor, main.Player)

    // The third takes back the edit made in `main`.
    do Undo.undoHistory shared &state
    Assert.True(ValueOption.isNone main.Player)

    // Redo replays them in the order they were made, with the view following.
    do Undo.redoHistory shared &state
    Assert.Equal(ValueSome mainActor, main.Player)
    Assert.Equal(mainPlace, state.ActiveZone)
    do Undo.redoHistory shared &state
    Assert.Equal(classroomPlace, state.ActiveZone)
    do Undo.redoHistory shared &state
    Assert.NotEqual(before, classroom.Light)

[<Fact>]
let ``each move is its own step, and moving away parks nothing`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace // direct here; US2 makes the editor's add a step
    do Undo.commit shared &state (ZoneMove (classroomPlace, mainPlace))
    Assert.Equal(mainPlace, state.ActiveZone)

    // Exactly one step: the move, and nothing parked by the switch it caused.
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

    do Undo.undoHistory shared &state
    Assert.Equal(classroomPlace, state.ActiveZone)
    Assert.Equal(0, List.length state.Editor.Undo.Applied)
    Assert.Equal(1, List.length state.Editor.Undo.Redo)

    do Undo.redoHistory shared &state
    Assert.Equal(mainPlace, state.ActiveZone)

[<Fact>]
let ``adding a zone and undoing it leaves the zones and the active zone as they were`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let before = state.Zones.Count

    do Undo.commit shared &state (ZoneAdd (mainPlace, atriumPlace))
    Assert.True(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(atriumPlace, state.ActiveZone)

    // One undo takes back the add **and** the zone change it caused: one click, one step (research D3).
    do Undo.undoHistory shared &state
    Assert.False(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(before, state.Zones.Count)

    do Undo.redoHistory shared &state
    Assert.True(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(atriumPlace, state.ActiveZone)

// ── A zone naming an unknown environment asset reports a failed layer without halting (spec 114) ──

[<Fact>]
let ``a switch to a zone naming an unknown environment asset reports a failed layer without halting`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()

    let absent : EnvironmentLayer =
        { Id = 1u
          Name = "room"
          AssetId = "missing"
          Placement = transformIdentity
          Settings = defaultLayerSettings
          Link = Linked
          PartEpoch = 1u
          Parts = SlotMap<Prop>(4u)
          SourceRevision = 0UL
          State = Active }
    let mainZone = state.Zones.[mainPlace]
    mainZone.Layers <- [| absent |]
    mainZone.LayerCount <- 1
    mainZone.NextEpoch <- 1u

    GameplayState.addZone shared &state classroomPlace
    Assert.Equal(classroomPlace, state.ActiveZone)
    GameplayState.switchZone shared &state mainPlace
    Assert.Equal(mainPlace, state.ActiveZone)
    let layer = (Zone.tryLayer mainZone absent.Id).Value
    match layer.State with
    | LayerState.Failed reason -> Assert.Contains("unknown environment asset", reason)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    match Zone.environmentStatus mainPlace mainZone with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        Assert.Equal("room", failures.[0].Layer)
        Assert.Equal("missing", failures.[0].Source)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)

[<Fact>]
let ``deleting a zone and undoing restores its entities, environment and light`` () =
    let assets = roomAssets ()
    // A placed prop asset too, so the round trip covers a prop as well as the environment's own part.
    assets.Props.["crate"] <- crateAsset ()
    let shared = sharedState assets
    let mutable state = newState ()

    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    let layerId = installLinked classroom state.Physics shared.Assets "room" "room"
    let partRef' = partRef (Zone.tryLayer classroom layerId).Value.PartEpoch 0u 0u
    let propRef' = Zone.spawnProp classroom state.Physics shared.Assets (entity "crate") "crate"
    let waypointRef' = Zone.spawnWaypoint classroom (entity "path")
    let triggerRef' = Zone.spawnTrigger classroom (entity "area")
    let light = { classroom.Light with Pitch = 33.0f }
    classroom.Light <- light
    Assert.True(Zone.isAlive classroom partRef')

    // Switch away first: the active place cannot be made absent (FR-011).
    GameplayState.switchZone shared &state mainPlace

    // Delete it: one step, carrying everything needed to put it back.
    do Undo.commit shared &state (ZoneDelete (mainPlace, classroomPlace, Zone.captureZone state.Zones.[classroomPlace]))
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

    // Undo: the zone is back with its entities at the **same refs** — so a ref held before the delete still
    // resolves (FR-009) — and the same environment, light and player designation. It is restored, not switched
    // to, so the active place is unchanged.
    do Undo.undoHistory shared &state
    Assert.True(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)
    let restored = state.Zones.[classroomPlace]
    Assert.True(Zone.isAlive restored partRef')
    Assert.True(Zone.isAlive restored propRef')
    Assert.True(Zone.isAlive restored waypointRef')
    Assert.True(Zone.isAlive restored triggerRef')
    Assert.Equal(light, restored.Light)

    // Redo deletes it again.
    do Undo.redoHistory shared &state
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

[<Fact>]
let ``deleting an inactive zone and undoing leaves the active zone alone`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace
    GameplayState.switchZone shared &state mainPlace

    // `previous` is the zone active at the time — `main` — because the deleted zone is not the active one.
    do Undo.commit shared &state (ZoneDelete (mainPlace, classroomPlace, Zone.captureZone state.Zones.[classroomPlace]))
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

    do Undo.undoHistory shared &state
    Assert.True(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone) // restored, but not switched to

    do Undo.redoHistory shared &state
    Assert.False(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

[<Fact>]
let ``a zone's contents carry its actors and its player designation`` () =
    // SC-003's actor clause, at the half the headless envelope reaches. `captureZone` reads the actor's ref and
    // authored state and the designation; *restoring* an actor is the other half and needs a renderer, which
    // `ActorRender.create` builds from the GPU device (`SDL.CreateGPUBuffer`) — so a restore is outside this
    // envelope, and `quickstart.md`'s step 3 is where the restored actor is seen by hand.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let handle = zone.Actors.Add(actor "pupil")
    zone.Player <- ValueSome handle

    let contents = Zone.captureZone zone
    Assert.Equal(1, List.length contents.Actors)
    let ref', captured = List.head contents.Actors
    Assert.Equal(handle.Index, ref'.Index)
    Assert.Equal((zone.Actors.Get handle).State, captured)
    Assert.Equal(ValueSome handle, contents.Player)

    // And `occupyZone` puts the designation back — a field of its own, which needs no actor to restore.
    let target = Zone.create ()
    do Zone.occupyZone target state.Physics shared.Assets { contents with Actors = [] }
    Assert.Equal(ValueSome handle, target.Player)

[<Fact>]
let ``undo and redo with nothing on their side are no-ops`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let activeZoneAtStart = state.ActiveZone

    do Undo.undoHistory shared &state
    do Undo.redoHistory shared &state
    do Undo.undoHistory shared &state

    Assert.True(List.isEmpty state.Editor.Undo.Applied)
    Assert.True(List.isEmpty state.Editor.Undo.Redo)
    Assert.Equal(activeZoneAtStart, state.ActiveZone)

[<Fact>]
let ``undoing through the whole history returns the project to where it started`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let lightAtStart = main.Light

    // A session that touches every kind of step: add a zone, move between zones, edit one, delete the added one.
    do Undo.commit shared &state (ZoneAdd (mainPlace, atriumPlace))
    do Undo.commit shared &state (ZoneMove (atriumPlace, mainPlace))
    do Undo.commit shared &state (SetLight (state.ActiveZone, lightAtStart, { lightAtStart with Pitch = 10.0f }))
    do Undo.commit shared &state (ZoneDelete (mainPlace, atriumPlace, Zone.captureZone state.Zones.[atriumPlace]))
    Assert.False(state.Zones.ContainsKey atriumPlace)

    // Undo the whole session: the project is exactly as it began, zones and entities included.
    for _ in 1 .. 4 do Undo.undoHistory shared &state
    Assert.Equal(1, state.Zones.Count)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(lightAtStart, main.Light)
    Assert.True(List.isEmpty state.Editor.Undo.Applied)

    // A new edit after the undos clears the redo side.
    do Undo.commit shared &state (SetLight (state.ActiveZone, lightAtStart, { lightAtStart with Pitch = 5.0f }))
    Assert.True(List.isEmpty state.Editor.Undo.Redo)

[<Fact>]
let ``switching re-frames the camera on the incoming zone`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()

    // A designated player in `classroom` at a known position.
    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    let handle = classroom.Actors.Add(actor "player")
    let a = &classroom.Actors.Get handle
    a <- { a with State.Base.Transform = { a.State.Base.Transform with Position = Vector3(8.0f, 0.0f, 8.0f) } }
    classroom.Player <- ValueSome handle

    // Switch away and move the camera, then switch back: the camera pivots on the
    // incoming zone's designated player (feet + follow height).
    GameplayState.switchZone shared &state mainPlace
    state.Camera <- { state.Camera with Target = Vector3(2.0f, 2.0f, 2.0f) }
    GameplayState.switchZone shared &state classroomPlace

    Assert.Equal(Vector3(8.0f, state.Follow.Height, 8.0f), state.Camera.Target)

// ── Commands carry the zone they act on (spec 077) ──

[<Fact>]
let ``a content step acts on its named place while another is active`` () =
    // US1. The step is recorded against `main` and is the top of the stack; `classroom` is made active
    // directly (no `ZoneMove` step), so undoing reaches the content step while a different place is active.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let lightBefore = main.Light

    do Undo.commit shared &state (SetLight (mainPlace, lightBefore, { lightBefore with Pitch = 42.0f }))
    GameplayState.addZone shared &state classroomPlace
    Assert.Equal(classroomPlace, state.ActiveZone)

    let cameraBefore = state.Camera
    let selectionBefore = state.Editor.Selection

    do Undo.undoHistory shared &state
    Assert.Equal(lightBefore, main.Light)                 // reversed in the place it names
    Assert.Equal(classroomPlace, state.ActiveZone)        // not disturbed
    Assert.Equal(cameraBefore, state.Camera)
    Assert.Equal(selectionBefore, state.Editor.Selection)

    do Undo.redoHistory shared &state
    Assert.Equal({ lightBefore with Pitch = 42.0f }, main.Light)
    Assert.Equal(classroomPlace, state.ActiveZone)

[<Fact>]
let ``undoing a zone delete rebuilds the zone in place without switching`` () =
    // FR-014, SC-006. The zone is restored at its own place; a temporary switch would re-frame the camera
    // and clear the selection, so both are asserted unchanged.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace
    GameplayState.switchZone shared &state mainPlace
    let classroom = state.Zones.[classroomPlace]
    let classroomLight = { classroom.Light with Pitch = 33.0f }
    classroom.Light <- classroomLight
    let marker = Zone.spawnWaypoint (GameplayState.activeZone state) (entity "marker")
    state.Editor <- { state.Editor with Selection = Some marker }

    do Undo.commit shared &state (ZoneDelete (mainPlace, classroomPlace, Zone.captureZone classroom))
    Assert.False(state.Zones.ContainsKey classroomPlace)

    let cameraBefore = state.Camera
    do Undo.undoHistory shared &state

    Assert.True(state.Zones.ContainsKey classroomPlace)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(cameraBefore, state.Camera)
    Assert.Equal(Some marker, state.Editor.Selection)          // a temporary switch would have cleared it
    Assert.Equal(classroomLight, state.Zones.[classroomPlace].Light)

[<Fact>]
let ``a batch may span places, applied and reversed as one step`` () =
    // US2, SC-002. The batch's second command acts on a place that is not active.
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state classroomPlace
    GameplayState.switchZone shared &state mainPlace
    let main = state.Zones.[mainPlace]
    let classroom = state.Zones.[classroomPlace]
    let mainLight = main.Light
    let classroomLight = classroom.Light
    let mainAfter = { mainLight with Pitch = 11.0f }
    let classroomAfter = { classroomLight with Pitch = 22.0f }

    do Undo.commit shared &state (Batch [ SetLight (mainPlace, mainLight, mainAfter); SetLight (classroomPlace, classroomLight, classroomAfter) ])
    Assert.Equal(mainAfter, main.Light)
    Assert.Equal(classroomAfter, classroom.Light)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

    let cameraBefore = state.Camera
    do Undo.undoHistory shared &state
    Assert.Equal(mainLight, main.Light)
    Assert.Equal(classroomLight, classroom.Light)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.Equal(cameraBefore, state.Camera)

    do Undo.redoHistory shared &state
    Assert.Equal(mainAfter, main.Light)
    Assert.Equal(classroomAfter, classroom.Light)
    Assert.Equal(mainPlace, state.ActiveZone)

// ── Clearing the world (spec 084) ──

[<Fact>]
let ``clearing the world retires every zone and resets the cue, to one empty active start zone`` () =
    let assets = roomAssets ()
    assets.Props.["crate"] <- crateAsset ()
    let shared = sharedState assets
    let mutable state = newState ()

    // A second zone with an environment, a placed prop, a waypoint, a trigger and a non-default light.
    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    let layerId = installLinked classroom state.Physics shared.Assets "room" "room"
    let partRef' = partRef (Zone.tryLayer classroom layerId).Value.PartEpoch 0u 0u
    let propRef' = Zone.spawnProp classroom state.Physics shared.Assets (entity "crate") "crate"
    let waypointRef' = Zone.spawnWaypoint classroom (entity "path")
    let triggerRef' = Zone.spawnTrigger classroom (entity "area")
    classroom.Light <- { classroom.Light with Pitch = 33.0f }

    // A running (non-empty) cue, a selection, and a camera to be left alone.
    state.Cue <- Cue.Wait 1.0
    state.Editor <- { state.Editor with Selection = Some propRef' }
    let cameraBefore = state.Camera

    do Undo.clearZones shared &state

    // One empty start zone, active, with the default light and no player.
    Assert.Equal(1, state.Zones.Count)
    Assert.Equal(GameplayState.startZone, state.ActiveZone)
    let fresh = GameplayState.activeZone state
    Assert.Equal(0u, fresh.Actors.Count)
    Assert.Equal(0u, fresh.Props.Count)
    Assert.Equal(0u, fresh.Waypoints.Count)
    Assert.Equal(0u, fresh.Triggers.Count)
    Assert.Equal(0, fresh.LayerCount)
    Assert.Equal(Texture.defaultLight, fresh.Light)
    Assert.True(ValueOption.isNone fresh.Player)

    // The cue is reset, the camera left where it is, the selection dropped, and the environment released.
    Assert.True(state.Cue.IsFin)
    Assert.Equal(cameraBefore, state.Camera)
    Assert.Equal(None, state.Editor.Selection)
    Assert.False(Assets.isEnvironmentResident shared.Assets "room")

    // Exactly one step on the history.
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

[<Fact>]
let ``undoing a clear restores every zone and the cue, and redo clears again`` () =
    let assets = roomAssets ()
    assets.Props.["crate"] <- crateAsset ()
    let shared = sharedState assets
    let mutable state = newState ()

    GameplayState.addZone shared &state classroomPlace
    let classroom = GameplayState.activeZone state
    let layerId = installLinked classroom state.Physics shared.Assets "room" "room"
    let partRef' = partRef (Zone.tryLayer classroom layerId).Value.PartEpoch 0u 0u
    let propRef' = Zone.spawnProp classroom state.Physics shared.Assets (entity "crate") "crate"
    let waypointRef' = Zone.spawnWaypoint classroom (entity "path")
    let triggerRef' = Zone.spawnTrigger classroom (entity "area")
    let light = { classroom.Light with Pitch = 33.0f }
    classroom.Light <- light
    state.Cue <- Cue.Wait 1.0

    let zonesBefore = state.Zones.Count
    Assert.Equal(classroomPlace, state.ActiveZone)

    // One clear = one step (a `Batch` of `ZonesClear` and `SetCue`).
    do Undo.clearZones shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    Assert.Equal(1, state.Zones.Count)
    Assert.True(state.Cue.IsFin)

    // Undo restores both zones with contents at the same refs, the previous active place, and the cue.
    do Undo.undoHistory shared &state
    Assert.Equal(zonesBefore, state.Zones.Count)
    Assert.Equal(classroomPlace, state.ActiveZone)
    let restored = state.Zones.[classroomPlace]
    Assert.True(Zone.isAlive restored partRef')
    Assert.True(Zone.isAlive restored propRef')
    Assert.True(Zone.isAlive restored waypointRef')
    Assert.True(Zone.isAlive restored triggerRef')
    Assert.Equal(light, restored.Light)
    Assert.False(state.Cue.IsFin)

    // Redo clears again.
    do Undo.redoHistory shared &state
    Assert.Equal(1, state.Zones.Count)
    Assert.Equal(GameplayState.startZone, state.ActiveZone)
    Assert.True(state.Cue.IsFin)

// ── State-owned caches (spec 105) ──

[<Fact>]
let ``two created gameplay states own independent editor caches and pinned environment`` () =
    let mutable first = newState ()
    let mutable second = newState ()

    Assert.False(obj.ReferenceEquals(first.Editor.CueRows, second.Editor.CueRows))
    Assert.False(obj.ReferenceEquals(first.Project, second.Project))
    Assert.Equal("", first.PinnedZone)
    Assert.Equal(0, first.PinnedSources.Length)
    Assert.Equal("", second.PinnedZone)
    Assert.Equal(0, second.PinnedSources.Length)

    first.Editor.CueRows.["cue"] <- (Cue.Fin, [])
    first.Editor.TransformCache <- ValueSome transformIdentity
    first.PinnedZone <- "room"
    first.PinnedSources <- [| "room" |]

    Assert.False(second.Editor.CueRows.ContainsKey "cue")
    Assert.Equal(ValueNone, second.Editor.TransformCache)
    Assert.Equal("", second.PinnedZone)
    Assert.Equal(0, second.PinnedSources.Length)

// ── Layer residency orchestration (spec 114 US2) ──

let private loadedRoom (shared: SharedState.SharedState) =
    match shared.Assets.Environments.["room"].Residency with
    | EnvironmentAsset.Resident loaded -> loaded
    | _ -> failwith "room fixture is not resident"

let private roomAndTwinAssets () : Assets.AssetManager =
    managerWith [] []
        [ "room", roomAsset ()
          "twin", residentAsset "twin" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] ]

let private placedLayer (zone: Zone.Zone) (assetId: string) (name: string) (position: Vector3) : EnvironmentLayer =
    let layer = Zone.createLayer zone assetId name
    { layer with Placement = { transformIdentity with Position = position } }

let private partNames (layer: EnvironmentLayer) : string list =
    let names = ResizeArray<string>()
    layer.Parts.IteriAlive (fun _ _ p -> names.Add p.State.Base.Name)
    List.ofSeq names

let private findAsset (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists(candidate) then Some candidate
        else if dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo(AppContext.BaseDirectory)) 0 with
    | Some path -> path
    | None -> failwithf "%s not found relative to the test output directory" relative

[<Fact>]
let ``active pin cache refreshes only on layer revision changes and preserves then releases shared sources`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let first = Zone.createLayer zone "room" "first"
    GameplayState.addLayer shared &state mainPlace first
    Assert.Equal(mainPlace, state.PinnedZone)
    Assert.Equal([| "room" |], state.PinnedSources)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.Equal(1UL, zone.LayersRevision)

    // An unchanged cache does no work and allocates nothing.
    Assert.Equal(1UL, state.PinnedRevision)
    let pinnedRef = state.PinnedSources
    for _ in 1 .. 100 do GameplayState.refreshPinned shared &state
    let before = GC.GetAllocatedBytesForCurrentThread()
    for _ in 1 .. 1000 do GameplayState.refreshPinned shared &state
    let after = GC.GetAllocatedBytesForCurrentThread()
    Assert.True(obj.ReferenceEquals(pinnedRef, state.PinnedSources))
    Assert.Equal(before, after)
    Assert.Equal(1UL, zone.LayersRevision)

    // A repeated source in one zone is pinned once; removing one owner keeps it resident.
    GameplayState.addLayer shared &state mainPlace (Zone.createLayer zone "room" "second")
    Assert.Equal(1, state.PinnedSources.Length)
    Assert.Equal(1, shared.Assets.PinnedIds.Count)
    GameplayState.deleteLayer shared &state mainPlace first.Id
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.Equal(1, state.PinnedSources.Length)
    let last = zone.Layers.[0].Id
    GameplayState.deleteLayer shared &state mainPlace last
    Assert.Equal(0, state.PinnedSources.Length)
    Assert.False(shared.Assets.PinnedIds.Contains "room")
    Assert.False(Assets.isEnvironmentResident shared.Assets "room")

[<Fact>]
let ``twenty direct switches between zones sharing a loaded source keep it protected and placements distinct`` () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = sharedState assets
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let p1 = Vector3(1.0f, 0.0f, 0.0f)
    let p2 = Vector3(2.0f, 0.0f, 0.0f)
    GameplayState.addLayer shared &state mainPlace (placedLayer main "room" "main-room" p1)
    GameplayState.addZone shared &state "other"
    let other = state.Zones.["other"]
    GameplayState.addLayer shared &state "other" (placedLayer other "room" "other-room" p2)

    for i in 1 .. 20 do
        let next = if i % 2 = 0 then mainPlace else "other"
        GameplayState.switchZone shared &state next
        Assert.True(shared.Assets.PinnedIds.Contains "room")
        Assert.True(Assets.isEnvironmentResident shared.Assets "room")
        Assert.True(shared.Assets.Pool.IsNone) // resident source was touched, never loaded again
    Assert.Equal(1u, main.Layers.[0].Parts.Count)
    Assert.Equal(1u, other.Layers.[0].Parts.Count)
    Assert.Equal({ transformIdentity with Position = p1 }, main.Layers.[0].Placement)
    Assert.Equal({ transformIdentity with Position = p2 }, other.Layers.[0].Placement)
    Assert.Equal(LayerState.Active, main.Layers.[0].State)
    Assert.Equal(LayerState.Active, other.Layers.[0].State)

[<Fact>]
let ``zone delete and world replacement release only sources no remaining present layer references`` () =
    let shared = sharedState (roomAndTwinAssets ())
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    GameplayState.addLayer shared &state mainPlace (Zone.createLayer main "room" "main-room")
    GameplayState.addZone shared &state "other"
    let other = state.Zones.["other"]
    GameplayState.addLayer shared &state "other" (Zone.createLayer other "twin" "other-room")
    GameplayState.switchZone shared &state mainPlace
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "twin")

    GameplayState.deleteZone shared &state "other"
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.False(Assets.isEnvironmentResident shared.Assets "twin")
    Assert.Equal([| "room" |], state.PinnedSources)

    // Deleting one of two owners keeps the shared source resident while the final owner releases it.
    let sharedOnly = sharedState (roomAssets ())
    let mutable state2 = newState ()
    let main2 = GameplayState.activeZone state2
    GameplayState.addLayer sharedOnly &state2 mainPlace (Zone.createLayer main2 "room" "main-room")
    GameplayState.addZone sharedOnly &state2 "other"
    let other2 = state2.Zones.["other"]
    GameplayState.addLayer sharedOnly &state2 "other" (Zone.createLayer other2 "room" "other-room")
    GameplayState.switchZone sharedOnly &state2 mainPlace
    GameplayState.deleteZone sharedOnly &state2 "other"
    Assert.True(Assets.isEnvironmentResident sharedOnly.Assets "room")
    Assert.True(sharedOnly.Assets.PinnedIds.Contains "room")

    // World clear/replace keeps incoming sources and releases retired ones.
    GameplayState.addZone shared &state "other"
    let other3 = state.Zones.["other"]
    GameplayState.addLayer shared &state "other" (Zone.createLayer other3 "twin" "other-room")
    GameplayState.switchZone shared &state mainPlace
    let contents = Zone.captureZone main
    GameplayState.replaceZones shared &state [ (mainPlace, contents) ] mainPlace
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.False(Assets.isEnvironmentResident shared.Assets "twin")
    Assert.Equal([| "room" |], state.PinnedSources)

[<Fact>]
let ``eviction deactivates the layer and its return restores parts placement and collision without duplicates`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let placed = { transformIdentity with Position = Vector3(2.0f, 3.0f, 4.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let layer = placedLayer zone "room" "room" Vector3.Zero
    let layer = { layer with Placement = placed }
    GameplayState.addLayer shared &state mainPlace layer
    Assert.Equal(1, zone.BodyToEntity.Count)
    let loaded = loadedRoom shared

    // The source is evicted/loading while the layer still says Active: reconcile tears down resources.
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let evicted = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Loading, evicted.State)
    Assert.Equal(1u, evicted.Parts.Count)
    Assert.True((evicted.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True(zone.Batch.Dirty)

    // The source returns: placement/settings/parts restore once, with no duplicate bodies or refs.
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.Equal(placed, restored.Placement)
    Assert.Equal(defaultLayerSettings, restored.Settings)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.True(Zone.isAlive zone (partRef restored.PartEpoch 0u 0u))

[<Fact>]
let ``removing a loading layer drops its selection and a replacement receives a fresh epoch`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let layer = Zone.createLayer zone "room" "room"
    GameplayState.addLayer shared &state mainPlace layer
    let oldLayer = (Zone.tryLayer zone layer.Id).Value
    let oldRef = partRef oldLayer.PartEpoch 0u 0u
    let loaded = loadedRoom shared
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    state.Editor <- { state.Editor with Selection = Some oldRef }

    Selection.removeLayer shared &state layer.Id
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(0, zone.LayerCount)

    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    GameplayState.addLayer shared &state mainPlace (Zone.createLayer zone "room" "room")
    let replacement = zone.Layers.[0]
    Assert.NotEqual<uint32>(oldLayer.Id, replacement.Id)
    Assert.NotEqual<uint32>(oldLayer.PartEpoch, replacement.PartEpoch)
    Assert.Equal(LayerState.Active, replacement.State)
    Assert.Equal(1u, replacement.Parts.Count)
    Assert.True(Zone.isAlive zone (partRef replacement.PartEpoch 0u 0u))
    Assert.False(Zone.isAlive zone oldRef)

[<Fact>]
let ``an unknown source becomes a failed layer preserving its settings while other layers remain usable`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let live = Zone.createLayer zone "room" "live"
    GameplayState.addLayer shared &state mainPlace live
    let settings = { defaultLayerSettings with Visible = false; Collision = false; Locked = true }
    let placement = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    let broken = Zone.createLayer zone "missing" "broken"
    let broken = { broken with Placement = placement; Settings = settings }
    GameplayState.addLayer shared &state mainPlace broken

    let stored = (Zone.tryLayer zone broken.Id).Value
    match stored.State with
    | LayerState.Failed reason -> Assert.Contains("unknown environment asset", reason)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(placement, stored.Placement)
    Assert.Equal(settings, stored.Settings)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone live.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer zone live.Id).Value.Parts.Count)
    match Zone.environmentStatus mainPlace zone with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        let failure = failures.[0]
        Assert.Equal(mainPlace, failure.Zone)
        Assert.Equal("broken", failure.Layer)
        Assert.Equal("missing", failure.Source)
        Assert.Contains("unknown environment asset", failure.Reason)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)

    // A failed layer is report-only: zone switching still completes normally.
    GameplayState.addZone shared &state "other"
    GameplayState.switchZone shared &state mainPlace
    Assert.Equal(mainPlace, state.ActiveZone)

[<Fact>]
let ``seventeen layers from distinct resident sources become active and survive replacing the middle`` () =
    let assets =
        managerWith [] []
            [ for i in 0 .. 17 ->
                sprintf "asset-%d" i, residentAsset (sprintf "asset-%d" i) [| triangleSubmesh () |] [| environmentPart "p" 0 1 |] ]
    let shared = sharedState assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let ids =
        [ for i in 0 .. 16 do
            let layer = placedLayer zone (sprintf "asset-%d" i) (sprintf "layer-%d" i) (Vector3(float32 i * 0.1f, 0.0f, 0.0f))
            GameplayState.addLayer shared &state mainPlace layer
            yield layer.Id ]
    Assert.Equal(17, zone.LayerCount)
    for i in 0 .. zone.LayerCount - 1 do
        Assert.Equal(LayerState.Active, zone.Layers.[i].State)
        Assert.Equal(1u, zone.Layers.[i].Parts.Count)
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)
    let survivors =
        [ for i in 0 .. zone.LayerCount - 1 do
            if i <> 8 then
                let layer = zone.Layers.[i]
                yield layer.Id, layer.PartEpoch, layer.Placement, partRef layer.PartEpoch 0u 0u ]

    GameplayState.deleteLayer shared &state mainPlace ids.[8]
    GameplayState.addLayer shared &state mainPlace (placedLayer zone "asset-17" "layer-17" Vector3.Zero)
    Assert.Equal(17, zone.LayerCount)
    for (id, epoch, placement, reference) in survivors do
        let layer = (Zone.tryLayer zone id).Value
        Assert.Equal(epoch, layer.PartEpoch)
        Assert.Equal(placement, layer.Placement)
        Assert.Equal(LayerState.Active, layer.State)
        Assert.True(Zone.isAlive zone reference)
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)

[<Fact>]
let ``linked layers in two rooms refresh to a revised source layout at their own placements`` () =
    let assets = managerWith [] [] [ "grounds", residentAsset "grounds" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] ]
    let shared = sharedState assets
    let mutable state = newState ()
    let mainZone = GameplayState.activeZone state
    let p1 = { transformIdentity with Position = Vector3(0.0f, 0.0f, 0.0f) }
    let p2 = { transformIdentity with Position = Vector3(8.0f, 0.0f, 0.0f) }
    let s1 = defaultLayerSettings
    let s2 = { defaultLayerSettings with Visible = false }
    let roomA = { placedLayer mainZone "grounds" "room-a" p1.Position with Placement = p1; Settings = s1 }
    GameplayState.addLayer shared &state mainPlace roomA
    GameplayState.addZone shared &state "other"
    let otherZone = state.Zones.["other"]
    let roomB = { placedLayer otherZone "grounds" "room-b" p2.Position with Placement = p2; Settings = s2 }
    GameplayState.addLayer shared &state "other" roomB
    GameplayState.switchZone shared &state mainPlace
    let beforeA = (Zone.tryLayer mainZone roomA.Id).Value
    let beforeB = (Zone.tryLayer otherZone roomB.Id).Value
    Assert.Equal(1u, beforeA.Parts.Count)
    Assert.Equal(1u, beforeB.Parts.Count)
    Assert.Equal<string list>([ "wall" ], partNames beforeA)
    Assert.Equal<string list>([ "wall" ], partNames beforeB)

    // Evict the source while room A is active: its resources tear down but its layout is retained.
    shared.Assets.Environments.["grounds"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace mainZone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer mainZone roomA.Id).Value.State)

    // A revised source (with a building added) becomes resident while room B stays inactive.
    let revised = residentAsset "grounds"
                    [| triangleSubmesh (); triangleSubmesh () |]
                    [| environmentPart "wall" 0 1; environmentPart "building" 1 1 |]
    shared.Assets.Environments.["grounds"].Residency <- revised.Residency
    do Zone.reconcileLayers mainPlace mainZone state.Physics shared.Assets
    let refreshedA = (Zone.tryLayer mainZone roomA.Id).Value
    Assert.Equal(LayerState.Active, refreshedA.State)
    Assert.Equal(2u, refreshedA.Parts.Count)
    Assert.Equal<string list>([ "wall"; "building" ], partNames refreshedA)
    Assert.Equal(roomA.Id, refreshedA.Id)
    Assert.Equal(beforeA.PartEpoch, refreshedA.PartEpoch)
    Assert.Equal(p1, refreshedA.Placement)
    Assert.Equal(s1, refreshedA.Settings)
    Assert.Equal(2, mainZone.BodyToEntity.Count)

    // Switching to the inactive room refreshes it too, keeping its distinct offset and settings.
    GameplayState.switchZone shared &state "other"
    let refreshedB = (Zone.tryLayer otherZone roomB.Id).Value
    Assert.Equal(LayerState.Active, refreshedB.State)
    Assert.Equal(2u, refreshedB.Parts.Count)
    Assert.Equal<string list>([ "wall"; "building" ], partNames refreshedB)
    Assert.Equal(roomB.Id, refreshedB.Id)
    Assert.Equal(beforeB.PartEpoch, refreshedB.PartEpoch)
    Assert.Equal(p2, refreshedB.Placement)
    Assert.Equal(s2, refreshedB.Settings)
    Assert.Equal(p1, (Zone.tryLayer mainZone roomA.Id).Value.Placement)

[<Fact>]
let ``supplied classroom and school grounds install as two ordered layers with 348 plus 458 owned parts`` () =
    let classroomModel = Gltf.load (findAsset "assets/environments/Classroom/Classroom.gltf")
    let schoolModel = Gltf.load (findAsset "assets/environments/SchoolGrounds/SchoolGrounds.gltf")
    Assert.Equal(348, classroomModel.Parts.Length)
    Assert.False(classroomModel.Parts |> Array.exists (fun part -> part.Name = "SummerCity"))
    Assert.Equal(458, schoolModel.Parts.Length)
    for prefix, expected in [ "Court backstop ", 15; "Promenade paving ", 19; "Fence end ", 1 ] do
        let parts = schoolModel.Parts |> Array.filter (fun part -> part.Name.StartsWith(prefix))
        Assert.Equal(expected, parts.Length)
        Assert.Equal(1, (parts |> Array.distinctBy (fun part -> part.SubmeshIndex)).Length)
    let trees = schoolModel.Parts |> Array.filter (fun part -> part.Name.Contains(" Tree ") || part.Name.StartsWith("Avenue planting"))
    Assert.Equal(200, trees.Length)
    Assert.Equal(4, (trees |> Array.distinctBy (fun part -> part.SubmeshIndex)).Length)
    let assets =
        managerWith [] [ "crate", crateAsset () ]
            [ "classroom", residentAssetFromModel "classroom" classroomModel
              "schoolgrounds", residentAssetFromModel "schoolgrounds" schoolModel ]
    let shared = sharedState assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let standalone = Zone.spawnProp zone state.Physics assets (entity "crate") "crate"
    let noCollision = { defaultLayerSettings with Collision = false }
    let classroom = { placedLayer zone "classroom" "classroom" Vector3.Zero with Settings = noCollision }
    let grounds = { placedLayer zone "schoolgrounds" "grounds" (Vector3(12.0f, 0.0f, 0.0f)) with Settings = noCollision }
    GameplayState.addLayer shared &state mainPlace classroom
    GameplayState.addLayer shared &state mainPlace grounds
    Assert.Equal(2, zone.LayerCount)
    Assert.Equal<string list>([ "classroom"; "grounds" ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Name ])
    let classroomStored = (Zone.tryLayer zone classroom.Id).Value
    let groundsStored = (Zone.tryLayer zone grounds.Id).Value
    Assert.Equal(LayerState.Active, classroomStored.State)
    Assert.Equal(LayerState.Active, groundsStored.State)
    Assert.Equal(348u, classroomStored.Parts.Count)
    Assert.Equal(458u, groundsStored.Parts.Count)

    // Ownership: every part resolves to its own layer and no part is shared between them.
    let ownCount (layer: EnvironmentLayer) : int =
        let mutable count = 0
        layer.Parts.IteriAlive (fun index generation _ ->
            let reference = partRef layer.PartEpoch index generation
            Assert.True(Zone.isAlive zone reference)
            match Zone.tryLayerForPart zone reference with
            | ValueSome owner -> Assert.Equal(layer.Id, owner.Id)
            | ValueNone -> Assert.Fail(sprintf "part %d of layer '%s' has no owning layer" index layer.Name)
            count <- count + 1)
        count
    Assert.Equal(348, ownCount classroomStored)
    Assert.Equal(458, ownCount groundsStored)

    // Standalone props stay outside the layers.
    Assert.True(Zone.isAlive zone standalone)
    Assert.Equal("crate", (Zone.tryEntityAt zone standalone).Value.Name)
    Assert.Equal(1u, zone.Props.Count)

    // Placement isolation: moving one layer leaves the other's placement and part locals untouched.
    let classroomPartBefore = (classroomStored.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform
    let groundsPartBefore = (groundsStored.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform
    let moved = { groundsStored.Placement with Position = Vector3(20.0f, 0.0f, 0.0f) }
    do Zone.setLayerPlacement zone state.Physics assets groundsStored.Id moved
    let classroomAfter = (Zone.tryLayer zone classroom.Id).Value
    let groundsAfter = (Zone.tryLayer zone grounds.Id).Value
    Assert.Equal(classroomStored.Placement, classroomAfter.Placement)
    Assert.Equal(moved, groundsAfter.Placement)
    Assert.Equal(348u, classroomAfter.Parts.Count)
    Assert.Equal(458u, groundsAfter.Parts.Count)
    Assert.Equal(classroomPartBefore, (classroomAfter.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform)
    Assert.Equal(groundsPartBefore, (groundsAfter.Parts.Get { Index = 0u; Generation = 0u }).State.Base.Transform)
    Assert.True(Zone.isAlive zone standalone)

[<Fact>]
let ``SC-007 failed and loading layers report status while cue simulation and switching keep running`` () =
    let assets = managerWith [] [] [ "room", roomAsset (); "pending", residentAsset "pending" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] ]
    let shared = sharedState assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    GameplayState.addLayer shared &state mainPlace (Zone.createLayer zone "room" "room")
    GameplayState.addLayer shared &state mainPlace (Zone.createLayer zone "pending" "pending")
    let pendingLayer = zone.Layers.[1]
    shared.Assets.Environments.["pending"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone pendingLayer.Id).Value.State)
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, Zone.environmentStatus mainPlace zone)

    let broken = Zone.createLayer zone "missing" "broken"
    GameplayState.addLayer shared &state mainPlace broken
    match Zone.environmentStatus mainPlace zone with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        Assert.Equal("broken", failures.[0].Layer)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)

    // Cue ticking, simulation and zone switching complete without waiting or halting.
    state.Cue <- Cue.Wait 0.0
    do CueEngine.tick shared &state 0.0
    Assert.True state.Cue.IsFin
    do Physics.step state.Physics (1.0f / 60.0f)
    GameplayState.addZone shared &state "other"
    Assert.Equal("other", state.ActiveZone)
    GameplayState.switchZone shared &state mainPlace
    Assert.Equal(mainPlace, state.ActiveZone)

    // Removing the failed layer leaves the loading status, then removing it leaves ready.
    GameplayState.deleteLayer shared &state mainPlace broken.Id
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, Zone.environmentStatus mainPlace zone)
    GameplayState.deleteLayer shared &state mainPlace pendingLayer.Id
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)

[<Fact>]
let ``reconcileLayers with active layers allocates nothing after warmup`` () =
    let assets =
        managerWith [] []
            [ for i in 0 .. 16 ->
                sprintf "asset-%d" i, residentAsset (sprintf "asset-%d" i) [| triangleSubmesh () |] [| environmentPart "p" 0 1 |] ]
    let shared = sharedState assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    for i in 0 .. 16 do
        let layer = placedLayer zone (sprintf "asset-%d" i) (sprintf "layer-%d" i) (Vector3(float32 i * 0.1f, 0.0f, 0.0f))
        GameplayState.addLayer shared &state mainPlace layer
    Assert.Equal(17, zone.LayerCount)
    let physics = state.Physics
    let manager = shared.Assets
    for _ in 1 .. 50 do Zone.reconcileLayers mainPlace zone physics manager
    TestSupport.assertAllocatesNothing 50 1000 (fun () -> Zone.reconcileLayers mainPlace zone physics manager)
