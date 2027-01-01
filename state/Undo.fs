module Undo

// The one undo history (spec 048). A scene edit, a zone move, a zone add, a zone delete, a cue edit and an
// adventure-flag edit are all steps on `EditorState.Undo`; there is no history per zone, and none of its own for the
// cue (spec 049) or the flags (spec 055).
//
// A content command names the **place** it acts on (spec 077), so the state-level runner resolves that place and the
// step acts on its own zone rather than whichever place is active — a `Batch` may span places, and undoing a step
// never changes the active place. `ZoneMove` stays a step because switching the active place is itself an edit the
// author can undo, not because undo depends on it.
//
// Compiled right after `state/GameplayState.fs`: a state-level step adds, removes or switches a zone, or
// writes the screen's cue, so the runners need the gameplay state and nothing below it. The `Command`
// *type* stays above the state: moving it would be cyclic, since `EditorState` names `UndoStack`, which
// names `Command`.

open System.Collections.Generic
open Command
open Entity

// Drop a part/layer selection left dangling after a layer removal/reset or an undo/redo (FR-006).
let private dropStaleSelections (state: byref<GameplayState.GameplayState>) : unit =
    do GameplayState.dropStaleSelections &state

// ── The runner — a command in, carried out on the state ──

// A step the history cannot carry out — its place or target is not in the state it names — is skipped and
// reported, not fatal (spec 080, US4): a runtime cue op mutates the scene without a history step, so a
// recorded step can outlive the place it names. The state mutators stay fail-fast for direct misuse.
let private skip (phase: string) (cmd: Command) (reason: string) : unit =
    do Diagnostics.reportf "Undo.%s: skipping %A: %s" phase cmd reason

