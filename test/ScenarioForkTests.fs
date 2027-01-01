module ScenarioForkTests

// The scenario fork (spec 078), asserted headlessly. The materialiser, the cue op, the editor step and its
// undo/redo, the footprint rules, non-idempotence, the capacity no-op and the unregistered no-op are all
// checkable with no window, no GPU and no device — as the rest of the suite is.

open System
open System.Collections.Generic
open System.Numerics
open Xunit
open Gltf
open Prime
open Command
open Cue
open Entity
open EnvironmentAsset
open ScenarioRegistry
open ScenarioZone
open ZoneTemplate
open TestSupport

// ── fixtures ──

/// A device-free `SharedState`: a fabricated actor asset, a resident environment asset, and an empty flag set.
let private sharedState () : SharedState.SharedState =
    headlessSharedWith (managerWith [ "aiko", actorAsset "aiko" ] [] [ "island-env", residentAsset "island-env" [||] [||] ])

let private newState () : GameplayState.GameplayState =
    headlessState ()

let private triggerState (name: string) : TriggerState =
    { Base = entity name; Radius = 1.0f; Height = 2.0f; Prompt = ""; Cues = noTriggerCues }

/// A scenario zone with an actor, a chained waypoint pair and a trigger.
let private fullZone () : ScenarioZone =
    { Staging = ZoneTemplate.empty
      Actors = [| { Base = entity "pupil"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics; Shader = Some (Surface.ActorShaderReference "Anime") } |]
      Waypoints =
        [| { Base = entity "wp-a"; Next = Some 1 }
           { Base = entity "wp-b"; Next = None } |]
      Triggers = [| triggerState "area" |] }

let private emptyZone : ScenarioZone =
    { Staging = ZoneTemplate.empty; Actors = [||]; Waypoints = [||]; Triggers = [||] }

let private contents (zones: (string * ScenarioZone) list) (cue: Cue.Cue) : ScenarioContents =
    { Zones = Map.ofList zones; Cue = cue }

/// Register `contents` under a scenario the way the panel's Register control does — one `SetScenario` step.
let private register (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (c: ScenarioContents) : unit =
    do ScenarioPanel.commit shared &state (setContents "Intro" (Some c) state.Scenarios)

let private light = { Texture.defaultLight with Pitch = 42.0f }

// A non-default sky, so a staging round-trip's sky is distinguishable from `Skydome.defaultSettings`.
let private sky = { Skydome.defaultSettings with Mode = Skydome.Procedural; Zenith = Vector3(0.1f, 0.2f, 0.3f); Horizon = Vector3(0.4f, 0.5f, 0.6f); Panorama = Some "skies/island.png"; Rotation = 42.0f; Brightness = 0.5f }

let private layerTemplate () : LayerTemplate =
    { Name = "island"
      AssetId = "island-env"
      Placement = transformIdentity
      Settings = TestSupport.testLayerSettings
      Link = Linked
      Parts = [||]
      PartMotions = Map.empty }

let private staging () : ZoneStaging =
    { Layers = [| layerTemplate () |]
      Wind = Grass.defaultWind
      Light = light
      Skydome = sky
      Props = [||] }

// ══════ US1 — the cue op (FR-001, FR-002, FR-003, FR-006, FR-009; SC-001) ══════

[<Fact>]
let ``the cue op materialises the scenario and forks its cue`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let scenarioCue = Cue.Print "scenario"
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] scenarioCue)
    let start = GameplayState.activeZone state
    let actorsBefore = start.Actors.Count
    let waypointsBefore = start.Waypoints.Count

    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    // every entity is appended into the active place ...
    Assert.Equal(actorsBefore + 1u, start.Actors.Count)
    Assert.Equal(waypointsBefore + 2u, start.Waypoints.Count)
    Assert.Equal(1u, start.Triggers.Count)
    // ... and the scenario's cue runs beside the rest (a `Fork` of it)
    match state.Cue with
    | Sequence(Fork inner, _) -> Assert.Equal(scenarioCue, inner)
    | other -> Assert.Fail(sprintf "expected a sequence forking the scenario cue, got %A" other)

// A bare `ForkScenario` — not at a sequence front — still runs the scenario's cue to completion (spec 080,
// US2): the op returns `Fork cue`, and the engine runs a fork with nothing beside it.
[<Fact>]
let ``a bare scenario-fork op runs the scenario's cue to completion`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, emptyZone ] (Cue.Print "scenario"))

    state.Cue <- ForkScenario "Intro"
    do CueEngine.tick shared &state 0.0
    do CueEngine.tick shared &state 0.0

    Assert.True(state.Cue.IsFin, "the scenario's cue ran and the fork completed")

[<Fact>]
let ``a forked waypoint chain links the newly added waypoints`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] Cue.Fin)

    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    let start = GameplayState.activeZone state
    let a = Zone.tryWaypointByName start "wp-a"
    let b = Zone.tryWaypointByName start "wp-b"
    match a, b with
    | Some ra, Some rb -> Assert.Equal(Some rb, Zone.waypointNext start ra)
    | _ -> Assert.Fail "expected both forked waypoints"

[<Fact>]
let ``the cue op creates an absent place without entering it, and detaches its actor body`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let active = state.ActiveZone
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)

    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(active, state.ActiveZone) // the active place is untouched
    let island = state.Zones.["Island"]
    match Zone.tryActorByName island "pupil" with
    | Some ref ->
        let actor = &island.Actors.Get(handleOf ref)
        match actor.Physics with
        | Some ph -> Assert.False(Physics.isAdded state.Physics ph.Body) // built into an inactive place
        | None -> Assert.Fail "expected a physics body"
    | None -> Assert.Fail "expected the forked actor"


[<Fact>]
let ``an unregistered scenario is a diagnostic no-op`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    let actorsBefore = start.Actors.Count

    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    Assert.Equal(actorsBefore, start.Actors.Count)
    Assert.True(state.Cue.IsFin) // the op performed nothing and left the walk at the end

[<Fact>]
let ``a fork naming a scenario that was deleted performs nothing and is not rewritten`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] (Cue.Print "scenario"))
    let start = GameplayState.activeZone state
    let actorsBefore = start.Actors.Count

    // the cue names a scenario that has since been deleted from the library (spec 083, US2-AC4, FR-013)
    state.Scenarios <- remove "Intro" state.Scenarios
    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    Assert.Equal(actorsBefore, start.Actors.Count) // nothing materialised
    Assert.True(state.Cue.IsFin) // the op performed nothing, reported why, and advanced past it

