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

    let part : PropState = { Base = entity "wall"; AssetId = None; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paint = None }
    let layerTemplate : ZoneTemplate.LayerTemplate =
        { Name = "room"; AssetId = "room"; Placement = transformIdentity
          Settings = TestSupport.testLayerSettings; Link = Editable; Parts = [| part |]; PartMotions = Map.empty }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [| layerTemplate |]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||]; Wind = Grass.defaultWind }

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
let ``identical unresolved props in separate zones report distinct diagnostics with zone and scope context`` () =
    do Diagnostics.clear ()
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let assignments : Surface.Assignments =
        { Whole = Some (TestSupport.testAssignment "Standard")
          Slots = [| { Surface.MaterialIndex = 4; Assignment = TestSupport.withInside (Vector3(0.0f, 0.0f, -1.0f)) (TestSupport.testAssignment "SchoolGlass") } |] }
    let prop : PropState =
        { Base = entity "styled crate"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 0
          Surfaces = assignments
          Paint = None }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [||]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [| prop |]; Wind = Grass.defaultWind }

    GameplayState.presentZone shared &state classroomPlace staging
    do GameplayState.stageZone shared &state mainPlace staging

    let reports = Diagnostics.recent () |> List.filter (fun report -> report.Message.Contains "styled crate")
    Assert.Equal(2, reports.Length)
    for report in reports do
        Assert.Equal(1, report.Count)
        Assert.Contains("Slot 4 > Shader 'SchoolGlass'", report.Message)
        Assert.Contains("slot material 4 is not present", report.Message)
    Assert.True(reports |> List.exists (fun report -> report.Message.Contains (sprintf "zone '%s'" mainPlace)))
    Assert.True(reports |> List.exists (fun report -> report.Message.Contains (sprintf "zone '%s'" classroomPlace)))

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

    do Undo.commit shared &state (ZoneAdd (mainPlace, atriumPlace, Zone.newInstance ()))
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
          Settings = TestSupport.testLayerSettings
          Link = Linked
          PartEpoch = 1u
          Parts = SlotMap<Prop>(4u)
          PartMotions = Map.empty
          SourceRevision = 0UL
          State = Active
          Wanted = true
          ProximityDwellSeconds = 0.0f }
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
    let triggerPayload = Zone.captureTrigger classroom triggerRef'
    do Zone.setTrigger classroom triggerRef'
        { triggerPayload with
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    let light = { classroom.Light with Pitch = 33.0f }
    classroom.Light <- light
    Assert.True(Zone.isAlive classroom partRef')

    // Switch away first: the active place cannot be made absent (FR-011).
    GameplayState.switchZone shared &state mainPlace
    // Simulate runtime occupancy on the now-inactive zone; delete/undo must not carry it.
    let triggerSlot = &classroom.Triggers.Get(handleOf triggerRef')
    triggerSlot.Triggered <- true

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
    let restoredTrigger = (Zone.tryTriggerAt restored triggerRef').Value
    Assert.Equal("Wait 1", describe restoredTrigger.State.Cues.Enter)
    Assert.Equal("Print(exit)", describe restoredTrigger.State.Cues.Exit)
    Assert.Equal("Wait 2", describe restoredTrigger.State.Cues.Interact)
    Assert.False restoredTrigger.Triggered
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
    let target = TestSupport.newZone ()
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
    do Undo.commit shared &state (ZoneAdd (mainPlace, atriumPlace, Zone.newInstance ()))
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

// ── Destructive zone history guards (spec 125) ──

[<Fact>]
let ``undoing a zone add refuses to remove gameplay-created actors`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    do Undo.commit shared &state (ZoneAdd (mainPlace, atriumPlace, Zone.newInstance ()))
    state.Zones.[atriumPlace].Actors.Add(actor "intruder") |> ignore
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("still contains actors", reason)
        Assert.Contains("intruder", reason)
    | other -> Assert.Fail(sprintf "expected gameplay-actor undo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(1u, state.Zones.[atriumPlace].Actors.Count)

[<Fact>]
let ``redoing a zone delete refuses to remove gameplay-created actors`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    GameplayState.addZone shared &state atriumPlace
    GameplayState.switchZone shared &state mainPlace
    do Undo.commit shared &state (ZoneDelete (mainPlace, atriumPlace, Zone.captureZone state.Zones.[atriumPlace]))
    do Undo.undoHistory shared &state
    Assert.True(state.Zones.ContainsKey atriumPlace)
    state.Zones.[atriumPlace].Actors.Add(actor "intruder") |> ignore
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("still contains actors", reason)
        Assert.Contains("intruder", reason)
    | other -> Assert.Fail(sprintf "expected gameplay-actor redo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(1u, state.Zones.[atriumPlace].Actors.Count)

[<Fact>]
let ``undoing a clear refuses to remove gameplay-created actors`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    do Undo.clearZones shared &state
    state.Zones.[GameplayState.startZone].Actors.Add(actor "intruder") |> ignore
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("still contains actors", reason)
        Assert.Contains("intruder", reason)
    | other -> Assert.Fail(sprintf "expected gameplay-actor clear undo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey GameplayState.startZone)
    Assert.Equal(1u, state.Zones.[GameplayState.startZone].Actors.Count)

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
    { layer with Placement = { transformIdentity with Position = position }; Settings = TestSupport.testLayerSettings }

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
    Assert.Equal(TestSupport.testLayerSettings, restored.Settings)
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
    let settings = { TestSupport.testLayerSettings with Visible = false; Collision = false }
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
    let s1 = TestSupport.testLayerSettings
    let s2 = { TestSupport.testLayerSettings with Visible = false }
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
let ``supplied classroom and school grounds install as two ordered layers with 234 plus 458 owned parts`` () =
    let classroomModel = Gltf.load (findAsset "assets/environments/Classroom/Classroom.gltf")
    let schoolModel = Gltf.load (findAsset "assets/environments/SchoolGrounds/SchoolGrounds.gltf")
    Assert.Equal(234, classroomModel.Parts.Length)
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
    let noCollision = { TestSupport.testLayerSettings with Collision = false }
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
    Assert.Equal(234u, classroomStored.Parts.Count)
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
    Assert.Equal(234, ownCount classroomStored)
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
    Assert.Equal(234u, classroomAfter.Parts.Count)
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

// ── Layer unloading (spec 117 US1) ──

[<Fact>]
let ``unloading a layer tears down its resources and re-enabling restores it from cache without loading`` () =
    let shared = sharedState (roomAndTwinAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let placed = placedLayer zone "room" "room" (Vector3(1.0f, 0.0f, 0.0f))
    let twin = placedLayer zone "twin" "twin" (Vector3(2.0f, 0.0f, 0.0f))
    GameplayState.addLayer shared &state mainPlace placed
    GameplayState.addLayer shared &state mainPlace twin
    Assert.Equal(2, zone.BodyToEntity.Count)

    do Zone.setLayerSettings zone state.Physics shared.Assets placed.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let unloaded = (Zone.tryLayer zone placed.Id).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(1u, unloaded.Parts.Count)
    Assert.True((unloaded.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone twin.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer zone twin.Id).Value.Parts.Count)
    Assert.False(shared.Assets.PinnedIds.Contains "room")
    Assert.True(shared.Assets.PinnedIds.Contains "twin")
    Assert.Equal([| "twin" |], state.PinnedSources)
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)
    Assert.Equal(1, Zone.unloadedLayerCount zone)

    do Zone.setLayerSettings zone state.Physics shared.Assets placed.Id TestSupport.testLayerSettings
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let restored = (Zone.tryLayer zone placed.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.Equal(2, zone.BodyToEntity.Count)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(placed.Placement, restored.Placement)
    Assert.Equal(TestSupport.testLayerSettings, restored.Settings)
    Assert.Equal(0, Zone.unloadedLayerCount zone)

[<Fact>]
let ``unloading a layer then losing its source restores it asynchronously when loaded again`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let placed = placedLayer zone "room" "room" (Vector3(2.0f, 3.0f, 4.0f))
    GameplayState.addLayer shared &state mainPlace placed
    let loaded = loadedRoom shared
    let placement = placed.Placement
    do Zone.setLayerSettings zone state.Physics shared.Assets placed.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    do GameplayState.refreshPinned shared &state
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone placed.Id).Value.State)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.False(shared.Assets.PinnedIds.Contains "room")

    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone placed.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer zone placed.Id).Value.Parts.Count)

    do Zone.setLayerSettings zone state.Physics shared.Assets placed.Id TestSupport.testLayerSettings
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone placed.Id).Value.State)
    Assert.True((Zone.tryLayer zone placed.Id).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.IsNone)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let restored = (Zone.tryLayer zone placed.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal(placement, restored.Placement)
    Assert.Equal(TestSupport.testLayerSettings, restored.Settings)
    Assert.True(Zone.isAlive zone (partRef restored.PartEpoch 0u 0u))

[<Fact>]
let ``a shared source stays protected for loaded layers while an unloaded-only source becomes evictable`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let loaded = loadedRoom shared
    let mainLoaded = placedLayer main "room" "main-loaded" (Vector3(1.0f, 0.0f, 0.0f))
    let mainUnloaded = placedLayer main "room" "main-unloaded" (Vector3(2.0f, 0.0f, 0.0f))
    GameplayState.addLayer shared &state mainPlace mainLoaded
    GameplayState.addLayer shared &state mainPlace mainUnloaded
    do Zone.setLayerSettings main state.Physics shared.Assets mainUnloaded.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    do GameplayState.refreshPinned shared &state
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main mainUnloaded.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer main mainUnloaded.Id).Value.Parts.Count)
    Assert.True(shared.Assets.PinnedIds.Contains "room")

    GameplayState.addZone shared &state "other"
    let other = state.Zones.["other"]
    let otherLoaded = placedLayer other "room" "other-loaded" (Vector3(3.0f, 0.0f, 0.0f))
    GameplayState.addLayer shared &state "other" otherLoaded
    GameplayState.switchZone shared &state mainPlace
    for i in 1 .. 20 do
        let next = if i % 2 = 1 then "other" else mainPlace
        GameplayState.switchZone shared &state next
        Assert.True(shared.Assets.PinnedIds.Contains "room")
        Assert.True(Assets.isEnvironmentResident shared.Assets "room")
        Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(LayerState.Active, (Zone.tryLayer main mainLoaded.Id).Value.State)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main mainUnloaded.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer main mainLoaded.Id).Value.Parts.Count)
    Assert.Equal(1u, (Zone.tryLayer main mainUnloaded.Id).Value.Parts.Count)
    Assert.Equal(1u, (Zone.tryLayer other otherLoaded.Id).Value.Parts.Count)

    // With every referencing layer unloaded, the source is unpinned but still cached under budget.
    GameplayState.switchZone shared &state "other"
    do Zone.setLayerSettings other state.Physics shared.Assets otherLoaded.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers "other" other state.Physics shared.Assets
    do GameplayState.refreshPinned shared &state
    Assert.False(shared.Assets.PinnedIds.Contains "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    GameplayState.switchZone shared &state mainPlace
    do Zone.setLayerSettings main state.Physics shared.Assets mainLoaded.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    do GameplayState.refreshPinned shared &state
    Assert.False(shared.Assets.PinnedIds.Contains "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")

    Lru.touch shared.Assets.Cache "room"
    shared.Assets.ResidentBytes <- Assets.EnvironmentBudgetBytes + 5L
    Assets.evictOverBudget shared.Assets
    Assert.False(Assets.isEnvironmentResident shared.Assets "room")

    // Re-enabling after eviction loads asynchronously and restores.
    do Zone.setLayerSettings main state.Physics shared.Assets mainLoaded.Id TestSupport.testLayerSettings
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer main mainLoaded.Id).Value.State)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    let restored = (Zone.tryLayer main mainLoaded.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.Equal(mainLoaded.Placement, restored.Placement)

// ── Hidden vs unloaded, late loads and status (spec 117 US2) ──

[<Fact>]
let ``a hidden loaded layer stays resident and becomes renderable again when shown`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let layer = placedLayer zone "room" "room" Vector3.Zero
    GameplayState.addLayer shared &state mainPlace layer
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { TestSupport.testLayerSettings with Visible = false }
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let hidden = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, hidden.State)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)
    Assert.True(Zone.gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.PartEligible)

    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id TestSupport.testLayerSettings
    Assert.True(Zone.gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartEligible)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)

