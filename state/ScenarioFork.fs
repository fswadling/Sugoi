module ScenarioFork

// The scenario fork (spec 078, extended by spec 079): the one materialiser both entry points call — a cue's
// `ForkScenario` op and the Scenario panel's Fork control. It **ensures** each recorded zone by name (creating an
// absent one and staging it, or restaging a present one), **appends** the zone's narrative entities, and **forks**
// the cue. It returns the commands that reverse the scene work, so the editor gets one undoable step and the cue op
// a runtime effect with no history.
//
// Listed after `state/GameplayState.fs` and before `state/CueEngine.fs` because it mutates the gameplay
// state (needs `GameplayState`, `Zone`) and both `CueEngine` (the op) and `editor/ScenarioPanel.fs`
// (the control) call it.

open System.Collections.Generic
open Command
open Entity
open ScenarioRegistry
open SlotMap
open ZoneTemplate

/// Whether `contents` fit the scene without changing it: appended entities need free room in each
/// target zone, and a staging's props replace all present props, so they need the whole props map to
/// hold them. A zone that is absent is created empty, so it has full capacity. Shared by the
/// materialiser and the MCP pre-check so both use the same rule.
let fitsScene (zones: Dictionary<string, Zone.Zone>) (contents: ScenarioContents) : bool =
    let room (map: SlotMap<'T>) (need: int) : bool = int map.Capacity - int map.Count >= need
    let roomFixed (capacity: uint32) (need: int) : bool = int capacity >= need
    let paintFits (context: string) (paints: SplatMap.PaintSet) : bool =
        let mutable ok = true
        for KeyValue (mapId, paint) in paints do
            match paint with
            | SplatMap.Damaged _ -> ()
            | SplatMap.Painted map ->
            match SplatMap.validateMap map with
            | Ok () -> ()
            | Error reason ->
                do Diagnostics.reportf "%s map '%s': %s" context (SplatMap.mapIdName mapId) reason
                ok <- false
        ok
    let stagingFits (staging: ZoneStaging) : bool =
        let mutable ok = true
        for layer in staging.Layers do
            match EnvironmentLayer.validatePlacement layer.Placement with
            | Ok () -> ()
            | Error reason ->
                do Diagnostics.reportf "scenario staging layer '%s': %s" layer.Name reason
                ok <- false
            for entry in layer.Settings.PartPaints do
                if not (paintFits (sprintf "scenario staging layer '%s' part '%s'" layer.Name entry.Name) entry.Paints) then ok <- false
        for prop in staging.Props do
            if not (paintFits (sprintf "scenario staging prop '%s'" prop.Base.Name) prop.Paints) then ok <- false
        ok
    let mutable fits = true
    for KeyValue (name, scenarioZone) in contents.Zones do
        if fits then
            let needActors = Array.length scenarioZone.Actors
            let needWaypoints = Array.length scenarioZone.Waypoints
            let needTriggers = Array.length scenarioZone.Triggers
            let needProps = Array.length scenarioZone.Staging.Props
            let ok =
                stagingFits scenarioZone.Staging
                && (match zones.TryGetValue name with
                    | true, zone ->
                        room zone.Actors needActors
                        && room zone.Waypoints needWaypoints
                        && room zone.Triggers needTriggers
                        && int zone.Props.Capacity >= needProps
                    | false, _ ->
                        // A fresh zone has the same fixed capacities `Zone.create` uses, without being built (F-44).
                        roomFixed Zone.ActorsCapacity needActors
                        && roomFixed Zone.WaypointsCapacity needWaypoints
                        && roomFixed Zone.TriggersCapacity needTriggers
                        && int Zone.PropsCapacity >= needProps)
            if not ok then fits <- false
    fits

/// Load a scenario into the live scene: **ensure** each recorded zone by name (create and stage an absent one;
/// restage a present one whose staging differs), **append** its narrative entities into it, and leave the cue to
/// the caller. Returns, in apply order, the commands that reverse the scene work — or `None` when the capacity
/// pre-check refuses, in which case nothing was changed (FR-009; the `option` separates "applied, nothing to add"
/// from "refused").
///
/// Non-idempotent for entities (FR-005): a second fork adds a second copy, and a duplicate entity name is a
/// legitimate scene. Zones are never duplicated — a zone's name is its identity (FR-003). Nothing here changes the
/// active zone, the camera or the selection (FR-007).
let materialiseWith
    (scenario: string option)
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (contents: ScenarioContents) : Command list option =

    if not (fitsScene state.Zones contents) then
        Diagnostics.reportf "scenario fork: a target zone lacks room for the scenario's entities or props"
        None
    else

    let commands = ResizeArray<Command>()
    let active = state.ActiveZone

    for KeyValue (name, scenarioZone) in contents.Zones do
        // ── ensure the zone: create-and-stage when absent, restage when present and different ──
        if not (state.Zones.ContainsKey name) then
            do GameplayState.presentZoneIn scenario shared &state name scenarioZone.Staging
            commands.Add(ZonePresent (name, scenarioZone.Staging, state.Zones.[name].Instance))
        else
            let previous = ScenarioZone.captureStaging state.Zones.[name]
            if not (ScenarioZone.sameStaging previous scenarioZone.Staging) then
                do GameplayState.stageZoneIn scenario shared &state name scenarioZone.Staging
                commands.Add(ZoneStage (name, previous, scenarioZone.Staging, state.Zones.[name].Instance))

        let zone = state.Zones.[name]

        // actors: the authored overlay is written back (`spawnActor` opens it off); a body built into an
        // inactive zone is detached so it does not simulate.
        for actor in scenarioZone.Actors do
            let ref = Zone.spawnActor zone state.Physics shared.Assets actor
            if name <> active then do Zone.detachActorBody state.Physics zone ref
            commands.Add(ActorCreate(name, ref, Zone.captureActor zone ref, zone.Instance))

        // waypoints: spawn all first, then re-link from the scenario's own indices, so each recorded
        // `WaypointCreate` payload carries the resolved `Next : EntityRef option` — no separate `Link` step.
        let refs = scenarioZone.Waypoints |> Array.map (fun waypoint -> Zone.spawnWaypoint zone waypoint.Base)
        scenarioZone.Waypoints |> Array.iteri (fun i waypoint ->
            match waypoint.Next with
            | Some next -> do Zone.setWaypointNext zone refs.[i] (Some refs.[next])
            | None -> ())
        for i in 0 .. refs.Length - 1 do
            commands.Add(WaypointCreate(name, refs.[i], Zone.captureWaypoint zone refs.[i]))

        // triggers: the authored shape is written back (`spawnTrigger` builds a default); no body to detach.
        for trigger in scenarioZone.Triggers do
            let ref = Zone.spawnTrigger zone trigger.Base
            do Zone.setTrigger zone ref trigger
            commands.Add(TriggerCreate(name, ref, Zone.captureTrigger zone ref))

    Some(List.ofSeq commands)

let materialise
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (contents: ScenarioContents) : Command list option =
    materialiseWith None shared &state contents