[<Fact>]
let ``the cue op adds no step to the history`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] (Cue.Print "scenario"))
    let steps = List.length state.Editor.Undo.Applied

    state.Cue <- Sequence(ForkScenario "Intro", FDeque.ofList [])
    do CueEngine.tick shared &state 0.0

    Assert.Equal(steps, List.length state.Editor.Undo.Applied)

// ══════ US2 — the editor fork as one undoable step (FR-004, FR-007, FR-008; SC-004) ══════

[<Fact>]
let ``the editor fork is one step, and undo and redo round-trip it`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let scenarioCue = Cue.Print "scenario"
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] scenarioCue)
    let start = GameplayState.activeZone state
    let actorsBefore = start.Actors.Count
    let stepsBefore = List.length state.Editor.Undo.Applied
    let cueBefore = state.Cue

    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(stepsBefore + 1, List.length state.Editor.Undo.Applied) // exactly one step
    Assert.Equal(actorsBefore + 1u, start.Actors.Count)
    Assert.Equal(Cue.forkInto scenarioCue cueBefore, state.Cue) // the screen cue became the fork

    do Undo.undoHistory shared &state
    Assert.Equal(actorsBefore, start.Actors.Count)
    Assert.Equal(cueBefore, state.Cue)

    do Undo.redoHistory shared &state
    Assert.Equal(actorsBefore + 1u, start.Actors.Count)
    Assert.Equal(Cue.forkInto scenarioCue cueBefore, state.Cue)

[<Fact>]
let ``undoing a fork removes the places it created and leaves active place and selection unchanged`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let active = state.ActiveZone
    let selection = state.Editor.Selection
    let cue = state.Cue
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(cue, state.Cue) // a `Fin` scenario cue leaves the running cue untouched

    do Undo.undoHistory shared &state
    Assert.False(state.Zones.ContainsKey "Island")
    Assert.Equal(active, state.ActiveZone)
    Assert.Equal(selection, state.Editor.Selection)
    Assert.Equal(cue, state.Cue)

[<Fact>]
let ``redoing a fork that creates a zone with an actor succeeds`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    Assert.True(state.Zones.ContainsKey "Island")
    let island = state.Zones.["Island"]
    let actorBefore = Zone.tryActorByName island "pupil"
    Assert.True actorBefore.IsSome
    Assert.Equal(1u, island.Actors.Count)
    do Undo.undoHistory shared &state
    Assert.False(state.Zones.ContainsKey "Island")
    // Redo validates ZonePresent before the dependent ActorCreate/WaypointCreate/TriggerCreate.
    do Undo.redoHistory shared &state
    Assert.True(state.Zones.ContainsKey "Island")
    let restored = state.Zones.["Island"]
    Assert.Equal(1u, restored.Actors.Count)
    Assert.Equal(2u, restored.Waypoints.Count)
    Assert.Equal(1u, restored.Triggers.Count)
    match Zone.tryActorByName restored "pupil" with
    | Some ref ->
        let actor = &restored.Actors.Get(handleOf ref)
        Assert.Equal(Some (Surface.ActorShaderReference "Anime"), actor.State.Shader)
    | None -> Assert.Fail "expected the forked actor after redo"

[<Fact>]
let ``redoing an editor fork refuses when gameplay already recreated the target zone`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    do Undo.undoHistory shared &state
    Assert.False(state.Zones.ContainsKey "Island")
    let scenario = (tryContents "Intro" state.Scenarios).Value
    match ScenarioFork.materialiseWith None shared &state scenario with
    | None -> Assert.Fail "expected the gameplay fork to materialise"
    | Some _ -> ()
    Assert.True(state.Zones.ContainsKey "Island")
    let zone = state.Zones.["Island"]
    let actorCount = zone.Actors.Count
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("already present", reason)
        Assert.Contains("Island", reason)
    | other -> Assert.Fail(sprintf "expected already-present zone redo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(actorCount, zone.Actors.Count)

[<Fact>]
let ``undoing an editor fork refuses to delete gameplay-created actors in the created zone`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    Assert.Equal(1u, state.Zones.["Island"].Actors.Count)
    let scenario = (tryContents "Intro" state.Scenarios).Value
    match ScenarioFork.materialiseWith None shared &state scenario with
    | None -> Assert.Fail "expected the gameplay fork to materialise"
    | Some _ -> ()
    let zone = state.Zones.["Island"]
    Assert.Equal(2u, zone.Actors.Count)
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("still contains actors", reason)
        Assert.Contains("pupil", reason)
    | other -> Assert.Fail(sprintf "expected gameplay-actor undo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(2u, zone.Actors.Count)

[<Fact>]
let ``undoing an editor fork refuses when gameplay replaced the zone with another incarnation`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", fullZone () ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    Assert.True(state.Zones.ContainsKey "Island")

    // Gameplay removes the forked zone and later forks a different scenario recreating it.
    do GameplayState.deleteZone shared &state "Island"
    let replacement : ScenarioContents =
        { Zones =
            Map.ofList [
                "Island",
                { emptyZone with
                    Actors =
                        [| { Base = entity "stranger"
                             AssetId = "aiko"
                             ShowCollider = false
                             Physics = dynamicPhysics
                             Shader = None } |] } ]
          Cue = Cue.Fin }
    match ScenarioFork.materialiseWith None shared &state replacement with
    | None -> Assert.Fail "expected the gameplay fork to materialise"
    | Some _ -> ()
    let actorRef = Zone.tryActorByName state.Zones.["Island"] "stranger"
    let applied = state.Editor.Undo.Applied
    let redo = state.Editor.Undo.Redo
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason -> Assert.Contains("Island", reason)
    | other -> Assert.Fail(sprintf "expected replaced-zone undo refusal, got %A" other)
    Assert.Equal<Command list>(applied, state.Editor.Undo.Applied)
    Assert.Equal<Command list>(redo, state.Editor.Undo.Redo)
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(1u, state.Zones.["Island"].Actors.Count)
    Assert.Equal(actorRef, Zone.tryActorByName state.Zones.["Island"] "stranger")

[<Fact>]
let ``forking an unregistered scenario does nothing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let placesBefore = state.Zones.Count
    let stepsBefore = List.length state.Editor.Undo.Applied

    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(placesBefore, state.Zones.Count)
    Assert.Equal(stepsBefore, List.length state.Editor.Undo.Applied)

// ── the fork step's history interactions (FR-012) ──

[<Fact>]
let ``ZonePresent makes a zone present from its staging, and undo removes it`` () =
    let shared = sharedState ()
    let mutable state = newState ()

    do Undo.apply shared &state (ZonePresent ("Island", staging (), Zone.newInstance ()))
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(1, state.Zones.["Island"].LayerCount) // its staging's layer streamed in
    Assert.Equal(light, state.Zones.["Island"].Light) // and its light
    Assert.NotEqual<string>("Island", state.ActiveZone) // presence, not entry

    do Undo.undo shared &state (ZonePresent ("Island", staging (), Zone.newInstance ()))
    Assert.False(state.Zones.ContainsKey "Island")

[<Fact>]
let ``the zone-level runner refuses a presence step, which is state-level`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    Assert.Throws<InvalidOperationException>(fun () -> Command.apply zone state.Physics shared.Assets (ZonePresent ("Island", ZoneTemplate.empty, Zone.newInstance ()))) |> ignore
    Assert.Throws<InvalidOperationException>(fun () -> Command.undo zone state.Physics shared.Assets (ZonePresent ("Island", ZoneTemplate.empty, Zone.newInstance ()))) |> ignore

[<Fact>]
let ``pruneCueSteps drops a fork's cue step but keeps its entity commands`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", fullZone () ] (Cue.Print "scenario"))

    do ScenarioPanel.fork shared &state "Intro"
    do Undo.pruneCueSteps &state

    match state.Editor.Undo.Applied with
    | Batch kept :: _ ->
        Assert.False(kept |> List.exists (fun c -> match c with SetCue _ -> true | _ -> false), "the cue step should be pruned")
        Assert.True(kept |> List.exists (fun c -> match c with ZonePresent _ -> true | _ -> false), "the entity batch should survive")
    | _ -> Assert.Fail "expected the fork's batch to survive the prune"

// ══════ US3 — footprint and edges (FR-002, FR-005, FR-010; SC-002, SC-003, SC-005) ══════

[<Fact>]
let ``an absent zone is created from the scenario's staging, or empty when it carries none`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Island", { emptyZone with Staging = staging () } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"
    Assert.True(state.Zones.ContainsKey "Island")
    Assert.Equal(1, state.Zones.["Island"].LayerCount)
    Assert.Equal(light, state.Zones.["Island"].Light)
    Assert.Equal(sky, state.Zones.["Island"].Skydome)

    // with no staging in the scenario, the zone is present and empty but for its entities
    let mutable state2 = newState ()
    do register shared &state2 (contents [ "Island", fullZone () ] Cue.Fin)
    do ScenarioPanel.fork shared &state2 "Intro"
    Assert.True(state2.Zones.ContainsKey "Island")
    Assert.Equal(Texture.defaultLight, state2.Zones.["Island"].Light)
    Assert.Equal(Skydome.defaultSettings, state2.Zones.["Island"].Skydome)

[<Fact>]
let ``a fork restages a present zone and leaves its player alone`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    start.Light <- { start.Light with Pitch = 77.0f }
    let player = ValueSome (start.Actors.Add({ State = { Base = entity "hero"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics; Shader = None }; Physics = None; Renderer = Unchecked.defaultof<ActorRender.ActorRender> }))
    start.Player <- player

    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = staging () } ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(light, start.Light) // the scenario's staging replaced the zone's look
    Assert.Equal(1, start.LayerCount)
    Assert.Equal(sky, start.Skydome) // and its sky
    Assert.Equal(player, start.Player) // the player is not staging and is untouched

[<Fact>]
let ``forking twice adds two copies`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, fullZone () ] Cue.Fin)
    let start = GameplayState.activeZone state
    let actorsBefore = start.Actors.Count

    do ScenarioPanel.fork shared &state "Intro"
    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(actorsBefore + 2u, start.Actors.Count) // not idempotent