[<Fact>]
let ``visibility and collision changes on an unloaded layer never load it and are preserved`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let layer = placedLayer zone "room" "room" Vector3.Zero
    GameplayState.addLayer shared &state mainPlace layer
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.True(shared.Assets.Pool.IsNone)

    let settings = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false; Collision = false }
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id settings
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let stored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Unloaded, stored.State)
    Assert.Equal(settings, stored.Settings)
    Assert.Equal(1u, stored.Parts.Count)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")
    Assert.True(shared.Assets.Pool.IsNone)

    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { settings with Streaming = Manual true }
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.False(restored.Settings.Visible)
    Assert.False(restored.Settings.Collision)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True((restored.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)

[<Fact>]
let ``unloading while a source is loading suppresses late geometry across ten trials`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let layer = placedLayer zone "room" "room" Vector3.Zero
    GameplayState.addLayer shared &state mainPlace layer
    let loaded = loadedRoom shared
    for _ in 1 .. 10 do
        shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
        do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { TestSupport.testLayerSettings with Streaming = Manual false }
        do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
        shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
        do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
        let unloaded = (Zone.tryLayer zone layer.Id).Value
        Assert.Equal(LayerState.Unloaded, unloaded.State)
        Assert.Equal(1u, unloaded.Parts.Count)
        Assert.True((unloaded.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
        Assert.Equal(0, zone.BodyToEntity.Count)
        do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id TestSupport.testLayerSettings
        do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
        Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)
        Assert.Equal(1, zone.BodyToEntity.Count)

[<Fact>]
let ``an unloaded layer with a missing source reports nothing until loaded then fails once`` () =
    do Diagnostics.clear ()
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let baseLayer = Zone.createLayer zone "missing" "missing"
    let layer = { baseLayer with Settings = { TestSupport.testLayerSettings with Streaming = Manual false } }
    let errorsBefore = Diagnostics.errorCount ()
    GameplayState.addLayer shared &state mainPlace layer
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let unloaded = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(errorsBefore, Diagnostics.errorCount ())
    Assert.Equal(0u, unloaded.Parts.Count)

    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id TestSupport.testLayerSettings
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    match (Zone.tryLayer zone layer.Id).Value.State with
    | LayerState.Failed reason -> Assert.Contains("unknown environment asset", reason)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(errorsBefore + 1, Diagnostics.errorCount ())
    Assert.Contains("zone 'start' layer 'missing'", Diagnostics.lastMessage ())

    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id { TestSupport.testLayerSettings with Streaming = Manual false }
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(errorsBefore + 1, Diagnostics.errorCount ())
    do Zone.setLayerSettings zone state.Physics shared.Assets layer.Id TestSupport.testLayerSettings
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    match (Zone.tryLayer zone layer.Id).Value.State with
    | LayerState.Failed _ -> ()
    | other -> Assert.Fail(sprintf "expected Failed again, got %A" other)
    Assert.Equal(errorsBefore + 2, Diagnostics.errorCount ())

[<Fact>]
let ``disabled layers leave status ready report only loaded failures and make no requests across frames and switches`` () =
    let room = roomAsset ()
    let loadedRoom =
        match room.Residency with
        | EnvironmentAsset.Resident loaded -> loaded
        | _ -> failwith "room fixture is not resident"
    let twin =
        let asset = residentAsset "twin" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |]
        { asset with Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", room; "twin", twin ])
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let roomLayer = placedLayer main "room" "room" Vector3.Zero
    GameplayState.addLayer shared &state mainPlace roomLayer
    let baseLayer = Zone.createLayer main "twin" "twin-off"
    let offLayer = { baseLayer with Settings = { TestSupport.testLayerSettings with Streaming = Manual false } }
    GameplayState.addLayer shared &state mainPlace offLayer
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace main)
    Assert.Equal(1, Zone.unloadedLayerCount main)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main offLayer.Id).Value.State)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.False(shared.Assets.PinnedIds.Contains "twin")
    Assert.True(shared.Assets.PinnedIds.Contains "room")

    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, Zone.environmentStatus mainPlace main)
    Assert.Equal(1, Zone.unloadedLayerCount main)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loadedRoom
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace main)

    let broken = Zone.createLayer main "missing" "broken"
    GameplayState.addLayer shared &state mainPlace broken
    match Zone.environmentStatus mainPlace main with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        Assert.Equal("broken", failures.[0].Layer)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(1, Zone.unloadedLayerCount main)
    GameplayState.deleteLayer shared &state mainPlace broken.Id
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace main)

    GameplayState.addZone shared &state "other"
    let other = state.Zones.["other"]
    let otherLayer = placedLayer other "room" "other-room" Vector3.Zero
    GameplayState.addLayer shared &state "other" otherLayer
    GameplayState.switchZone shared &state mainPlace
    for i in 1 .. 20 do
        let next = if i % 2 = 1 then "other" else mainPlace
        GameplayState.switchZone shared &state next
        let active = GameplayState.activeZone state
        for _ in 1 .. 30 do
            do GameplayState.refreshPinned shared &state
            do Zone.reconcileLayers state.ActiveZone active state.Physics shared.Assets
        Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
        Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace main)

// ── Unloaded layers through staging, replace and allocation (spec 117 US3) ──

[<Fact>]
let ``presenting and restaging a zone requests and pins only loaded layers and never duplicates them`` () =
    let twin =
        { residentAsset "twin" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] with
            Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", roomAsset (); "twin", twin ])
    let mutable state = newState ()
    let live : ZoneTemplate.LayerTemplate =
        { Name = "live"; AssetId = "room"; Placement = transformIdentity; Settings = TestSupport.testLayerSettings; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let off = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false }
    let parked : ZoneTemplate.LayerTemplate =
        { Name = "parked"
          AssetId = "twin"
          Placement = { transformIdentity with Position = Vector3(4.0f, 0.0f, 0.0f) }
          Settings = off
          Link = Linked
          Parts = [||]
          PartMotions = Map.empty }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [| live; parked |]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||]; Wind = Grass.defaultWind }
    GameplayState.presentZone shared &state atriumPlace staging
    let zone = state.Zones.[atriumPlace]
    Assert.Equal(2, zone.LayerCount)
    Assert.Equal<string list>([ "live"; "parked" ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Name ])
    // An inactive zone installs its layers but requests and materialises nothing until it becomes active.
    Assert.Equal(LayerState.Unloaded, zone.Layers.[0].State)
    Assert.Equal(LayerState.Unloaded, zone.Layers.[1].State)
    Assert.Equal(off, zone.Layers.[1].Settings)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
    Assert.False(shared.Assets.PinnedIds.Contains "twin")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(staging, ScenarioZone.captureStaging zone)

    GameplayState.switchZone shared &state atriumPlace
    Assert.Equal(LayerState.Active, zone.Layers.[0].State)
    Assert.Equal(1u, zone.Layers.[0].Parts.Count)
    Assert.Equal([| "room" |], state.PinnedSources)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.False(shared.Assets.PinnedIds.Contains "twin")

    // Restaging the identical recipe replaces rather than append, and still never requests the unloaded source.
    GameplayState.stageZone shared &state atriumPlace staging
    Assert.Equal(2, zone.LayerCount)
    Assert.Equal<string list>([ "live"; "parked" ], [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Name ])
    Assert.Equal(LayerState.Unloaded, zone.Layers.[1].State)
    Assert.Equal(off, zone.Layers.[1].Settings)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
    Assert.Equal([| "room" |], state.PinnedSources)
    Assert.False(shared.Assets.PinnedIds.Contains "twin")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(staging, ScenarioZone.captureStaging zone)

