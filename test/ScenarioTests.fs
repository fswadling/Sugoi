module ScenarioTests

// The scenario library (spec 070; string-keyed since spec 083), asserted headlessly: the ordered library, the
// capture, add/delete/clear/register, and the one step on the one history. Nothing here opens a window, a GPU or a
// device — the capture is pure over the zones it is handed, and the step writes the state-level library, so both are
// checkable with no device.

open Xunit
open System
open System.Collections.Generic
open System.Numerics
open Prime
open Command
open Entity
open ScenarioRegistry
open TestSupport

// ── fixtures ──

/// A headless gameplay state: the single `GameplayState.startZone` zone, as the app starts.
let private newState () : GameplayState.GameplayState =
    headlessState ()

/// A device-free `SharedState`: an empty asset manager and an empty flag set.
let private sharedState () : SharedState.SharedState =
    headlessShared ()

/// Register the current scene under `"Intro"`, the way the panel's Register control does — one `SetScenario` step.
let private register (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    do ScenarioPanel.commit shared &state (setContents "Intro" (Some (capture state.Zones state.Cue)) state.Scenarios)

let private raises (f: unit -> unit) : bool =
    try
        f ()
        false
    with _ ->
        true

// ══════ the library (FR-001, FR-007) ══════

[<Fact>]
let ``a fresh library is empty, and names reads insertion order`` () =
    Assert.Empty(names (create ()))
    let lib = add "A" (add "B" (add "C" (create ())))
    Assert.Equal<string list>([ "C"; "B"; "A" ], names lib)

[<Fact>]
let ``adding records a name; a duplicate add is a no-op and never clears registered contents`` () =
    let lib = add "Intro" (create ())
    Assert.True(exists "Intro" lib)
    Assert.True((tryContents "Intro" lib).IsNone) // named, not yet registered

    // a repeated add of an unregistered name changes nothing
    Assert.Equal<string list>([ "Intro" ], names (add "Intro" lib))

    // a repeated add of a *registered* name leaves its contents alone (FR-007, edge case)
    let contents = { Zones = Map.empty; Cue = Cue.Fin }
    let registered = setContents "Intro" (Some contents) lib
    let afterDup = add "Intro" registered
    Assert.Equal<string list>([ "Intro" ], names afterDup)
    Assert.Equal<ScenarioContents option>(Some contents, tryContents "Intro" afterDup)

[<Fact>]
let ``a name is trimmed, and case is exact`` () =
    Assert.Equal("MetAiko", normalise " MetAiko ")
    // "intro" and "Intro" are different scenarios
    let lib = add "intro" (add "Intro" (create ()))
    Assert.Equal<string list>([ "Intro"; "intro" ], names lib)

[<Fact>]
let ``canAdd refuses a blank name and one already present`` () =
    let empty = create ()
    Assert.False(canAdd "" empty)
    Assert.False(canAdd "   " empty) // blank after trimming
    Assert.True(canAdd "Intro" empty)
    Assert.True(canAdd "  Intro  " empty) // trimmed to a valid name
    // a name already present (registered or merely named) cannot be added again
    Assert.False(canAdd "Intro" (add "Intro" empty))
    Assert.False(canAdd "  Intro  " (add "Intro" empty))

// ══════ the capture (FR-002, FR-009, SC-003) ══════

[<Fact>]
let ``the capture carries every present zone and the cue`` () =
    let zones = Dictionary<string, Zone.Zone>()
    let main = TestSupport.newZone ()
    do ignore (Zone.spawnWaypoint main (entity "start"))
    zones.[GameplayState.startZone] <- main
    zones.["Island"] <- TestSupport.newZone ()
    let cue = Cue.Print "scenario"

    let contents = capture zones cue

    Assert.Equal(2, contents.Zones.Count)
    Assert.Equal(ScenarioZone.capture main, Map.find GameplayState.startZone contents.Zones)
    Assert.Equal(ScenarioZone.capture zones.["Island"], Map.find "Island" contents.Zones)
    Assert.Equal(cue, contents.Cue)
    // The waypoint it was authored with is in the capture, part for part.
    let capturedMain = Map.find GameplayState.startZone contents.Zones
    Assert.Equal(1, Array.length capturedMain.Waypoints)
    Assert.Equal("start", capturedMain.Waypoints.[0].Base.Name)

[<Fact>]
let ``a captured zone is ref-free: waypoint chains become indices`` () =
    let zone = TestSupport.newZone ()
    let first = Zone.spawnWaypoint zone (entity "a")
    let second = Zone.spawnWaypoint zone (entity "b")
    do Zone.setWaypointNext zone first (Some second)
    do ignore (zone.Actors.Add(actor "pupil"))
    do ignore (zone.Triggers.Add({ State = { Base = entity "area"; Radius = 1.0f; Height = 2.0f; Prompt = ""; Cues = noTriggerCues }; Triggered = false }))

    let captured = ScenarioZone.capture zone

    // A chain is an index into the captured waypoints, not an `EntityRef` into a live zone.
    let expected : ScenarioZone.ScenarioWaypoint array =
        [| { Base = entity "a"; Next = Some 1 }
           { Base = entity "b"; Next = None } |]
    Assert.Equal<ScenarioZone.ScenarioWaypoint>(expected, captured.Waypoints)
    // The narrative entities are captured; the zone's staging is not part of the narrative test here.
    Assert.Equal(1, Array.length captured.Actors)
    Assert.Equal("pupil", captured.Actors.[0].Base.Name)
    Assert.Equal(1, Array.length captured.Triggers)
    Assert.Equal("area", captured.Triggers.[0].Base.Name)

[<Fact>]
let ``a dangling waypoint link is captured as absent`` () =
    // spec 080, US6: the runtime reads a link whose target is gone as a chain end; the capture must agree
    // rather than raise, so a scene the runtime accepts can be registered.
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    do Zone.setWaypointNext zone a (Some b)
    do Zone.removeWaypoint zone b

    let captured = ScenarioZone.capture zone

    Assert.Equal(1, Array.length captured.Waypoints)
    Assert.Equal("a", captured.Waypoints.[0].Base.Name)
    Assert.True(captured.Waypoints.[0].Next.IsNone, "the dangling link is captured as no next")

[<Fact>]
let ``a place with no narrative entities is captured as an empty scenario zone`` () =
    let zones = Dictionary<string, Zone.Zone>()
    zones.[GameplayState.startZone] <- TestSupport.newZone ()
    zones.["Island"] <- TestSupport.newZone ()

    let contents = capture zones Cue.Fin

    Assert.Equal(2, contents.Zones.Count)
    let island = Map.find "Island" contents.Zones
    Assert.Equal(0, Array.length island.Actors)
    Assert.Equal(0, Array.length island.Waypoints)
    Assert.Equal(0, Array.length island.Triggers)

// ══════ layer staging capture (spec 114) ══════

let private layerAssets () : Assets.AssetManager =
    managerWith [] []
        [ "room", roomAsset ()
          "twin",
          residentAsset "twin" [| triangleSubmesh (); triangleSubmesh () |]
              [| environmentPart "left" 0 1; environmentPart "right" 1 1 |] ]

[<Fact>]
let ``staging capture keeps ordered layers with their settings link and editable parts while omitting linked parts`` () =
    let assets = layerAssets ()
    let zone = TestSupport.newZone ()
    let state = stateWithZone zone
    let p1 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    let p2 = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let s1 = { TestSupport.testLayerSettings with Visible = false }
    let s2 = { TestSupport.testLayerSettings with Collision = false }
    let first = let l = Zone.createLayer zone "room" "first" in { l with Placement = p1; Settings = s1 }
    do Zone.installLayer zone state.Physics assets first
    let second = let l = Zone.createLayer zone "twin" "second" in { l with Placement = p2; Settings = s2 }
    do Zone.installLayer zone state.Physics assets second
    do Zone.setLayerLink zone state.Physics second.Id Editable
    let secondLayer = (Zone.tryLayer zone second.Id).Value
    let leftRef = partRef secondLayer.PartEpoch 0u 0u
    let moved = { transformIdentity with Position = Vector3(5.0f, 0.0f, 0.0f) }
    do Zone.setName zone leftRef "edited left"
    do Zone.setTransform zone state.Physics leftRef moved
    let third = let l = Zone.createLayer zone "room" "empty-editable" in { l with Link = Editable }
    do Zone.installLayer zone state.Physics assets third

    let staging = ScenarioZone.captureStaging zone
    Assert.Equal(3, staging.Layers.Length)
    Assert.Equal<string list>([ "first"; "second"; "empty-editable" ], staging.Layers |> Array.map (fun l -> l.Name) |> Array.toList)
    let firstTemplate = staging.Layers.[0]
    Assert.Equal("room", firstTemplate.AssetId)
    Assert.Equal(p1, firstTemplate.Placement)
    Assert.Equal(s1, firstTemplate.Settings)
    Assert.Equal(Linked, firstTemplate.Link)
    Assert.Empty(firstTemplate.Parts)
    let secondTemplate = staging.Layers.[1]
    Assert.Equal("twin", secondTemplate.AssetId)
    Assert.Equal(p2, secondTemplate.Placement)
    Assert.Equal(s2, secondTemplate.Settings)
    Assert.Equal(Editable, secondTemplate.Link)
    Assert.Equal(2, secondTemplate.Parts.Length)
    Assert.Equal("edited left", secondTemplate.Parts.[0].Base.Name)
    Assert.Equal(moved, secondTemplate.Parts.[0].Base.Transform)
    Assert.Equal("right", secondTemplate.Parts.[1].Base.Name)
    let thirdTemplate = staging.Layers.[2]
    Assert.Equal(Editable, thirdTemplate.Link)
    Assert.Empty(thirdTemplate.Parts)

    // A linked layer still awaiting its first load captures its source and placement, never its parts.
    let loadingZone = TestSupport.newZone ()
    let loading = { Zone.createLayer loadingZone "room" "waiting" with State = Loading }
    loadingZone.Layers <- [| loading |]
    loadingZone.LayerCount <- 1
    let loadingTemplate = (ScenarioZone.captureStaging loadingZone).Layers.[0]
    Assert.Equal("room", loadingTemplate.AssetId)
    Assert.Equal("waiting", loadingTemplate.Name)
    Assert.Equal(Linked, loadingTemplate.Link)
    Assert.Empty(loadingTemplate.Parts)

[<Fact>]
let ``staging capture preserves loaded and unloaded settings across a mixed seventeen-layer zone`` () =
    let assets = layerAssets ()
    let zone = TestSupport.newZone ()
    let state = stateWithZone zone
    let savedPart : PropState =
        { Base = entity "wall"; AssetId = None; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
    for i in 0 .. 16 do
        let assetId = if i % 2 = 0 then "room" else "twin"
        let link = if i % 3 = 0 then Editable else Linked
        let settings =
            { TestSupport.testLayerSettings with
                Streaming = Manual (i % 2 = 0)
                Visible = i % 3 <> 0
                Collision = i % 5 <> 0 }
        let baseLayer = Zone.createLayer zone assetId (sprintf "layer-%d" i)
        let placed =
            { baseLayer with
                Placement = { transformIdentity with Position = Vector3(float32 i, 0.0f, 0.0f) }
                Settings = settings
                Link = link }
        let layer =
            if link = Editable then { placed with Parts = ZoneTemplate.layerPartsFromTemplate [| savedPart |] } else placed
        do Zone.installLayer zone state.Physics assets layer
    let staging = ScenarioZone.captureStaging zone
    Assert.Equal(17, staging.Layers.Length)
    for i in 0 .. 16 do
        let template = staging.Layers.[i]
        Assert.Equal(sprintf "layer-%d" i, template.Name)
        Assert.Equal(Manual (i % 2 = 0), template.Settings.Streaming)
        Assert.Equal(i % 3 <> 0, template.Settings.Visible)
        Assert.Equal(i % 5 <> 0, template.Settings.Collision)
        let link = if i % 3 = 0 then Editable else Linked
        Assert.Equal(link, template.Link)
        if link = Editable then
            Assert.Equal(1, template.Parts.Length)
            Assert.Equal("wall", template.Parts.[0].Base.Name)
        else Assert.Empty(template.Parts)

// ══════ register / clear / delete (FR-003, FR-004, FR-005) ══════

[<Fact>]
let ``register files the scene; clear empties it but keeps the name; delete removes the name`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    Assert.True((tryContents "Intro" state.Scenarios).IsNone)

    // panel Add: name a scenario with no contents
    do ScenarioPanel.commit shared &state (add (normalise " Intro ") state.Scenarios)
    Assert.Equal<string list>([ "Intro" ], names state.Scenarios)

    // panel Register: file the current scene under it
    do register shared &state
    Assert.True((tryContents "Intro" state.Scenarios).IsSome)

    // panel Clear: empty the contents, keep the name
    do ScenarioPanel.commit shared &state (setContents "Intro" None state.Scenarios)
    Assert.True((tryContents "Intro" state.Scenarios).IsNone)
    Assert.Equal<string list>([ "Intro" ], names state.Scenarios)

    // panel Delete: remove the name and any contents
    do ScenarioPanel.commit shared &state (remove "Intro" state.Scenarios)
    Assert.Empty(names state.Scenarios)

[<Fact>]
let ``a registration survives a zone switch`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state
    let filed = tryContents "Intro" state.Scenarios
    Assert.True(filed.IsSome)

    // make a second place present and active; the library is the gameplay state's, not a zone's
    do GameplayState.addZone shared &state "Island"
    Assert.Equal("Island", state.ActiveZone)
    Assert.Equal(filed, tryContents "Intro" state.Scenarios)

// ══════ the step on one history (FR-010, FR-011) ══════

[<Fact>]
let ``register records one step, and undo and redo round-trip it`` () =
    let shared = sharedState ()
    let mutable state = newState ()

    do register shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

    do Undo.undoHistory shared &state
    Assert.True((tryContents "Intro" state.Scenarios).IsNone)
    Assert.Equal(0, List.length state.Editor.Undo.Applied)

    do Undo.redoHistory shared &state
    Assert.True((tryContents "Intro" state.Scenarios).IsSome)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)

[<Fact>]
let ``an add and a delete are each one step`` () =
    let shared = sharedState ()
    let mutable state = newState ()

    do ScenarioPanel.commit shared &state (add "Intro" state.Scenarios)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    do ScenarioPanel.commit shared &state (remove "Intro" state.Scenarios)
    Assert.Equal(2, List.length state.Editor.Undo.Applied)

    do Undo.undoHistory shared &state
    Assert.Equal<string list>([ "Intro" ], names state.Scenarios)
    do Undo.undoHistory shared &state
    Assert.Empty(names state.Scenarios)

[<Fact>]
let ``undo of a re-registration restores the previous contents, not nothing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let capturedWaypoints (s: GameplayState.GameplayState) : int =
        match tryContents "Intro" s.Scenarios with
        | Some contents -> Array.length (Map.find GameplayState.startZone contents.Zones).Waypoints
        | None -> -1

    do register shared &state
    Assert.Equal(0, capturedWaypoints state)

    do ignore (Zone.spawnWaypoint (GameplayState.activeZone state) (entity "path"))
    do register shared &state
    Assert.Equal(1, capturedWaypoints state)

    do Undo.undoHistory shared &state
    Assert.Equal(0, capturedWaypoints state) // the earlier registration, not an empty slot

[<Fact>]
let ``undo of a clear restores the contents it held`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state
    let filed = tryContents "Intro" state.Scenarios

    do ScenarioPanel.commit shared &state (setContents "Intro" None state.Scenarios)
    Assert.True((tryContents "Intro" state.Scenarios).IsNone)

    do Undo.undoHistory shared &state
    Assert.Equal(filed, tryContents "Intro" state.Scenarios)

[<Fact>]
let ``registering disturbs nothing in the scene`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zones = state.Zones.Count
    let active = state.ActiveZone
    let cue = state.Cue
    let position = state.Camera.Position
    let target = state.Camera.Target
    let selection = state.Editor.Selection

    do register shared &state
    do Undo.undoHistory shared &state

    Assert.Equal(zones, state.Zones.Count)
    Assert.Equal(active, state.ActiveZone)
    Assert.Equal(cue, state.Cue)
    Assert.Equal(position, state.Camera.Position)
    Assert.Equal(target, state.Camera.Target)
    Assert.Equal(selection, state.Editor.Selection)

[<Fact>]
let ``a registration carries the zone's light but not its player`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let handle = zone.Actors.Add(actor "pupil")

    do register shared &state
    let first = tryContents "Intro" state.Scenarios

    // The player designation is not staging: changing it alone leaves the capture as it was (spec 079).
    zone.Player <- ValueSome handle
    do register shared &state
    let afterPlayer = tryContents "Intro" state.Scenarios
    Assert.Equal<ScenarioContents option>(first, afterPlayer)

    // The light IS staging now (spec 079): changing it changes the capture.
    zone.Light <- { zone.Light with Pitch = 90.0f }
    do register shared &state
    let afterLight = tryContents "Intro" state.Scenarios
    Assert.NotEqual<ScenarioContents option>(afterPlayer, afterLight)

// ══════ the Register guard (spec 095 FR-018) ══════

[<Fact>]
let ``the Register guard refuses a mid-run cue and allows an authored one`` () =
    // A run-form op (a `…State` case) is run progress, not authoring, and cannot round-trip through the project
    // file, so the Register control is refused (FR-018). An authored cue — including a non-`Fin` one that has
    // never played — is fileable.
    Assert.False(ScenarioPanel.canFile (Cue.WaitState(1.0, 2.0)))
    Assert.False(ScenarioPanel.canFile (Cue.Parallel(Cue.Fin, Cue.WaitState(1.0, 2.0))))
    Assert.True(ScenarioPanel.canFile Cue.Fin)
    Assert.True(ScenarioPanel.canFile (Cue.Wait 1.0))
    Assert.True(ScenarioPanel.canFile (Cue.Print "authored"))

[<Fact>]
let ``the zone-level runner refuses a scenario step, which is state-level`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let step = SetScenario (create (), create ())
    Assert.True(raises (fun () -> Command.apply zone state.Physics shared.Assets step))
    Assert.True(raises (fun () -> Command.undo zone state.Physics shared.Assets step))

[<Fact>]
let ``trigger capture preserves all three event cues and never occupancy`` () =
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone ref
    let cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 3.0 }
    do Zone.setTrigger zone ref { payload with Cues = cues }
    // Occupancy is runtime-only; set it straight on the slot for the capture to ignore.
    let slot = &zone.Triggers.Get(handleOf ref)
    slot.Triggered <- true

    let captured = ScenarioZone.capture zone
    Assert.Equal(1, Array.length captured.Triggers)
    let c = captured.Triggers.[0].Cues
    Assert.Equal("Wait 1", describe c.Enter)
    Assert.Equal("Print(exit)", describe c.Exit)
    Assert.Equal("Wait 3", describe c.Interact)
    // Capture does not carry occupancy and leaves the live flag where it was.
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

// ── spec 128 retained roles in scenario capture/registration ──

[<Fact>]
let ``registration captures dormant paint roles and staging equality compares them`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = newState ()
    state.Zones.[GameplayState.startZone] <- zone
    let ref = Zone.spawnProp zone state.Physics assets (entity "painted") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "Standard"); Slots = [||] }
    let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Independent SplatMap.Blend
    let map = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] roles
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    do register shared &state
    let captured = (tryContents "Intro" state.Scenarios).Value
    let capturedProp = (Map.find GameplayState.startZone captured.Zones).Staging.Props.[0]
    match TestSupport.paintOf capturedProp.Paints with
    | Some (SplatMap.Painted capturedMap) ->
        Assert.Equal(roles, capturedMap.Roles)
        Assert.Equal<byte array>(map.Weights, capturedMap.Weights)
    | _ -> Assert.Fail "registration must capture the retained paint roles"
    // Staging equality distinguishes retained roles while keeping bytes/layout equal.
    let withOtherRoles =
        { ZoneTemplate.empty with
            Props = [| { capturedProp with Paints = TestSupport.paintSetOf (Some (SplatMap.Painted { map with Roles = SplatMap.allBlendRoles })) } |] }
    let withRoles = { ZoneTemplate.empty with Props = [| capturedProp |] }
    Assert.True(ScenarioZone.sameStaging withRoles { ZoneTemplate.empty with Props = [| { capturedProp with Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) } |] })
    Assert.False(ScenarioZone.sameStaging withRoles withOtherRoles)
    // A new registration captures the current live retained roles.
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted { map with Roles = SplatMap.allBlendRoles }))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    do register shared &state
    let reRegistered = (tryContents "Intro" state.Scenarios).Value
    let reProp = (Map.find GameplayState.startZone reRegistered.Zones).Staging.Props.[0]
    match TestSupport.paintOf reProp.Paints with
    | Some (SplatMap.Painted updated) -> Assert.Equal(SplatMap.allBlendRoles, updated.Roles)
    | _ -> Assert.Fail "re-registration must capture updated roles"

[<Fact>]
let ``staging equality distinguishes zone wind`` () =
    let calm = { ZoneTemplate.empty with Wind = Grass.defaultWind }
    let windy = { ZoneTemplate.empty with Wind = { Grass.defaultWind with DirectionDegrees = 90.0f; SpeedMetresPerSecond = 4.0f; Strength = 0.6f } }
    Assert.True(ScenarioZone.sameStaging calm { ZoneTemplate.empty with Wind = Grass.defaultWind })
    Assert.False(ScenarioZone.sameStaging calm windy)