[<Fact>]
let ``a full target zone refuses the whole fork and creates no place`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state

    // fill the trigger map to capacity (32), so the scenario's trigger cannot fit
    for i in 0 .. int start.Triggers.Capacity - 1 do
        do Zone.spawnTrigger start (entity (sprintf "t%d" i)) |> ignore
    Assert.Equal(start.Triggers.Capacity, start.Triggers.Count)
    Assert.Equal(0u, start.Triggers.Capacity - start.Triggers.Count)

    // the scenario names an absent place too: a refusal must not create it either
    let c = contents [ GameplayState.startZone, fullZone (); "Island", fullZone () ] Cue.Fin
    do register shared &state c
    let actorsBefore = start.Actors.Count

    Assert.True((ScenarioFork.materialise shared &state c).IsNone) // the pre-check refuses up front
    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(actorsBefore, start.Actors.Count) // nothing appended
    Assert.False(state.Zones.ContainsKey "Island") // no place created

// ══════ scenario-owned staging (spec 079) ══════

[<Fact>]
let ``a fork brings a created zone up with its environment and light from the scenario`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Moon", { emptyZone with Staging = staging () } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"

    let created = state.Zones.["Moon"]
    Assert.Equal(1, created.LayerCount)
    Assert.Equal("island-env", created.Layers.[0].AssetId)
    Assert.Equal(light, created.Light)
    Assert.Equal(sky, created.Skydome)

[<Fact>]
let ``an environment-less zone carries a sky through register and fork`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do register shared &state (contents [ "Void", { emptyZone with Staging = { ZoneTemplate.empty with Skydome = sky } } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"

    Assert.True(state.Zones.ContainsKey "Void")
    Assert.Equal(0, state.Zones.["Void"].LayerCount)
    Assert.Equal(sky, state.Zones.["Void"].Skydome)

[<Fact>]
let ``a fork reuses a present zone and replaces its staging, without duplicating it`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    start.Light <- { start.Light with Pitch = 90.0f } // a look the scenario will replace
    let zonesBefore = state.Zones.Count
    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = staging () } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(zonesBefore, state.Zones.Count) // reused, never duplicated
    Assert.Equal(1, start.LayerCount)
    Assert.Equal(light, start.Light) // the scenario's staging won
    Assert.Equal(sky, start.Skydome)

[<Fact>]
let ``a restage is skipped when the zone's staging already matches`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = staging () } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"
    let epoch = start.Layers.[0].PartEpoch // the layer the first fork loaded
    do ScenarioPanel.fork shared &state "Intro"

    Assert.Equal(epoch, start.Layers.[0].PartEpoch) // the second fork did not reload it
    Assert.Equal(light, start.Light)

[<Fact>]
let ``the editor fork's one step round-trips a restage`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    // An **environment-less** zone with an authored light: staging carries the light with no environment (spec 079),
    // so the round-trip restores it exactly rather than resetting it to the default.
    start.Light <- { start.Light with Pitch = 90.0f }
    let lightBefore = start.Light
    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = staging () } ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"
    Assert.Equal(light, start.Light) // restaged to the scenario's

    do Undo.undoHistory shared &state
    Assert.Equal(lightBefore, start.Light) // one step restores the previous staging

    do Undo.redoHistory shared &state
    Assert.Equal(light, start.Light)

[<Fact>]
let ``forking restages retained paint roles and undo restores prior staging`` () =
    let assets =
        managerWith [] [ "crate", crateAsset () ] [ "island-env", residentAsset "island-env" [||] [||] ]
    let shared = headlessSharedWith assets
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Blend SplatMap.Independent
    let map = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] roles
    let propState : PropState =
        { Base = entity "painted"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
          Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
    let scenarioStaging = { ZoneTemplate.empty with Props = [| propState |] }
    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = scenarioStaging } ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    Assert.Equal<ZoneStaging>(scenarioStaging, ScenarioZone.captureStaging start)
    let liveProp = start.Props.Get { Index = 0u; Generation = 0u }
    match TestSupport.paintOf liveProp.State.Paints with
    | Some (SplatMap.Painted live) ->
        Assert.Equal(roles, live.Roles)
        Assert.Equal<byte array>(map.Weights, live.Weights)
    | _ -> Assert.Fail "expected the forked paint with retained roles"
    do Undo.undoHistory shared &state
    Assert.Empty((ScenarioZone.captureStaging start).Props)