[<Fact>]
let ``staging preserves standalone prop surface assignments`` () =
    let shared = sharedState (propAssets ())
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let ref = Zone.spawnProp zone state.Physics shared.Assets (entity "styled crate") "crate"
    let assignments : Surface.Assignments =
        { Whole = Some (TestSupport.testAssignment "StandardCel")
          Slots = [||] }
    do Zone.setPropSurfaces zone ref assignments
    let staging = ScenarioZone.captureStaging zone
    Assert.Equal<Surface.Assignments array>([| assignments |], staging.Props |> Array.map (fun prop -> prop.Surfaces))
    GameplayState.stageZone shared &state mainPlace staging
    let props = Zone.captureProps (GameplayState.activeZone state)
    Assert.Equal(1, props.Length)
    Assert.Equal(assignments, (snd props.[0]).Surfaces)

[<Fact>]
let ``adding and replacing zones request and pin only loaded layers`` () =
    let twin =
        { residentAsset "twin" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] with
            Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", roomAsset (); "twin", twin ])
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    GameplayState.addLayer shared &state mainPlace (placedLayer main "room" "live" Vector3.Zero)
    let off = { TestSupport.testLayerSettings with Streaming = Manual false }
    let baseLayer = Zone.createLayer main "twin" "parked"
    let parked = { baseLayer with Settings = off }
    GameplayState.addLayer shared &state mainPlace parked
    Assert.Equal(2, main.LayerCount)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main parked.Id).Value.State)
    Assert.Equal(off, (Zone.tryLayer main parked.Id).Value.Settings)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
    Assert.Equal([| "room" |], state.PinnedSources)
    Assert.False(shared.Assets.PinnedIds.Contains "twin")
    Assert.True(shared.Assets.Pool.IsNone)

    let captured = Zone.captureZone main
    GameplayState.replaceZones shared &state [ (GameplayState.startZone, captured) ] GameplayState.startZone
    let restored = GameplayState.activeZone state
    Assert.Equal(2, restored.LayerCount)
    Assert.Equal<string list>([ "live"; "parked" ], [ for i in 0 .. restored.LayerCount - 1 -> restored.Layers.[i].Name ])
    Assert.Equal(LayerState.Active, restored.Layers.[0].State)
    Assert.Equal(LayerState.Unloaded, restored.Layers.[1].State)
    Assert.Equal(off, restored.Layers.[1].Settings)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["twin"].Residency)
    Assert.Equal([| "room" |], state.PinnedSources)
    Assert.False(shared.Assets.PinnedIds.Contains "twin")
    Assert.True(shared.Assets.Pool.IsNone)

[<Fact>]
let ``mixed loaded and unloaded layers reconcile and refresh pins without allocating or requesting unloaded sources`` () =
    let assets =
        managerWith [] []
            [ for i in 0 .. 16 ->
                let id = if i % 2 = 0 then sprintf "live-%d" i else sprintf "parked-%d" i
                let asset = residentAsset id [| triangleSubmesh () |] [| environmentPart "p" 0 1 |]
                id, (if i % 2 = 0 then asset else { asset with Residency = EnvironmentAsset.NotLoaded }) ]
    let shared = sharedState assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    for i in 0 .. 16 do
        let assetId = if i % 2 = 0 then sprintf "live-%d" i else sprintf "parked-%d" i
        let baseLayer = placedLayer zone assetId (sprintf "layer-%d" i) (Vector3(float32 i * 0.1f, 0.0f, 0.0f))
        let layer =
            if i % 2 = 0 then baseLayer else { baseLayer with Settings = { TestSupport.testLayerSettings with Streaming = Manual false } }
        GameplayState.addLayer shared &state mainPlace layer
    Assert.Equal(17, zone.LayerCount)
    Assert.Equal(8, Zone.unloadedLayerCount zone)
    for i in 1 .. 2 .. 16 do
        Assert.Equal(LayerState.Unloaded, zone.Layers.[i].State)
        Assert.Equal(EnvironmentAsset.NotLoaded, assets.Environments.[sprintf "parked-%d" i].Residency)
    for i in 0 .. 2 .. 16 do
        Assert.Equal(LayerState.Active, zone.Layers.[i].State)
    Assert.True(assets.Pool.IsNone)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    do GameplayState.refreshPinned shared &state
    let physics = state.Physics
    let manager = shared.Assets
    TestSupport.assertAllocatesNothing 50 1000 (fun () -> Zone.reconcileLayers mainPlace zone physics manager)
    TestSupport.assertAllocatesNothing 50 1000 (fun () -> GameplayState.refreshPinned shared &state)
    for _ in 1 .. 600 do
        do GameplayState.refreshPinned shared &state
        do Zone.reconcileLayers mainPlace zone physics manager
    for i in 1 .. 2 .. 16 do
        Assert.Equal(EnvironmentAsset.NotLoaded, manager.Environments.[sprintf "parked-%d" i].Residency)
    Assert.True(manager.Pool.IsNone)
    Assert.Equal(8, Zone.unloadedLayerCount zone)

// ── Proximity streaming (spec 118 US2/US3) ──

let private proximitySettings (loadDistance: float32) (unloadDistance: float32) (dwellSeconds: float32) : LayerSettings =
    { TestSupport.testLayerSettings with Streaming = Proximity { LoadDistance = loadDistance; UnloadDistance = unloadDistance; DwellSeconds = dwellSeconds } }

let private bindPlayer (zone: Zone.Zone) (world: Physics.World) (position: Vector3) : EntityRef =
    let handle = zone.Actors.Add(actor "player")
    let ref = actorRef handle.Index handle.Generation
    do Zone.setTransform zone world ref { transformIdentity with Position = position }
    zone.Player <- ValueSome handle
    ref

let private movePlayer (zone: Zone.Zone) (world: Physics.World) (ref: EntityRef) (position: Vector3) : unit =
    do Zone.setTransform zone world ref { transformIdentity with Position = position }

let private insertLayer (zone: Zone.Zone) (layer: EnvironmentLayer) : unit =
    zone.Layers <- [| layer |]
    zone.LayerCount <- 1
    zone.NextEpoch <- max zone.NextEpoch (max layer.Id layer.PartEpoch)

let private roomLoaded () =
    match (roomAsset ()).Residency with
    | EnvironmentAsset.Resident loaded -> loaded
    | _ -> failwith "room fixture is not resident"

let private stopPool (shared: SharedState.SharedState) : unit =
    match shared.Assets.Pool with
    | Some pool ->
        let workers = pool.Workers
        do AssetLoad.stopPool pool
        let mutable waited = 0
        while Array.exists (fun (t: System.Threading.Thread) -> t.IsAlive) workers && waited < 5000 do
            do System.Threading.Thread.Sleep 10
            waited <- waited + 10
        shared.Assets.Pool <- None
    | None -> ()

