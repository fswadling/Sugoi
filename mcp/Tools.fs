module Mcp.Tools

// Tool/resource dispatch for the in-process MCP editor server (spec 108). Every mutation runs on the
// frame thread through the existing editor write paths and records exactly one step on the one undo
// history; reads and resources never mutate state. Result/error envelopes are owned here.

open System
open System.Collections.Generic
open System.Numerics
open System.Text.Json
open System.Text.Json.Nodes
open Entity
open Zone
open Prime
open Mcp.Wire

type ToolDef =
    { Name : string
      Description : string
      InputSchema : string }

type ResourceDef =
    { Uri : string
      Name : string
      Description : string
      MimeType : string }

// ── envelopes ──

let errorOutcome (message: string) : Outcome =
    let o = JsonObject()
    o.["ok"] <- jbool false
    o.["error"] <- jstr message
    { Json = o.ToJsonString(); IsError = true }

let okOutcome (pairs: (string * JsonNode) list) : Outcome =
    let o = JsonObject()
    o.["ok"] <- jbool true
    for (k, v) in pairs do o.[k] <- v
    { Json = o.ToJsonString(); IsError = false }

let private fail (message: string) : Outcome = errorOutcome message

// ── argument parsing ──

let private parseArgs (raw: string) : Result<JsonDocument, string> =
    try
        let text = if String.IsNullOrWhiteSpace raw then "{}" else raw
        let doc = JsonDocument.Parse text
        if doc.RootElement.ValueKind = JsonValueKind.Object then Ok doc else
        do doc.Dispose()
        Error "arguments must be a JSON object"
    with ex -> Error (sprintf "invalid arguments: %s" ex.Message)

let private parseRef (args: JsonElement) : Result<EntityRef, string> =
    match getString args "ref" with
    | Ok text -> tryParseRef text
    | Error message -> Error message

let private requirePresentZone (state: GameplayState.GameplayState) (zoneName: string) : Result<Zone, string> =
    match state.Zones.TryGetValue zoneName with
    | true, zone -> Ok zone
    | false, _ -> Error (sprintf "zone '%s' is not present" zoneName)

let private requireActiveZone (state: GameplayState.GameplayState) (zoneName: string) : Result<Zone, string> =
    if not (state.Zones.ContainsKey zoneName) then Error (sprintf "zone '%s' is not present" zoneName) else
    if zoneName <> state.ActiveZone then Error (sprintf "zone '%s' is not the active zone; switch to it first" zoneName) else
    Ok (GameplayState.activeZone state)

let private tryLiveRef (zone: Zone) (ref: EntityRef) : Result<EntityRef, string> =
    match Zone.tryEntityAt zone ref with
    | Some _ -> Ok ref
    | None -> Error (sprintf "entity '%s' is not live in the active zone" (refString ref))

let private partEditRefusal (zone: Zone) (ref: EntityRef) : string option =
    if ref.Kind <> EntityKind.Part then None else
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> Some (sprintf "entity '%s' is not live in the active zone" (refString ref))
    | ValueSome layer when layer.Link <> Editable ->
        Some (sprintf "part edit refused: layer '%s' is linked; make it editable first" layer.Name)
    | ValueSome layer when not layer.Wanted ->
        Some (sprintf "part edit refused: layer '%s' is unloaded; load it first" layer.Name)
    | ValueSome _ -> None

let private tryEditableLiveRef (zone: Zone) (ref: EntityRef) : Result<EntityRef, string> =
    match tryLiveRef zone ref with
    | Error message -> Error message
    | Ok ref ->
    match partEditRefusal zone ref with
    | Some message -> Error message
    | None -> Ok ref

let private withZone (zoneName: string) (node: JsonNode) : JsonNode =
    let o = node.AsObject()
    o.["zone"] <- jstr zoneName
    o

let private outcomeChanged (changed: bool) (persisted: bool) (extra: (string * JsonNode) list) : Outcome =
    okOutcome ([ "changed", jbool changed; "persisted", jbool persisted ] @ extra)

// ── entity scanning and serialization ──

let private collectEntities (zone: Zone) : (EntityRef * Entity) list =
    let items = ResizeArray<EntityRef * Entity>()
    let actors = zone.Actors.Slots
    for i in 0 .. actors.Length - 1 do
        let slot = &actors.[i]
        if slot.Alive then items.Add(actorRef (uint32 i) slot.Generation, slot.Value.State.Base)
    let props = zone.Props.Slots
    for i in 0 .. props.Length - 1 do
        let slot = &props.[i]
        if slot.Alive then items.Add(propRef (uint32 i) slot.Generation, slot.Value.State.Base)
    let waypoints = zone.Waypoints.Slots
    for i in 0 .. waypoints.Length - 1 do
        let slot = &waypoints.[i]
        if slot.Alive then items.Add(waypointRef (uint32 i) slot.Generation, slot.Value.Base)
    let triggers = zone.Triggers.Slots
    for i in 0 .. triggers.Length - 1 do
        let slot = &triggers.[i]
        if slot.Alive then items.Add(triggerRef (uint32 i) slot.Generation, slot.Value.State.Base)
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        let parts = layer.Parts.Slots
        for i in 0 .. parts.Length - 1 do
            let slot = &parts.[i]
            if slot.Alive then items.Add(partRef layer.PartEpoch (uint32 i) slot.Generation, slot.Value.State.Base)
    List.ofSeq items

let private findEntityByName (zone: Zone) (kind: EntityKind option) (name: string) : Result<EntityRef, string> =
    let matches =
        collectEntities zone
        |> List.filter (fun (ref, e) ->
            (match kind with Some k -> ref.Kind = k | None -> true) && e.Name = name)
    match matches with
    | [ (ref, _) ] -> Ok ref
    | [] -> Error (sprintf "no entity named '%s' in the zone" name)
    | _ -> Error (sprintf "entity name '%s' is ambiguous; use a ref" name)

let private partMotionJson (zone: Zone) (ref: EntityRef) (state: PropState) : JsonNode =
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> jnull
    | ValueSome layer ->
    match layer.PartMotions.TryFind state.Base.Name with
    | None -> jnull
    | Some (Entity.Slide offset) -> jobj [ "kind", jstr "Slide"; "offset", vec3Json offset ]
    | Some (Entity.Swing (axis, degrees)) -> jobj [ "kind", jstr "Swing"; "axis", vec3Json axis; "degrees", jfloat degrees ]

let private entityJson (zone: Zone) (ref: EntityRef) : Result<JsonNode, string> =
    match ref.Kind with
    | EntityKind.Actor ->
        if zone.Actors.IsAlive(handleOf ref) then
            let a = &zone.Actors.Get(handleOf ref)
            Ok (actorJson ref a.State)
        else Error (sprintf "entity '%s' is not live" (refString ref))
    | EntityKind.Prop ->
        if zone.Props.IsAlive(handleOf ref) then
            let p = &zone.Props.Get(handleOf ref)
            Ok (propJson ref "prop" p.State)
        else Error (sprintf "entity '%s' is not live" (refString ref))
    | EntityKind.Part ->
        match partsFor zone ref with
        | Some parts when parts.IsAlive(handleOf ref) ->
            let p = &parts.Get(handleOf ref)
            let node = propJson ref "part" p.State
            node.AsObject().["motion"] <- partMotionJson zone ref p.State
            Ok node
        | _ -> Error (sprintf "entity '%s' is not live" (refString ref))
    | EntityKind.Waypoint ->
        if zone.Waypoints.IsAlive(handleOf ref) then
            let w = &zone.Waypoints.Get(handleOf ref)
            Ok (waypointJson ref (waypointNext zone ref) w)
        else Error (sprintf "entity '%s' is not live" (refString ref))
    | EntityKind.Trigger ->
        if zone.Triggers.IsAlive(handleOf ref) then
            let t = &zone.Triggers.Get(handleOf ref)
            Ok (triggerJson ref t.State)
        else Error (sprintf "entity '%s' is not live" (refString ref))
    | EntityKind.Environment -> Error "the environment is not an addressable entity"

let private lightJson (l: Texture.LightSettings) : JsonNode =
    jobj [ "pitch", jfloat l.Pitch; "yaw", jfloat l.Yaw; "color", vec3Json l.Color; "ambient", jfloat l.Ambient ]

let private skyModeName (mode: Skydome.SkyMode) : string =
    match mode with
    | Skydome.Disabled -> "Disabled"
    | Skydome.Procedural -> "Procedural"
    | Skydome.Panoramic -> "Panoramic"

let private tryParseSkyMode (text: string) : Result<Skydome.SkyMode, string> =
    match text.Trim().ToLowerInvariant() with
    | "disabled" -> Ok Skydome.Disabled
    | "procedural" -> Ok Skydome.Procedural
    | "panoramic" -> Ok Skydome.Panoramic
    | _ -> Error (sprintf "'mode' must be Disabled, Procedural or Panoramic (got '%s')" text)

let private skydomeJson (s: Skydome.Settings) : JsonNode =
    jobj [
        "enabled", jbool (s.Mode <> Skydome.Disabled)
        "mode", jstr (skyModeName s.Mode)
        "zenith", vec3Json s.Zenith
        "horizon", vec3Json s.Horizon
        "panorama", match s.Panorama with Some reference -> jstr reference | None -> jnull
        "rotation", jfloat s.Rotation
        "brightness", jfloat s.Brightness
    ]