[<Fact>]
let ``ZoneStage apply and undo round-trip a restage, detaching an inactive zone's bodies`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do GameplayState.addZone shared &state "Hall" // present and active
    do ignore (Zone.spawnActor state.Zones.["Hall"] state.Physics shared.Assets { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None })
    do GameplayState.switchZone shared &state GameplayState.startZone // Hall is now inactive

    let previous = ScenarioZone.captureStaging state.Zones.["Hall"]
    do Undo.apply shared &state (ZoneStage ("Hall", previous, staging (), Zone.newInstance ()))

    let hall = state.Zones.["Hall"]
    Assert.Equal(light, hall.Light)
    match Zone.tryActorByName hall "npc" with
    | Some ref ->
        let actor = &hall.Actors.Get(handleOf ref)
        match actor.Physics with
        | Some ph -> Assert.False(Physics.isAdded state.Physics ph.Body) // built while inactive
        | None -> Assert.Fail "expected a body"
    | None -> Assert.Fail "expected the actor"

    do Undo.undo shared &state (ZoneStage ("Hall", previous, staging (), Zone.newInstance ()))
    Assert.Equal(Texture.defaultLight, hall.Light)

[<Fact>]
let ``the zone-level runner refuses a restage step, which is state-level`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    Assert.Throws<InvalidOperationException>(fun () -> Command.apply zone state.Physics shared.Assets (ZoneStage ("Hall", ZoneTemplate.empty, ZoneTemplate.empty, Zone.newInstance ()))) |> ignore
    Assert.Throws<InvalidOperationException>(fun () -> Command.undo zone state.Physics shared.Assets (ZoneStage ("Hall", ZoneTemplate.empty, ZoneTemplate.empty, Zone.newInstance ()))) |> ignore

[<Fact>]
let ``a fork refuses a target whose props the scenario's staging would not fit`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    let bigProps =
        Array.init (int start.Props.Capacity + 1) (fun i ->
            { Base = entity (sprintf "p%d" i); AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty })
    let c = contents [ GameplayState.startZone, { emptyZone with Staging = { (staging ()) with Props = bigProps } } ] Cue.Fin
    do register shared &state c

    Assert.True((ScenarioFork.materialise shared &state c).IsNone) // the props do not fit
    Assert.Equal(Texture.defaultLight, start.Light) // nothing changed at all

// ── Layer staging, fork and delete/restore (spec 114 US3) ──

let private layerShared () : SharedState.SharedState =
    headlessSharedWith (
        managerWith [] []
            [ "room", roomAsset ()
              "twin", residentAsset "twin" [| triangleSubmesh (); triangleSubmesh () |] [| environmentPart "left" 0 1; environmentPart "right" 1 1 |] ])

let private unloadedShared () : SharedState.SharedState =
    let dormant =
        { residentAsset "dormant" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] with
            Residency = EnvironmentAsset.NotLoaded }
    headlessSharedWith (managerWith [] [] [ "room", roomAsset (); "dormant", dormant ])

let private editablePart (name: string) (x: float32) : PropState =
    { Base = { entity name with Transform = { transformIdentity with Position = Vector3(x, 0.0f, 0.0f) } }
      AssetId = None
      SubmeshIndex = 0
      SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty }

let private requireSome (value: 'T option) : 'T =
    match value with
    | Some v -> v
    | None -> failwith "expected Some"

[<Fact>]
let ``forking an absent zone materializes ordered linked and editable layers exactly once`` () =
    let shared = layerShared ()
    let mutable state = newState ()
    let p1 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    let p2 = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let s1 = { TestSupport.testLayerSettings with Visible = false }
    let s2 = { TestSupport.testLayerSettings with Collision = false }
    let linked : LayerTemplate =
        { Name = "linked"; AssetId = "room"; Placement = p1; Settings = s1; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let editable : LayerTemplate =
        { Name = "edited"; AssetId = "room"; Placement = p2; Settings = s2; Link = Editable; Parts = [| editablePart "edited wall" 3.0f |]; PartMotions = Map.empty }
    let zoneStaging : ZoneStaging =
        { Layers = [| linked; editable |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ "Moon", { emptyZone with Staging = zoneStaging } ] Cue.Fin

    let commands = ScenarioFork.materialise shared &state c |> requireSome
    Assert.NotEmpty(commands)
    let moon = state.Zones.["Moon"]
    Assert.Equal(2, moon.LayerCount)
    Assert.Equal<string list>([ "linked"; "edited" ], [ for i in 0 .. moon.LayerCount - 1 -> moon.Layers.[i].Name ])
    let linkedLayer = moon.Layers.[0]
    Assert.Equal("room", linkedLayer.AssetId)
    Assert.Equal(p1, linkedLayer.Placement)
    Assert.Equal(s1, linkedLayer.Settings)
    Assert.Equal(Linked, linkedLayer.Link)
    // An inactive zone holds its layers unreconciled: the linked layer's parts materialise on activation.
    Assert.Equal(0u, linkedLayer.Parts.Count)
    let editableLayer = moon.Layers.[1]
    Assert.Equal("room", editableLayer.AssetId)
    Assert.Equal(p2, editableLayer.Placement)
    Assert.Equal(s2, editableLayer.Settings)
    Assert.Equal(Editable, editableLayer.Link)
    Assert.Equal(1u, editableLayer.Parts.Count)
    Assert.Equal("edited wall", (Zone.tryEntityAt moon (partRef editableLayer.PartEpoch 0u 0u)).Value.Name)
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging moon)

    // A second fork of identical staging restages nothing and appends no duplicate layers.
    let identities : (uint32 * uint32 * EntityRef) list =
        [ for i in 0 .. moon.LayerCount - 1 -> moon.Layers.[i].Id, moon.Layers.[i].PartEpoch, partRef moon.Layers.[i].PartEpoch 0u 0u ]
    let commands2 = ScenarioFork.materialise shared &state c |> requireSome
    Assert.Empty(commands2)
    Assert.Equal(2, moon.LayerCount)
    let identitiesAfter : (uint32 * uint32 * EntityRef) list =
        [ for i in 0 .. moon.LayerCount - 1 -> moon.Layers.[i].Id, moon.Layers.[i].PartEpoch, partRef moon.Layers.[i].PartEpoch 0u 0u ]
    Assert.Equal<(uint32 * uint32 * EntityRef) list>(identities, identitiesAfter)
    Assert.True(Zone.isAlive moon (partRef editableLayer.PartEpoch 0u 0u))

[<Fact>]
let ``part motion definitions survive scenario capture fork restage and zone delete restore`` () =
    let shared = layerShared ()
    let definitions = Map.ofList [ "wall", Entity.Slide(Vector3(0.0f, 0.0f, 1.0f)) ]
    let motionLayer : LayerTemplate =
        { Name = "motion"; AssetId = "room"; Placement = transformIdentity; Settings = TestSupport.testLayerSettings; Link = Linked; Parts = [||]; PartMotions = definitions }
    let motionStaging : ZoneStaging = { Layers = [| motionLayer |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }

    // Restage into the present active zone: the definition applies to the resident wall and is captured.
    let mutable state = newState ()
    do register shared &state (contents [ GameplayState.startZone, { emptyZone with Staging = motionStaging } ] Cue.Fin)
    do ScenarioPanel.fork shared &state "Intro"
    let start = state.Zones.[GameplayState.startZone]
    Assert.Equal(1, start.LayerCount)
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, start.Layers.[0].PartMotions)
    Assert.Equal(1u, start.Layers.[0].Parts.Count)
    Assert.Equal(Some definitions.["wall"], start.Layers.[0].PartMotions.TryFind "wall")
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, (ScenarioZone.captureStaging start).Layers.[0].PartMotions)
    do Undo.undoHistory shared &state
    Assert.Equal(0, start.LayerCount)
    do Undo.redoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, start.Layers.[0].PartMotions)

    // Fork into an absent zone, then delete and restore it: the layer's definitions ride the captured zone.
    let mutable state2 = newState ()
    do register shared &state2 (contents [ "Moon", { emptyZone with Staging = motionStaging } ] Cue.Fin)
    do ScenarioPanel.fork shared &state2 "Intro"
    let moon = state2.Zones.["Moon"]
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, moon.Layers.[0].PartMotions)
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, (ScenarioZone.captureStaging moon).Layers.[0].PartMotions)
    let captured = Zone.captureZone moon
    do Undo.apply shared &state2 (ZoneDelete (GameplayState.startZone, "Moon", captured))
    Assert.False(state2.Zones.ContainsKey "Moon")
    do Undo.undo shared &state2 (ZoneDelete (GameplayState.startZone, "Moon", captured))
    let restored = state2.Zones.["Moon"]
    Assert.Equal<Map<string, PartMotionDefinition>>(definitions, restored.Layers.[0].PartMotions)