[<Fact>]
let ``a proximity layer out of range requests nothing and loads asynchronously on entry then lazily unloads`` () =
    let loaded = roomLoaded ()
    let room = { roomAsset () with Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", room ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let layer =
        { placedLayer zone "room" "room" Vector3.Zero with
            Settings = proximitySettings 2.0f 5.0f 0.0f
            Wanted = false }
    insertLayer zone layer
    let player = bindPlayer zone state.Physics (Vector3(100.0f, 0.0f, 0.0f))

    // Outside every margin: no request, no pin, no geometry, distinct readout, Ready status.
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let parked = (Zone.tryLayer zone layer.Id).Value
    Assert.False parked.Wanted
    Assert.Equal(LayerState.Unloaded, parked.State)
    Assert.Equal("Unloaded (proximity)", EnvironmentLayer.stateLabel parked)
    Assert.Equal(EnvironmentLayer.EnvironmentReady, Zone.environmentStatus mainPlace zone)
    Assert.Equal(1, Zone.unloadedLayerCount zone)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["room"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(0, zone.BodyToEntity.Count)

    // Entering the load margin requests asynchronously and attaches nothing until the source lands.
    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(EnvironmentAsset.Loading, shared.Assets.Environments.["room"].Residency)
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(0, zone.BodyToEntity.Count)
    // Stop the fixture's load worker before landing the source by hand; the test drives no real decode.
    stopPool shared
    Assert.True(shared.Assets.Pool.IsNone)

    // The source lands: geometry and collision appear exactly once.
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let active = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, active.State)
    Assert.Equal(1u, active.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.Equal(0, Zone.unloadedLayerCount zone)

    // Leaving past the unload margin detaches and unpins lazily: the source stays cached.
    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let unloaded = (Zone.tryLayer zone layer.Id).Value
    Assert.False unloaded.Wanted
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(1u, unloaded.Parts.Count)
    Assert.True((unloaded.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsNone)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.False(shared.Assets.PinnedIds.Contains "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")

    // Re-entering while cached restores on the next reconcile with no new load.
    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal("Resident", EnvironmentLayer.stateLabel restored)

[<Fact>]
let ``proximity hysteresis and dwell prevent boundary churn and unload exactly once after dwell`` () =
    let shared = sharedState (roomAssets ())
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let settings = proximitySettings 2.0f 5.0f 2.0f
    let player = bindPlayer zone state.Physics (Vector3(0.5f, 0.5f, 0.5f))
    let layer = { placedLayer zone "room" "room" Vector3.Zero with Settings = settings }
    GameplayState.addLayer shared &state mainPlace layer
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    let revisionBefore = zone.LayersRevision
    movePlayer zone state.Physics player (Vector3(100.0f, 0.5f, 0.5f))

    // Outside the unload margin while wanted: the dwell accumulates without unloading yet.
    do GameplayState.updateLayerStreaming shared &state 1.0f
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(1.0f, (Zone.tryLayer zone layer.Id).Value.ProximityDwellSeconds)
    Assert.Equal(revisionBefore, zone.LayersRevision)

    // Re-entering the band between the load and unload margins resets the dwell and keeps it wanted.
    movePlayer zone state.Physics player (Vector3(4.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 5.0f
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(0.0f, (Zone.tryLayer zone layer.Id).Value.ProximityDwellSeconds)

    // Oscillating across the load boundary inside the band causes no churn or revision bumps.
    let revisionBand = zone.LayersRevision
    for i in 1 .. 20 do
        let x = if i % 2 = 0 then 3.0f else 4.0f
        movePlayer zone state.Physics player (Vector3(x, 0.5f, 0.5f))
        do GameplayState.updateLayerStreaming shared &state 0.25f
        Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(revisionBand, zone.LayersRevision)

    // Leaving beyond the unload margin unloads only when the full dwell has elapsed, once.
    movePlayer zone state.Physics player (Vector3(100.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 1.0f
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    do GameplayState.updateLayerStreaming shared &state 0.5f
    Assert.True((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(1.5f, (Zone.tryLayer zone layer.Id).Value.ProximityDwellSeconds)
    do GameplayState.updateLayerStreaming shared &state 0.5f
    Assert.False((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(0.0f, (Zone.tryLayer zone layer.Id).Value.ProximityDwellSeconds)
    Assert.Equal(revisionBand + 1UL, zone.LayersRevision)
    do GameplayState.updateLayerStreaming shared &state 1.0f
    Assert.False((Zone.tryLayer zone layer.Id).Value.Wanted)
    Assert.Equal(revisionBand + 1UL, zone.LayersRevision)

[<Fact>]
let ``a missing player leaves proximity layers unwanted while editing preserves streaming state and inactive zones are never streamed`` () =
    let dormant = { residentAsset "dormant" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] with Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", roomAsset (); "dormant", dormant ])
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let roomLayer =
        { placedLayer main "room" "room" Vector3.Zero with
            Settings = proximitySettings 1.0f 2.0f 0.0f
            Wanted = false }
    insertLayer main roomLayer

    // Editing does not force Proximity layers wanted: with no player bound they stay unloaded.
    state.Editing <- true
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    Assert.Equal(0.0f, (Zone.tryLayer main roomLayer.Id).Value.ProximityDwellSeconds)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let parked = (Zone.tryLayer main roomLayer.Id).Value
    Assert.Equal(LayerState.Unloaded, parked.State)
    Assert.Equal("Unloaded (proximity)", EnvironmentLayer.stateLabel parked)

    // Play with no bound player also leaves it unwanted.
    state.Editing <- false
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer main roomLayer.Id).Value.Wanted)

    // A bound player drives streaming in edit and play alike; switching modes never mutates the state.
    let mainPlayer = bindPlayer main state.Physics (Vector3(100.0f, 0.0f, 0.0f))
    state.Editing <- true
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    movePlayer main state.Physics mainPlayer (Vector3(0.5f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.Equal(LayerState.Active, (Zone.tryLayer main roomLayer.Id).Value.State)
    state.Editing <- false
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    Assert.Equal(LayerState.Active, (Zone.tryLayer main roomLayer.Id).Value.State)
    state.Editing <- true
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer main roomLayer.Id).Value.Wanted)

    // Leaving the region while editing unloads it, and switching to play keeps it unloaded.
    movePlayer main state.Physics mainPlayer (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main roomLayer.Id).Value.State)
    state.Editing <- false
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer main roomLayer.Id).Value.Wanted)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer main roomLayer.Id).Value.State)

    // An inactive zone's proximity layer is not requested or streamed.
    GameplayState.addZone shared &state "other"
    GameplayState.switchZone shared &state mainPlace
    let other = state.Zones.["other"]
    let otherLayer =
        { placedLayer other "dormant" "dormant" Vector3.Zero with
            Settings = proximitySettings 1.0f 2.0f 2.0f }
    GameplayState.addLayer shared &state "other" otherLayer
    let otherPlayer = bindPlayer other state.Physics (Vector3(100.0f, 0.0f, 0.0f))
    // Simulate a stale wanted bit with an accumulated dwell on the inactive layer.
    other.Layers.[0] <- { (Zone.tryLayer other otherLayer.Id).Value with Wanted = true; ProximityDwellSeconds = 1.5f }
    do GameplayState.refreshPinned shared &state
    do Zone.reconcileLayers mainPlace main state.Physics shared.Assets
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer other otherLayer.Id).Value.State)

    // Switching evaluates the incoming zone freshly before requesting: the far player suppresses it
    // even with a non-zero default dwell and stale wanted state.
    GameplayState.switchZone shared &state "other"
    let evaluated = (Zone.tryLayer other otherLayer.Id).Value
    Assert.False evaluated.Wanted
    Assert.Equal(0.0f, evaluated.ProximityDwellSeconds)
    Assert.Equal(LayerState.Unloaded, evaluated.State)
    Assert.Equal("Unloaded (proximity)", EnvironmentLayer.stateLabel evaluated)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    movePlayer other state.Physics otherPlayer (Vector3(100.0f, 0.0f, 0.0f))

[<Fact>]
let ``active-zone proximity install and staging evaluate freshly without requesting out-of-range layers`` () =
    let dormant =
        { residentAsset "dormant" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] with
            Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", roomAsset (); "dormant", dormant ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    do bindPlayer zone state.Physics (Vector3(100.0f, 0.5f, 0.5f)) |> ignore

    // Installing a Proximity layer into the active zone while playing out of range must not
    // request, pin or attach it, even with the default dwell.
    let layer =
        { placedLayer zone "dormant" "dormant" Vector3.Zero with
            Settings = proximitySettings 2.0f 5.0f 2.0f }
    GameplayState.addLayer shared &state mainPlace layer
    let installed = (Zone.tryLayer zone layer.Id).Value
    Assert.False installed.Wanted
    Assert.Equal(0.0f, installed.ProximityDwellSeconds)
    Assert.Equal(LayerState.Unloaded, installed.State)
    Assert.Equal("Unloaded (proximity)", EnvironmentLayer.stateLabel installed)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(0, zone.BodyToEntity.Count)

    // Staging the active zone evaluates all layers freshly: the far layer stays unloaded while
    // an in-range resident layer attaches.
    let near : ZoneTemplate.LayerTemplate =
        { Name = "near"; AssetId = "room"; Placement = { transformIdentity with Position = Vector3(99.0f, 0.0f, 0.0f) }
          Settings = proximitySettings 2.0f 5.0f 2.0f; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let far : ZoneTemplate.LayerTemplate =
        { Name = "far"; AssetId = "dormant"; Placement = transformIdentity
          Settings = proximitySettings 2.0f 5.0f 2.0f; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [| far; near |]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||]; Wind = Grass.defaultWind }
    GameplayState.stageZone shared &state mainPlace staging
    let stagedFar = zone.Layers.[0]
    let stagedNear = zone.Layers.[1]
    Assert.False stagedFar.Wanted
    Assert.Equal(LayerState.Unloaded, stagedFar.State)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True stagedNear.Wanted
    Assert.Equal(LayerState.Active, stagedNear.State)
    Assert.Equal(1u, stagedNear.Parts.Count)
    Assert.True((stagedNear.Parts.Get { Index = 0u; Generation = 0u }).Physics.IsSome)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal(1, Zone.unloadedLayerCount zone)

[<Fact>]
let ``unknown or failed-bounds sources make proximity layers wanted and report failed without a request`` () =
    let bad = { roomAsset () with LocalBounds = None; Residency = EnvironmentAsset.Failed "bounds missing" }
    let shared = sharedState (managerWith [] [] [ "bad", bad ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    do bindPlayer zone state.Physics (Vector3(100.0f, 0.0f, 0.0f)) |> ignore
    Diagnostics.clear ()

    let missing =
        { placedLayer zone "missing" "missing" Vector3.Zero with
            Settings = proximitySettings 1.0f 2.0f 0.0f
            Wanted = false }
    insertLayer zone missing
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone missing.Id).Value.Wanted)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    match (Zone.tryLayer zone missing.Id).Value.State with
    | LayerState.Failed reason -> Assert.Contains("unknown environment asset", reason)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)

    let failedBounds =
        { placedLayer zone "bad" "bad" Vector3.Zero with
            Settings = proximitySettings 1.0f 2.0f 0.0f
            Wanted = false }
    insertLayer zone failedBounds
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone failedBounds.Id).Value.Wanted)
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    match (Zone.tryLayer zone failedBounds.Id).Value.State with
    | LayerState.Failed reason -> Assert.Contains("bounds missing", reason)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(EnvironmentAsset.Failed "bounds missing", shared.Assets.Environments.["bad"].Residency)