let private playerRefJson (zone: Zone) : JsonNode =
    match zone.Player with
    | ValueSome handle -> jstr (refString (actorRef handle.Index handle.Generation))
    | ValueNone -> jnull

let private layerStateName (state: LayerState) : string =
    match state with
    | Active -> "Resident"
    | Unloaded -> "Unloaded"
    | Loading -> "Loading"
    | Failed _ -> "Failed"
    | Incompatible _ -> "Incompatible"

let private streamingJson (streaming: LayerStreaming) : JsonNode * JsonNode =
    match streaming with
    | Manual _ -> jstr "Manual", jnull
    | Proximity proximity ->
    jstr "Proximity",
    jobj [ "loadDistance", jfloat proximity.LoadDistance
           "unloadDistance", jfloat proximity.UnloadDistance
           "dwellSeconds", jfloat proximity.DwellSeconds ]

let private layerJson (layer: EnvironmentLayer) : JsonNode =
    let streaming, proximity = streamingJson layer.Settings.Streaming
    jobj [
        "id", jint (int layer.Id)
        "name", jstr layer.Name
        "assetId", jstr layer.AssetId
        "source", jstr layer.AssetId
        "state", jstr (layerStateName layer.State)
        "link", jstr (match layer.Link with Linked -> "Linked" | Editable -> "Editable")
        "visible", jbool layer.Settings.Visible
        "collision", jbool layer.Settings.Collision
        "streaming", streaming
        "loaded", jbool layer.Wanted
        "proximity", proximity
        "placement", transformJson layer.Placement
        "position", vec3Json layer.Placement.Position
        "rotation", rotationJson layer.Placement.Rotation
        "scale", vec3Json layer.Placement.Scale
        "partCount", jint (int layer.Parts.Count)
        "partCapacity", jint (int layer.Parts.Capacity)
        "partMotionCount", jint (Map.count layer.PartMotions)
    ]

let private layersJson (zone: Zone) : JsonNode =
    [ for i in 0 .. zone.LayerCount - 1 -> layerJson zone.Layers.[i] ] |> jarr

let private zoneSummary (zoneName: string) (zone: Zone) (active: string) : JsonNode =
    jobj [
        "name", jstr zoneName
        "active", jbool (zoneName = active)
        "actorCount", jint (int zone.Actors.Count)
        "propCount", jint (int zone.Props.Count)
        "waypointCount", jint (int zone.Waypoints.Count)
        "triggerCount", jint (int zone.Triggers.Count)
        "layers", layersJson zone
        "environment", jnull
        "player", playerRefJson zone
    ]

let private zoneJson (zoneName: string) (zone: Zone) (active: string) : Result<JsonNode, string> =
    let entitiesOf (kind: EntityKind) : JsonNode =
        collectEntities zone
        |> List.filter (fun (ref, _) -> ref.Kind = kind)
        |> List.choose (fun (ref, _) -> match entityJson zone ref with Ok n -> Some n | Error _ -> None)
        |> jarr
    let props =
        collectEntities zone
        |> List.filter (fun (ref, _) -> ref.Kind = EntityKind.Prop)
        |> List.choose (fun (ref, _) -> match entityJson zone ref with Ok n -> Some n | Error _ -> None)
        |> jarr
    let parts =
        collectEntities zone
        |> List.filter (fun (ref, _) -> ref.Kind = EntityKind.Part)
        |> List.choose (fun (ref, _) -> match entityJson zone ref with Ok n -> Some n | Error _ -> None)
        |> jarr
    let actors = entitiesOf EntityKind.Actor
    let waypoints = entitiesOf EntityKind.Waypoint
    let triggers = entitiesOf EntityKind.Trigger
    Ok (jobj [
        "name", jstr zoneName
        "active", jbool (zoneName = active)
        "layers", layersJson zone
        "environment", jnull
        "light", lightJson zone.Light
        "skydome", skydomeJson zone.Skydome
        "player", playerRefJson zone
        "actors", actors
        "props", props
        "parts", parts
        "waypoints", waypoints
        "triggers", triggers
    ])

// ── editor, history, diagnostics ──

let private historyJson (state: GameplayState.GameplayState) : JsonNode =
    let label (cmd: Command.Command) : string =
        let case, _ = Microsoft.FSharp.Reflection.FSharpValue.GetUnionFields(box cmd, typeof<Command.Command>)
        match Command.placeOf cmd with
        | Some place -> sprintf "%s (%s)" case.Name place
        | None -> case.Name
    jobj [
        "undo", jarr (state.Editor.Undo.Applied |> List.map (label >> jstr))
        "redo", jarr (state.Editor.Undo.Redo |> List.map (label >> jstr))
    ]

let private dialogueJson (d: Dialogue.Dialogue) : JsonNode =
    let kind, speaker, emotion =
        match d.Kind with
        | Dialogue.PortraitDialogue (s, e) -> "PortraitDialogue", Some s, Some (Dialogue.emotionName e)
        | Dialogue.Dialogue -> "Dialogue", None, None
        | Dialogue.Thought -> "Thought", None, None
    jobj [
        "shown", jbool d.Shown
        "text", jstr d.Text
        "kind", jstr kind
        "speaker", match speaker with Some s -> jstr s | None -> jnull
        "emotion", match emotion with Some e -> jstr e | None -> jnull
    ]

let private stateJson (shared: SharedState.SharedState) (state: GameplayState.GameplayState) : JsonNode =
    jobj [
        "screen", jstr "gameplay"
        "mode", jstr (if state.Editing then "editing" else "playing")
        "activeZone", jstr state.ActiveZone
        "selection", match state.Editor.Selection with Some r -> jstr (refString r) | None -> jnull
        "fade", jfloat state.Fade
        "advents", jarr (OSet.toSeq shared.Advents |> List.ofSeq |> List.sort |> List.map jstr)
        "dialogue", dialogueJson state.Dialogue
        "cue", jobj [ "executing", jbool (CueTree.executing state.Cue); "finite", jbool state.Cue.IsFin ]
        "undoDepth", jint (List.length state.Editor.Undo.Applied)
        "redoDepth", jint (List.length state.Editor.Undo.Redo)
    ]

let private getState (shared: SharedState.SharedState) (state: GameplayState.GameplayState) (_: JsonElement) : Outcome =
    okOutcome [ "state", stateJson shared state ]

let private getHistory (state: GameplayState.GameplayState) (_: JsonElement) : Outcome =
    okOutcome [ "history", historyJson state ]

let private getDiagnostics (_: JsonElement) : Outcome =
    let reports =
        Diagnostics.recent ()
        |> List.map (fun r -> jobj [ "message", jstr r.Message; "count", jint r.Count ])
        |> jarr
    okOutcome [ "reports", reports; "total", jint (Diagnostics.errorCount ()) ]

let private commandLabel (cmd: Command.Command) : string =
    let case, _ = Microsoft.FSharp.Reflection.FSharpValue.GetUnionFields(box cmd, typeof<Command.Command>)
    match Command.placeOf cmd with
    | Some place -> sprintf "%s (%s)" case.Name place
    | None -> case.Name