[<Fact>]
let ``part motion cues survive scenario capture fork restage and zone delete restore`` () =
    let shared = layerShared ()
    let openCue = OpenPart(GameplayState.startZone, "Midori School", "door01_1.001", 0.5)
    let closeCue = ClosePart(GameplayState.startZone, "Midori School", "door01_1.001", 0.5)
    let opennessCue = SetPartOpenness(GameplayState.startZone, "Midori School", "door01_1.001", 0.25, 1.25)
    let trigger : TriggerState =
        { Base = entity "door-area"
          Radius = 1.5f
          Height = 2.0f
          Prompt = ""
          Cues = { Enter = openCue; Exit = closeCue; Interact = opennessCue } }
    let screenCue = Parallel(openCue, opennessCue)

    // Capture from a live zone carries all three authored part-motion cues and the screen cue.
    let live = TestSupport.newZone ()
    let triggerRef = Zone.spawnTrigger live (entity "door-area")
    do Zone.setTrigger live triggerRef trigger
    let zones = Dictionary<string, Zone.Zone>()
    zones.[GameplayState.startZone] <- live
    let captured = ScenarioRegistry.capture zones screenCue
    let capturedZone = Map.find GameplayState.startZone captured.Zones
    let capturedCues = capturedZone.Triggers.[0].Cues
    Assert.Equal(describe openCue, describe capturedCues.Enter)
    Assert.Equal(describe closeCue, describe capturedCues.Exit)
    Assert.Equal(describe opennessCue, describe capturedCues.Interact)
    Assert.Equal(describe screenCue, describe captured.Cue)

    // Fork into an absent zone preserves the trigger and screen cue, and undo/redo round-trips it.
    let mutable state = newState ()
    do register shared &state (contents [ "Moon", { emptyZone with Triggers = [| trigger |] } ] screenCue)
    do ScenarioPanel.fork shared &state "Intro"
    let moon = state.Zones.["Moon"]
    let moonRef = Zone.tryTriggerByName moon "door-area" |> Option.get
    let moonCues = (Zone.tryTriggerAt moon moonRef).Value.State.Cues
    Assert.Equal(describe openCue, describe moonCues.Enter)
    Assert.Equal(describe closeCue, describe moonCues.Exit)
    Assert.Equal(describe opennessCue, describe moonCues.Interact)
    Assert.Equal(describe screenCue, describe state.Cue)
    do Undo.undoHistory shared &state
    Assert.False(state.Zones.ContainsKey "Moon")
    Assert.True(state.Cue.IsFin)
    do Undo.redoHistory shared &state
    Assert.True(state.Zones.ContainsKey "Moon")
    Assert.Equal(describe screenCue, describe state.Cue)

    // Restaging the present active zone appends the trigger cues; undo removes them and redo restores them.
    let mutable state2 = newState ()
    let start = state2.Zones.[GameplayState.startZone]
    do register shared &state2 (contents [ GameplayState.startZone, { emptyZone with Triggers = [| trigger |] } ] screenCue)
    do ScenarioPanel.fork shared &state2 "Intro"
    let restagedRef = Zone.tryTriggerByName start "door-area" |> Option.get
    let restagedCues = (Zone.tryTriggerAt start restagedRef).Value.State.Cues
    Assert.Equal(describe openCue, describe restagedCues.Enter)
    Assert.Equal(describe closeCue, describe restagedCues.Exit)
    Assert.Equal(describe opennessCue, describe restagedCues.Interact)
    do Undo.undoHistory shared &state2
    Assert.True((Zone.tryTriggerByName start "door-area").IsNone)
    do Undo.redoHistory shared &state2
    Assert.True((Zone.tryTriggerByName start "door-area").IsSome)

    // Zone delete/restore carries the authored trigger cues unchanged.
    let mutable state3 = newState ()
    do GameplayState.addZone shared &state3 "Hall"
    let hall = state3.Zones.["Hall"]
    let hallTriggerRef = Zone.spawnTrigger hall (entity "door-area")
    do Zone.setTrigger hall hallTriggerRef trigger
    let zoneContents = Zone.captureZone hall
    do GameplayState.switchZone shared &state3 GameplayState.startZone
    do Undo.apply shared &state3 (ZoneDelete (GameplayState.startZone, "Hall", zoneContents))
    Assert.False(state3.Zones.ContainsKey "Hall")
    do Undo.undo shared &state3 (ZoneDelete (GameplayState.startZone, "Hall", zoneContents))
    let restored = state3.Zones.["Hall"]
    let restoredRef = Zone.tryTriggerByName restored "door-area" |> Option.get
    let restoredCues = (Zone.tryTriggerAt restored restoredRef).Value.State.Cues
    Assert.Equal(describe openCue, describe restoredCues.Enter)
    Assert.Equal(describe closeCue, describe restoredCues.Exit)
    Assert.Equal(describe opennessCue, describe restoredCues.Interact)