[<Fact>]
let ``mixed-mode seventeen-layer streaming refresh and reconcile allocate nothing in steady state`` () =
    let assets =
        managerWith [] []
            [ for i in 0 .. 16 ->
                sprintf "asset-%d" i, residentAsset (sprintf "asset-%d" i) [| triangleSubmesh () |] [| environmentPart "p" 0 1 |] ]
    let shared = sharedState assets
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let player = bindPlayer zone state.Physics (Vector3(1000.0f, 0.0f, 0.0f))
    for i in 0 .. 16 do
        let settings =
            match i % 3 with
            | 0 -> { TestSupport.testLayerSettings with Streaming = Manual true }
            | 1 -> { TestSupport.testLayerSettings with Streaming = Manual false }
            | _ -> proximitySettings 1.0f 2.0f 0.0f
        let layer =
            { placedLayer zone (sprintf "asset-%d" i) (sprintf "layer-%d" i) (Vector3(float32 i * 10.0f, 0.0f, 0.0f)) with
                Settings = settings }
        GameplayState.addLayer shared &state mainPlace layer
    // Converge the fresh proximity layers outside their ranges first.
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.refreshPinned shared &state
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let revision = zone.LayersRevision
    let physics = state.Physics
    let manager = shared.Assets
    for _ in 1 .. 50 do
        do GameplayState.updateLayerStreaming shared &state 0.1f
    for _ in 1 .. 50 do do GameplayState.refreshPinned shared &state
    for _ in 1 .. 50 do do Zone.reconcileLayers mainPlace zone physics manager
    TestSupport.assertAllocatesNothing 50 600 (fun () -> GameplayState.updateLayerStreaming shared &state 0.016f)
    TestSupport.assertAllocatesNothing 50 600 (fun () -> GameplayState.refreshPinned shared &state)
    TestSupport.assertAllocatesNothing 50 600 (fun () -> Zone.reconcileLayers mainPlace zone physics manager)
    for _ in 1 .. 600 do
        do GameplayState.updateLayerStreaming shared &state 0.016f
        do GameplayState.refreshPinned shared &state
        do Zone.reconcileLayers mainPlace zone physics manager
    Assert.Equal(revision, zone.LayersRevision)
    Assert.Equal(11, Zone.unloadedLayerCount zone)
    // Moving the player onto one proximity layer flips exactly one wanted bit: one revision bump.
    movePlayer zone state.Physics player (Vector3(20.5f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.016f
    Assert.Equal(revision + 1UL, zone.LayersRevision)

[<Fact>]
let ``manual-loaded and wanted proximity layers keep a shared source protected over budget across player journeys`` () =
    let shared = sharedState (roomAndTwinAssets ())
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let manualLoaded =
        { placedLayer zone "room" "manual-loaded" Vector3.Zero with
            Settings = { TestSupport.testLayerSettings with Streaming = Manual true } }
    let manualOff =
        { placedLayer zone "room" "manual-off" (Vector3(2.0f, 0.0f, 0.0f)) with
            Settings = { TestSupport.testLayerSettings with Streaming = Manual false } }
    let proxy =
        { placedLayer zone "room" "proxy" (Vector3(4.0f, 0.0f, 0.0f)) with
            Settings = proximitySettings 2.0f 3.0f 0.0f }
    GameplayState.addLayer shared &state mainPlace manualOff
    GameplayState.addLayer shared &state mainPlace manualLoaded
    GameplayState.addLayer shared &state mainPlace proxy
    let player = bindPlayer zone state.Physics (Vector3(4.5f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.refreshPinned shared &state
    Assert.True((Zone.tryLayer zone manualLoaded.Id).Value.Wanted)
    Assert.False((Zone.tryLayer zone manualOff.Id).Value.Wanted)
    Assert.True((Zone.tryLayer zone proxy.Id).Value.Wanted)
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.Equal(1, Zone.unloadedLayerCount zone)

    // Twenty player journeys: the proxy comes and goes while the manual-loaded layer and shared source stay.
    for i in 1 .. 20 do
        let near = i % 2 = 0
        movePlayer zone state.Physics player (if near then Vector3(4.5f, 0.5f, 0.5f) else Vector3(100.0f, 0.0f, 0.0f))
        do GameplayState.updateLayerStreaming shared &state 0.1f
        do GameplayState.reconcileZoneLayers shared &state mainPlace
        Assert.Equal(near, (Zone.tryLayer zone proxy.Id).Value.Wanted)
        Assert.True((Zone.tryLayer zone manualLoaded.Id).Value.Wanted)
        Assert.True(shared.Assets.PinnedIds.Contains "room")
        Assert.True(Assets.isEnvironmentResident shared.Assets "room")
        Assert.Equal(LayerState.Active, (Zone.tryLayer zone manualLoaded.Id).Value.State)
        if not near then
            Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone proxy.Id).Value.State)
            Assert.Equal(1, zone.BodyToEntity.Count)

    // The manual-disabled layer stayed absent throughout; the manual-loaded layer's geometry is intact.
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone manualOff.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer zone manualLoaded.Id).Value.Parts.Count)
    Assert.True((Zone.tryLayer zone manualLoaded.Id).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.IsSome)

    // Over-budget wanted sets stay protected: the engine never caps, ranks or evicts pinned sources.
    Lru.touch shared.Assets.Cache "room"
    shared.Assets.ResidentBytes <- Assets.EnvironmentBudgetBytes + 1L
    do Assets.evictOverBudget shared.Assets
    Assert.True(shared.Assets.PinnedIds.Contains "room")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")