let private undo (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (_: JsonElement) : Outcome =
    match state.Editor.Undo.Applied with
    | [] -> okOutcome [ "changed", jbool false ]
    | cmd :: _ ->
    let label = commandLabel cmd
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> okOutcome [ "changed", jbool true; "label", jstr label ]
    | Undo.HistoryEmpty -> okOutcome [ "changed", jbool false ]
    | Undo.HistoryRefused reason -> fail (sprintf "undo refused: %s" reason)

let private redo (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (_: JsonElement) : Outcome =
    match state.Editor.Undo.Redo with
    | [] -> okOutcome [ "changed", jbool false ]
    | cmd :: _ ->
    let label = commandLabel cmd
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryChange -> okOutcome [ "changed", jbool true; "label", jstr label ]
    | Undo.HistoryEmpty -> okOutcome [ "changed", jbool false ]
    | Undo.HistoryRefused reason -> fail (sprintf "redo refused: %s" reason)

// ── zones ──

let private listZones (state: GameplayState.GameplayState) (_: JsonElement) : Outcome =
    let zones =
        state.Zones
        |> Seq.sortBy (fun pair -> pair.Key)
        |> Seq.map (fun pair -> zoneSummary pair.Key pair.Value state.ActiveZone)
        |> jarr
    okOutcome [ "zones", zones ]

let private getZone (state: GameplayState.GameplayState) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requirePresentZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match zoneJson zoneName zone state.ActiveZone with
    | Error message -> fail message
    | Ok node -> okOutcome [ "zone", node ]

let private addZone (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok name ->
    if String.IsNullOrWhiteSpace name then fail "zone name must not be blank" else
    if state.Zones.ContainsKey name then fail (sprintf "zone '%s' is already present" name) else
    do Undo.commit shared &state (Command.ZoneAdd (state.ActiveZone, name, Zone.newInstance ()))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "zone", jstr name; "active", jbool true ]

let private switchZone (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok name ->
    if not (state.Zones.ContainsKey name) then fail (sprintf "zone '%s' is not present" name) else
    if name = state.ActiveZone then
        do GameplayState.selectZone shared &state name
        okOutcome [ "changed", jbool false; "persisted", jbool false; "zone", jstr name ]
    else
        do Undo.commit shared &state (Command.ZoneMove (state.ActiveZone, name))
        okOutcome [ "changed", jbool true; "persisted", jbool false; "zone", jstr name ]

let private deleteZone (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok name ->
    if not (state.Zones.ContainsKey name) then fail (sprintf "zone '%s' is not present" name) else
    if name = state.ActiveZone then fail (sprintf "zone '%s' is the active zone; switch away first" name) else
    let contents = Zone.captureZone state.Zones.[name]
    do Undo.commit shared &state (Command.ZoneDelete (state.ActiveZone, name, contents))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "zone", jstr name ]

let private setZoneEnvironment (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "assetId" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok assetId ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    if not (shared.Assets.Environments.ContainsKey assetId) then fail (sprintf "unknown environment '%s'" assetId) else
    let asset = shared.Assets.Environments.[assetId]
    let layer = Zone.createLayer zone assetId asset.Name
    do Undo.commit shared &state (Command.LayerAdd (state.ActiveZone, layer))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "environment", jstr assetId; "layerId", jint (int layer.Id) ]

let private setZoneLight (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    let readVec field =
        match rawProp field args with
        | None -> Ok None
        | Some v when v.ValueKind = JsonValueKind.Null -> Ok None
        | Some v -> match tryVec3 field v with Ok vec -> Ok (Some vec) | Error message -> Error message
    match tryFloat args "pitch", tryFloat args "yaw", readVec "color", tryFloat args "ambient" with
    | Error message, _, _, _ | _, Error message, _, _
    | _, _, Error message, _ | _, _, _, Error message -> fail message
    | Ok pitch, Ok yaw, Ok color, Ok ambient ->
    let before = zone.Light
    let next =
        { before with
            Pitch = defaultArg pitch before.Pitch
            Yaw = defaultArg yaw before.Yaw
            Color = defaultArg color before.Color
            Ambient = defaultArg ambient before.Ambient }
    do Selection.setLight shared &state (fun _ -> next)
    okOutcome [ "changed", jbool (next <> before); "persisted", jbool false; "light", lightJson next ]

let private setZoneSkydome (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    let readVec field =
        match rawProp field args with
        | None -> Ok None
        | Some v when v.ValueKind = JsonValueKind.Null -> Ok None
        | Some v -> match tryVec3 field v with Ok vec -> Ok (Some vec) | Error message -> Error message
    let readPanorama () =
        match rawProp "panorama" args with
        | None -> Ok None
        | Some v when v.ValueKind = JsonValueKind.Null -> Ok (Some None)
        | Some v when v.ValueKind = JsonValueKind.String -> Ok (Some (Some (v.GetString())))
        | Some _ -> Error "'panorama' must be a string or null"
    let parsed =
        match tryBool args "enabled", tryString args "mode", readPanorama (), tryFloat args "rotation", tryFloat args "brightness", readVec "zenith", readVec "horizon" with
        | Ok enabled, Ok modeName, Ok panorama, Ok rotation, Ok brightness, Ok zenith, Ok horizon ->
            Ok (enabled, modeName, panorama, rotation, brightness, zenith, horizon)
        | Error message, _, _, _, _, _, _ | _, Error message, _, _, _, _, _
        | _, _, Error message, _, _, _, _ | _, _, _, Error message, _, _, _
        | _, _, _, _, Error message, _, _ | _, _, _, _, _, Error message, _
        | _, _, _, _, _, _, Error message -> Error message
    match parsed with
    | Error message -> fail message
    | Ok (enabled, modeName, panorama, rotation, brightness, zenith, horizon) ->
    let before = zone.Skydome
    let modeResult =
        match modeName with
        | Some text -> tryParseSkyMode text
        | None ->
        match enabled with
        | Some true -> Ok Skydome.Procedural
        | Some false -> Ok Skydome.Disabled
        | None -> Ok before.Mode
    let rotationResult =
        match rotation with
        | None -> Ok before.Rotation
        | Some value ->
        match Skydome.normalizeRotation value with
        | Some wrapped -> Ok wrapped
        | None -> Error "'rotation' must be a finite number of degrees"
    let brightnessResult =
        match brightness with
        | None -> Ok before.Brightness
        | Some value ->
        match Skydome.trySetBrightness value with
        | Some accepted -> Ok accepted
        | None -> Error "'brightness' must be a finite value between 0 and 2"
    match modeResult, rotationResult, brightnessResult with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok mode, Ok rotationValue, Ok brightnessValue ->
    let raw =
        { before with
            Mode = mode
            Zenith = defaultArg zenith before.Zenith
            Horizon = defaultArg horizon before.Horizon
            Panorama = match panorama with Some reference -> reference | None -> before.Panorama
            Rotation = rotationValue
            Brightness = brightnessValue }
    match Skydome.validateSettings raw with
    | Error message -> fail message
    | Ok next ->
    do Selection.setSkydome shared &state (fun _ -> next)
    okOutcome [ "changed", jbool (next <> before); "persisted", jbool false; "skydome", skydomeJson next ]

// ── layers ──

let private requireLayer (zoneName: string) (zone: Zone) (args: JsonElement) : Result<EnvironmentLayer, string> =
    match tryInt args "layerId" with
    | Error message -> Error message
    | Ok None -> Error "'layerId' is required"
    | Ok (Some id) when id <= 0 -> Error (sprintf "'layerId' %d must be a positive integer" id)
    | Ok (Some id) ->
    match Zone.tryLayer zone (uint32 id) with
    | ValueSome layer -> Ok layer
    | ValueNone -> Error (sprintf "layer %d is not present in zone '%s'" id zoneName)

let private layerOutcome (zoneName: string) (zone: Zone) (layerId: uint32) (changed: bool) : Outcome =
    match Zone.tryLayer zone layerId with
    | ValueSome layer -> okOutcome [ "changed", jbool changed; "persisted", jbool false; "layer", withZone zoneName (layerJson layer) ]
    | ValueNone -> fail (sprintf "layer %d is not present in zone '%s'" layerId zoneName)

let private tryLayerStreaming (current: LayerStreaming) (args: JsonElement) : Result<LayerStreaming, string> =
    match rawProp "streaming" args with
    | None -> Ok current
    | Some v when v.ValueKind = JsonValueKind.Null -> Ok current
    | Some el ->
    if el.ValueKind <> JsonValueKind.Object then Error "'streaming' must be an object" else
    match tryString el "mode", tryBool el "loaded", tryFloat el "loadDistance", tryFloat el "unloadDistance", tryFloat el "dwellSeconds" with
    | Error message, _, _, _, _ | _, Error message, _, _, _
    | _, _, Error message, _, _ | _, _, _, Error message, _ | _, _, _, _, Error message -> Error message
    | Ok modeName, Ok loaded, Ok loadDistance, Ok unloadDistance, Ok dwellSeconds ->
    let proximityUpdate (proximity: LayerProximity) =
        let next =
            { proximity with
                LoadDistance = defaultArg loadDistance proximity.LoadDistance
                UnloadDistance = defaultArg unloadDistance proximity.UnloadDistance
                DwellSeconds = defaultArg dwellSeconds proximity.DwellSeconds }
        match EnvironmentLayer.validateProximity next with
        | Ok () -> Ok next
        | Error reason -> Error reason
    match modeName with
    | None ->
        match current with
        | Manual currentLoaded ->
            if loadDistance.IsSome || unloadDistance.IsSome || dwellSeconds.IsSome then
                Error "proximity fields require 'streaming.mode': 'Proximity'"
            else Ok (Manual (defaultArg loaded currentLoaded))
        | Proximity proximity ->
            if loaded.IsSome then Error "'streaming.loaded' requires 'streaming.mode': 'Manual'" else
            match proximityUpdate proximity with
            | Ok next -> Ok (Proximity next)
            | Error message -> Error message
    | Some "Manual" ->
        if loadDistance.IsSome || unloadDistance.IsSome || dwellSeconds.IsSome then
            Error "proximity fields require 'streaming.mode': 'Proximity'"
        else
            let currentLoaded =
                match current with
                | Manual loaded -> loaded
                | Proximity _ -> true
            Ok (Manual (defaultArg loaded currentLoaded))
    | Some "Proximity" ->
        if loaded.IsSome then Error "'streaming.loaded' requires 'streaming.mode': 'Manual'" else
        let currentProximity =
            match current with
            | Proximity proximity -> proximity
            | Manual _ -> defaultLayerProximity
        match proximityUpdate currentProximity with
        | Ok next -> Ok (Proximity next)
        | Error message -> Error message
    | Some other -> Error (sprintf "unknown streaming mode '%s' (expected 'Manual' or 'Proximity')" other)

let private setLayerSettings (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    match tryBool args "visible", tryBool args "collision", tryLayerStreaming layer.Settings.Streaming args with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok visible, Ok collision, Ok streaming ->
    let before = layer.Settings
    let after =
        { before with
            Visible = defaultArg visible before.Visible
            Collision = defaultArg collision before.Collision
            Streaming = streaming }
    if after = before then layerOutcome zoneName zone layer.Id false else
    do Selection.setLayerSettings shared &state layer.Id after
    layerOutcome zoneName zone layer.Id true

let private renameLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok raw ->
    let name = raw.Trim()
    if name = "" then fail "layer name must not be blank" else
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    let changed = layer.Name <> name
    if changed then do Selection.renameLayer shared &state layer.Id name
    layerOutcome zoneName zone layer.Id changed

let private setLayerPlacement (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    let before = layer.Placement
    match tryTransformInput before args with
    | Error message -> fail message
    | Ok after ->
    if after = before then layerOutcome zoneName zone layer.Id false else
    match EnvironmentLayer.validatePlacement after with
    | Error reason -> fail reason
    | Ok () ->
    do Selection.setLayerPlacement shared &state layer.Id after
    layerOutcome zoneName zone layer.Id true

let private makeLayerEditable (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    match layer.Link with
    | Editable -> layerOutcome zoneName zone layer.Id false
    | Linked ->
    if layer.State <> Active then fail (sprintf "layer '%s' must finish loading before it can be made editable" layer.Name) else
    do Selection.makeLayerEditable shared &state layer.Id
    layerOutcome zoneName zone layer.Id true

let private resetLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    if layer.Link <> Editable then fail (sprintf "reset layer '%s': layer is linked (make it editable first)" layer.Name)
    elif not (Assets.isEnvironmentResident shared.Assets layer.AssetId) then
        fail (sprintf "reset layer '%s': source asset '%s' is not resident" layer.Name layer.AssetId)
    else
    do Selection.resetLayer shared &state layer.Id
    layerOutcome zoneName zone layer.Id true

let private removeLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match requireLayer zoneName zone args with
    | Error message -> fail message
    | Ok layer ->
    let name = layer.Name
    do Selection.removeLayer shared &state layer.Id
    okOutcome [ "changed", jbool true; "persisted", jbool false; "layerId", jint (int layer.Id); "name", jstr name ]

// ── entities ──

let private listEntities (state: GameplayState.GameplayState) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requirePresentZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match tryString args "kind", tryString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok kindName, Ok name ->
    let kind =
        match kindName with
        | None -> Ok None
        | Some text -> match tryParseKind text with Ok k -> Ok (Some k) | Error message -> Error message
    match kind with
    | Error message -> fail message
    | Ok kind ->
    let entities =
        collectEntities zone
        |> List.filter (fun (ref, e) ->
            (match kind with Some k -> ref.Kind = k | None -> true)
            && (match name with Some n -> e.Name = n | None -> true))
        |> List.choose (fun (ref, _) -> match entityJson zone ref with Ok n -> Some (withZone zoneName n) | Error _ -> None)
        |> jarr
    okOutcome [ "zone", jstr zoneName; "entities", entities ]

let private getEntity (state: GameplayState.GameplayState) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requirePresentZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match tryString args "ref", tryString args "kind", tryString args "name" with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok refText, Ok kindName, Ok name ->
    match refText with
    | Some text ->
        match tryParseRef text with
        | Error message -> fail message
        | Ok ref ->
        match entityJson zone ref with
        | Error message -> fail message
        | Ok node -> okOutcome [ "entity", withZone zoneName node ]
    | None ->
        match name with
        | None -> fail "get_entity requires 'ref' or 'name'"
        | Some entityName ->
        let kind =
            match kindName with
            | None -> Ok None
            | Some text -> match tryParseKind text with Ok k -> Ok (Some k) | Error message -> Error message
        match kind with
        | Error message -> fail message
        | Ok kind ->
        match findEntityByName zone kind entityName with
        | Error message -> fail message
        | Ok ref ->
        match entityJson zone ref with
        | Error message -> fail message
        | Ok node -> okOutcome [ "entity", withZone zoneName node ]

let private spawnOutcome (zoneName: string) (state: GameplayState.GameplayState) : Outcome =
    match state.Editor.Selection with
    | Some ref -> okOutcome [ "zone", jstr zoneName; "ref", jstr (refString ref); "persisted", jbool false ]
    | None -> fail "spawn did not produce a selected entity"

/// Optional string argument that distinguishes omission from an explicitly supplied JSON null/value.
let private tryOptionalString (el: JsonElement) (name: string) : Result<string option, string> =
    match rawProp name el with
    | None -> Ok None
    | Some value when value.ValueKind = JsonValueKind.String -> Ok (Some (value.GetString()))
    | Some _ -> Error (sprintf "'%s' must be a string" name)

let private spawnActor (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "assetId", tryString args "name", tryOptionalString args "shader" with
    | Error message, _, _, _ | _, Error message, _, _ | _, _, Error message, _ | _, _, _, Error message -> fail message
    | Ok zoneName, Ok assetId, Ok name, Ok explicitShader ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match shared.Assets.Actors.TryGetValue assetId with
    | false, _ -> fail (sprintf "unknown actor asset '%s'" assetId)
    | true, asset ->
    match explicitShader with
    | Some raw ->
        let reference = Some (Surface.ActorShaderReference (raw.Trim()))
        match ShaderLibrary.resolveActor state.Shaders reference with
        | Error reason -> fail (sprintf "invalid actor shader '%s': %s" raw reason)
        | Ok _ ->
        if zone.Actors.Count >= zone.Actors.Capacity then fail (sprintf "zone '%s' is at actor capacity" zoneName) else
        match trySpawnTransform args with
        | Error message -> fail message
        | Ok transform ->
        let entityName = defaultArg name asset.Name
        let entity = { Spawning.baseEntity entityName with Transform = transform }
        do Spawning.spawnActorWith shared &state entity assetId reference
        spawnOutcome zoneName state
    | None ->
    if zone.Actors.Count >= zone.Actors.Capacity then fail (sprintf "zone '%s' is at actor capacity" zoneName) else
    match trySpawnTransform args with
    | Error message -> fail message
    | Ok transform ->
    let entityName = defaultArg name asset.Name
    let entity = { Spawning.baseEntity entityName with Transform = transform }
    do Spawning.spawnActor shared &state entity assetId
    spawnOutcome zoneName state

let private listActorShaders (state: GameplayState.GameplayState) (_: JsonElement) : Outcome =
    let names =
        Selection.actorDefinitions state.Shaders
        |> List.map (fun definition -> definition.Name)
    let defaultName =
        match state.DefaultActorShader with
        | Some (Surface.ActorShaderReference name) -> jstr name
        | None -> jnull
    okOutcome [ "shaders", jarr (names |> List.map jstr); "default", defaultName ]

let private setActorShader (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "ref", getString args "shader" with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok zoneName, Ok refText, Ok shaderName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match Wire.tryParseRef refText with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Actor -> fail "set_actor_shader requires an actor ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    match Selection.setActorShader shared &state ref (Some (Surface.ActorShaderReference (shaderName.Trim()))) with
    | Error reason -> fail reason
    | Ok changed ->
    match entityJson zone ref with
    | Error message -> fail message
    | Ok entity -> okOutcome [ "changed", jbool changed; "persisted", jbool false; "entity", entity ]

let private spawnProp (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "assetId", tryString args "name" with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok zoneName, Ok assetId, Ok name ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match shared.Assets.Props.TryGetValue assetId with
    | false, _ -> fail (sprintf "unknown prop asset '%s'" assetId)
    | true, asset ->
    if zone.Props.Count >= zone.Props.Capacity then fail (sprintf "zone '%s' is at prop capacity" zoneName) else
    match trySpawnTransform args with
    | Error message -> fail message
    | Ok transform ->
    let entityName = defaultArg name asset.Name
    let entity = { Spawning.baseEntity entityName with Transform = transform }
    do Spawning.spawnProp shared &state entity assetId
    spawnOutcome zoneName state

let private spawnWaypoint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", tryString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok name ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    if zone.Waypoints.Count >= zone.Waypoints.Capacity then fail (sprintf "zone '%s' is at waypoint capacity" zoneName) else
    match trySpawnTransform args with
    | Error message -> fail message
    | Ok transform ->
    let entity = { Spawning.baseEntity (defaultArg name "Waypoint") with Transform = transform }
    do Spawning.spawnWaypoint &state entity
    spawnOutcome zoneName state

let private spawnTrigger (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", tryString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok name ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    if zone.Triggers.Count >= zone.Triggers.Capacity then fail (sprintf "zone '%s' is at trigger capacity" zoneName) else
    match trySpawnTransform args with
    | Error message -> fail message
    | Ok transform ->
    let entity = { Spawning.baseEntity (defaultArg name "Trigger") with Transform = transform }
    do Spawning.spawnTrigger &state entity
    spawnOutcome zoneName state

let private deleteEntity (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref ->
    match tryEditableLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    do Selection.deleteRef shared &state ref
    okOutcome [ "changed", jbool true; "persisted", jbool false; "ref", jstr (refString ref) ]

let private duplicateEntity (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", tryString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok newName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref ->
    match tryEditableLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let entity = (Zone.tryEntityAt zone ref).Value
    let fits =
        match ref.Kind with
        | EntityKind.Actor -> zone.Actors.Count < zone.Actors.Capacity
        | EntityKind.Prop -> zone.Props.Count < zone.Props.Capacity
        | EntityKind.Part ->
            match Zone.tryLayerForPart zone ref with
            | ValueSome layer -> layer.Parts.Count < layer.Parts.Capacity
            | ValueNone -> false
        | EntityKind.Waypoint -> zone.Waypoints.Count < zone.Waypoints.Capacity
        | EntityKind.Trigger -> zone.Triggers.Count < zone.Triggers.Capacity
        | EntityKind.Environment -> false
    if not fits then fail (sprintf "zone '%s' is at capacity for %s" zoneName (kindName ref.Kind)) else
    let source =
        match newName with
        | Some name when not (String.IsNullOrWhiteSpace name) -> { entity with Name = name.Trim() }
        | _ -> entity
    do Spawning.duplicate shared &state ref source
    spawnOutcome zoneName state

let private renameEntity (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "name" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok raw ->
    let name = raw.Trim()
    if name = "" then fail "entity name must not be blank" else
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref ->
    match tryEditableLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    match Selection.renameRef shared &state ref name with
    | Error message -> fail message
    | Ok changed ->
    okOutcome [ "changed", jbool changed; "persisted", jbool false; "ref", jstr (refString ref); "name", jstr name ]

let private setTransform (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref ->
    match tryEditableLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let before = (Zone.tryEntityAt zone ref).Value.Transform
    match tryTransformInput before args with
    | Error message -> fail message
    | Ok after ->
    if after = before then okOutcome [ "changed", jbool false; "persisted", jbool false; "transform", transformJson after ] else
    do Undo.commitDistinct shared &state (Command.Transform (state.ActiveZone, ref, before, after))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "transform", transformJson after ]

let private setEntityFlags (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    let flagsNode (f: EntityFlags) : JsonNode =
        jobj [ "enabled", jbool f.Enabled; "visible", jbool f.Visible; "selectable", jbool f.Selectable; "draggable", jbool f.Draggable ]
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref ->
    match tryEditableLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let before = Zone.captureFlags zone ref
    match tryBool args "enabled", tryBool args "visible", tryBool args "selectable", tryBool args "draggable" with
    | Error message, _, _, _ | _, Error message, _, _ | _, _, Error message, _ | _, _, _, Error message -> fail message
    | Ok enabled, Ok visible, Ok selectable, Ok draggable ->
    let after =
        { Enabled = defaultArg enabled before.Enabled
          Visible = defaultArg visible before.Visible
          Selectable = defaultArg selectable before.Selectable
          Draggable = defaultArg draggable before.Draggable }
    if after = before then okOutcome [ "changed", jbool false; "persisted", jbool false; "flags", flagsNode after ] else
    do Undo.commit shared &state (Command.EntityFlags (state.ActiveZone, ref, before, after))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "flags", flagsNode after ]

let private setActorPhysics (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Actor -> fail "set_actor_physics requires an actor ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let before = (Zone.captureActor zone ref).Physics
    match tryActorPhysics before args with
    | Error message -> fail message
    | Ok after ->
    if after = before then okOutcome [ "changed", jbool false; "persisted", jbool false; "physics", actorPhysicsJson after ] else
    do Selection.updateActorPhysicsRef shared &state ref (fun _ -> after)
    okOutcome [ "changed", jbool true; "persisted", jbool false; "physics", actorPhysicsJson after ]

let private setPartMotion (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    let requiredVec name =
        match rawProp name args with
        | Some v -> tryVec3 name v
        | None -> Error (sprintf "'%s' is required" name)
    let requiredFloat name =
        match tryFloat args name with
        | Ok (Some v) -> Ok v
        | Ok None -> Error (sprintf "'%s' is required" name)
        | Error message -> Error message
    let parseDefinition () =
        match getString args "kind" with
        | Error message -> Error message
        | Ok kind ->
        match kind.Trim() with
        | "None" -> Ok None
        | "Slide" ->
            match requiredVec "offset" with
            | Error message -> Error message
            | Ok offset ->
            let definition = Entity.Slide offset
            match PartMotion.validate definition with
            | Error reason -> Error reason
            | Ok () -> Ok (Some definition)
        | "Swing" ->
            match requiredVec "axis", requiredFloat "degrees" with
            | Error message, _ | _, Error message -> Error message
            | Ok axis, Ok degrees ->
            let definition = Entity.Swing(axis, degrees)
            match PartMotion.validate definition with
            | Error reason -> Error reason
            | Ok () -> Ok (Some definition)
        | other -> Error (sprintf "unknown motion kind '%s'" other)
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Part -> fail "set_part_motion requires a part ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    match parseDefinition () with
    | Error message -> fail message
    | Ok definition ->
    match Selection.setPartMotion shared &state ref definition with
    | Error message -> fail message
    | Ok changed ->
    match entityJson zone ref with
    | Error message -> fail message
    | Ok entity -> okOutcome [ "changed", jbool changed; "persisted", jbool false; "entity", entity ]

let private setTrigger (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Trigger -> fail "set_trigger requires a trigger ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let before = Zone.captureTrigger zone ref
    match tryFloat args "radius", tryFloat args "height", tryString args "prompt" with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok radius, Ok height, Ok prompt ->
    let after =
        { before with
            Radius = defaultArg radius before.Radius
            Height = defaultArg height before.Height
            Prompt = defaultArg prompt before.Prompt }
    if after = before then okOutcome [ "changed", jbool false; "persisted", jbool false; "trigger", triggerJson ref after ] else
    do Selection.updateTriggerRef shared &state ref (fun _ -> after)
    okOutcome [ "changed", jbool true; "persisted", jbool false; "trigger", triggerJson ref after ]

let private linkWaypoint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone" with
    | Error message -> fail message
    | Ok zoneName ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Waypoint -> fail "link_waypoint requires a waypoint ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    let nextResult =
        match rawProp "next" args with
        | None -> Error "'next' is required (a waypoint ref or null)"
        | Some el when el.ValueKind = JsonValueKind.Null -> Ok None
        | Some el when el.ValueKind = JsonValueKind.String ->
            match tryParseRef (el.GetString()) with
            | Ok target when target.Kind = EntityKind.Waypoint ->
                match tryLiveRef zone target with
                | Ok _ -> Ok (Some target)
                | Error message -> Error message
            | Ok _ -> Error "the waypoint chain target must be a waypoint"
            | Error message -> Error message
        | Some _ -> Error "'next' must be a waypoint ref or null"
    match nextResult with
    | Error message -> fail message
    | Ok next ->
    let before = Zone.waypointNext zone ref
    do Selection.linkRef shared &state ref next
    okOutcome [ "changed", jbool (before <> next); "persisted", jbool false; "next", match next with Some r -> jstr (refString r) | None -> jnull ]

let private setPlayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", rawProp "ref" args with
    | Error message, _ -> fail message
    | _, None -> fail "'ref' is required (an actor ref or null)"
    | Ok zoneName, Some refEl ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    if refEl.ValueKind = JsonValueKind.Null then
        let before = zone.Player
        if before = ValueNone then okOutcome [ "changed", jbool false; "persisted", jbool false; "player", jnull ] else
        do Undo.commit shared &state (Command.SetPlayer (state.ActiveZone, before, ValueNone))
        okOutcome [ "changed", jbool true; "persisted", jbool false; "player", jnull ]
    elif refEl.ValueKind = JsonValueKind.String then
        match tryParseRef (refEl.GetString()) with
        | Error message -> fail message
        | Ok ref when ref.Kind <> EntityKind.Actor -> fail "set_player requires an actor ref or null"
        | Ok ref ->
        match tryLiveRef zone ref with
        | Error message -> fail message
        | Ok ref ->
        let before = zone.Player
        do Selection.setPlayer shared &state ref
        okOutcome [ "changed", jbool (zone.Player <> before); "persisted", jbool false; "player", jstr (refString ref) ]
    else fail "'ref' must be an actor ref or null"

// ── cue and advents ──

let private tryTriggerEvent (args: JsonElement) : Result<TriggerEvent, string> =
    let accepted = "enter, exit, or interact"
    match tryString args "event" with
    | Error message -> Error message
    | Ok None -> Error (sprintf "'event' is required (%s)" accepted)
    | Ok (Some value) ->
    match value with
    | "enter" -> Ok Enter
    | "exit" -> Ok Exit
    | "interact" -> Ok Interact
    | other -> Error (sprintf "'event' must be one of %s (got '%s')" accepted other)

let private getCue (state: GameplayState.GameplayState) (args: JsonElement) : Outcome =
    match tryString args "zone", tryString args "ref" with
    | Error message, _ | _, Error message -> fail message
    | Ok zoneName, Ok refText ->
    match zoneName, refText with
    | None, None ->
        okOutcome [
            "cue", jstr (Project.encodeCue state.Cue)
            "executing", jbool (CueTree.executing state.Cue)
        ]
    | Some zoneName, Some refText ->
        match requirePresentZone state zoneName with
        | Error message -> fail message
        | Ok zone ->
        match tryParseRef refText with
        | Error message -> fail message
        | Ok ref when ref.Kind <> EntityKind.Trigger -> fail "get_cue with a ref requires a trigger"
        | Ok ref ->
        match tryTriggerEvent args with
        | Error message -> fail message
        | Ok event ->
        if not (zone.Triggers.IsAlive(handleOf ref)) then fail (sprintf "trigger '%s' is not live in zone '%s'" (refString ref) zoneName) else
        let trigger = Zone.captureTrigger zone ref
        let cue = cueForEvent event trigger.Cues
        okOutcome [
            "cue", jstr (Project.encodeCue cue)
            "executing", jbool (CueTree.executing cue)
        ]
    | _ -> fail "get_cue takes either no arguments (screen cue) or both 'zone' and 'ref' (trigger cue)"

let private setCue (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "cue" with
    | Error message -> fail message
    | Ok cueText ->
    match Project.tryDecodeCue cueText with
    | Error message -> fail (sprintf "invalid cue: %s" message)
    | Ok cue ->
    if CueTree.executing cue then fail "a cue containing run-state operations cannot be authored" else
    let before = state.Cue
    do Undo.commit shared &state (Command.SetCue (before, cue))
    okOutcome [ "changed", jbool true; "persisted", jbool false; "executing", jbool false ]

let private setTriggerCue (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "zone", getString args "cue", tryTriggerEvent args with
    | Error message, _, _ | _, Error message, _ | _, _, Error message -> fail message
    | Ok zoneName, Ok cueText, Ok event ->
    match requireActiveZone state zoneName with
    | Error message -> fail message
    | Ok zone ->
    match parseRef args with
    | Error message -> fail message
    | Ok ref when ref.Kind <> EntityKind.Trigger -> fail "set_trigger_cue requires a trigger ref"
    | Ok ref ->
    match tryLiveRef zone ref with
    | Error message -> fail message
    | Ok ref ->
    match Project.tryDecodeCue cueText with
    | Error message -> fail (sprintf "invalid cue: %s" message)
    | Ok cue ->
    if CueTree.executing cue then fail "a cue containing run-state operations cannot be authored" else
    let before = cueForEvent event (Zone.captureTrigger zone ref).Cues
    if before = cue then okOutcome [ "changed", jbool false; "persisted", jbool false; "ref", jstr (refString ref) ] else
    do Selection.updateTriggerRef shared &state ref (fun t -> { t with Cues = withEventCue event cue t.Cues })
    okOutcome [ "changed", jbool true; "persisted", jbool false; "ref", jstr (refString ref) ]

let private listAdvents (shared: SharedState.SharedState) (_: JsonElement) : Outcome =
    okOutcome [ "advents", jarr (OSet.toSeq shared.Advents |> List.ofSeq |> List.sort |> List.map jstr) ]

let private addAdvent (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = raw.Trim()
    if name = "" then fail "advent name must not be blank" else
    if OSet.contains name shared.Advents then fail (sprintf "advent '%s' is already present" name) else
    do AdventPanel.commit shared &state (OSet.add name shared.Advents)
    okOutcome [ "changed", jbool true; "persisted", jbool false; "name", jstr name ]

let private removeAdvent (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = raw.Trim()
    if not (OSet.contains name shared.Advents) then fail (sprintf "advent '%s' is not present" name) else
    do AdventPanel.commit shared &state (OSet.remove name shared.Advents)
    okOutcome [ "changed", jbool true; "persisted", jbool false; "name", jstr name ]

// ── scenarios ──

let private scenarioSummary (name: string) (contents: ScenarioRegistry.ScenarioContents option) : JsonNode =
    match contents with
    | Some c ->
        jobj [
            "name", jstr name
            "registered", jbool true
            "zoneCount", jint c.Zones.Count
            "cueExecuting", jbool (CueTree.executing c.Cue)
        ]
    | None ->
        jobj [ "name", jstr name; "registered", jbool false; "zoneCount", jint 0 ]

let private listScenarios (state: GameplayState.GameplayState) (_: JsonElement) : Outcome =
    let scenarios =
        ScenarioRegistry.names state.Scenarios
        |> List.map (fun name -> scenarioSummary name (ScenarioRegistry.tryContents name state.Scenarios))
        |> jarr
    okOutcome [ "scenarios", scenarios ]

let private getScenario (state: GameplayState.GameplayState) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    if name = "" then fail "scenario name must not be blank" else
    if not (ScenarioRegistry.exists name state.Scenarios) then fail (sprintf "scenario '%s' does not exist" name) else
    match ScenarioRegistry.tryContents name state.Scenarios with
    | Some contents ->
        okOutcome [ "name", jstr name; "registered", jbool true; "contents", jstr (Project.encodeContents contents) ]
    | None ->
        okOutcome [ "name", jstr name; "registered", jbool false ]

let private addScenario (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    if not (ScenarioRegistry.canAdd name state.Scenarios) then
        fail (if name = "" then "scenario name must not be blank" else sprintf "scenario '%s' already exists" name)
    else
    do ScenarioPanel.commit shared &state (ScenarioRegistry.add name state.Scenarios)
    okOutcome [ "changed", jbool true; "persisted", jbool true; "name", jstr name ]

let private clearScenario (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    match ScenarioRegistry.tryContents name state.Scenarios with
    | None ->
        if ScenarioRegistry.exists name state.Scenarios then fail (sprintf "scenario '%s' is not registered" name)
        else fail (sprintf "scenario '%s' does not exist" name)
    | Some _ ->
    do ScenarioPanel.commit shared &state (ScenarioRegistry.setContents name None state.Scenarios)
    okOutcome [ "changed", jbool true; "persisted", jbool true; "name", jstr name ]

let private deleteScenario (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    if not (ScenarioRegistry.exists name state.Scenarios) then fail (sprintf "scenario '%s' does not exist" name) else
    do ScenarioPanel.commit shared &state (ScenarioRegistry.remove name state.Scenarios)
    okOutcome [ "changed", jbool true; "persisted", jbool true; "name", jstr name ]

let private registerScenario (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    if not (ScenarioRegistry.exists name state.Scenarios) then fail (sprintf "scenario '%s' does not exist; add it first" name) else
    if not (ScenarioPanel.canFile state.Cue) then fail "the screen cue is still running; finish or replace it before registering" else
    match ScenarioPanel.tryRegisterContents state with
    | Error reason -> fail (sprintf "scenario registration refused: %s" reason)
    | Ok contents ->
    do ScenarioPanel.commit shared &state (ScenarioRegistry.setContents name (Some contents) state.Scenarios)
    okOutcome [ "changed", jbool true; "persisted", jbool true; "name", jstr name; "zoneCount", jint contents.Zones.Count ]

let private forkScenario (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name" with
    | Error message -> fail message
    | Ok raw ->
    let name = ScenarioRegistry.normalise raw
    match ScenarioRegistry.tryContents name state.Scenarios with
    | None ->
        if ScenarioRegistry.exists name state.Scenarios then fail (sprintf "scenario '%s' is not registered" name)
        else fail (sprintf "scenario '%s' does not exist" name)
    | Some contents ->
    if not (ScenarioFork.fitsScene state.Zones contents) then
        fail (sprintf "scenario '%s' could not be forked (a target zone may lack room)" name)
    else
    let before = List.length state.Editor.Undo.Applied
    do ScenarioPanel.fork shared &state name
    if List.length state.Editor.Undo.Applied = before then
        fail (sprintf "scenario '%s' could not be forked (a target zone may lack room)" name)
    else
    okOutcome [ "changed", jbool true; "persisted", jbool false; "name", jstr name ]

let private containsExecutingCue (contents: ScenarioRegistry.ScenarioContents) : bool =
    let triggerExecuting (t: TriggerState) : bool =
        CueTree.executing t.Cues.Enter || CueTree.executing t.Cues.Exit || CueTree.executing t.Cues.Interact
    CueTree.executing contents.Cue
    || contents.Zones |> Map.exists (fun _ zone -> zone.Triggers |> Array.exists triggerExecuting)

let private setScenarioContents (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (args: JsonElement) : Outcome =
    match getString args "name", getString args "contents" with
    | Error message, _ | _, Error message -> fail message
    | Ok raw, Ok contentsText ->
    let name = ScenarioRegistry.normalise raw
    if name = "" then fail "scenario name must not be blank" else
    match Project.tryDecodeContents contentsText with
    | Error message -> fail (sprintf "invalid scenario contents: %s" message)
    | Ok contents when containsExecutingCue contents -> fail "scenario contents cannot contain a run-state cue"
    | Ok contents ->
    match ScenarioPanel.validateScenarioContents shared state name contents with
    | Error reason -> fail (sprintf "invalid scenario contents: %s" reason)
    | Ok () ->
    do ScenarioPanel.commit shared &state (ScenarioRegistry.setContents name (Some contents) state.Scenarios)
    okOutcome [ "changed", jbool true; "persisted", jbool true; "name", jstr name; "zoneCount", jint contents.Zones.Count ]

// ── assets and diagnostics ──

let private actorCatalogueEntry (a: ActorAsset.ActorAsset) : JsonNode =
    let clips = a.Model.Model.Anims |> Array.map (fun anim -> anim.Name) |> Array.toList |> List.map jstr
    let morphs, manual =
        match a.Morphs with
        | Some m ->
            let all = m.Names |> Array.toList |> List.map jstr
            let manualNames = m.Names |> Array.skip m.AutomaticCount |> Array.toList |> List.map jstr
            all, manualNames
        | None -> [], []
    let portraits =
        match a.Portraits with
        | Some _ -> Dialogue.emotions |> List.map (Dialogue.emotionName >> jstr)
        | None -> []
    jobj [
        "id", jstr a.Id
        "name", jstr a.Name
        "clips", jarr clips
        "morphs", jarr morphs
        "manualMorphs", jarr manual
        "portraits", jarr portraits
    ]

let private namedAsset (id: string) (name: string) : JsonNode =
    jobj [ "id", jstr id; "name", jstr name ]

let private assetsJson (assets: Assets.AssetManager) : JsonNode =
    let actors =
        assets.Actors.Values |> Seq.sortBy (fun a -> a.Id) |> Seq.map actorCatalogueEntry |> jarr
    let environments =
        assets.Environments.Values |> Seq.sortBy (fun a -> a.Id) |> Seq.map (fun a -> namedAsset a.Id a.Name) |> jarr
    let props =
        assets.Props.Values |> Seq.sortBy (fun a -> a.Id) |> Seq.map (fun a -> namedAsset a.Id a.Name) |> jarr
    let music = Assets.musicNames assets |> List.map (fun id -> namedAsset id assets.AudioAssets.[id].Name) |> jarr
    let sounds = Assets.soundAssets assets |> List.map (fun a -> namedAsset a.Id a.Name) |> jarr
    jobj [ "actors", actors; "environments", environments; "props", props; "music", music; "sounds", sounds ]

let private listAssets (shared: SharedState.SharedState) (_: JsonElement) : Outcome =
    okOutcome [ "assets", assetsJson shared.Assets ]

let private getAsset (shared: SharedState.SharedState) (args: JsonElement) : Outcome =
    match getString args "kind", getString args "id" with
    | Error message, _ | _, Error message -> fail message
    | Ok kind, Ok id ->
    let entry =
        match kind with
        | "actor" ->
            match shared.Assets.Actors.TryGetValue id with
            | true, a -> Ok (actorCatalogueEntry a)
            | false, _ -> Error (sprintf "unknown actor asset '%s'" id)
        | "environment" ->
            match shared.Assets.Environments.TryGetValue id with
            | true, a -> Ok (namedAsset a.Id a.Name)
            | false, _ -> Error (sprintf "unknown environment asset '%s'" id)
        | "prop" ->
            match shared.Assets.Props.TryGetValue id with
            | true, a -> Ok (namedAsset a.Id a.Name)
            | false, _ -> Error (sprintf "unknown prop asset '%s'" id)
        | "music" ->
            if List.contains id (Assets.musicNames shared.Assets) then Ok (namedAsset id shared.Assets.AudioAssets.[id].Name)
            else Error (sprintf "unknown music asset '%s'" id)
        | "sound" ->
            match Assets.soundAssets shared.Assets |> List.tryFind (fun a -> a.Id = id) with
            | Some a -> Ok (namedAsset a.Id a.Name)
            | None -> Error (sprintf "unknown sound asset '%s'" id)
        | _ -> Error (sprintf "unknown asset kind '%s'" kind)
    match entry with
    | Error message -> fail message
    | Ok node -> okOutcome [ "asset", node ]

let cueReference : string =
    """Cue reference — Sugoi s-syntax (Prime symbolic expressions)

Control flow:
  Fin                                         nothing left to run
  [Sequence <current> <rest...>]              run current, then the queued cues
  [Parallel <left> <right>]                   run both branches
  [Fork <inner>]                              run inner beside the rest
  [Loop Always <body>] / [Loop [Times n] <body>] / [Loop [Until "advent"] <body>]
  [If "advent" <thenCue> <elseCue>]

Timing, presentation and screen:
  [Wait seconds] [FadeOut duration] [FadeIn duration]
  [Exposit "text" <kind>] [ExpositWith "text" <kind> <endings> <timeout>] [ExpositWait "text" <kind> <endings> <timeout>]
  [CloseExposition] [Print "text"]
  [PlaySound "soundId"]

Zones and narrative:
  [SetZone "zone"] [RemoveZone "zone"]
  [AddAdvent "name"] [RemoveAdvent "name"] [Await "name"]
  [ForkScenario "scenario"]

Actors (all actor ops name their place, actor, and arguments):
  [AddActor "zone" "actorName" "assetId" "waypoint"] [RemoveActor "zone" "actorName"]
  [Animate "zone" "actor" "clip" weight duration]
  [CrossFadeAnimation "zone" "actor" "fromClip" "toClip" weight duration]
  [Morph "zone" "actor" "morph" weight duration]
  [CrossFadeMorph "zone" "actor" "fromMorph" "toMorph" weight duration]
  [MoveActor "actor" "waypointChain" speed "movingClip" "idleClip"]
  [RotateActor "actor" "waypoint" duration]
  [EnablePlayer "zone" "actor"] [DisablePlayer "zone" "actor"]
  [EnableTrigger "zone" "trigger"] [DisableTrigger "zone" "trigger"]

Camera:
  [SetCamera "zone" "waypoint"] [FlyCamera "zone" "waypointChain" speed]

Music (music is global, no place):
  [AddMusic "song"] [RemoveMusic "song"] [PlayMusic "song"] [StopMusic "song"] [PlayBed] [StopBed]
  [SetMusicLevel "song" level duration] [SetMusicMaster level duration]
  [CrossFadeMusic "fromSong" "toSong" duration]

Part motion (definitions live on the environment layer; cues carry no geometry):
  [OpenPart "zone" "layer" "part" duration]
  [ClosePart "zone" "layer" "part" duration]
  [SetPartOpenness "zone" "layer" "part" openness duration]

Run-state forms (produced while a cue runs, never authored; rejected by set_cue/set_trigger_cue):
  WaitState, FadeOutState, FadeInState, ExpositWaitState, BlendState, MoveActorState,
  RotateActorState, FlyCameraState, AwaitState,
  MusicLevelState, MusicMasterState, CrossFadeMusicState, PartMotionState

Cue values use the same symbolic encoding as project.manifest. Valid authored cues contain no run-state
operations; read them with get_cue and pass the text to set_cue/set_trigger_cue.

Trigger cues: get_cue/set_trigger_cue with a trigger ref require 'event' = "enter" | "exit" | "interact"."""

let private getCueReference (_: JsonElement) : Outcome =
    okOutcome [ "text", jstr cueReference ]

// ── resources ──

let resources : ResourceDef list =
    [ { Uri = "sugoi://state"; Name = "Editor state"; Description = "Screen/mode, active zone, selection, fade, advents, dialogue and cue summary"; MimeType = "application/json" }
      { Uri = "sugoi://project"; Name = "Project library"; Description = "The current scenario library as project.manifest s-syntax"; MimeType = "text/plain" }
      { Uri = "sugoi://assets"; Name = "Asset catalogue"; Description = "Discovered actors, environments, props, music and sounds"; MimeType = "application/json" }
      { Uri = "sugoi://diagnostics"; Name = "Diagnostics"; Description = "Recent non-fatal reports and total count"; MimeType = "application/json" }
      { Uri = "sugoi://cue-reference"; Name = "Cue reference"; Description = "Cue vocabulary and s-syntax argument shapes"; MimeType = "text/plain" } ]

let private readResourceImpl (shared: SharedState.SharedState) (state: GameplayState.GameplayState) (uri: string) : Outcome =
    match uri with
    | "sugoi://state" -> okOutcome [ "state", stateJson shared state ]
    | "sugoi://project" -> { Json = Project.encodeWith state.Textures state.Shaders state.DefaultActorShader state.Scenarios; IsError = false }
    | "sugoi://assets" -> okOutcome [ "assets", assetsJson shared.Assets ]
    | "sugoi://diagnostics" -> getDiagnostics (JsonDocument.Parse("{}").RootElement)
    | "sugoi://cue-reference" -> { Json = cueReference; IsError = false }
    | _ -> errorOutcome (sprintf "unknown resource '%s'" uri)

// ── tool catalog ──

let private sString = jobj [ "type", jstr "string" ] : JsonNode
let private sNullableString = jobj [ "type", jarr [ jstr "string"; jstr "null" ] ] : JsonNode
let private sNumber = jobj [ "type", jstr "number" ] : JsonNode
let private sInt = jobj [ "type", jstr "integer" ] : JsonNode
let private sBool = jobj [ "type", jstr "boolean" ] : JsonNode
let private sObject = jobj [ "type", jstr "object" ] : JsonNode

let private schema (properties: (string * JsonNode) list) (required: string list) : string =
    let props = JsonObject()
    for (k, v) in properties do props.[k] <- v.DeepClone()
    let o = JsonObject()
    o.["type"] <- jstr "object"
    o.["properties"] <- props
    o.["required"] <- jarr (required |> List.map jstr)
    o.ToJsonString()

let private tool name description properties required : ToolDef =
    { Name = name; Description = description; InputSchema = schema properties required }

let tools : ToolDef list =
    [ tool "get_state" "Read the live editor state summary" [] []
      tool "get_diagnostics" "Read recent non-fatal diagnostics and the total count" [] []
      tool "get_history" "Read undo/redo step labels" [] []
      tool "undo" "Undo one step on the shared history" [] []
      tool "redo" "Redo one step on the shared history" [] []
      tool "list_assets" "List discovered actors, environments, props, music and sounds" [] []
      tool "get_asset" "Read one asset catalogue entry" [ "kind", sString; "id", sString ] [ "kind"; "id" ]
      tool "get_cue_reference" "Describe the cue vocabulary and s-syntax argument shapes" [] []
      tool "list_zones" "List present zones with counts and active flag" [] []
      tool "get_zone" "Read a zone's staging and entities" [ "zone", sString ] [ "zone" ]
      tool "add_zone" "Add and activate an empty zone" [ "name", sString ] [ "name" ]
      tool "switch_zone" "Switch the active zone" [ "zone", sString ] [ "zone" ]
      tool "delete_zone" "Delete an inactive zone" [ "zone", sString ] [ "zone" ]
      tool "set_zone_environment" "Stage an environment in the active zone" [ "zone", sString; "assetId", sString ] [ "zone"; "assetId" ]
      tool "set_zone_light" "Edit the active zone's sun settings" [ "zone", sString; "pitch", sNumber; "yaw", sNumber; "color", sObject; "ambient", sNumber ] [ "zone" ]
      tool "set_zone_skydome" "Edit the active zone's sky settings" [ "zone", sString; "enabled", sBool; "mode", sString; "panorama", sNullableString; "zenith", sObject; "horizon", sObject; "rotation", sNumber; "brightness", sNumber ] [ "zone" ]
      tool "set_layer_settings" "Edit a layer's visibility, collision and streaming settings" [ "zone", sString; "layerId", sInt; "visible", sBool; "collision", sBool; "streaming", sObject ] [ "zone"; "layerId" ]
      tool "rename_layer" "Rename a layer in the active zone" [ "zone", sString; "layerId", sInt; "name", sString ] [ "zone"; "layerId"; "name" ]
      tool "set_layer_placement" "Edit a layer's position, rotation and/or scale" [ "zone", sString; "layerId", sInt; "position", sObject; "rotation", sObject; "scale", sObject ] [ "zone"; "layerId" ]
      tool "make_layer_editable" "Make a linked layer editable" [ "zone", sString; "layerId", sInt ] [ "zone"; "layerId" ]
      tool "reset_layer" "Reset an editable layer to its source layout" [ "zone", sString; "layerId", sInt ] [ "zone"; "layerId" ]
      tool "remove_layer" "Remove a layer from the active zone" [ "zone", sString; "layerId", sInt ] [ "zone"; "layerId" ]
      tool "list_entities" "List entities in a present zone" [ "zone", sString; "kind", sString; "name", sString ] [ "zone" ]
      tool "get_entity" "Read one entity by ref or name lookup" [ "zone", sString; "ref", sString; "kind", sString; "name", sString ] [ "zone" ]
      tool "spawn_actor" "Spawn a kinematic actor in the active zone" [ "zone", sString; "assetId", sString; "name", sString; "transform", sObject; "shader", sString ] [ "zone"; "assetId" ]
      tool "spawn_prop" "Spawn a prop in the active zone" [ "zone", sString; "assetId", sString; "name", sString; "transform", sObject ] [ "zone"; "assetId" ]
      tool "spawn_waypoint" "Spawn a waypoint in the active zone" [ "zone", sString; "name", sString; "transform", sObject ] [ "zone" ]
      tool "spawn_trigger" "Spawn a default trigger in the active zone" [ "zone", sString; "name", sString; "transform", sObject ] [ "zone" ]
      tool "delete_entity" "Delete an entity in the active zone" [ "zone", sString; "ref", sString ] [ "zone"; "ref" ]
      tool "duplicate_entity" "Duplicate an entity in the active zone" [ "zone", sString; "ref", sString; "name", sString ] [ "zone"; "ref" ]
      tool "rename_entity" "Rename an entity in the active zone" [ "zone", sString; "ref", sString; "name", sString ] [ "zone"; "ref"; "name" ]
      tool "set_transform" "Edit an entity's position, rotation and/or scale" [ "zone", sString; "ref", sString; "position", sObject; "rotation", sObject; "scale", sObject ] [ "zone"; "ref" ]
      tool "set_entity_flags" "Edit an entity's enabled/visible/selectable/draggable flags" [ "zone", sString; "ref", sString; "enabled", sBool; "visible", sBool; "selectable", sBool; "draggable", sBool ] [ "zone"; "ref" ]
      tool "set_actor_physics" "Edit an actor's authored physics" [ "zone", sString; "ref", sString; "mobility", sString; "mass", sNumber; "friction", sNumber; "restitution", sNumber; "gravityFactor", sNumber ] [ "zone"; "ref" ]
      tool "set_actor_shader" "Assign a compatible project shader to an actor" [ "zone", sString; "ref", sString; "shader", sString ] [ "zone"; "ref"; "shader" ]
      tool "list_actor_shaders" "List actor-compatible shader definitions and the current default" [] []
      tool "set_part_motion" "Author or clear an environment part's motion definition" [ "zone", sString; "ref", sString; "kind", sString; "offset", sObject; "axis", sObject; "degrees", sNumber ] [ "zone"; "ref"; "kind" ]
      tool "set_trigger" "Edit a trigger's shape and prompt" [ "zone", sString; "ref", sString; "radius", sNumber; "height", sNumber; "prompt", sString ] [ "zone"; "ref" ]
      tool "link_waypoint" "Set or clear a waypoint chain link" [ "zone", sString; "ref", sString; "next", sNullableString ] [ "zone"; "ref" ]
      tool "set_player" "Set or clear the active zone's player actor" [ "zone", sString; "ref", sNullableString ] [ "zone" ]
      tool "get_cue" "Read the screen cue or one event cue of a trigger" [ "zone", sString; "ref", sString; "event", sString ] []
      tool "set_cue" "Replace the screen cue with an authored s-syntax cue" [ "cue", sString ] [ "cue" ]
      tool "set_trigger_cue" "Set one event cue of a trigger" [ "zone", sString; "ref", sString; "event", sString; "cue", sString ] [ "zone"; "ref"; "event"; "cue" ]
      tool "list_advents" "List adventure flags" [] []
      tool "add_advent" "Add an adventure flag" [ "name", sString ] [ "name" ]
      tool "remove_advent" "Remove an adventure flag" [ "name", sString ] [ "name" ]
      tool "list_scenarios" "List scenarios in authored order" [] []
      tool "get_scenario" "Read one scenario's bare contents in s-syntax" [ "name", sString ] [ "name" ]
      tool "add_scenario" "Add a named scenario" [ "name", sString ] [ "name" ]
      tool "clear_scenario" "Clear a registered scenario's contents" [ "name", sString ] [ "name" ]
      tool "delete_scenario" "Delete a scenario" [ "name", sString ] [ "name" ]
      tool "register_scenario" "Capture the present scene under an existing scenario name" [ "name", sString ] [ "name" ]
      tool "fork_scenario" "Fork a registered scenario into the live scene" [ "name", sString ] [ "name" ]
      tool "set_scenario_contents" "Install whole scenario contents from s-syntax" [ "name", sString; "contents", sString ] [ "name"; "contents" ]
    ]

// ── dispatch ──

let invoke (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (rawArgs: string) : Outcome =
    match parseArgs rawArgs with
    | Error message -> errorOutcome message
    | Ok document ->
    try
        let args = document.RootElement
        let paintBlocked = state.Editor.PaintStroke.IsSome && (name = "undo" || name = "redo" || name = "register_scenario")
        if paintBlocked then
            errorOutcome (sprintf "'%s' is refused while a paint stroke is active" name)
        else
        if state.Editor.PaintStroke.IsSome && not (name.StartsWith("get_") || name.StartsWith("list_")) then
            PaintTool.cancelStroke &state
        match name with
        | "get_state" -> getState shared state args
        | "get_diagnostics" -> getDiagnostics args
        | "get_history" -> getHistory state args
        | "undo" -> undo shared &state args
        | "redo" -> redo shared &state args
        | "list_assets" -> listAssets shared args
        | "get_asset" -> getAsset shared args
        | "get_cue_reference" -> getCueReference args
        | "list_zones" -> listZones state args
        | "get_zone" -> getZone state args
        | "add_zone" -> addZone shared &state args
        | "switch_zone" -> switchZone shared &state args
        | "delete_zone" -> deleteZone shared &state args
        | "set_zone_environment" -> setZoneEnvironment shared &state args
        | "set_zone_light" -> setZoneLight shared &state args
        | "set_zone_skydome" -> setZoneSkydome shared &state args
        | "set_layer_settings" -> setLayerSettings shared &state args
        | "rename_layer" -> renameLayer shared &state args
        | "set_layer_placement" -> setLayerPlacement shared &state args
        | "make_layer_editable" -> makeLayerEditable shared &state args
        | "reset_layer" -> resetLayer shared &state args
        | "remove_layer" -> removeLayer shared &state args
        | "list_entities" -> listEntities state args
        | "get_entity" -> getEntity state args
        | "spawn_actor" -> spawnActor shared &state args
        | "spawn_prop" -> spawnProp shared &state args
        | "spawn_waypoint" -> spawnWaypoint shared &state args
        | "spawn_trigger" -> spawnTrigger shared &state args
        | "delete_entity" -> deleteEntity shared &state args
        | "duplicate_entity" -> duplicateEntity shared &state args
        | "rename_entity" -> renameEntity shared &state args
        | "set_transform" -> setTransform shared &state args
        | "set_entity_flags" -> setEntityFlags shared &state args
        | "set_actor_physics" -> setActorPhysics shared &state args
        | "set_actor_shader" -> setActorShader shared &state args
        | "list_actor_shaders" -> listActorShaders state args
        | "set_part_motion" -> setPartMotion shared &state args
        | "set_trigger" -> setTrigger shared &state args
        | "link_waypoint" -> linkWaypoint shared &state args
        | "set_player" -> setPlayer shared &state args
        | "get_cue" -> getCue state args
        | "set_cue" -> setCue shared &state args
        | "set_trigger_cue" -> setTriggerCue shared &state args
        | "list_advents" -> listAdvents shared args
        | "add_advent" -> addAdvent shared &state args
        | "remove_advent" -> removeAdvent shared &state args
        | "list_scenarios" -> listScenarios state args
        | "get_scenario" -> getScenario state args
        | "add_scenario" -> addScenario shared &state args
        | "clear_scenario" -> clearScenario shared &state args
        | "delete_scenario" -> deleteScenario shared &state args
        | "register_scenario" -> registerScenario shared &state args
        | "fork_scenario" -> forkScenario shared &state args
        | "set_scenario_contents" -> setScenarioContents shared &state args
        | _ -> errorOutcome (sprintf "unknown tool '%s'" name)
    finally
        do document.Dispose()

let readResource (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (uri: string) : Outcome =
    let stateCopy = state
    readResourceImpl shared stateCopy uri