[<Fact>]
let ``forking into a present zone replaces its layers once and undo restores the previous staging`` () =
    let shared = layerShared ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    let p0 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    GameplayState.addLayer shared &state GameplayState.startZone (let l = Zone.createLayer start "room" "original" in { l with Placement = p0 })

    let p2 = { transformIdentity with Position = Vector3(4.0f, 0.0f, 0.0f) }
    let linked : LayerTemplate =
        { Name = "restaged"; AssetId = "twin"; Placement = p2; Settings = TestSupport.testLayerSettings; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let newStaging : ZoneStaging = { Layers = [| linked |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ GameplayState.startZone, { emptyZone with Staging = newStaging } ] Cue.Fin

    let commands = ScenarioFork.materialise shared &state c |> requireSome
    Assert.True(commands |> List.exists (fun cmd -> match cmd with ZoneStage _ -> true | _ -> false))
    do Undo.commit shared &state (Batch commands)
    Assert.Equal(1, start.LayerCount) // replaced, never appended
    Assert.Equal("restaged", start.Layers.[0].Name)
    Assert.Equal("twin", start.Layers.[0].AssetId)
    Assert.Equal(p2, start.Layers.[0].Placement)
    Assert.Equal(newStaging, ScenarioZone.captureStaging start)

    do Undo.undoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal("original", start.Layers.[0].Name)
    Assert.Equal("room", start.Layers.[0].AssetId)
    Assert.Equal(p0, start.Layers.[0].Placement)

    do Undo.redoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal("restaged", start.Layers.[0].Name)
    Assert.Equal(p2, start.Layers.[0].Placement)

[<Fact>]
let ``invalid staging placement is refused before clearing the existing layers and selection`` () =
    do Diagnostics.clear ()
    let shared = layerShared ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    let p0 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    GameplayState.addLayer shared &state GameplayState.startZone (let l = Zone.createLayer start "room" "original" in { l with Placement = p0 })
    let original = start.Layers.[0]
    let reference = partRef original.PartEpoch 0u 0u
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some original.Id }
    let depth = state.Editor.Undo.Applied.Length

    let invalid : LayerTemplate =
        { Name = "broken"; AssetId = "room"; Placement = { transformIdentity with Scale = Vector3(1.0f, 2.0f, 1.0f) }
          Settings = TestSupport.testLayerSettings; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let badStaging : ZoneStaging = { Layers = [| invalid |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ GameplayState.startZone, { emptyZone with Staging = badStaging } ] Cue.Fin

    Assert.True((ScenarioFork.materialise shared &state c).IsNone)
    Assert.Equal(1, start.LayerCount)
    Assert.Equal(original.Id, start.Layers.[0].Id)
    Assert.Equal(original.PartEpoch, start.Layers.[0].PartEpoch)
    Assert.Equal(p0, start.Layers.[0].Placement)
    Assert.Equal(Some reference, state.Editor.Selection)
    Assert.Equal(Some original.Id, state.Editor.SelectedLayer)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.True(Diagnostics.recent() |> List.exists (fun report -> report.Message.Contains "uniform"))

[<Fact>]
let ``deleting a zone and undoing restores its layers ids epochs parts and placement while shared sources stay resident`` () =
    let shared = layerShared ()
    let mutable state = newState ()
    // Main keeps the shared `room` source referenced while Hall is deleted.
    let main = GameplayState.activeZone state
    GameplayState.addLayer shared &state GameplayState.startZone (Zone.createLayer main "room" "main-room")
    GameplayState.addZone shared &state "Hall"
    let hall = state.Zones.["Hall"]
    let p1 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    let p2 = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }
    let s2 = { TestSupport.testLayerSettings with Visible = false }
    let linked = let l = Zone.createLayer hall "room" "linked-room" in { l with Placement = p1 }
    GameplayState.addLayer shared &state "Hall" linked
    let editableDraft = let l = Zone.createLayer hall "room" "edited-room" in { l with Placement = p2; Settings = s2 }
    GameplayState.addLayer shared &state "Hall" editableDraft
    do Zone.setLayerLink hall state.Physics editableDraft.Id Editable
    let editable = (Zone.tryLayer hall editableDraft.Id).Value
    let editedRef = partRef editable.PartEpoch 0u 0u
    let editedState = { (Zone.capturePart hall editedRef) with Base = { (Zone.capturePart hall editedRef).Base with Name = "kept edit"; Transform = { transformIdentity with Position = Vector3(7.0f, 0.0f, 0.0f) } } }
    do Zone.setName hall editedRef editedState.Base.Name
    do Zone.setTransform hall state.Physics editedRef editedState.Base.Transform
    let identities : (uint32 * string * uint32 * Transform * LayerSettings * LayerLink) list =
        [ for i in 0 .. hall.LayerCount - 1 ->
            let l = hall.Layers.[i]
            l.Id, l.Name, l.PartEpoch, l.Placement, l.Settings, l.Link ]
    let contents' = Zone.captureZone hall
    do GameplayState.switchZone shared &state GameplayState.startZone

    do Undo.apply shared &state (ZoneDelete (GameplayState.startZone, "Hall", contents'))
    Assert.False(state.Zones.ContainsKey "Hall")
    Assert.True(Assets.isEnvironmentResident shared.Assets "room") // main still references it

    do Undo.undo shared &state (ZoneDelete (GameplayState.startZone, "Hall", contents'))
    Assert.True(state.Zones.ContainsKey "Hall")
    let restored = state.Zones.["Hall"]
    Assert.Equal(2, restored.LayerCount)
    let identitiesAfter : (uint32 * string * uint32 * Transform * LayerSettings * LayerLink) list =
        [ for i in 0 .. restored.LayerCount - 1 ->
            let l = restored.Layers.[i]
            l.Id, l.Name, l.PartEpoch, l.Placement, l.Settings, l.Link ]
    Assert.Equal<(uint32 * string * uint32 * Transform * LayerSettings * LayerLink) list>(identities, identitiesAfter)
    Assert.True(Zone.isAlive restored editedRef)
    Assert.Equal(editedState, Zone.capturePart restored editedRef)
    Assert.True(Assets.isEnvironmentResident shared.Assets "room")

// ── Unloaded layers through fork, restage and delete/undo (spec 117 US3) ──

[<Fact>]
let ``forking a zone with an unloaded layer installs it unloaded and never requests or pins its source`` () =
    let shared = unloadedShared ()
    let mutable state = newState ()
    let off = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false }
    let live : LayerTemplate =
        { Name = "live"; AssetId = "room"; Placement = transformIdentity; Settings = TestSupport.testLayerSettings; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let parked : LayerTemplate =
        { Name = "parked"
          AssetId = "dormant"
          Placement = { transformIdentity with Position = Vector3(3.0f, 0.0f, 0.0f) }
          Settings = off
          Link = Editable
          Parts = [| editablePart "saved wall" 1.0f |]
          PartMotions = Map.empty }
    let zoneStaging : ZoneStaging = { Layers = [| live; parked |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ "Moon", { emptyZone with Staging = zoneStaging } ] Cue.Fin

    let commands = ScenarioFork.materialise shared &state c |> requireSome
    Assert.NotEmpty(commands)
    let moon = state.Zones.["Moon"]
    Assert.Equal(2, moon.LayerCount)
    // The forked zone is inactive: neither layer is requested or reconciled until it becomes active.
    Assert.Equal(LayerState.Unloaded, moon.Layers.[0].State)
    let parkedLayer = moon.Layers.[1]
    Assert.Equal(off, parkedLayer.Settings)
    Assert.Equal(LayerState.Unloaded, parkedLayer.State)
    Assert.Equal(1u, parkedLayer.Parts.Count)
    Assert.Equal("saved wall", (Zone.tryEntityAt moon (partRef parkedLayer.PartEpoch 0u 0u)).Value.Name)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging moon)

    // A second fork of identical staging restages nothing and adds no duplicate layers.
    let identities : (uint32 * uint32) list = [ for i in 0 .. moon.LayerCount - 1 -> moon.Layers.[i].Id, moon.Layers.[i].PartEpoch ]
    let commands2 = ScenarioFork.materialise shared &state c |> requireSome
    Assert.Empty(commands2)
    Assert.Equal(2, moon.LayerCount)
    let identitiesAfter : (uint32 * uint32) list = [ for i in 0 .. moon.LayerCount - 1 -> moon.Layers.[i].Id, moon.Layers.[i].PartEpoch ]
    Assert.Equal<(uint32 * uint32) list>(identities, identitiesAfter)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")

[<Fact>]
let ``restaging a present zone installs an unloaded layer without requesting it and undo restores the staging`` () =
    let shared = unloadedShared ()
    let mutable state = newState ()
    let start = GameplayState.activeZone state
    GameplayState.addLayer shared &state GameplayState.startZone (Zone.createLayer start "room" "original")
    // A second zone keeps `room` referenced so restaging start releases only its own layers.
    GameplayState.addZone shared &state "Library"
    let library = state.Zones.["Library"]
    GameplayState.addLayer shared &state "Library" (Zone.createLayer library "room" "library-room")
    GameplayState.switchZone shared &state GameplayState.startZone
    let off = { TestSupport.testLayerSettings with Streaming = Manual false }
    let parked : LayerTemplate =
        { Name = "parked"; AssetId = "dormant"; Placement = transformIdentity; Settings = off; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let newStaging : ZoneStaging = { Layers = [| parked |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ GameplayState.startZone, { emptyZone with Staging = newStaging } ] Cue.Fin

    let commands = ScenarioFork.materialise shared &state c |> requireSome
    Assert.True(commands |> List.exists (fun cmd -> match cmd with ZoneStage _ -> true | _ -> false))
    do Undo.commit shared &state (Batch commands)
    Assert.Equal(1, start.LayerCount)
    let layer = start.Layers.[0]
    Assert.Equal(off, layer.Settings)
    Assert.Equal(LayerState.Unloaded, layer.State)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.Equal(newStaging, ScenarioZone.captureStaging start)

    let commandsAgain = ScenarioFork.materialise shared &state c |> requireSome
    Assert.Empty(commandsAgain)
    Assert.Equal(1, start.LayerCount)

    do Undo.undoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal("original", start.Layers.[0].Name)
    Assert.Equal("room", start.Layers.[0].AssetId)
    Assert.Equal(LayerState.Active, start.Layers.[0].State)
    Assert.Equal(Entity.defaultLayerSettings, start.Layers.[0].Settings)

    do Undo.redoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal("parked", start.Layers.[0].Name)
    Assert.Equal(off, start.Layers.[0].Settings)
    Assert.Equal(LayerState.Unloaded, start.Layers.[0].State)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)

[<Fact>]
let ``deleting a zone with an unloaded layer and undoing restores Loaded false without requesting or pinning it`` () =
    let shared = unloadedShared ()
    let mutable state = newState ()
    GameplayState.addZone shared &state "Hall"
    let hall = state.Zones.["Hall"]
    let off = { TestSupport.testLayerSettings with Streaming = Manual false }
    let parked = { Zone.createLayer hall "dormant" "parked" with Settings = off }
    GameplayState.addLayer shared &state "Hall" parked
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer hall parked.Id).Value.State)
    let contents' = Zone.captureZone hall
    do GameplayState.switchZone shared &state GameplayState.startZone

    do Undo.apply shared &state (ZoneDelete (GameplayState.startZone, "Hall", contents'))
    Assert.False(state.Zones.ContainsKey "Hall")
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)

    do Undo.undo shared &state (ZoneDelete (GameplayState.startZone, "Hall", contents'))
    Assert.True(state.Zones.ContainsKey "Hall")
    let restored = state.Zones.["Hall"]
    Assert.Equal(1, restored.LayerCount)
    let layer = restored.Layers.[0]
    Assert.Equal(off, layer.Settings)
    Assert.Equal(LayerState.Unloaded, layer.State)
    Assert.Equal(EnvironmentAsset.NotLoaded, shared.Assets.Environments.["dormant"].Residency)
    Assert.True(shared.Assets.Pool.IsNone)
    Assert.False(shared.Assets.PinnedIds.Contains "dormant")
    Assert.Equal(off, contents'.Layers.[0].Settings)

[<Fact>]
let ``forking restaging deleting and undoing a zone preserve mixed streaming modes without runtime fields`` () =
    let shared = layerShared ()
    let mutable state = newState ()
    let proximity = { LoadDistance = 3.0f; UnloadDistance = 6.0f; DwellSeconds = 1.5f }
    let layers =
        [| { Name = "manual-on"; AssetId = "room"; Placement = transformIdentity
             Settings = { TestSupport.testLayerSettings with Streaming = Manual true }; Link = Linked; Parts = [||]; PartMotions = Map.empty }
           { Name = "manual-off"; AssetId = "room"; Placement = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }
             Settings = { TestSupport.testLayerSettings with Streaming = Manual false }; Link = Linked; Parts = [||]; PartMotions = Map.empty }
           { Name = "proximity"; AssetId = "room"; Placement = { transformIdentity with Position = Vector3(4.0f, 0.0f, 0.0f) }
             Settings = { TestSupport.testLayerSettings with Streaming = Proximity proximity; Visible = false; Collision = false }
             Link = Editable; Parts = [| editablePart "saved" 1.0f |]; PartMotions = Map.empty } |]
    let zoneStaging : ZoneStaging = { Layers = layers; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ "Moon", { emptyZone with Staging = zoneStaging } ] Cue.Fin
    ScenarioFork.materialise shared &state c |> requireSome |> ignore
    let moon = state.Zones.["Moon"]
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging moon)
    Assert.Equal(LayerState.Unloaded, moon.Layers.[0].State)

    // Runtime wanted/dwell fields are never part of capture.
    moon.Layers.[0] <- { moon.Layers.[0] with Wanted = false; ProximityDwellSeconds = 7.0f }
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging moon)

    // Activating evaluates each mode: Manual-on loads, Manual-off and (with no bound player in the scene)
    // Proximity rest unloaded.
    GameplayState.switchZone shared &state "Moon"
    Assert.True(moon.Layers.[0].Wanted)
    Assert.False(moon.Layers.[1].Wanted)
    Assert.False(moon.Layers.[2].Wanted)
    Assert.Equal(LayerState.Active, moon.Layers.[0].State)
    Assert.Equal(LayerState.Unloaded, moon.Layers.[1].State)
    Assert.Equal(LayerState.Unloaded, moon.Layers.[2].State)
    Assert.Equal(1u, moon.Layers.[2].Parts.Count)
    Assert.Equal("saved", (Zone.tryEntityAt moon (partRef moon.Layers.[2].PartEpoch 0u 0u)).Value.Name)

    // Restaging identical staging replaces once and preserves every mode and payload.
    GameplayState.stageZone shared &state "Moon" zoneStaging
    Assert.Equal(3, moon.LayerCount)
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging moon)

    // Deleting and undoing restores the modes and normalizes runtime state on the inactive zone.
    moon.Layers.[2] <- { moon.Layers.[2] with ProximityDwellSeconds = 4.0f }
    GameplayState.switchZone shared &state GameplayState.startZone
    let captured = Zone.captureZone moon
    do Undo.apply shared &state (ZoneDelete (GameplayState.startZone, "Moon", captured))
    Assert.False(state.Zones.ContainsKey "Moon")
    do Undo.undo shared &state (ZoneDelete (GameplayState.startZone, "Moon", captured))
    let restored = state.Zones.["Moon"]
    Assert.Equal(zoneStaging, ScenarioZone.captureStaging restored)
    Assert.Equal(LayerState.Unloaded, restored.Layers.[0].State)
    Assert.True(restored.Layers.[0].Wanted)
    Assert.False(restored.Layers.[1].Wanted)
    Assert.False(restored.Layers.[2].Wanted)
    Assert.Equal(0.0f, restored.Layers.[2].ProximityDwellSeconds)
    Assert.Equal(Proximity proximity, restored.Layers.[2].Settings.Streaming)

[<Fact>]
let ``pane selections and inside directions survive fork restage undo delete restore and project round-trip`` () =
    let shared = layerShared ()
    let mutable state = newState ()
    let inside = Vector3(0.0f, 0.0f, -1.0f)
    let surfaces : Surface.PartSurface array =
        [| { Name = "wall"
             SubmeshIndex = 0
             SubmeshCount = 1
             Assignments =
               { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass"))
                 Slots = [||] } } |]
    let paneSettings = { TestSupport.testLayerSettings with PartSurfaces = surfaces }
    let linked : LayerTemplate =
        { Name = "linked"; AssetId = "room"; Placement = transformIdentity; Settings = paneSettings; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let zoneStaging : ZoneStaging = { Layers = [| linked |]; Light = light; Skydome = sky; Props = [||]; Wind = Grass.defaultWind }
    let c = contents [ GameplayState.startZone, { emptyZone with Staging = zoneStaging } ] Cue.Fin
    do register shared &state c

    do ScenarioPanel.fork shared &state "Intro"
    let start = GameplayState.activeZone state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal<Surface.PartSurface array>(surfaces, start.Layers.[0].Settings.PartSurfaces)
    Assert.Equal<ZoneStaging>(zoneStaging, ScenarioZone.captureStaging start)

    // Undo and redo the restage: the selection survives both.
    do Undo.undoHistory shared &state
    Assert.Equal(0, start.LayerCount)
    do Undo.redoHistory shared &state
    Assert.Equal(1, start.LayerCount)
    Assert.Equal<Surface.PartSurface array>(surfaces, start.Layers.[0].Settings.PartSurfaces)

    // Delete and restore the zone: selections and inside directions survive on the captured zone.
    GameplayState.addZone shared &state "Moon"
    let moon = state.Zones.["Moon"]
    let moonLayer = { Zone.createLayer moon "room" "moon" with Settings = paneSettings }
    GameplayState.addLayer shared &state "Moon" moonLayer
    Assert.Equal<Surface.PartSurface array>(surfaces, moon.Layers.[0].Settings.PartSurfaces)
    let captured = Zone.captureZone moon
    GameplayState.switchZone shared &state GameplayState.startZone
    do Undo.apply shared &state (ZoneDelete (GameplayState.startZone, "Moon", captured))
    do Undo.undo shared &state (ZoneDelete (GameplayState.startZone, "Moon", captured))
    let restored = state.Zones.["Moon"]
    Assert.Equal(1, restored.LayerCount)
    Assert.Equal<Surface.PartSurface array>(surfaces, restored.Layers.[0].Settings.PartSurfaces)

    // The project file round-trips the captured selection and inside direction.
    let contentsNow =
        { Zones = Map.ofList [ GameplayState.startZone, ScenarioZone.capture start ]; Cue = Cue.Fin }
    let text = Project.encodeContents contentsNow
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        let layers = (Map.find GameplayState.startZone reloaded.Zones).Staging.Layers
        Assert.Equal<Surface.PartSurface array>(surfaces, layers.[0].Settings.PartSurfaces)

[<Fact>]
let ``a forked trigger carries all three event cues and starts unoccupied`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 3.0 }
    let zone =
        { fullZone () with
            Triggers = [| { triggerState "area" with Cues = cues } |] }
    do register shared &state (contents [ GameplayState.startZone, zone ] Cue.Fin)

    do ScenarioPanel.fork shared &state "Intro"

    let start = GameplayState.activeZone state
    let ref =
        match Zone.tryTriggerByName start "area" with
        | Some r -> r
        | None -> failwith "expected the forked trigger"
    let live = (Zone.tryTriggerAt start ref).Value
    Assert.Equal("Wait 1", describe live.State.Cues.Enter)
    Assert.Equal("Print(exit)", describe live.State.Cues.Exit)
    Assert.Equal("Wait 3", describe live.State.Cues.Interact)
    Assert.False live.Triggered

[<Fact>]
let ``identical unresolved props in the same zone across scenarios report distinct scenario context`` () =
    do Diagnostics.clear ()
    let shared = headlessSharedWith (managerWith [] [ "crate", crateAsset () ] [])
    let mutable state = newState ()
    let assignments : Surface.Assignments =
        { Whole = Some (TestSupport.testAssignment "Standard")
          Slots = [| { Surface.MaterialIndex = 4; Assignment = TestSupport.withInside (Vector3(0.0f, 0.0f, -1.0f)) (TestSupport.testAssignment "SchoolGlass") } |] }
    let hallWith (offset: Vector3) : ScenarioZone =
        let prop : PropState =
            { Base = { entity "styled crate" with Transform = { transformIdentity with Position = offset } }
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 0
              Surfaces = assignments
              Paints = Map.empty }
        { Staging = { Layers = [||]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [| prop |]; Wind = Grass.defaultWind }
          Actors = [||]
          Waypoints = [||]
          Triggers = [||] }
    do ScenarioPanel.commit shared &state (setContents "Intro" (Some (contents [ "Hall", hallWith Vector3.Zero ] Cue.Fin)) state.Scenarios)
    do ScenarioPanel.commit shared &state (setContents "Evening" (Some (contents [ "Hall", hallWith Vector3.UnitX ] Cue.Fin)) state.Scenarios)

    do ScenarioPanel.fork shared &state "Intro"
    do ScenarioPanel.fork shared &state "Evening"

    let reports = Diagnostics.recent () |> List.filter (fun report -> report.Message.Contains "styled crate")
    Assert.Equal(2, reports.Length)
    for report in reports do
        Assert.Equal(1, report.Count)
        Assert.Contains("zone 'Hall'", report.Message)
        Assert.Contains("Slot 4 > Shader 'SchoolGlass'", report.Message)
        Assert.Contains("slot material 4 is not present", report.Message)
    Assert.True(reports |> List.exists (fun report -> report.Message.Contains "scenario 'Intro'"))
    Assert.True(reports |> List.exists (fun report -> report.Message.Contains "scenario 'Evening'"))