[<Fact>]
let ``proximity leave while loading suppresses late geometry and reentry before completion restores once`` () =
    let loaded = roomLoaded ()
    let room = { roomAsset () with Residency = EnvironmentAsset.NotLoaded }
    let shared = sharedState (managerWith [] [] [ "room", room ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let layer =
        { placedLayer zone "room" "room" Vector3.Zero with
            Settings = proximitySettings 2.0f 4.0f 0.0f
            Wanted = false }
    insertLayer zone layer
    let player = bindPlayer zone state.Physics (Vector3(1.0f, 0.5f, 0.5f))

    // Entering the margin starts an in-flight load.
    do GameplayState.updateLayerStreaming shared &state 0.1f
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(0u, (Zone.tryLayer zone layer.Id).Value.Parts.Count)

    // Leaving while loading unloads the layer; the source landing later produces no late geometry.
    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let late = (Zone.tryLayer zone layer.Id).Value
    Assert.False late.Wanted
    Assert.Equal(LayerState.Unloaded, late.State)
    Assert.Equal(0u, late.Parts.Count)
    Assert.Equal(0, zone.BodyToEntity.Count)

    // Re-entering before completion and toggling again does not duplicate or get stuck: once the
    // source lands the layer restores a single part and a single body.
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident loaded
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(1u, (Zone.tryLayer zone layer.Id).Value.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)

[<Fact>]
let ``proximity reentry after source eviction loads asynchronously without stale or duplicate geometry`` () =
    let shared = sharedState (managerWith [] [] [ "room", roomAsset () ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let initialLoaded =
        match shared.Assets.Environments.["room"].Residency with
        | EnvironmentAsset.Resident loaded -> loaded
        | _ -> failwith "room fixture is not resident"
    let layer =
        { placedLayer zone "room" "room" Vector3.Zero with
            Settings = proximitySettings 2.0f 4.0f 0.0f
            Wanted = false }
    insertLayer zone layer
    let player = bindPlayer zone state.Physics (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(1u, (Zone.tryLayer zone layer.Id).Value.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)

    // Leave the region: the layer detaches but its source remains cached in the fixture.
    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")

    // Simulate budget eviction, then re-enter: the layer waits in Loading until the new source lands.
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.NotLoaded
    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Loading, (Zone.tryLayer zone layer.Id).Value.State)
    let reloaded =
        match (roomAsset ()).Residency with
        | EnvironmentAsset.Resident loaded -> loaded
        | _ -> failwith "room fixture is not resident"
    Assert.NotEqual(initialLoaded.Revision, reloaded.Revision)
    shared.Assets.Environments.["room"].Residency <- EnvironmentAsset.Resident reloaded
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, restored.State)
    Assert.Equal(1u, restored.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal(reloaded.Revision, restored.SourceRevision)
    Assert.Equal("wall", (Zone.tryEntityAt zone (partRef restored.PartEpoch 0u 0u)).Value.Name)
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(1u, (Zone.tryLayer zone layer.Id).Value.Parts.Count)
    Assert.Equal(1, zone.BodyToEntity.Count)

[<Fact>]
let ``proximity unload and restore leave sibling actors props and layers unchanged`` () =
    let side = residentAsset "side" [| triangleSubmesh () |] [| environmentPart "floor" 0 1 |]
    let shared = sharedState (managerWith [] [ "crate", crateAsset () ] [ "room", roomAsset (); "side", side ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let prop = Zone.spawnProp zone state.Physics shared.Assets (entity "crate") "crate"
    let propPhysics = (zone.Props.Get(handleOf prop)).Physics
    Assert.True propPhysics.IsSome
    let npcHandle = zone.Actors.Add(actor "npc")
    let npcRef = actorRef npcHandle.Index npcHandle.Generation
    let sibling =
        { placedLayer zone "side" "side" (Vector3(10.0f, 0.0f, 0.0f)) with
            Settings = TestSupport.testLayerSettings }
    GameplayState.addLayer shared &state mainPlace sibling
    let siblingBefore = (Zone.tryLayer zone sibling.Id).Value
    let siblingPartRef = partRef siblingBefore.PartEpoch 0u 0u
    let siblingPartPhysics = (zone.Props.Get(handleOf siblingPartRef)).Physics
    let assertSiblingUnchanged () =
        let current = (Zone.tryLayer zone sibling.Id).Value
        Assert.Equal(LayerState.Active, current.State)
        Assert.Equal(siblingBefore.Wanted, current.Wanted)
        Assert.Equal(siblingBefore.Settings, current.Settings)
        Assert.Equal(siblingBefore.Placement, current.Placement)
        Assert.Equal(siblingBefore.PartEpoch, current.PartEpoch)
        Assert.Equal(siblingBefore.SourceRevision, current.SourceRevision)
        Assert.Equal(siblingBefore.Parts.Count, current.Parts.Count)
        Assert.True(Zone.isAlive zone siblingPartRef)
        Assert.Equal(siblingPartPhysics, (zone.Props.Get(handleOf siblingPartRef)).Physics)
    let layer =
        { placedLayer zone "room" "room" Vector3.Zero with
            Settings = proximitySettings 2.0f 4.0f 0.0f }
    let player = bindPlayer zone state.Physics (Vector3(1.0f, 0.5f, 0.5f))
    GameplayState.addLayer shared &state mainPlace layer
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.Equal(3, zone.BodyToEntity.Count)
    do assertSiblingUnchanged ()

    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.True(Zone.isAlive zone prop)
    Assert.True(Zone.isAlive zone npcRef)
    Assert.Equal(propPhysics, (zone.Props.Get(handleOf prop)).Physics)
    Assert.Equal(2, zone.BodyToEntity.Count)
    do assertSiblingUnchanged ()

    movePlayer zone state.Physics player (Vector3(1.0f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layer.Id).Value.State)
    Assert.True(Zone.isAlive zone prop)
    Assert.True(Zone.isAlive zone npcRef)
    Assert.Equal(propPhysics, (zone.Props.Get(handleOf prop)).Physics)
    Assert.Equal(3, zone.BodyToEntity.Count)
    do assertSiblingUnchanged ()

// ── Selected window panes: persistence, unresolved reporting and streaming integrity (spec 120) ──

let private glassRoomAsset () : EnvironmentAsset =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    residentAsset "glass" [| blendSub |] [| environmentPart "pane" 0 1 |]

let private paneSelection (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : Surface.PartSurface =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Assignments =
        { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass"))
          Slots = [||] } }

[<Fact>]
let ``pane selections survive link changes reset to source and layer removal undo while unresolved entries report and remain`` () =
    do Diagnostics.clear ()
    let shared = sharedState (managerWith [] [] [ "glass", glassRoomAsset () ])
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let pane = paneSelection "pane" 0 1 (Vector3(0.0f, 0.0f, -1.0f))
    let ghost = paneSelection "ghost" 5 1 (Vector3.UnitZ)
    let panes = [| pane; ghost |]
    let settings = { TestSupport.testLayerSettings with PartSurfaces = panes }
    let layer = { Zone.createLayer zone "glass" "glass" with Settings = settings }
    GameplayState.addLayer shared &state mainPlace layer

    let installed = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, installed.State)
    Assert.Equal<Surface.PartSurface array>(panes, installed.Settings.PartSurfaces)
    let messages = [ for report in Diagnostics.recent () -> report.Message ]
    Assert.True(messages |> List.exists (fun message -> message.Contains "ghost" && message.Contains "no matching part"))
    Assert.False(messages |> List.exists (fun message -> message.Contains "'pane'"))

    // Making the layer editable and undoing the link change preserve the selections.
    Selection.makeLayerEditable shared &state layer.Id
    Assert.Equal(Editable, (Zone.tryLayer zone layer.Id).Value.Link)
    Assert.Equal<Surface.PartSurface array>(panes, (Zone.tryLayer zone layer.Id).Value.Settings.PartSurfaces)
    do Undo.undoHistory shared &state
    Assert.Equal(Linked, (Zone.tryLayer zone layer.Id).Value.Link)
    Assert.Equal<Surface.PartSurface array>(panes, (Zone.tryLayer zone layer.Id).Value.Settings.PartSurfaces)

    // Reset to source keeps the selections and reports the unresolved entry again.
    Selection.makeLayerEditable shared &state layer.Id
    do Diagnostics.clear ()
    Selection.resetLayer shared &state layer.Id
    do Zone.reconcileLayers mainPlace zone state.Physics shared.Assets
    let reset = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, reset.State)
    Assert.Equal<Surface.PartSurface array>(panes, reset.Settings.PartSurfaces)
    Assert.Contains("ghost", Diagnostics.lastMessage ())

    // Removing the layer and undoing restores its selections.
    Selection.removeLayer shared &state layer.Id
    Assert.Equal(0, zone.LayerCount)
    do Undo.undoHistory shared &state
    let restored = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal<Surface.PartSurface array>(panes, restored.Settings.PartSurfaces)

[<Fact>]
let ``selecting panes leaves collision bodies placement parts and proximity streaming sequence unchanged`` () =
    let shared = sharedState (managerWith [] [] [ "glass", glassRoomAsset () ])
    let mutable state = newState ()
    state.Editing <- false
    let zone = GameplayState.activeZone state
    let placement = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let layer =
        { placedLayer zone "glass" "glass" Vector3.Zero with
            Placement = placement
            Settings = proximitySettings 2.0f 4.0f 0.0f }
    let player = bindPlayer zone state.Physics (Vector3(2.5f, 0.5f, 0.5f))
    GameplayState.addLayer shared &state mainPlace layer
    let before = (Zone.tryLayer zone layer.Id).Value
    let partRefBefore = partRef before.PartEpoch 0u 0u
    let partPhysicsBefore = (before.Parts.Get { Index = 0u; Generation = 0u }).Physics
    let revisionBefore = zone.LayersRevision
    let bodiesBefore = zone.BodyToEntity.Count
    Assert.Equal(LayerState.Active, before.State)
    Assert.True before.Wanted
    Assert.Equal(1, bodiesBefore)
    Assert.True partPhysicsBefore.IsSome

    let pane = paneSelection "pane" 0 1 (Vector3(0.0f, 0.0f, -1.0f))
    Selection.setLayerSettings shared &state layer.Id { before.Settings with PartSurfaces = [| pane |] }
    let after = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal<Surface.PartSurface array>([| pane |], after.Settings.PartSurfaces)
    Assert.Equal(LayerState.Active, after.State)
    Assert.True after.Wanted
    Assert.Equal(before.Placement, after.Placement)
    Assert.Equal(before.PartEpoch, after.PartEpoch)
    Assert.Equal(before.Parts.Count, after.Parts.Count)
    Assert.Equal(revisionBefore, zone.LayersRevision)
    Assert.Equal(bodiesBefore, zone.BodyToEntity.Count)
    Assert.True(Zone.isAlive zone partRefBefore)
    Assert.Equal(partPhysicsBefore, (after.Parts.Get { Index = 0u; Generation = 0u }).Physics)
    Assert.Equal(1, zone.BodyToEntity.Count)

    // Leaving and re-entering the proximity range unloads and reloads exactly as before, keeping the selection.
    movePlayer zone state.Physics player (Vector3(100.0f, 0.0f, 0.0f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let unloaded = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.Equal<Surface.PartSurface array>([| pane |], unloaded.Settings.PartSurfaces)
    movePlayer zone state.Physics player (Vector3(2.5f, 0.5f, 0.5f))
    do GameplayState.updateLayerStreaming shared &state 0.1f
    do GameplayState.reconcileZoneLayers shared &state mainPlace
    let reloaded = (Zone.tryLayer zone layer.Id).Value
    Assert.Equal(LayerState.Active, reloaded.State)
    Assert.Equal(1, zone.BodyToEntity.Count)
    Assert.Equal<Surface.PartSurface array>([| pane |], reloaded.Settings.PartSurfaces)
    Assert.Equal(placement, reloaded.Placement)

[<Fact>]
let ``camera motion over a selected pane in an active zone allocates nothing and uploads nothing`` () =
    let shared = sharedState (managerWith [] [] [ "glass", glassRoomAsset () ])
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let pane = paneSelection "pane" 0 1 (Vector3(0.0f, 0.0f, -1.0f))
    let layer =
        { Zone.createLayer zone "glass" "glass" with
            Settings = { TestSupport.testLayerSettings with PartSurfaces = [| pane |] } }
    GameplayState.addLayer shared &state mainPlace layer
    Assert.True(Zone.gatherStatic 0n zone ValueNone Vector3.Zero)
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    let fadeBefore = zone.Batch.TransparentItems.[0].Data
    let mutable frame = 0
    TestSupport.assertAllocatesNothing 50 600 (fun () ->
        let camera = Vector3(float32 (frame % 10) * 0.1f, 0.0f, float32 (frame % 5) * 0.2f)
        frame <- frame + 1
        if Zone.gatherStatic 0n zone ValueNone camera then failwith "a camera-only move gathered")
    Assert.False zone.Batch.OpaqueUploadDirty
    Assert.False zone.Batch.TransparentUploadDirty
    Assert.Equal(fadeBefore, zone.Batch.TransparentItems.[0].Data)

// ── Trigger occupancy across zone switch and restore (spec 121 US1) ──

[<Fact>]
let ``switching zones clears trigger occupancy silently and re-entry is a fresh entry`` () =
    let shared = sharedState (managerWith [] [ "crate", crateAsset () ] [])
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let mainActor = main.Actors.Add(actor "hero")
    let mainTrigger = Zone.spawnTrigger main (entity "area")
    let mainPayload = Zone.captureTrigger main mainTrigger
    do Zone.setTrigger main mainTrigger
        { mainPayload with
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    main.Player <- ValueSome mainActor
    let mutable closest = ValueNone
    let mutable cue = Cue.Fin
    do Systems.updateTriggers main &closest &cue
    Assert.Equal("Wait 1", describe cue)
    Assert.True((Zone.tryTriggerAt main mainTrigger).Value.Triggered)
    state.InteractableTrigger <- closest
    Assert.Equal(ValueSome mainTrigger, state.InteractableTrigger)
    state.Cue <- Cue.Wait 5.0
    let cueBefore = describe state.Cue

    // The outgoing room's occupancy and tracking clear silently, with no exit cue.
    GameplayState.addZone shared &state classroomPlace
    Assert.False((Zone.tryTriggerAt main mainTrigger).Value.Triggered)
    Assert.Equal(main.Player, main.TriggerPlayer)
    Assert.Equal(ValueNone, state.InteractableTrigger)
    Assert.Equal(cueBefore, describe state.Cue)

    // Occupy a trigger in the new room too, then switch away and back.
    let classroom = state.Zones.[classroomPlace]
    let classroomActor = classroom.Actors.Add(actor "pupil")
    let classroomTrigger = Zone.spawnTrigger classroom (entity "area")
    let classroomPayload = Zone.captureTrigger classroom classroomTrigger
    do Zone.setTrigger classroom classroomTrigger
        { classroomPayload with
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    classroom.Player <- ValueSome classroomActor
    let mutable classClosest = ValueNone
    let mutable classCue = Cue.Fin
    do Systems.updateTriggers classroom &classClosest &classCue
    Assert.Equal("Wait 1", describe classCue)
    Assert.True((Zone.tryTriggerAt classroom classroomTrigger).Value.Triggered)
    state.InteractableTrigger <- classClosest

    GameplayState.switchZone shared &state mainPlace
    Assert.False((Zone.tryTriggerAt classroom classroomTrigger).Value.Triggered)
    Assert.Equal(classroom.Player, classroom.TriggerPlayer)
    Assert.Equal(ValueNone, state.InteractableTrigger)

    // Returning to the classroom with the player inside is a fresh entry.
    GameplayState.switchZone shared &state classroomPlace
    Assert.False((Zone.tryTriggerAt classroom classroomTrigger).Value.Triggered)
    let mutable returnClosest = ValueNone
    let mutable returnCue = Cue.Fin
    do Systems.updateTriggers classroom &returnClosest &returnCue
    Assert.Equal("Wait 1", describe returnCue)
    Assert.True((Zone.tryTriggerAt classroom classroomTrigger).Value.Triggered)

[<Fact>]
let ``replaceZones restores triggers unoccupied and the first play update is a fresh entry`` () =
    let shared = sharedState (managerWith [ "aiko", actorAsset "aiko" ] [] [])
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    let heroState : ActorState = { (actor "hero").State with AssetId = "aiko" }
    let hero = main.Actors.Add { State = heroState; Physics = None; Renderer = Assets.createActorRender shared.Assets "aiko" }
    let trigger = Zone.spawnTrigger main (entity "area")
    let payload = Zone.captureTrigger main trigger
    do Zone.setTrigger main trigger
        { payload with
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    main.Player <- ValueSome hero
    let mutable closest = ValueNone
    let mutable cue = Cue.Fin
    do Systems.updateTriggers main &closest &cue
    Assert.Equal("Wait 1", describe cue)
    Assert.True((Zone.tryTriggerAt main trigger).Value.Triggered)
    state.InteractableTrigger <- closest
    let contents = Zone.captureZone main

    GameplayState.replaceZones shared &state [ (mainPlace, contents) ] mainPlace
    let restored = state.Zones.[mainPlace]
    let restoredTrigger =
        match Zone.tryTriggerByName restored "area" with
        | Some ref -> ref
        | None -> failwith "expected the restored trigger"
    Assert.False((Zone.tryTriggerAt restored restoredTrigger).Value.Triggered)
    Assert.Equal(ValueNone, state.InteractableTrigger)

    let mutable freshClosest = ValueNone
    let mutable freshCue = Cue.Fin
    do Systems.updateTriggers restored &freshClosest &freshCue
    Assert.Equal("Wait 1", describe freshCue)
    Assert.True((Zone.tryTriggerAt restored restoredTrigger).Value.Triggered)

[<Fact>]
let ``a play/edit mode transition resets trigger occupancy silently and resuming is a fresh entry`` () =
    let shared = sharedState (managerWith [] [ "crate", crateAsset () ] [])
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let hero = zone.Actors.Add(actor "hero")
    let trigger = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone trigger
    do Zone.setTrigger zone trigger
        { payload with
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    zone.Player <- ValueSome hero
    state.Editing <- false
    let mutable closest = ValueNone
    let mutable cue = Cue.Fin
    do Systems.updateTriggers zone &closest &cue
    Assert.Equal("Wait 1", describe cue)
    Assert.True((Zone.tryTriggerAt zone trigger).Value.Triggered)
    state.InteractableTrigger <- closest
    Assert.Equal(ValueSome trigger, state.InteractableTrigger)
    state.Cue <- Cue.Wait 5.0
    let running = describe state.Cue

    // Stopping play (Editing false -> true): occupancy and tracking clear silently, no exit cue.
    state.Editing <- true
    do GameplayScreen.applyModeTransition false &state
    Assert.False((Zone.tryTriggerAt zone trigger).Value.Triggered)
    Assert.Equal(ValueNone, state.InteractableTrigger)
    Assert.Equal(zone.Player, zone.TriggerPlayer)
    Assert.Equal(running, describe state.Cue)

    // Resuming play (Editing true -> false) resets again, and the first play update is a fresh entry.
    state.Editing <- false
    do GameplayScreen.applyModeTransition true &state
    Assert.False((Zone.tryTriggerAt zone trigger).Value.Triggered)
    Assert.Equal(ValueNone, state.InteractableTrigger)
    let mutable resumedClosest = ValueNone
    do Systems.updateTriggers zone &resumedClosest &state.Cue
    Assert.Equal("Par(Wait 5, Wait 1)", describe state.Cue)
    Assert.Equal(ValueSome trigger, resumedClosest)
    Assert.True((Zone.tryTriggerAt zone trigger).Value.Triggered)

    // A frame that does not change mode leaves occupancy and tracking alone.
    state.InteractableTrigger <- resumedClosest
    state.Editing <- false
    do GameplayScreen.applyModeTransition false &state
    Assert.True((Zone.tryTriggerAt zone trigger).Value.Triggered)
    Assert.Equal(ValueSome trigger, state.InteractableTrigger)

// ── spec 128 external reload role validation and accepted reload ──

let private roleExternalFixture () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let independentSurface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (Surface.Painted (SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            None
    let blendSurface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Moss" SplatMap.Blend |]
            (Some (Surface.Painted (SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            None
    let baseLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr independentSurface)
        |> addLayeredDefinition "Blend" (TestSupport.layeredComposition Surface.Pbr blendSurface)
    let candidate =
        testShaderLibrary
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr blendSurface)
        |> addLayeredDefinition "Blend" (TestSupport.layeredComposition Surface.Pbr blendSurface)
    zone.Library <- baseLibrary
    state.Shaders <- baseLibrary
    let ref = Zone.spawnProp zone state.Physics assets (entity "live") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "Ind"); Slots = [||] }
    shared, state, zone, ref, baseLibrary, candidate

let private roleScenarioContents (name: string) (map: SplatMap.Map) : ScenarioRegistry.ScenarioContents =
    let propState : PropState =
        { Base = entity name
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (testAssignment "Ind"); Slots = [||] }
          Paint = Some (SplatMap.Painted map) }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }

[<Fact>]
let ``external reload rejects over-budget role changes across live and registered paint`` () =
    let shared, initial, zone, ref, baseLibrary, candidate = roleExternalFixture ()
    let mutable state = initial
    let liveMap =
        TestSupport.mapWith 1 1 [| 100uy; 0uy; 50uy; 0uy |]
            (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    match Zone.setPropPaint zone ref (Some (SplatMap.Painted liveMap)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let overMap =
        TestSupport.mapWith 1 1 [| 150uy; 0uy; 150uy; 0uy |]
            (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    let registry = ScenarioRegistry.setContents "Intro" (Some (roleScenarioContents "registered" overMap)) (ScenarioRegistry.create ())
    match GameplayState.validateExternalReloadWith state.Textures candidate None registry shared.Assets state with
    | Ok () -> Assert.Fail "an over-budget role change in a registered scenario must reject the reload"
    | Error reason ->
        Assert.Contains("scenario 'Intro'", reason)
        Assert.Contains("Blue", reason)
        Assert.Contains("Blend budget", reason)
    Assert.True(obj.ReferenceEquals(baseLibrary, state.Shaders))
    Assert.Equal(Some (SplatMap.Painted liveMap), Zone.getPropPaint zone ref)
    // With a within-budget registered paint the reload succeeds and updates both retained roles.
    let validMap =
        TestSupport.mapWith 1 1 [| 100uy; 0uy; 40uy; 0uy |]
            (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    let validRegistry = ScenarioRegistry.setContents "Intro" (Some (roleScenarioContents "registered" validMap)) (ScenarioRegistry.create ())
    match GameplayState.validateExternalReloadWith state.Textures candidate None validRegistry shared.Assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    GameplayState.acceptExternalReloadWith shared.Assets state.Textures candidate None validRegistry &state
    match Zone.getPropPaint zone ref with
    | Some (SplatMap.Painted updated) ->
        Assert.Equal(SplatMap.Blend, updated.Roles.Blue)
        Assert.Equal<byte array>(liveMap.Weights, updated.Weights)
    | _ -> Assert.Fail "expected live roles updated on accepted reload"
    let registeredProp =
        (Map.find GameplayState.startZone ((ScenarioRegistry.tryContents "Intro" state.Scenarios).Value).Zones).Staging.Props.[0]
    match registeredProp.Paint with
    | Some (SplatMap.Painted updated) ->
        Assert.Equal(SplatMap.Blend, updated.Roles.Blue)
        Assert.Equal<byte array>(validMap.Weights, updated.Weights)
    | _ -> Assert.Fail "expected registered roles updated on accepted reload"

[<Fact>]
let ``external reload accepts label-only changes for unloaded scenario candidates`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let oldLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "SlotA" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
        |> addLayeredDefinition "SlotB" (TestSupport.layeredComposition Surface.Pbr (red "Polish2" SplatMap.Independent))
    let newLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "SlotA" (TestSupport.layeredComposition Surface.Pbr (red "PolishRenamed" SplatMap.Independent))
        |> addLayeredDefinition "SlotB" (TestSupport.layeredComposition Surface.Pbr (red "Polish2" SplatMap.Independent))
    let assignments : Surface.Assignments =
        { Whole = Some (testAssignment "Whole")
          Slots =
            [| { MaterialIndex = 0; Assignment = testAssignment "SlotA" }
               { MaterialIndex = 1; Assignment = testAssignment "SlotB" } |] }
    let prop : PropState =
        { Base = entity "unloaded"
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = assignments
          Paint = None }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| prop |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let previousRegistry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- oldLibrary
    state.Scenarios <- previousRegistry
    let assets = managerWith [] [] []
    match GameplayState.validateExternalReloadWith state.Textures newLibrary None previousRegistry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``external reload accepts simultaneous shader and scenario assignment changes`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let previousLibrary =
        testShaderLibrary
        |> addLayeredDefinition "A" (TestSupport.layeredComposition Surface.Pbr (red "A" SplatMap.Blend))
        |> addLayeredDefinition "C" (TestSupport.layeredComposition Surface.Pbr (red "C" SplatMap.Independent))
    let nextLibrary =
        testShaderLibrary
        |> addLayeredDefinition "A" (TestSupport.layeredComposition Surface.Pbr (red "A" SplatMap.Independent))
        |> addLayeredDefinition "C" (TestSupport.layeredComposition Surface.Pbr (red "C" SplatMap.Independent))
    let assignments (whole: string) (slots: (int * string) array) : Surface.Assignments =
        { Whole = Some (testAssignment whole)
          Slots = slots |> Array.map (fun (index, name) -> { MaterialIndex = index; Assignment = testAssignment name }) }
    let contents (a: Surface.Assignments) : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging =
                { ZoneTemplate.empty with
                    Props =
                        [| { Base = entity "p"
                             AssetId = None
                             SubmeshIndex = 0
                             SubmeshCount = 1
                             Surfaces = a
                             Paint = None } |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let previousRegistry = ScenarioRegistry.setContents "Intro" (Some (contents (assignments "A" [| 0, "A"; 1, "A" |]))) (ScenarioRegistry.create ())
    let nextRegistry = ScenarioRegistry.setContents "Intro" (Some (contents (assignments "A" [| 0, "A"; 1, "C" |]))) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- previousLibrary
    state.Scenarios <- previousRegistry
    let assets = managerWith [] [] []
    match GameplayState.validateExternalReloadWith state.Textures nextLibrary None nextRegistry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``scenario prop role validation uses the whole prop asset material membership`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let library =
        testShaderLibrary
        |> addLayeredDefinition "BlendRole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "IndRole" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let asset =
        TestSupport.residentAsset "twoslot"
            [| { TestSupport.triangleSubmesh () with MaterialIndex = 0 }
               { TestSupport.triangleSubmesh () with MaterialIndex = 1 } |]
            [||]
    let assets = managerWith [] [ "twoslot", asset ] []
    let assignments : Surface.Assignments =
        { Whole = Some (testAssignment "BlendRole")
          Slots = [| { MaterialIndex = 1; Assignment = testAssignment "IndRole" } |] }
    let prop : PropState =
        { Base = entity "p"
          AssetId = Some "twoslot"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = assignments
          Paint = None }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| prop |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- library
    state.Scenarios <- registry
    match GameplayState.validateExternalReloadWith state.Textures library None registry assets state with
    | Ok () -> Assert.Fail "stored prop submesh range must not hide a conflicting material slot"
    | Error reason ->
        Assert.Contains("conflicting roles", reason)
        Assert.Contains("Red", reason)

[<Fact>]
let ``duplicate scenario prop names match previous instances by occurrence`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let previousLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let nextLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "PolishRenamed" SplatMap.Independent))
    let makeProp (surfaces: Surface.Assignments) : PropState =
        { Base = entity "duplicate"
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = surfaces
          Paint = None }
    let firstAssignments =
        { Whole = Some (testAssignment "Whole"); Slots = [||] } : Surface.Assignments
    let secondAssignments : Surface.Assignments =
        { Whole = Some (testAssignment "Whole")
          Slots = [| { MaterialIndex = 0; Assignment = testAssignment "Ind" } |] }
    let contents : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Props = [| makeProp firstAssignments; makeProp secondAssignments |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- previousLibrary
    state.Scenarios <- registry
    let assets = managerWith [] [] []
    match GameplayState.validateExternalReloadWith state.Textures nextLibrary None registry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``duplicate scenario layer names match previous instances by content signature`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let previousLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let nextLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "PolishRenamed" SplatMap.Independent))
    let assignments (whole: string) (slots: (int * string) array) : Surface.Assignments =
        { Whole = Some (testAssignment whole)
          Slots = slots |> Array.map (fun (index, name) -> { MaterialIndex = index; Assignment = testAssignment name }) }
    let layerWith (a: Surface.Assignments) (x: float32) : ZoneTemplate.LayerTemplate =
        let partSurface : Surface.PartSurface = { Name = "p"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = a }
        { Name = "dupe"
          AssetId = "missing"
          Placement = { transformIdentity with Position = Vector3(x, 0.0f, 0.0f) }
          Settings = { TestSupport.testLayerSettings with PartSurfaces = [| partSurface |] }
          Link = Editable
          Parts = [||]
          PartMotions = Map.empty }
    let contents : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Layers = [| layerWith (assignments "Whole" [||]) 0.0f; layerWith (assignments "Whole" [| 0, "Ind" |]) 1.0f |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- previousLibrary
    state.Scenarios <- registry
    let assets = managerWith [] [] []
    match GameplayState.validateExternalReloadWith state.Textures nextLibrary None registry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``removing the first duplicate scenario prop still matches the remaining prop`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let previousLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let nextLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "PolishRenamed" SplatMap.Independent))
    let makeProp (a: Surface.Assignments) : PropState =
        { Base = entity "duplicate"
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = a
          Paint = None }
    let first : Surface.Assignments = { Whole = Some (testAssignment "Whole"); Slots = [||] }
    let second : Surface.Assignments =
        { Whole = Some (testAssignment "Whole")
          Slots = [| { MaterialIndex = 0; Assignment = testAssignment "Ind" } |] }
    let contents (props: PropState array) : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Props = props }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let previousRegistry = ScenarioRegistry.setContents "Intro" (Some (contents [| makeProp first; makeProp second |])) (ScenarioRegistry.create ())
    let nextRegistry = ScenarioRegistry.setContents "Intro" (Some (contents [| makeProp second |])) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- previousLibrary
    state.Scenarios <- previousRegistry
    let assets = managerWith [] [] []
    match GameplayState.validateExternalReloadWith state.Textures nextLibrary None nextRegistry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``registered scenario missing part uses conservative stored role validation`` () =
    let blue role =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" role |]
            None None
    let previousLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (blue SplatMap.Independent))
    let nextLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (blue SplatMap.Blend))
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let overBudget =
        TestSupport.mapWith 1 1 [| 255uy; 0uy; 204uy; 0uy |]
            (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    let safe =
        TestSupport.mapWith 1 1 [| 0uy; 0uy; 204uy; 0uy |]
            (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    let contents (map: SplatMap.Map) : ScenarioRegistry.ScenarioContents =
        let layer : ZoneTemplate.LayerTemplate =
            { Name = "room"
              AssetId = "room"
              Placement = transformIdentity
              Settings =
                { TestSupport.testLayerSettings with
                    Shader = testAssignment "Ind"
                    PartPaints = [| { Name = "ghost"; SubmeshIndex = 5; SubmeshCount = 1; Paint = Some (SplatMap.Painted map) } |] }
              Link = Linked
              Parts = [||]
              PartMotions = Map.empty }
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let overRegistry = ScenarioRegistry.setContents "Intro" (Some (contents overBudget)) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- previousLibrary
    state.Scenarios <- overRegistry
    match GameplayState.validateExternalReloadWith state.Textures nextLibrary None overRegistry assets state with
    | Error reason -> Assert.Contains("Blend budget", reason)
    | Ok () -> Assert.Fail "missing stored part must use conservative role validation"
    // A safe conversion updates the missing part's retained role even with a resident asset.
    let safeRegistry = ScenarioRegistry.setContents "Intro" (Some (contents safe)) (ScenarioRegistry.create ())
    let mutable safeState = newState ()
    safeState.Shaders <- previousLibrary
    safeState.Scenarios <- safeRegistry
    match GameplayState.validateExternalReloadWith safeState.Textures nextLibrary None safeRegistry assets safeState with
    | Error reason -> Assert.Fail reason
    | Ok () ->
        GameplayState.acceptExternalReloadWith assets safeState.Textures nextLibrary None safeRegistry &safeState
        let layer = (Map.find GameplayState.startZone ((ScenarioRegistry.tryContents "Intro" safeState.Scenarios).Value).Zones).Staging.Layers.[0]
        match EnvironmentLayer.findPartPaint layer.Settings.PartPaints "ghost" 5 1 with
        | ValueSome entry ->
            match entry.Paint with
            | Some (SplatMap.Painted updated) ->
                Assert.Equal(SplatMap.Blend, updated.Roles.Blue)
                Assert.Equal<byte array>(safe.Weights, updated.Weights)
            | _ -> Assert.Fail "missing part paint was not retained"
        | ValueNone -> Assert.Fail "missing part paint entry disappeared"

[<Fact>]
let ``editable scenario layer parts resolve exact material membership from resident geometry`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let library =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let assets =
        managerWith [] []
            [ "two",
              TestSupport.residentAsset "two" [| TestSupport.triangleSubmesh (); TestSupport.triangleSubmesh () |]
                  [| TestSupport.environmentPart "p0" 0 1; TestSupport.environmentPart "p1" 1 1 |] ]
    let makePart (name: string) (index: int) : PropState =
        { Base = entity name
          AssetId = Some "two"
          SubmeshIndex = index
          SubmeshCount = 1
          Surfaces = Surface.emptyAssignments
          Paint = None }
    let overrideFor (name: string) (index: int) : Surface.PartSurface =
        { Name = name
          SubmeshIndex = index
          SubmeshCount = 1
          Assignments = { Whole = None; Slots = [| { MaterialIndex = index; Assignment = testAssignment "Ind" } |] } }
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "two"
          AssetId = "two"
          Placement = transformIdentity
          Settings =
            { TestSupport.testLayerSettings with
                Shader = testAssignment "Whole"
                PartSurfaces = [| overrideFor "p0" 0; overrideFor "p1" 1 |] }
          Link = Editable
          Parts = [| makePart "p0" 0; makePart "p1" 1 |]
          PartMotions = Map.empty }
    let contents : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- library
    match GameplayState.validateExternalReloadWith state.Textures library None registry assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``editable scenario layer rejects stored parts missing from the asset part table`` () =
    let red name role =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Red name role |] None None
    let library =
        testShaderLibrary
        |> addLayeredDefinition "Whole" (TestSupport.layeredComposition Surface.Pbr (red "Dirt" SplatMap.Blend))
        |> addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (red "Polish" SplatMap.Independent))
    let assets =
        managerWith [] []
            [ "two",
              TestSupport.residentAsset "two" [| TestSupport.triangleSubmesh (); TestSupport.triangleSubmesh () |]
                  [| TestSupport.environmentPart "left" 0 1; TestSupport.environmentPart "right" 1 1 |] ]
    let storedPart : PropState =
        { Base = entity "whole"
          AssetId = Some "two"
          SubmeshIndex = 0
          SubmeshCount = 2
          Surfaces = Surface.emptyAssignments
          Paint = None }
    let assignments =
        { Whole = None
          Slots =
            [| { MaterialIndex = 0; Assignment = testAssignment "Ind" }
               { MaterialIndex = 1; Assignment = testAssignment "Ind" } |] } : Surface.Assignments
    let partSurface : Surface.PartSurface =
        { Name = "whole"; SubmeshIndex = 0; SubmeshCount = 2; Assignments = assignments }
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "two"
          AssetId = "two"
          Placement = transformIdentity
          Settings =
            { TestSupport.testLayerSettings with
                Shader = testAssignment "Whole"
                PartSurfaces = [| partSurface |] }
          Link = Editable
          Parts = [| storedPart |]
          PartMotions = Map.empty }
    let contents : ScenarioRegistry.ScenarioContents =
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        { Zones = Map.ofList [ GameplayState.startZone, zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let mutable state = newState ()
    state.Shaders <- library
    match GameplayState.validateExternalReloadWith state.Textures library None registry assets state with
    | Ok () -> Assert.Fail "stored part range must resolve in the asset part table"
    | Error reason -> Assert.Contains("material-membership-unavailable", reason)

[<Fact>]
let ``global grass quality defaults to High and is runtime-only state`` () =
    let state = newState ()
    Assert.Equal(Grass.High, state.GrassQuality)
    Assert.Equal(0.0f, state.GrassWindTime)
    Assert.True(state.GrassBenchmark.IsNone)