/// Apply one command to the gameplay state. A content command names its place (spec 077), so it is carried out on
/// **that place's zone**, not the active one — a `Batch` may therefore span places. A state-level step (a zone
/// move/add/delete, the cue, the flags, the scenario library) is carried out here.
let rec apply (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (cmd: Command) : unit =
    match cmd with
    | ZoneMove (_, next) ->
        if state.Zones.ContainsKey next then
            GameplayState.switchZone shared &state next
        else
            skip "apply" cmd (sprintf "the place '%s' is not present" next)
    | ZoneAdd (_, name, instance) ->
        if state.Zones.ContainsKey name then
            skip "apply" cmd (sprintf "the place '%s' is already present" name)
        else
            GameplayState.addZoneWith shared &state name instance
    | ZoneDelete (_, name, _) ->
        if not (state.Zones.ContainsKey name) then
            skip "apply" cmd (sprintf "the place '%s' is not present" name)
        elif name = state.ActiveZone then
            skip "apply" cmd (sprintf "the place '%s' is the active place" name)
        else
            GameplayState.deleteZone shared &state name
    // Make a zone present **without** entering it, staged from the command's `Staging` (spec 079). The active zone
    // is unchanged — the command only ever names an absent zone.
    | ZonePresent (name, staging, instance) ->
        if state.Zones.ContainsKey name then
            skip "apply" cmd (sprintf "the place '%s' is already present" name)
        else
            GameplayState.presentZoneWith shared &state name staging instance
    // Replace a present zone's staging (spec 079); the state-level runner knows the active zone, so an inactive
    // zone's built bodies are detached inside `stageZone`.
    | ZoneStage (name, _, next, _) ->
        if state.Zones.ContainsKey name then
            GameplayState.stageZone shared &state name next
        else
            skip "apply" cmd (sprintf "the place '%s' is not present" name)
    // Retire every zone and install the fresh start (spec 084). A whole-world step: it needs the physics world, the GPU
    // device and the active place, so only this runner can carry it. The target is fixed, so the payload is only for
    // undo; the running cue is reset by a sibling `SetCue` in the same batch.
    | LayerAdd (name, layer) ->
        if state.Zones.ContainsKey name then
            do GameplayState.addLayer shared &state name layer
        else
            skip "apply" cmd (sprintf "the place '%s' is not present" name)
    | LayerRemove (name, _, layer) ->
        if state.Zones.ContainsKey name then
            do GameplayState.deleteLayer shared &state name layer.Id
        else
            skip "apply" cmd (sprintf "the place '%s' is not present" name)
    | LayerReset (name, _, next) ->
        if state.Zones.ContainsKey name then
            do GameplayState.replaceLayer shared &state name next
        else
            skip "apply" cmd (sprintf "the place '%s' is not present" name)
    | ZonesClear (_, _, fresh) ->
        GameplayState.replaceZones shared &state [ (GameplayState.startZone, { Zone.emptyContents with Instance = fresh }) ] GameplayState.startZone
    // A batch may mix state-level and zone-level steps (spec 061: Instantiate is a presence/active change
    // and a template load as one step), so it is dispatched here, through the state-level runner, rather
    // than delegated whole to `Command.apply` (which refuses state-level steps).
    | Batch commands -> for cmd in commands do apply shared &state cmd
    // The cue is not a zone's, so a cue step is a write of the value and nothing else — no zone, no camera, no
    // selection (research D5). The cue is the screen's own value, so it needs neither `state.Physics` nor
    // `shared.Assets`.
    | SetCue (_, next) -> state.Cue <- next
    // The adventure flags are not a zone's either: the step writes `SharedState.Advents`, so the state-level
    // runner carries it as it carries `SetCue` (spec 055 FR-007; the set is a set of names since spec 082).
    | Advent (_, next) -> shared.Advents <- next
    // The scenario library is not a zone's either: the step writes the whole library (spec 070; string-keyed
    // since spec 083), so the state-level runner carries it as it carries the adventure flags. The library lives on
    // the gameplay state, beside the zones.
    | SetScenario (_, next) -> state.Scenarios <- next
    | SetTextureLibrary (_, next) ->
        GameplayState.setTextureLibrary next &state
        ignore (ProjectTextures.reconcile shared.Assets state.TextureStore next)
    | TextureRename (_, _, _, nextTextures, _, nextShaders) ->
        GameplayState.setTextureLibrary nextTextures &state
        ignore (ProjectTextures.reconcile shared.Assets state.TextureStore nextTextures)
        GameplayState.setShaderLibrary nextShaders &state
    | SetShaderLibrary (_, next) -> GameplayState.setShaderLibrary next &state
    | SetDefaultActorShader (_, next) -> state.DefaultActorShader <- next
    | ShaderRename (oldName, newName, _, nextLibrary, _, nextScenarios, _, nextDefault) ->
        for KeyValue (_, zone) in state.Zones do
            ShaderUses.rewriteZone oldName newName zone
            zone.Library <- nextLibrary
            do Zone.refreshSurfaces zone
            do Zone.refreshActors zone
        state.Shaders <- nextLibrary
        state.DefaultActorShader <- nextDefault
        state.Scenarios <- nextScenarios
    // The music mix is not a zone's either: the step writes `SharedState.Mix` and brings the runtime decks
    // in line with the new authored value (spec 087 D9), so a weight, loop, master or row-set change — or
    // undoing one — is heard immediately on a playing row.
    | SetMix (_, next) ->
        shared.Mix <- next
        Music.reconcile shared.Assets.Audio shared.Rack shared.Mix
    // A content command names its own place: resolve it to its zone so the step acts on its own place rather
    // than the active one (spec 077). A step that names no place cannot reach here; an absent place is a broken
    // invariant, because LIFO reaches a step while its place is still present.
    | _ ->
        let place =
            match Command.placeOf cmd with
            | Some place -> place
            | None -> failwith "History.apply: a step that names no place reached the zone-level runner"
        match state.Zones.TryGetValue place with
        | true, zone ->
            Command.apply zone state.Physics shared.Assets cmd
            // A step applied to an inactive place can rebuild a body (a mode change, a scale change, or a
            // restored player promotion). Detach it again so an inactive zone never simulates.
            if place <> state.ActiveZone then do Zone.deactivatePhysics zone state.Physics
        | false, _ -> skip "apply" cmd (sprintf "the place '%s' is not present" place)
    do dropStaleSelections &state

/// The inverse of `apply`.
let rec undo (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (cmd: Command) : unit =
    match cmd with
    | ZoneMove (previous, _) ->
        if state.Zones.ContainsKey previous then
            GameplayState.switchZone shared &state previous
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" previous)
    | ZoneAdd (previous, name, _) ->
        // Leave the added zone first (it is the active one, and only an inactive zone may be released), then take
        // it away. It is empty by now: every edit made to it came later on the history and has been undone first.
        // A place a runtime cue has since removed makes the step un-carryable: skip it rather than abort (spec 080).
        if state.Zones.ContainsKey previous && state.Zones.ContainsKey name then
            GameplayState.switchZone shared &state previous
            GameplayState.deleteZone shared &state name
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" (if state.Zones.ContainsKey previous then name else previous))
    | ZoneDelete (_, name, contents) ->
        // Rebuild the zone **in place**, without switching (spec 077 FR-014). `Zone.occupy*` builds bodies that
        // join the simulation as they are created, so a zone that is not active has them detached right after —
        // the same build-then-detach `populateZone` uses for a place that is not active. The active place, the
        // camera and the selection are undisturbed.
        if state.Zones.ContainsKey name then
            skip "undo" cmd (sprintf "the place '%s' is already present" name)
        else

        let zone = Zone.createWith contents.Instance
        zone.Library <- state.Shaders
        zone.Active <- false
        state.Zones.[name] <- zone
        Zone.occupyZoneNamed name state.Zones.[name] state.Physics shared.Assets contents
        do Zone.reconcileSky name state.Zones.[name] shared.Assets
        Zone.deactivatePhysics state.Zones.[name] state.Physics
    // Undo a presence step by removing the zone (spec 078). It is not the active one: a fork's created zone is
    // never active, and a later switch onto it was undone first (LIFO) — the same invariant `ZoneDelete` relies on.
    | ZonePresent (name, _, _) ->
        if not (state.Zones.ContainsKey name) then
            skip "undo" cmd (sprintf "the place '%s' is not present" name)
        elif name = state.ActiveZone then
            skip "undo" cmd (sprintf "the place '%s' is the active place" name)
        else
            GameplayState.deleteZone shared &state name
    // Undo a restage by staging back to the zone's previous staging (spec 079).
    | ZoneStage (name, previous, _, _) ->
        if state.Zones.ContainsKey name then
            GameplayState.stageZone shared &state name previous
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" name)
    | LayerAdd (name, layer) ->
        if state.Zones.ContainsKey name then
            do GameplayState.deleteLayer shared &state name layer.Id
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" name)
    | LayerRemove (name, index, layer) ->
        if state.Zones.ContainsKey name then
            do GameplayState.addLayerAt shared &state name index layer
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" name)
    | LayerReset (name, before, _) ->
        if state.Zones.ContainsKey name then
            do GameplayState.replaceLayer shared &state name before
        else
            skip "undo" cmd (sprintf "the place '%s' is not present" name)
    | ZonesClear (zones, active, _) ->
        GameplayState.replaceZones shared &state zones active
    | SetCue (previous, _) -> state.Cue <- previous
    | Advent (previous, _) -> shared.Advents <- previous
    | SetScenario (previous, _) -> state.Scenarios <- previous
    | SetTextureLibrary (previous, _) ->
        GameplayState.setTextureLibrary previous &state
        ignore (ProjectTextures.reconcile shared.Assets state.TextureStore previous)
    | TextureRename (_, _, previousTextures, _, previousShaders, _) ->
        GameplayState.setTextureLibrary previousTextures &state
        ignore (ProjectTextures.reconcile shared.Assets state.TextureStore previousTextures)
        GameplayState.setShaderLibrary previousShaders &state
    | SetShaderLibrary (previous, _) -> GameplayState.setShaderLibrary previous &state
    | SetDefaultActorShader (previous, _) -> state.DefaultActorShader <- previous
    | ShaderRename (oldName, newName, previousLibrary, _, previousScenarios, _, previousDefault, _) ->
        for KeyValue (_, zone) in state.Zones do
            ShaderUses.rewriteZone newName oldName zone
            zone.Library <- previousLibrary
            do Zone.refreshSurfaces zone
            do Zone.refreshActors zone
        state.Shaders <- previousLibrary
        state.DefaultActorShader <- previousDefault
        state.Scenarios <- previousScenarios
    | SetMix (previous, _) ->
        shared.Mix <- previous
        Music.reconcile shared.Assets.Audio shared.Rack shared.Mix
    | Batch commands ->
        // Backwards, through the state-level runner, so a mixed batch reverses in dependency order.
        for cmd in List.rev commands do undo shared &state cmd
    // A content command names its own place: resolve it to its zone (spec 077), exactly as `apply` does.
    | _ ->
        let place =
            match Command.placeOf cmd with
            | Some place -> place
            | None -> failwith "History.undo: a step that names no place reached the zone-level runner"
        match state.Zones.TryGetValue place with
        | true, zone ->
            Command.undo zone state.Physics shared.Assets cmd
            if place <> state.ActiveZone then do Zone.deactivatePhysics zone state.Physics
        | false, _ -> skip "undo" cmd (sprintf "the place '%s' is not present" place)
    do dropStaleSelections &state

/// Apply a command and push it onto the one history, clearing the redo side. The editor's write path for a zone
/// step and for an entity **delete** — a delete routes through the state-level runner where undo/redo do, so the
/// reversal lives in one place. The other entity edits still apply and push themselves onto the same field;
/// routing them through here too would be churn with no behaviour change.
let commit (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (cmd: Command) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    do apply shared &state cmd
    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo cmd }

/// Like `commit`, but the step is never coalesced with the previous one. One MCP tool call is one
/// author action, so consecutive transform calls each get their own undo step.
let commitDistinct (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (cmd: Command) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    do apply shared &state cmd
    state.Editor <- { state.Editor with Undo = UndoStack.pushDistinct state.Editor.Undo cmd }

// ── Clearing the world (spec 084) ──

/// Retire every present zone and reset the running cue, as one step on the one history (spec 084). The Edit-menu item
/// and its shortcut both call this, so the zones and the cue are captured once, here. The cue reset rides the existing
/// `SetCue` step in the same `Batch` (skipped when the cue is already empty), so `ZonesClear` stays zones-only and one
/// clear is one step; `pruneCueSteps` already reaches into a batch on Play and keeps the zone step undoable.
let clearZones (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let zones = state.Zones
    let previous = [ for KeyValue (name, zone) in zones -> name, Zone.captureZone zone ]
    let cueSteps = if state.Cue.IsFin then [] else [ SetCue (state.Cue, Cue.Fin) ]
    do commit shared &state (Batch (ZonesClear (previous, state.ActiveZone, Zone.newInstance ()) :: cueSteps))

// ── Pruning the cue's steps ──

/// Drop every cue step from both sides of the one history, leaving every other step exactly as it was
/// (spec 049 FR-005). Called when Play begins: the cue advances while playing, so a recorded cue could no longer
/// be applied cleanly, while a zone step is unaffected and must stay undoable. It takes no `SharedState`,
/// because a cue step touches no zone and no resource.
///
/// A scenario fork is one `Batch` holding a `SetCue` beside the entity commands (spec 078), so the prune reaches
/// **into** a batch: it drops the nested `SetCue` and keeps the rest, leaving the fork's entities undoable on the
/// way into play. A batch emptied by the drop is itself dropped.
let pruneCueSteps (state: byref<GameplayState.GameplayState>) : unit =
    let rec keep (cmd: Command) : Command option =
        match cmd with
        | SetCue _ -> None
        | Batch commands ->
            match List.choose keep commands with
            | [] -> None
            | survivors -> Some (Batch survivors)
        | _ -> Some cmd

    state.Editor <-
        { state.Editor with
            Undo =
                { Applied = List.choose keep state.Editor.Undo.Applied
                  Redo = List.choose keep state.Editor.Undo.Redo } }

// ── Stepping the history ──

[<Struct>]
type HistoryOutcome =
    | HistoryChange
    | HistoryEmpty
    | HistoryRefused of string

let private validateActorState (state: GameplayState.GameplayState) (actor: ActorState) : Result<unit, string> =
    match actor.Shader with
    | None -> Ok ()
    | Some _ -> ShaderLibrary.resolveActor state.Shaders actor.Shader |> Result.map ignore

// ── Projected validation for dependent batches (spec 125) ──
// A fork batch creates an absent zone before adding entities to it. Validation walks a batch in
// apply/undo order against a shallow projection of zone presence and actor slots so earlier commands
// are visible to later ones, while the real scene stays untouched until the whole step is accepted.

type private ProjectedZone =
    { Zone : Zone.Zone
      Slots : Dictionary<uint32, struct (bool * uint32)> }

type private Projection =
    { Zones : Dictionary<string, ProjectedZone> }

let private newProjectedZone (state: GameplayState.GameplayState) (instance: uint64) : ProjectedZone =
    let zone = Zone.createWith instance
    zone.Library <- state.Shaders
    { Zone = zone; Slots = Dictionary() }

let private projectedZoneFromContents (state: GameplayState.GameplayState) (contents: Zone.ZoneContents) : ProjectedZone =
    let projected = newProjectedZone state contents.Instance
    for (ref, _) in contents.Actors do
        if ref.Kind = EntityKind.Actor then
            projected.Slots.[ref.Index] <- struct (true, ref.Generation)
    projected

let private initialProjection (state: GameplayState.GameplayState) : Projection =
    let zones = Dictionary<string, ProjectedZone>()
    for KeyValue (name, zone) in state.Zones do
        zones.[name] <- { Zone = zone; Slots = Dictionary() }
    { Zones = zones }

let private projectedSlot (zone: ProjectedZone) (index: uint32) : struct (bool * uint32) =
    match zone.Slots.TryGetValue index with
    | true, state -> state
    | false, _ ->
        if index < zone.Zone.Actors.Capacity then
            let slot = zone.Zone.Actors.Slots.[int index]
            struct (slot.Alive, slot.Generation)
        else struct (false, 0u)

/// Actor refs still alive in the projected zone, including gameplay-created actors that no
/// earlier command in the batch reversed.
let private remainingActorRefs (zone: ProjectedZone) : EntityRef list =
    [ for i in 0 .. int zone.Zone.Actors.Capacity - 1 do
        let index = uint32 i
        let struct (alive, generation) = projectedSlot zone index
        if alive then yield actorRef index generation ]

let private contentsActorRefs (contents: Zone.ZoneContents) : EntityRef list =
    [ for (ref, _) in contents.Actors do
        if ref.Kind = EntityKind.Actor then yield ref ]

let private describeActorRefs (zone: ProjectedZone) (refs: EntityRef list) : string =
    refs
    |> List.map (fun ref ->
        match Zone.tryEntityAt zone.Zone ref with
        | Some entity -> sprintf "actor '%s' (%u:%u)" entity.Name ref.Index ref.Generation
        | None -> sprintf "actor %u:%u" ref.Index ref.Generation)
    |> String.concat ", "

let private requireLiveActor (place: string) (ref: EntityRef) (zone: ProjectedZone) : Result<unit, string> =
    let struct (alive, generation) = projectedSlot zone ref.Index
    if ref.Kind <> EntityKind.Actor || not alive || generation <> ref.Generation then
        Error (sprintf "actor %u:%u in zone '%s' is no longer live" ref.Index ref.Generation place)
    else Ok ()

let private requireFreeActorSlot (place: string) (ref: EntityRef) (zone: ProjectedZone) : Result<unit, string> =
    let struct (alive, _) = projectedSlot zone ref.Index
    if ref.Kind <> EntityKind.Actor then
        Error (sprintf "ref %u:%u is not an actor" ref.Index ref.Generation)
    elif alive then
        Error (sprintf "actor slot %u in zone '%s' is occupied by another actor" ref.Index place)
    else Ok ()

/// A history step may only act on the same incarnation of a zone it was recorded against; a
/// recreated zone starts its slot generations afresh and would otherwise alias the old entity refs.
let private requireZoneInstance (name: string) (expected: uint64) (zone: ProjectedZone) : Result<unit, string> =
    if expected <> 0UL && zone.Zone.Instance <> expected then
        Error (sprintf "zone '%s' has been replaced by a different incarnation" name)
    else Ok ()

/// A destructive zone step is entitled to remove exactly the actors it recorded. Unexpected
/// actors (typically spawned by gameplay) and missing recorded actors both refuse the step.
let private requireActorSet (name: string) (expected: EntityRef list) (zone: ProjectedZone) : Result<unit, string> =
    let current = remainingActorRefs zone
    let unexpected = current |> List.filter (fun ref -> not (List.contains ref expected))
    if not unexpected.IsEmpty then
        Error (sprintf "zone '%s' still contains actors not created by this operation: %s" name (describeActorRefs zone unexpected))
    else
    let missing = expected |> List.filter (fun ref -> not (List.contains ref current))
    if not missing.IsEmpty then
        Error (sprintf "zone '%s' is missing actors recorded by this operation: %s" name (describeActorRefs zone missing))
    else Ok ()

/// Every present zone matches a recorded world snapshot: same names, incarnations and actor sets.
let private requireZonesMatch (projection: Projection) (expected: (string * Zone.ZoneContents) list) : Result<unit, string> =
    let expectedMap = Dictionary<string, Zone.ZoneContents>()
    for (name, contents) in expected do expectedMap.[name] <- contents
    let mutable failure = None
    for KeyValue (name, zone) in projection.Zones do
        if failure.IsNone then
            match expectedMap.TryGetValue name with
            | false, _ -> failure <- Some (sprintf "zone '%s' is not part of this operation" name)
            | true, contents ->
            match requireZoneInstance name contents.Instance zone with
            | Error reason -> failure <- Some reason
            | Ok () ->
            match requireActorSet name (contentsActorRefs contents) zone with
            | Error reason -> failure <- Some reason
            | Ok () -> ()
    if failure.IsNone then
        for (name, _) in expected do
            if not (projection.Zones.ContainsKey name) then
                failure <- Some (sprintf "zone '%s' is not present" name)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// What a clear installed: one empty fresh incarnation of the start zone, and nothing else.
let private requireClearedWorld (projection: Projection) (fresh: uint64) : Result<unit, string> =
    if projection.Zones.Count <> 1 then
        Error "the cleared world contains zones not created by this operation"
    else
    match projection.Zones.TryGetValue GameplayState.startZone with
    | false, _ -> Error (sprintf "zone '%s' is not present" GameplayState.startZone)
    | true, zone ->
    match requireZoneInstance GameplayState.startZone fresh zone with
    | Error reason -> Error reason
    | Ok () -> requireActorSet GameplayState.startZone [] zone

/// Update the shallow projection to reflect one command in the direction it is being applied.
let rec private projectHistoryCommand (state: GameplayState.GameplayState) (projection: Projection) (undoing: bool) (cmd: Command) : unit =
    match cmd with
    | Batch _ -> () // recursive validation projects a nested batch's children in order
    | ZonePresent (name, _, instance)
    | ZoneAdd (_, name, instance) ->
        if undoing then projection.Zones.Remove name |> ignore
        else projection.Zones.[name] <- newProjectedZone state instance
    | ZoneDelete (_, name, contents) ->
        if undoing then projection.Zones.[name] <- projectedZoneFromContents state contents
        else projection.Zones.Remove name |> ignore
    | ZonesClear (previous, _, fresh) ->
        projection.Zones.Clear()
        if undoing then
            for (name, contents) in previous do
                projection.Zones.[name] <- projectedZoneFromContents state contents
        else
            projection.Zones.[GameplayState.startZone] <- newProjectedZone state fresh
    | ActorCreate (place, ref, _, _) ->
        match projection.Zones.TryGetValue place with
        | true, zone when ref.Kind = EntityKind.Actor ->
            if undoing then
                let struct (_, generation) = projectedSlot zone ref.Index
                zone.Slots.[ref.Index] <- struct (false, generation + 1u)
            else
                zone.Slots.[ref.Index] <- struct (true, ref.Generation)
        | _ -> ()
    | ActorDelete (place, ref, _, _) ->
        match projection.Zones.TryGetValue place with
        | true, zone when ref.Kind = EntityKind.Actor ->
            if undoing then
                zone.Slots.[ref.Index] <- struct (true, ref.Generation)
            else
                let struct (_, generation) = projectedSlot zone ref.Index
                zone.Slots.[ref.Index] <- struct (false, generation + 1u)
        | _ -> ()
    | _ -> ()

let rec private validateHistoryStep (shared: SharedState.SharedState) (state: GameplayState.GameplayState) (projection: Projection) (undoing: bool) (cmd: Command) : Result<unit, string> =
    match cmd with
    | Batch commands ->
        let ordered = if undoing then List.rev commands else commands
        let mutable failure = None
        for item in ordered do
            if failure.IsNone then
                match validateHistoryStep shared state projection undoing item with
                | Error reason -> failure <- Some reason
                | Ok () -> projectHistoryCommand state projection undoing item
        match failure with
        | Some reason -> Error reason
        | None -> Ok ()
    | _ ->
    let regions = seq { for KeyValue (name, zone) in projection.Zones do yield name, zone.Zone }
    match cmd with
    | SetTextureLibrary (previous, next) ->
        let candidate = if undoing then previous else next
        ShaderLibrary.validateTextureReferences candidate state.Shaders
    | TextureRename (_, _, previousTextures, nextTextures, previousShaders, nextShaders) ->
        let textures = if undoing then previousTextures else nextTextures
        let shaders = if undoing then previousShaders else nextShaders
        ShaderLibrary.validateTextureReferences textures shaders
    | SetShaderLibrary (previous, next) ->
        let candidate = if undoing then previous else next
        match ShaderLibrary.validateTextureReferences state.Textures candidate with
        | Error reason -> Error reason
        | Ok () -> ShaderUses.validateLibraryChange state.Shaders candidate regions state.Scenarios shared.Assets state.DefaultActorShader
    | SetDefaultActorShader (previous, next) ->
        let candidate = if undoing then previous else next
        ShaderLibrary.validateDefaultActorShader state.Shaders candidate
    | ShaderRename (_, _, previousLibrary, nextLibrary, _, _, previousDefault, nextDefault) ->
        let candidateLibrary = if undoing then previousLibrary else nextLibrary
        let candidateDefault = if undoing then previousDefault else nextDefault
        ShaderLibrary.validateDefaultActorShader candidateLibrary candidateDefault
    | ActorShaderSet (place, ref, before, after, expectedInstance) ->
        match projection.Zones.TryGetValue place with
        | false, _ -> Error (sprintf "zone '%s' is not present" place)
        | true, zone ->
        match requireZoneInstance place expectedInstance zone with
        | Error reason -> Error reason
        | Ok () ->
        match requireLiveActor place ref zone with
        | Error reason -> Error reason
        | Ok () ->
        let candidate = if undoing then before else after
        match candidate with
        | None -> Ok ()
        | Some _ -> ShaderLibrary.resolveActor state.Shaders candidate |> Result.map ignore
    | ActorCreate (place, ref, actor, expectedInstance) ->
        match projection.Zones.TryGetValue place with
        | false, _ -> Error (sprintf "zone '%s' is not present" place)
        | true, zone ->
        match requireZoneInstance place expectedInstance zone with
        | Error reason -> Error reason
        | Ok () ->
        if undoing then requireLiveActor place ref zone
        else
        match requireFreeActorSlot place ref zone with
        | Error reason -> Error reason
        | Ok () -> validateActorState state actor
    | ActorDelete (place, ref, actor, expectedInstance) ->
        match projection.Zones.TryGetValue place with
        | false, _ -> Error (sprintf "zone '%s' is not present" place)
        | true, zone ->
        match requireZoneInstance place expectedInstance zone with
        | Error reason -> Error reason
        | Ok () ->
        if undoing then
            match requireFreeActorSlot place ref zone with
            | Error reason -> Error reason
            | Ok () -> validateActorState state actor
        else
            requireLiveActor place ref zone
    | ZoneAdd (previous, name, expectedInstance) ->
        if undoing then
            if not (projection.Zones.ContainsKey previous) then
                Error (sprintf "zone '%s' is not present" previous)
            else
            match projection.Zones.TryGetValue name with
            | false, _ -> Error (sprintf "zone '%s' is not present" name)
            | true, zone ->
            match requireZoneInstance name expectedInstance zone with
            | Error reason -> Error reason
            | Ok () -> requireActorSet name [] zone
        elif projection.Zones.ContainsKey name then
            Error (sprintf "zone '%s' is already present" name)
        else Ok ()
    | ZonePresent (name, _, expectedInstance) ->
        if undoing then
            match projection.Zones.TryGetValue name with
            | false, _ -> Error (sprintf "zone '%s' is not present" name)
            | true, zone ->
            if name = state.ActiveZone then Error (sprintf "zone '%s' is the active zone" name)
            else
            match requireZoneInstance name expectedInstance zone with
            | Error reason -> Error reason
            | Ok () -> requireActorSet name [] zone
        elif projection.Zones.ContainsKey name then
            Error (sprintf "zone '%s' is already present" name)
        else Ok ()
    | ZoneDelete (_, name, contents) ->
        if undoing then
            if projection.Zones.ContainsKey name then
                Error (sprintf "zone '%s' is already present" name)
            else Ok ()
        else
        match projection.Zones.TryGetValue name with
        | false, _ -> Error (sprintf "zone '%s' is not present" name)
        | true, zone ->
        if name = state.ActiveZone then Error (sprintf "zone '%s' is the active zone" name)
        else
        match requireZoneInstance name contents.Instance zone with
        | Error reason -> Error reason
        | Ok () -> requireActorSet name (contentsActorRefs contents) zone
    | ZonesClear (previous, _, fresh) ->
        if undoing then requireClearedWorld projection fresh
        else requireZonesMatch projection previous
    | ZoneStage (name, _, _, expectedInstance) ->
        match projection.Zones.TryGetValue name with
        | false, _ -> Error (sprintf "zone '%s' is not present" name)
        | true, zone -> requireZoneInstance name expectedInstance zone
    | _ -> Ok ()

type private PreflightState =
    { mutable Library : ShaderLibrary.ShaderLibrary
      mutable Textures : TextureLibrary.TextureLibrary
      mutable ReconcileTextures : bool
      mutable Rename : (string * string) option
      PropAssignments : Dictionary<string, Dictionary<EntityRef, Surface.Assignments>>
      PropPaints : Dictionary<string, Dictionary<EntityRef, SplatMap.PaintSet>>
      LayerSettings : Dictionary<string, Dictionary<uint32, LayerSettings>> }

let private withPaintEntry (mapId: SplatMap.PaintMapId) (paint: SplatMap.Paint option) (paints: SplatMap.PaintSet) : SplatMap.PaintSet =
    match paint with
    | Some value -> Map.add mapId value paints
    | None -> Map.remove mapId paints

let private setZoneOverride (table: Dictionary<string, Dictionary<'K, 'V>>) (zoneName: string) (key: 'K) (value: 'V) : unit =
    let inner =
        match table.TryGetValue zoneName with
        | true, existing -> existing
        | false, _ ->
            let created = Dictionary<'K, 'V>()
            table.[zoneName] <- created
            created
    inner.[key] <- value

let private getZoneOverride (table: Dictionary<string, Dictionary<'K, 'V>>) (zoneName: string) (key: 'K) : 'V option =
    match table.TryGetValue zoneName with
    | true, inner ->
        match inner.TryGetValue key with
        | true, value -> Some value
        | false, _ -> None
    | false, _ -> None

let private lookupZoneMap (table: Dictionary<string, Dictionary<'K, 'V>>) (zoneName: string) : Map<'K, 'V> =
    match table.TryGetValue zoneName with
    | true, inner -> inner |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq
    | false, _ -> Map.empty

let private currentPropState (state: GameplayState.GameplayState) (zoneName: string) (ref: EntityRef) : PropState option =
    match state.Zones.TryGetValue zoneName with
    | true, zone when ref.Kind = EntityKind.Prop && zone.Props.IsAlive(Entity.handleOf ref) -> Some (zone.Props.Get(Entity.handleOf ref)).State
    | _ -> None

let private currentLayerSettings (state: GameplayState.GameplayState) (zoneName: string) (layerId: uint32) : LayerSettings option =
    match state.Zones.TryGetValue zoneName with
    | true, zone ->
        match Zone.tryLayer zone layerId with
        | ValueSome layer -> Some layer.Settings
        | ValueNone -> None
    | false, _ -> None

let rec private collectPreflightState (state: GameplayState.GameplayState) (undoing: bool) (pending: PreflightState) (cmd: Command) : unit =
    let candidate before after = if undoing then before else after
    match cmd with
    | Batch commands ->
        let ordered = if undoing then List.rev commands else commands
        for item in ordered do collectPreflightState state undoing pending item
    | SetShaderLibrary (previous, next) ->
        pending.Library <- candidate previous next
    | SetTextureLibrary (previous, next) ->
        pending.Textures <- candidate previous next
        pending.ReconcileTextures <- true
    | TextureRename (_, _, previousTextures, nextTextures, previousShaders, nextShaders) ->
        pending.Textures <- candidate previousTextures nextTextures
        pending.Library <- candidate previousShaders nextShaders
        pending.ReconcileTextures <- true
    | ShaderRename (oldName, newName, previousLibrary, nextLibrary, _, _, _, _) ->
        pending.Library <- candidate previousLibrary nextLibrary
        pending.Rename <- if undoing then Some (newName, oldName) else Some (oldName, newName)
    | PropSurfacesSet (place, r, before, after) ->
        setZoneOverride pending.PropAssignments place r (candidate before after)
    | PropPaintSet (place, r, mapId, before, after) ->
        let current =
            match getZoneOverride pending.PropPaints place r with
            | Some value -> value
            | None ->
                match currentPropState state place r with
                | Some propState -> propState.Paints
                | None -> Map.empty
        setZoneOverride pending.PropPaints place r (withPaintEntry mapId (candidate before after) current)
    | PropPaintPatch (place, r, mapId, hadPaint, layout, roles, changes) ->
        let currentPaints =
            match getZoneOverride pending.PropPaints place r with
            | Some value -> value
            | None ->
                match currentPropState state place r with
                | Some propState -> propState.Paints
                | None -> Map.empty
        let current = Map.tryFind mapId currentPaints
        let result =
            if undoing then
                if not hadPaint then Ok None
                else SplatMap.applyStrokePatchWithRoles false current layout roles changes
            else
                if hadPaint then SplatMap.applyStrokePatchWithRoles true current layout roles changes
                elif current.IsNone then SplatMap.applyStrokePatchWithRoles true None layout roles changes
                else Error "paint patch expected an unpainted prop"
        match result with
        | Ok paint -> setZoneOverride pending.PropPaints place r (withPaintEntry mapId paint currentPaints)
        | Error _ -> ()
    | PartPaintSet (place, layerId, name, submeshIndex, submeshCount, mapId, before, after) ->
        let baseSettings =
            match getZoneOverride pending.LayerSettings place layerId with
            | Some settings -> settings
            | None ->
                match currentLayerSettings state place layerId with
                | Some settings -> settings
                | None -> defaultLayerSettings
        let currentPaints = PaintTarget.paintOfPart baseSettings name submeshIndex submeshCount
        let paints = withPaintEntry mapId (candidate before after) currentPaints
        let settings = PaintTarget.withPartPaint name submeshIndex submeshCount paints baseSettings
        setZoneOverride pending.LayerSettings place layerId settings
    | PartPaintPatch (place, layerId, name, submeshIndex, submeshCount, mapId, hadPaint, layout, roles, changes) ->
        let baseSettings =
            match getZoneOverride pending.LayerSettings place layerId with
            | Some settings -> settings
            | None ->
                match currentLayerSettings state place layerId with
                | Some settings -> settings
                | None -> defaultLayerSettings
        let currentPaints = PaintTarget.paintOfPart baseSettings name submeshIndex submeshCount
        let current = Map.tryFind mapId currentPaints
        let result =
            if undoing then
                if not hadPaint then Ok None
                else SplatMap.applyStrokePatchWithRoles false current layout roles changes
            else
                if hadPaint then SplatMap.applyStrokePatchWithRoles true current layout roles changes
                elif current.IsNone then SplatMap.applyStrokePatchWithRoles true None layout roles changes
                else Error "paint patch expected an unpainted part"
        match result with
        | Ok paint ->
            let paints = withPaintEntry mapId paint currentPaints
            let settings = PaintTarget.withPartPaint name submeshIndex submeshCount paints baseSettings
            setZoneOverride pending.LayerSettings place layerId settings
        | Error _ -> ()
    | LayerSettingsSet (place, layerId, before, after) ->
        setZoneOverride pending.LayerSettings place layerId (candidate before after)
    | _ -> ()

let private preflightProposed (store: PaintStore.PaintStore) (assets: Assets.AssetManager) (projectTextures: ProjectTextures.Store) (state: GameplayState.GameplayState) (undoing: bool) (cmd: Command) : Result<unit, string> =
    let pending =
        { Library = state.Shaders
          Textures = state.Textures
          ReconcileTextures = false
          Rename = None
          PropAssignments = Dictionary()
          PropPaints = Dictionary()
          LayerSettings = Dictionary() }
    collectPreflightState state undoing pending cmd
    let snapshot = if pending.ReconcileTextures then Some (ProjectTextures.snapshot projectTextures) else None
    let reconciled =
        if pending.ReconcileTextures then
            match ProjectTextures.reconcileTransactional assets projectTextures pending.Textures with
            | Ok () -> Ok ()
            | Error errors -> Error (List.head errors)
        else Ok ()
    match reconciled with
    | Error reason -> Error reason
    | Ok () ->
    let dedupePairs (pairs: struct (string * string) seq) =
        let seen = HashSet<struct (string * string)>()
        pairs |> Seq.filter (fun pair -> seen.Add pair) |> Seq.toArray
    let dedupePaints (paints: struct (string * SplatMap.Map) seq) =
        let seen = HashSet<string>()
        paints |> Seq.filter (fun (struct (key, _)) -> seen.Add key) |> Seq.toArray
    let requirements =
        match pending.Rename with
        | Some (oldName, newName) ->
            let baseRequirements = [ for KeyValue (_, zone) in state.Zones -> PaintRequirements.collectWithLibrary state.Shaders zone ]
            let basePairs = baseRequirements |> Seq.collect (fun r -> r.Pairs) |> dedupePairs
            let pairs = PaintRequirements.renamePairs oldName newName basePairs
            let paints = baseRequirements |> Seq.collect (fun r -> PaintRequirements.requiredPaintMaps r) |> dedupePaints
            [| pairs, paints |]
        | None ->
            [| for KeyValue (zoneName, zone) in state.Zones ->
                let propAssignments = lookupZoneMap pending.PropAssignments zoneName
                let propPaints = lookupZoneMap pending.PropPaints zoneName
                let layerSettings = lookupZoneMap pending.LayerSettings zoneName
                let reqs = PaintRequirements.collectWith pending.Library propAssignments propPaints layerSettings zone
                let pairs = reqs.Pairs
                let paints = PaintRequirements.requiredPaintMaps reqs
                pairs, paints |]
    let pairs = requirements |> Seq.collect fst |> dedupePairs
    let paints = requirements |> Seq.collect snd |> dedupePaints
    match PaintStore.preflightLayeredWithPaints store pending.Library pending.Textures projectTextures pairs paints with
    | Ok () -> Ok ()
    | Error reasons ->
        match snapshot with
        | Some previous -> ProjectTextures.rollback assets projectTextures previous
        | None -> ()
        Error (String.concat "; " reasons)

/// Step history back with an explicit outcome; an invalidating step is refused and both stacks stay intact.
let tryUndoHistory (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : HistoryOutcome =
    match state.Editor.Undo.Applied with
    | [] -> HistoryEmpty
    | cmd :: rest ->
    match validateHistoryStep shared state (initialProjection state) true cmd with
    | Error reason -> HistoryRefused reason
    | Ok () ->
    let preflight =
        match state.PaintStore with
        | Some store -> preflightProposed store shared.Assets state.TextureStore state true cmd
        | _ -> Ok ()
    match preflight with
    | Error reason -> HistoryRefused reason
    | Ok () ->
        do undo shared &state cmd
        state.Editor <- { state.Editor with Undo = { Applied = rest; Redo = cmd :: state.Editor.Undo.Redo } }
        HistoryChange

/// Step history forward with an explicit outcome; an invalidating step is refused and both stacks stay intact.
let tryRedoHistory (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : HistoryOutcome =
    match state.Editor.Undo.Redo with
    | [] -> HistoryEmpty
    | cmd :: rest ->
    match validateHistoryStep shared state (initialProjection state) false cmd with
    | Error reason -> HistoryRefused reason
    | Ok () ->
    let preflight =
        match state.PaintStore with
        | Some store -> preflightProposed store shared.Assets state.TextureStore state false cmd
        | _ -> Ok ()
    match preflight with
    | Error reason -> HistoryRefused reason
    | Ok () ->
        do apply shared &state cmd
        state.Editor <- { state.Editor with Undo = { Applied = cmd :: state.Editor.Undo.Applied; Redo = rest } }
        HistoryChange

/// Backwards-compatible unit wrappers: errors are reported as diagnostics, matching the editor's prior
/// behavior while MCP and explicit callers use the try variants for outcome reporting.
let undoHistory (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match tryUndoHistory shared &state with
    | HistoryRefused reason -> do Diagnostics.reportf "undo refused: %s" reason
    | HistoryChange | HistoryEmpty -> ()

let redoHistory (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match tryRedoHistory shared &state with
    | HistoryRefused reason -> do Diagnostics.reportf "redo refused: %s" reason
    | HistoryChange | HistoryEmpty -> ()
