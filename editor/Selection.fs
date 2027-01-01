module Selection

// Selection edits shared by the Outliner (inline Del/Dup per row, plus the
// selection-based buttons) and the editor keyboard shortcuts (Del / Ctrl+D).
// The `*Ref` variants act on a specific entity, for the inline row buttons.

open Entity
open Command

/// Whether a part operation is permitted: its owning layer is editable and wanted. Quiet — no
/// diagnostic — for per-frame gesture paths, which must not report repeatedly (spec 114 FR-004/FR-005; spec 117 FR-007; spec 118).
let partEditAllowedQuiet (zone: Zone.Zone) (ref: EntityRef) : bool =
    if ref.Kind <> EntityKind.Part then true else
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> false
    | ValueSome layer -> layer.Link = Editable && layer.Wanted

/// Refuse a part operation when its owning layer is linked or not wanted (spec 114 FR-004/FR-005; spec 117 FR-007; spec 118).
let partEditAllowed (zone: Zone.Zone) (ref: EntityRef) : bool =
    if ref.Kind <> EntityKind.Part then true else
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> false
    | ValueSome layer when layer.Link <> Editable ->
        do Diagnostics.reportf "part edit refused: layer '%s' is linked; make it editable first" layer.Name
        false
    | ValueSome layer when not layer.Wanted ->
        do Diagnostics.reportf "part edit refused: layer '%s' is unloaded; load it first" layer.Name
        false
    | ValueSome _ -> true

// Delete a specific entity, recording it by kind so undo restores it in full. Clears the
// selection only when it was the deleted entity; otherwise leaves selection/drag untouched.
let deleteRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    let zone = GameplayState.activeZone state
    let entity = Zone.tryEntityAt zone ref
    match entity with
    | None -> ()
    | Some _ when not (partEditAllowed zone ref) -> ()
    | Some _ ->

    // Every kind records its own record; there is no kind-agnostic payload left to fall
    // back to, so an unhandled kind cannot slip through quietly.
    let cmd =
        match ref.Kind with
        | EntityKind.Actor -> ActorDelete (state.ActiveZone, ref, Zone.captureActor zone ref, zone.Instance)
        | EntityKind.Prop -> PropDelete (state.ActiveZone, ref, Zone.captureProp zone ref)
        | EntityKind.Part ->
            let layer = Zone.tryLayerForPart zone ref
            match layer with
            | ValueNone -> invalidOp "deleteRef: the part's layer is not live"
            | ValueSome layer ->
                let part = Zone.capturePart zone ref
                let found = Surface.findPart layer.Settings.PartSurfaces part.Base.Name part.SubmeshIndex part.SubmeshCount
                let surface =
                    match found with
                    | ValueSome entry -> Some entry
                    | ValueNone -> None
                let paintEntry =
                    match EnvironmentLayer.partResolutionIn layer.Parts part.Base.Name part.SubmeshIndex part.SubmeshCount with
                    | EnvironmentLayer.Unique ->
                        match EnvironmentLayer.findPartPaint layer.Settings.PartPaints part.Base.Name part.SubmeshIndex part.SubmeshCount with
                        | ValueSome entry -> Some entry
                        | ValueNone -> None
                    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> None
                PartDelete (state.ActiveZone, ref, part, surface, paintEntry)
        | EntityKind.Waypoint -> WaypointDelete (state.ActiveZone, ref, Zone.captureWaypoint zone ref)
        | EntityKind.Trigger -> TriggerDelete (state.ActiveZone, ref, Zone.captureTrigger zone ref)
        | EntityKind.Environment -> invalidOp "deleteRef: the environment is not an addressable entity"
    // Through the state-level runner so undo/redo reverse it in one place.
    do Undo.commit shared &state cmd
    if state.Editor.Selection = Some ref then
        state.Editor <- { state.Editor with Selection = None; Drag = None }

// Delete the selected entity.
let delete (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match state.Editor.Selection with
    | None -> ()
    | Some ref ->
    do deleteRef shared &state ref

// Duplicate a specific entity and select the copy.
let duplicateRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    let entity = Zone.tryEntityAt (GameplayState.activeZone state) ref
    match entity with
    | None -> ()
    | Some e ->
    do Spawning.duplicate shared &state ref e

// Duplicate the selected entity.
let duplicate (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match state.Editor.Selection with
    | None -> ()
    | Some ref -> duplicateRef shared &state ref

// Which entity a finished text-field edit should rename, and to what. `owner` is the
// entity the edited text was typed for — not necessarily the current selection, which
// can change underneath an in-progress edit — and `finished` is the field's commit
// signal (submitted, or left after an edit). None means "commit nothing": nothing was
// being edited, the edit is not finished, or the text is empty. Whether the value
// actually changes is left to the caller. The Inspector uses this for both its text
// fields, the entity name and a trigger's prompt.
let renameTarget (owner: EntityRef option) (finished: bool) (text: string) : (EntityRef * string) option =
    match owner with
    | Some ref when finished ->
        let name = text.Trim()
        if name = "" then None else Some (ref, name)
    | _ -> None

// Rename a specific entity as one undoable step. No-op when the ref no longer resolves
// or the name is unchanged; an empty or whitespace-only name is refused (the inspector
// never commits one). Selection and drag are left alone: a rename is a label change,
// not a change of what is being edited.
let renameRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (name: string) : Result<bool, string> =
    let name = name.Trim()
    if name = "" then Error "renameRef: the name is empty" else

    let zone = GameplayState.activeZone state
    match Zone.tryEntityAt zone ref with
    | None -> Error (sprintf "rename refused: %A is not live" ref)
    | Some e when name = e.Name -> Ok false
    | Some _ when not (partEditAllowed zone ref) -> Error "rename refused: the target is not editable"
    | Some e ->
    match ref.Kind with
    | EntityKind.Part ->
        match Zone.tryLayerForPart zone ref with
        | ValueNone -> Error "rename refused: the part's layer is not loaded"
        | ValueSome layer when not (Zone.partNameAvailable layer name) ->
            Error (sprintf "rename refused: '%s' is already used by a live part, motion definition or surface assignment in layer '%s'" name layer.Name)
        | ValueSome _ ->
            let cmd = Rename (state.ActiveZone, ref, e.Name, name)
            do Undo.commit shared &state cmd
            Ok true
    | _ ->
        let cmd = Rename (state.ActiveZone, ref, e.Name, name)
        do Undo.commit shared &state cmd
        Ok true

// Author or clear a part's motion definition as one undoable step. Linked resident layers are allowed.
let setPartMotion (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (definition: PartMotionDefinition option) : Result<bool, string> =
    let fail (message: string) : Result<bool, string> =
        do Diagnostics.reportf "%s" message
        Error message
    let zone = GameplayState.activeZone state
    if ref.Kind <> EntityKind.Part then fail "setPartMotion: the ref is not a part" else
    match Zone.tryEntityAt zone ref with
    | None -> fail "setPartMotion: the part is not live"
    | Some part ->
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> fail "setPartMotion: the part's layer is not loaded"
    | ValueSome layer ->
    if layer.State <> Active then fail (sprintf "setPartMotion: layer '%s' is not resident" layer.Name) else
    if not (Zone.hasUniqueLivePartName zone ref) then
        fail (sprintf "setPartMotion: part name '%s' is ambiguous in layer '%s'" part.Name layer.Name) else
    match definition with
    | Some d ->
        match PartMotion.validate d with
        | Error reason -> fail (sprintf "setPartMotion: %s" reason)
        | Ok () ->
            let before = layer.PartMotions.TryFind part.Name
            if before = Some d then Ok false else
            let cmd = PartMotionSet(state.ActiveZone, layer.Id, part.Name, before, Some d)
            do Undo.commit shared &state cmd
            Ok true
    | None ->
        let before = layer.PartMotions.TryFind part.Name
        match before with
        | None -> Ok false
        | Some _ ->
            let cmd = PartMotionSet(state.ActiveZone, layer.Id, part.Name, before, None)
            do Undo.commit shared &state cmd
            Ok true

// Point a waypoint at another (`Some`), or end its chain (`None`), as one undoable
// step. No-op when it already points there. Selection and drag are left alone: the
// chain changes, not what is being edited.
let linkRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (next: EntityRef option) : unit =
    let zone = GameplayState.activeZone state
    let before = Zone.waypointNext zone ref
    if before = next then () else

    let cmd = Link (state.ActiveZone, ref, before, next)
    do Undo.commit shared &state cmd

// Apply `change` to a trigger's authored value as one undoable step, recorded against the
// ref the edit was made for (which is not always the selected one: a text field can outlive
// a selection change). No-op when the ref no longer resolves or the change is a no-op, so
// leaving a widget without editing it records nothing.
let updateTriggerRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (change: TriggerState -> TriggerState) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryTriggerAt zone ref with
    | ValueNone -> ()
    | ValueSome trigger ->
    let before = trigger.State
    let after = change before
    if after = before then () else

    let cmd = TriggerSet (state.ActiveZone, ref, before, after)
    do Undo.commit shared &state cmd

/// Definitions a static target may select: Standard, Window and Grass programs only.
let staticDefinitions (library: ShaderLibrary.ShaderLibrary) : ShaderLibrary.ShaderDefinition list =
    ShaderLibrary.definitions library
    |> List.filter (fun definition -> match definition.Program with Surface.Static _ -> true | Surface.Actor _ -> false)

/// Definitions an actor target or the project default may select: AnimeActor programs only.
let actorDefinitions (library: ShaderLibrary.ShaderLibrary) : ShaderLibrary.ShaderDefinition list =
    ShaderLibrary.definitions library
    |> List.filter (fun definition -> match definition.Program with Surface.Actor Surface.AnimeActor -> true | Surface.Static _ -> false)

let private trimActorReference (reference: Surface.ActorShaderReference option) : Surface.ActorShaderReference option =
    match reference with
    | Some (Surface.ActorShaderReference name) -> Some (Surface.ActorShaderReference (ShaderLibrary.trimName name))
    | None -> None

/// Assign or reassign one actor's named shader as one local undoable step.
let setActorShader (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (shader: Surface.ActorShaderReference option) : Result<bool, string> =
    let shader = trimActorReference shader
    let zone = GameplayState.activeZone state
    if ref.Kind <> EntityKind.Actor || not (Zone.isAlive zone ref) then Error "actor shader assignment requires a live actor" else
    match shader with
    | Some _ ->
        match ShaderLibrary.resolveActor state.Shaders shader with
        | Error reason -> Error reason
        | Ok _ ->
        let before = (Zone.captureActor zone ref).Shader
        if before = shader then Ok false else
        do Undo.commit shared &state (ActorShaderSet (state.ActiveZone, ref, before, shader, zone.Instance))
        Ok true
    | None ->
        let before = (Zone.captureActor zone ref).Shader
        if before = shader then Ok false else
        do Undo.commit shared &state (ActorShaderSet (state.ActiveZone, ref, before, shader, zone.Instance))
        Ok true

/// Set or clear the project default actor shader as one state-level undoable step.
let setDefaultActorShader (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (shader: Surface.ActorShaderReference option) : bool =
    let shader = trimActorReference shader
    match ShaderLibrary.validateDefaultActorShader state.Shaders shader with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok () when shader = state.DefaultActorShader -> true
    | Ok () ->
        do Undo.commit shared &state (SetDefaultActorShader (state.DefaultActorShader, shader))
        true

/// Preflight fallible layer-array and paint-texture replacements for a proposed shader/texture
/// library and assignment state so a failed preparation refuses the edit before commit.
let private livePaintPairs (state: GameplayState.GameplayState) : struct (string * string) array =
    PaintRequirements.collectPairs (state.Zones |> Seq.map (fun pair -> pair.Value))

let private dedupePairs (pairs: struct (string * string) seq) : struct (string * string) array =
    let seen = System.Collections.Generic.HashSet<struct (string * string)>()
    pairs |> Seq.filter (fun pair -> seen.Add pair) |> Seq.toArray

let private dedupePaints (paints: struct (string * SplatMap.Map) seq) : struct (string * SplatMap.Map) array =
    let seen = System.Collections.Generic.HashSet<string>()
    paints |> Seq.filter (fun (struct (key, _)) -> seen.Add key) |> Seq.toArray

/// One map-keyed paint command per entry that differs between two sparse paint sets.
let private changedPaintCommands (previous: SplatMap.PaintSet) (next: SplatMap.PaintSet) (make: SplatMap.PaintMapId -> SplatMap.Paint option -> SplatMap.Paint option -> Command) : Command list =
    let keys =
        Seq.append (previous |> Map.toSeq |> Seq.map fst) (next |> Map.toSeq |> Seq.map fst)
        |> Set.ofSeq
        |> Set.toList
    keys
    |> List.choose (fun mapId ->
        let before = Map.tryFind mapId previous
        let after = Map.tryFind mapId next
        if before = after then None else Some (make mapId before after))

let private preflightRaw (state: GameplayState.GameplayState) (textures: TextureLibrary.TextureLibrary) (shaders: ShaderLibrary.ShaderLibrary) (pairs: struct (string * string) array) (paints: struct (string * SplatMap.Map) array) : bool =
    match state.PaintStore with
    | None -> true
    | Some store ->
    match PaintStore.preflightLayeredWithPaints store shaders textures state.TextureStore pairs paints with
    | Ok () -> true
    | Error reasons ->
    for reason in reasons do Diagnostics.reportf "paint store: %s" reason
    false

let private requirementsFor (state: GameplayState.GameplayState) (library: ShaderLibrary.ShaderLibrary) (overrideZone: string option) (propAssignments: Map<EntityRef, Surface.Assignments>) (propPaints: Map<EntityRef, SplatMap.PaintSet>) (layerSettings: Map<uint32, LayerSettings>) : PaintRequirements.Requirements list =
    [ for KeyValue (zoneName, zone) in state.Zones do
        if Some zoneName = overrideZone then
            yield PaintRequirements.collectWith library propAssignments propPaints layerSettings zone
        else
            yield PaintRequirements.collectWithLibrary library zone ]

let private preflightRequirements (state: GameplayState.GameplayState) (textures: TextureLibrary.TextureLibrary) (shaders: ShaderLibrary.ShaderLibrary) (requirements: PaintRequirements.Requirements list) : bool =
    let pairs = requirements |> Seq.collect (fun r -> r.Pairs) |> dedupePairs
    let paints = requirements |> Seq.collect (fun r -> PaintRequirements.requiredPaintMaps r) |> dedupePaints
    preflightRaw state textures shaders pairs paints

let private preflightLayeredPairs (state: GameplayState.GameplayState) (textures: TextureLibrary.TextureLibrary) (shaders: ShaderLibrary.ShaderLibrary) (pairs: struct (string * string) array) : bool =
    let paints =
        state.Zones
        |> Seq.collect (fun pair -> PaintRequirements.collectWithLibrary state.Shaders pair.Value |> PaintRequirements.requiredPaintMaps)
        |> dedupePaints
    preflightRaw state textures shaders pairs paints

let private preflightLayered (state: GameplayState.GameplayState) (textures: TextureLibrary.TextureLibrary) (shaders: ShaderLibrary.ShaderLibrary) : bool =
    preflightRequirements state textures shaders (requirementsFor state shaders None Map.empty Map.empty Map.empty)

// ── role validation and retained-role planning helpers ──

let private propRoleTarget (zoneName: string) (prop: Prop) (assignments: Surface.Assignments) (paints: SplatMap.PaintSet) : PaintRoles.RoleTarget =
    let state = prop.State
    let membership =
        let r = prop.Renderer
        if not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
            PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
        else PaintRoles.Unavailable "target geometry is not resident"
    { Context = sprintf "zone '%s' prop '%s'" zoneName state.Base.Name
      Parent = None
      Assignments = assignments
      Paint = paints
      Membership = membership }

let private partPaintIn (layer: EnvironmentLayer) (settings: LayerSettings) (state: PropState) : SplatMap.PaintSet =
    let resolution = EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
    match resolution with
    | EnvironmentLayer.Unique ->
        match EnvironmentLayer.findPartPaint settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
        | ValueSome entry -> entry.Paints
        | ValueNone -> state.Paints
    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> state.Paints

let private partRoleTarget (zoneName: string) (layer: EnvironmentLayer) (settings: LayerSettings) (part: Prop) (paints: SplatMap.PaintSet) : PaintRoles.RoleTarget =
    let state = part.State
    let proposedLayer = { layer with Settings = settings }
    let lookup = EnvironmentLayer.buildPartLookup proposedLayer
    let assignments = EnvironmentLayer.assignmentsAt lookup state.Base.Name state.SubmeshIndex state.SubmeshCount
    let membership =
        let r = part.Renderer
        if layer.State = Active && not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
            PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
        else PaintRoles.Unavailable (sprintf "layer '%s' is not loaded" layer.Name)
    { Context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" zoneName layer.Name state.Base.Name state.SubmeshIndex (state.SubmeshIndex + state.SubmeshCount - 1)
      Parent = Some settings.Shader
      Assignments = assignments
      Paint = paints
      Membership = membership }

/// Validate a layer settings/assignment change across every live and stored part, returning the
/// proposed settings with any role-changing live part's retained role metadata updated.
let private planLayerRoleChange (zoneName: string) (zone: Zone.Zone) (layer: EnvironmentLayer) (beforeSettings: LayerSettings) (afterSettings: LayerSettings) : Result<LayerSettings, string> =
    let mutable failure = None
    let mutable next = afterSettings
    let seen = System.Collections.Generic.HashSet<struct (string * int * int)>()
    let slots = layer.Parts.Slots
    let mutable k = 0
    while failure.IsNone && k < slots.Length do
        let slot = &slots.[k]
        if slot.Alive then
            let part = slot.Value
            let state = part.State
            let key = struct (state.Base.Name, state.SubmeshIndex, state.SubmeshCount)
            let unique =
                match EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount with
                | EnvironmentLayer.Unique -> true
                | EnvironmentLayer.Ambiguous | EnvironmentLayer.Missing -> false
            if unique && seen.Add key then
                let paint = partPaintIn layer beforeSettings state
                let before = partRoleTarget zoneName layer beforeSettings part paint
                let after = partRoleTarget zoneName layer afterSettings part paint
                match PaintRoles.validateAssignmentRoleChange zone.Library before after with
                | Error reason -> failure <- Some reason
                | Ok result when result.Changed ->
                    next <- PaintTarget.withPartPaint state.Base.Name state.SubmeshIndex state.SubmeshCount result.UpdatedPaint next
                | Ok _ -> ()
        k <- k + 1
    let unavailable = PaintRoles.Unavailable (sprintf "layer '%s' is not loaded" layer.Name)
    if failure.IsNone then
        for entry in beforeSettings.PartPaints do
            if failure.IsNone then
                let key = struct (entry.Name, entry.SubmeshIndex, entry.SubmeshCount)
                if seen.Add key then
                    let assignmentsFor (settings: LayerSettings) =
                        match Surface.findPart settings.PartSurfaces entry.Name entry.SubmeshIndex entry.SubmeshCount with
                        | ValueSome surface -> surface.Assignments
                        | ValueNone -> Surface.emptyAssignments
                    let context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" zoneName layer.Name entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
                    let before : PaintRoles.RoleTarget =
                        { Context = context; Parent = Some beforeSettings.Shader; Assignments = assignmentsFor beforeSettings; Paint = entry.Paints; Membership = unavailable }
                    let after : PaintRoles.RoleTarget =
                        { Context = context; Parent = Some afterSettings.Shader; Assignments = assignmentsFor afterSettings; Paint = entry.Paints; Membership = unavailable }
                    match PaintRoles.validateAssignmentRoleChange zone.Library before after with
                    | Error reason -> failure <- Some reason
                    | Ok result when result.Changed ->
                        next <- PaintTarget.withPartPaint entry.Name entry.SubmeshIndex entry.SubmeshCount result.UpdatedPaint next
                    | Ok _ -> ()
    if failure.IsNone then
        for entry in beforeSettings.PartSurfaces do
            if failure.IsNone then
                let key = struct (entry.Name, entry.SubmeshIndex, entry.SubmeshCount)
                if seen.Add key then
                    let assignmentsFor (settings: LayerSettings) =
                        match Surface.findPart settings.PartSurfaces entry.Name entry.SubmeshIndex entry.SubmeshCount with
                        | ValueSome surface -> surface.Assignments
                        | ValueNone -> Surface.emptyAssignments
                    let context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" zoneName layer.Name entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
                    let before : PaintRoles.RoleTarget =
                        { Context = context; Parent = Some beforeSettings.Shader; Assignments = assignmentsFor beforeSettings; Paint = Map.empty; Membership = unavailable }
                    let after : PaintRoles.RoleTarget =
                        { Context = context; Parent = Some afterSettings.Shader; Assignments = assignmentsFor afterSettings; Paint = Map.empty; Membership = unavailable }
                    match PaintRoles.validateAssignmentRoleChange zone.Library before after with
                    | Error reason -> failure <- Some reason
                    | Ok _ -> ()
    match failure with
    | Some reason -> Error reason
    | None -> Ok next

// Apply `change` to an actor's authored physics as one undoable step, recorded against the
// ref the edit was made for. No-op when the ref no longer resolves or the change is a no-op,
// so leaving a widget without editing it records nothing.
let updateActorPhysicsRef (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (change: ActorPhysics -> ActorPhysics) : unit =
    let zone = GameplayState.activeZone state
    if ref.Kind <> EntityKind.Actor || not (Zone.isAlive zone ref) then () else

    let before = (Zone.captureActor zone ref).Physics
    let after = change before
    if after = before then () else

    let cmd = ActorPhysicsSet (state.ActiveZone, ref, before, after)
    do Undo.commit shared &state cmd

// Apply `change` to the active zone's light as one undoable step (spec 043, FR-006). `before` is
// the zone's light as it still stands — a control holds its edit in a local until the commit — so
// one drag is one step; a commit that changes nothing records nothing, exactly as `updateTriggerRef`
// above.
let setLight (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (change: Texture.LightSettings -> Texture.LightSettings) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Light
    let after = change before
    if after = before then () else

    let cmd = SetLight (state.ActiveZone, before, after)
    do Undo.commit shared &state cmd

// Apply `change` to the active zone's sky as one undoable step (spec 092), the pendant of `setLight`: the
// control holds its edit in a local until the commit, so one drag is one step, and a commit that changes
// nothing records nothing.
let setSkydome (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (change: Skydome.Settings -> Skydome.Settings) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Skydome
    match Skydome.validateSettings (change before) with
    | Error _ -> () // an invalid edit leaves the previous value intact (FR-006)
    | Ok after when after = before ->
        // Re-selecting the same panorama retries its failed residency, so an in-place repair restores
        // the sky without recording an empty undo step (spec 112 FR-009).
        match zone.SkyResidency, after.Mode, after.Panorama with
        | Skydome.Failed (failed, _), Skydome.Panoramic, Some reference when failed = reference ->
            zone.SkyResidency <- Skydome.Unloaded
            do Zone.reconcileSky state.ActiveZone zone shared.Assets
        | _ -> ()
    | Ok after ->
    state.Editor <- { state.Editor with SkyGesture = None }
    let cmd = SetSkydome (state.ActiveZone, before, after)
    do Undo.commit shared &state cmd
    do Zone.reconcileSky state.ActiveZone zone shared.Assets

// Preview a sky edit live (spec 112 FR-007): write the active zone's sky in place and capture the value
// before the gesture once, so a drag previews every frame without recording a step per frame.
let previewSkydome (state: byref<GameplayState.GameplayState>) (change: Skydome.Settings -> Skydome.Settings) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Skydome
    let after = change before
    if after = before then () else

    match state.Editor.SkyGesture with
    | Some (zoneName, _) when zoneName = state.ActiveZone -> ()
    | _ -> state.Editor <- { state.Editor with SkyGesture = Some (state.ActiveZone, before) }
    zone.Skydome <- after

// Finish a live sky gesture: push one `SetSkydome` step when the value changed and reconcile residency
// for any reference/mode change. A return to the starting value records nothing (spec 112 FR-007).
let commitSkydomeGesture (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match state.Editor.SkyGesture with
    | None -> ()
    | Some (zoneName, before) ->
    state.Editor <- { state.Editor with SkyGesture = None }
    match state.Zones.TryGetValue zoneName with
    | false, _ -> ()
    | true, zone ->
    let after = zone.Skydome
    if after <> before then
        let cmd = SetSkydome (zoneName, before, after)
        state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo cmd }
        do Zone.reconcileSky zoneName zone shared.Assets

// Apply `change` to the active zone's grass wind as one undoable step (spec 129), the pendant
// of `setSkydome`: validated through core/Grass and recording nothing when unchanged.
let setWind (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (change: Grass.WindSettings -> Grass.WindSettings) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Wind
    let after = change before
    if after = before then () else
    match Grass.validateWind after with
    | Error reason -> do Diagnostics.reportf "zone '%s': %s" state.ActiveZone reason
    | Ok () ->
        state.Editor <- { state.Editor with WindGesture = None }
        let cmd = SetWind (state.ActiveZone, before, after)
        do Undo.commit shared &state cmd

let previewWind (state: byref<GameplayState.GameplayState>) (change: Grass.WindSettings -> Grass.WindSettings) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Wind
    let after = change before
    if after = before then () else
    match Grass.validateWind after with
    | Error _ -> ()
    | Ok () ->
        match state.Editor.WindGesture with
        | Some (zoneName, _) when zoneName = state.ActiveZone -> ()
        | _ -> state.Editor <- { state.Editor with WindGesture = Some (state.ActiveZone, before) }
        zone.Wind <- after

let commitWindGesture (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match state.Editor.WindGesture with
    | None -> ()
    | Some (zoneName, before) ->
    state.Editor <- { state.Editor with WindGesture = None }
    match state.Zones.TryGetValue zoneName with
    | false, _ -> ()
    | true, zone ->
    let after = zone.Wind
    if after <> before then
        let cmd = SetWind (zoneName, before, after)
        state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo cmd }

// Bind `ref`'s actor as the active zone's player as one undoable step (spec 045). The ref is checked
// before any command exists — `playerHandleOf` fails loudly for a non-actor — and binding the actor who
// already is the player records nothing, so the control can be pressed twice without an empty step.
let setPlayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) : unit =
    let zone = GameplayState.activeZone state
    let before = zone.Player
    let after = ValueSome (Systems.playerHandleOf ref)
    if after = before then () else

    let cmd =
        let actor = Zone.captureActor zone ref
        if actor.Physics.Mobility = Dynamic then SetPlayer (state.ActiveZone, before, after)
        else
        let promoted = { actor.Physics with Mobility = Dynamic; GravityFactor = dynamicPhysics.GravityFactor }
        Batch [ ActorPhysicsSet (state.ActiveZone, ref, actor.Physics, promoted)
                SetPlayer (state.ActiveZone, before, after) ]
    do Undo.commit shared &state cmd

// Drop a Part/layer selection left dangling by a layer removal/reset: a stale ref/layer is never
// actionable. Actor/Prop selections are left alone — a stale one can resolve again on undo/redo.
let dropStalePartSelection (state: byref<GameplayState.GameplayState>) : unit =
    do GameplayState.dropStaleSelections &state

let dropStaleSelections (state: byref<GameplayState.GameplayState>) : unit =
    dropStalePartSelection &state

/// Select a layer as the Inspector's subject (clearing any entity selection).
let selectLayer (state: byref<GameplayState.GameplayState>) (layerId: uint32) : unit =
    state.Editor <- { state.Editor with SelectedLayer = Some layerId; Selection = None; Drag = None }

/// Rename a layer as one undoable step (no-op for an absent id or empty name).
let renameLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (name: string) : unit =
    let name = name.Trim()
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    if name = "" then () else
    if name = layer.Name then () else
    do Undo.commit shared &state (LayerRename (state.ActiveZone, layerId, layer.Name, name))

let setLayerPlacement (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (placement: Transform) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    match EnvironmentLayer.validatePlacement placement with
    | Error reason -> Diagnostics.reportf "layer '%s': %s" layer.Name reason
    | Ok () when placement = layer.Placement -> ()
    | Ok () -> do Undo.commit shared &state (LayerTransform (state.ActiveZone, layerId, layer.Placement, placement))

let private reportPruneWarnings (prefix: string) (warnings: string list) : unit =
    for warning in warnings do
        do Diagnostics.reportf "%s: %s" prefix warning

let private pruneLayerSettings (library: ShaderLibrary.ShaderLibrary) (settings: LayerSettings) : LayerSettings * string list =
    let single : Surface.Assignments = { Whole = Some settings.Shader; Slots = [||] }
    let prunedSingle, layerWarnings = ShaderLibrary.pruneAssignments library None single
    let layerShader = prunedSingle.Whole |> Option.defaultValue Surface.emptyStaticAssignment
    let partWarnings = ResizeArray<string>()
    let parts =
        settings.PartSurfaces
        |> Array.choose (fun part ->
            let pruned, warnings = ShaderLibrary.pruneAssignments library (Some layerShader) part.Assignments
            for warning in warnings do partWarnings.Add warning
            if Surface.hasAssignments pruned then Some { part with Assignments = pruned } else None)
    { settings with Shader = layerShader; PartSurfaces = parts }, layerWarnings @ List.ofSeq partWarnings

let setLayerSettings (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (settings: LayerSettings) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    let settings, warnings =
        if settings.Shader = layer.Settings.Shader then settings, []
        else
        let pruned = pruneLayerSettings zone.Library settings
        let adjusted, warnings = pruned
        do reportPruneWarnings (sprintf "layer '%s'" layer.Name) warnings
        adjusted, warnings
    let surfaces = Surface.validatePartSurfaces settings.PartSurfaces
    let validation =
        match surfaces with
        | Error reason -> Error reason
        | Ok () ->
        let streaming = settings.Streaming
        match streaming with
        | Proximity proximity -> EnvironmentLayer.validateProximity proximity
        | _ -> Ok ()
    let shaderValidation =
        match validation with
        | Error reason -> Error reason
        | Ok () when settings.Shader.Shader.IsNone && settings.Shader.Overrides.Inside.IsNone -> Ok ()
        | Ok () when settings.Shader = layer.Settings.Shader && settings.PartSurfaces = layer.Settings.PartSurfaces -> Ok ()
        | Ok () ->
        match Surface.validateStaticAssignment settings.Shader with
        | Error reason -> Error reason
        | Ok () ->
        match SurfaceResolver.validateLayerEligibilityFor zone.Library layer settings with
        | Error reason -> Error reason
        | Ok () -> Ok ()
    match shaderValidation with
    | Error reason -> do Diagnostics.reportf "zone '%s' layer '%s': %s" state.ActiveZone layer.Name reason
    | Ok () when settings = layer.Settings -> ()
    | Ok () ->
    let surfaceChanged = settings.Shader <> layer.Settings.Shader || settings.PartSurfaces <> layer.Settings.PartSurfaces || settings.PartPaints <> layer.Settings.PartPaints
    if not surfaceChanged then
        do Undo.commit shared &state (LayerSettingsSet (state.ActiveZone, layerId, layer.Settings, settings))
    else
    match planLayerRoleChange state.ActiveZone zone layer layer.Settings settings with
    | Error reason -> do Diagnostics.reportf "zone '%s' layer '%s': %s" state.ActiveZone layer.Name reason
    | Ok adjustedSettings ->
    let requirements = requirementsFor state state.Shaders (Some state.ActiveZone) Map.empty Map.empty (Map.ofList [ layerId, adjustedSettings ])
    if preflightRequirements state state.Textures state.Shaders requirements then
        do Undo.commit shared &state (LayerSettingsSet (state.ActiveZone, layerId, layer.Settings, adjustedSettings))

let private findPartTarget (layer: EnvironmentLayer) (name: string) (submeshIndex: int) (submeshCount: int) : Result<PropState * EnvironmentRender.EnvironmentRender, string> =
    let resolution = EnvironmentLayer.partResolutionIn layer.Parts name submeshIndex submeshCount
    let range = sprintf "%d..%d" submeshIndex (submeshIndex + submeshCount - 1)
    match resolution with
    | EnvironmentLayer.Missing -> Error (sprintf "part '%s' (submeshes %s) is not present" name range)
    | EnvironmentLayer.Ambiguous -> Error (sprintf "part '%s' (submeshes %s) matches multiple parts (ambiguous)" name range)
    | EnvironmentLayer.Unique ->
    let slots = layer.Parts.Slots
    let mutable found = None
    let mutable i = 0
    while found.IsNone && i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive then
            let state = slot.Value.State
            if state.SubmeshIndex = submeshIndex
               && state.SubmeshCount = submeshCount
               && System.String.Equals(state.Base.Name, name, System.StringComparison.Ordinal) then
                found <- Some (state, slot.Value.Renderer)
        i <- i + 1
    match found with
    | Some target -> Ok target
    | None -> Error (sprintf "part '%s' (submeshes %s) is not present" name range)

let private applyPartAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (layer: EnvironmentLayer) (partName: string) (submeshIndex: int) (submeshCount: int) (assignments: Surface.Assignments) : unit =
    let entry : Surface.PartSurface =
        { Name = partName
          SubmeshIndex = submeshIndex
          SubmeshCount = submeshCount
          Assignments = assignments }
    let surfaces =
        if Surface.hasAssignments assignments then Surface.upsertPart layer.Settings.PartSurfaces entry
        else Surface.removePart layer.Settings.PartSurfaces partName submeshIndex submeshCount
    if surfaces = layer.Settings.PartSurfaces then () else
    do setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = surfaces }

let private commitPartAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (layer: EnvironmentLayer) (partName: string) (submeshIndex: int) (submeshCount: int) (assignments: Surface.Assignments) : unit =
    let zone = GameplayState.activeZone state
    let validation = Surface.validateAssignments assignments
    match validation with
    | Error reason -> do Diagnostics.reportf "zone '%s' layer '%s' part '%s' (submeshes %d..%d): %s" state.ActiveZone layer.Name partName submeshIndex (submeshIndex + submeshCount - 1) reason
    | Ok () when not (Surface.hasAssignments assignments) ->
        do applyPartAssignments shared &state layerId layer partName submeshIndex submeshCount assignments
    | Ok () ->
    let target = findPartTarget layer partName submeshIndex submeshCount
    match target with
    | Error reason -> do Diagnostics.reportf "zone '%s' layer '%s': %s" state.ActiveZone layer.Name reason
    | Ok (_, renderer) ->
    let previous =
        let found = Surface.findPart layer.Settings.PartSurfaces partName submeshIndex submeshCount
        match found with
        | ValueSome entry -> entry.Assignments
        | ValueNone -> Surface.emptyAssignments
    let eligibility = SurfaceResolver.validateAssignmentsFor zone.Library (Some layer.Settings.Shader) false renderer previous assignments
    match eligibility with
    | Error reason -> do Diagnostics.reportf "zone '%s' layer '%s' part '%s' (submeshes %d..%d): %s" state.ActiveZone layer.Name partName submeshIndex (submeshIndex + submeshCount - 1) reason
    | Ok () -> do applyPartAssignments shared &state layerId layer partName submeshIndex submeshCount assignments

/// Replace one layer part's surface assignments (one LayerSettingsSet step; linked/editable alike).
let setPartAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) (assignments: Surface.Assignments) : unit =
    let zone = GameplayState.activeZone state
    let layer = Zone.tryLayer zone layerId
    match layer with
    | ValueNone -> ()
    | ValueSome layer -> do commitPartAssignments shared &state layerId layer partName submeshIndex submeshCount assignments

/// Replace one standalone prop's surface assignments (one PropSurfacesSet step).
let setPropAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (assignments: Surface.Assignments) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    if ref.Kind <> EntityKind.Prop then () else
    let zone = GameplayState.activeZone state
    if not (zone.Props.IsAlive(handleOf ref)) then () else
    let prop = zone.Props.Get(handleOf ref)
    let validation = Surface.validateAssignments assignments
    match validation with
    | Error reason -> do Diagnostics.reportf "zone '%s' prop '%s': %s" state.ActiveZone prop.State.Base.Name reason
    | Ok () ->
    let eligibility = SurfaceResolver.validateAssignmentsFor zone.Library None true prop.Renderer prop.State.Surfaces assignments
    match eligibility with
    | Error reason -> do Diagnostics.reportf "zone '%s' prop '%s': %s" state.ActiveZone prop.State.Base.Name reason
    | Ok () ->
    if prop.State.Surfaces = assignments then () else
    let before = propRoleTarget state.ActiveZone prop prop.State.Surfaces prop.State.Paints
    let after = propRoleTarget state.ActiveZone prop assignments prop.State.Paints
    match PaintRoles.validateAssignmentRoleChange zone.Library before after with
    | Error reason -> do Diagnostics.reportf "zone '%s' prop '%s': %s" state.ActiveZone prop.State.Base.Name reason
    | Ok roleResult ->
    let paintOverride =
        if roleResult.Changed then Map.ofList [ ref, roleResult.UpdatedPaint ] else Map.empty
    let requirements = requirementsFor state state.Shaders (Some state.ActiveZone) (Map.ofList [ ref, assignments ]) paintOverride Map.empty
    if preflightRequirements state state.Textures state.Shaders requirements then
        let activeZone = state.ActiveZone
        let paintCommands = changedPaintCommands prop.State.Paints roleResult.UpdatedPaint (fun mapId beforePaint afterPaint -> PropPaintSet (activeZone, ref, mapId, beforePaint, afterPaint))
        let cmd =
            if paintCommands.IsEmpty then PropSurfacesSet (activeZone, ref, prop.State.Surfaces, assignments)
            else Batch (PropSurfacesSet (activeZone, ref, prop.State.Surfaces, assignments) :: paintCommands)
        do Undo.commit shared &state cmd

let private assignmentAtScope (scope: int option) (assignments: Surface.Assignments) : Surface.StaticAssignment option =
    match scope with
    | None -> assignments.Whole
    | Some index ->
    match Surface.findSlot assignments index with
    | ValueSome slot -> Some slot.Assignment
    | ValueNone -> None

let private withAssignmentScope (scope: int option) (assignment: Surface.StaticAssignment) (assignments: Surface.Assignments) : Surface.Assignments =
    match scope with
    | None -> { assignments with Whole = Some assignment }
    | Some index -> Surface.setSlot index assignment assignments

/// Warnings that choosing `assignment` at `scope` would remove from `assignments` (calculated
/// before committing so the Inspector can show the consequences alongside each shader choice).
let switchWarnings (library: ShaderLibrary.ShaderLibrary) (parent: Surface.StaticAssignment option) (scope: int option) (assignment: Surface.StaticAssignment) (assignments: Surface.Assignments) : string list =
    let next = withAssignmentScope scope assignment assignments
    let _, warnings = ShaderLibrary.pruneAssignments library parent next
    warnings

/// Warnings that switching a layer's shader would remove from its layer or part overrides.
let layerSwitchWarnings (library: ShaderLibrary.ShaderLibrary) (settings: LayerSettings) : string list =
    let _, warnings = pruneLayerSettings library settings
    warnings

/// Switch or clear one part/slot shader selection, preserving compatible overrides and removing
/// incompatible ones with a warning in the same undoable commit.
let switchPartAssignment (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) (scope: int option) (assignment: Surface.StaticAssignment) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    let current =
        match Surface.findPart layer.Settings.PartSurfaces partName submeshIndex submeshCount with
        | ValueSome entry -> entry.Assignments
        | ValueNone -> Surface.emptyAssignments
    let next = withAssignmentScope scope assignment current
    let pruned, warnings = ShaderLibrary.pruneAssignments zone.Library (Some layer.Settings.Shader) next
    do reportPruneWarnings (sprintf "part '%s'" partName) warnings
    do setPartAssignments shared &state layerId partName submeshIndex submeshCount pruned

/// Switch or clear one prop/slot shader selection, preserving compatible overrides and removing
/// incompatible ones with a warning in the same undoable commit.
let switchPropAssignment (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (scope: int option) (assignment: Surface.StaticAssignment) : unit =
    if ref.Kind <> EntityKind.Prop then () else
    let zone = GameplayState.activeZone state
    if not (zone.Props.IsAlive(handleOf ref)) then () else
    let prop = zone.Props.Get(handleOf ref)
    let next = withAssignmentScope scope assignment prop.State.Surfaces
    let pruned, warnings = ShaderLibrary.pruneAssignments zone.Library None next
    do reportPruneWarnings (sprintf "prop '%s'" prop.State.Base.Name) warnings
    do setPropAssignments shared &state ref pruned

/// Transient layer parameter preview (spec 124): no authored state, history or persistence.
let previewLayerSettings (state: byref<GameplayState.GameplayState>) (layerId: uint32) (settings: LayerSettings) : unit =
    match Surface.validateStaticAssignment settings.Shader with
    | Error _ -> ()
    | Ok () -> do Zone.previewLayerSettings (GameplayState.activeZone state) layerId settings

/// Transient local parameter preview (spec 124): no authored state, history or persistence. Invalid
/// intermediate values are not rendered, retaining the last valid appearance.
let previewPartAssignments (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) (assignments: Surface.Assignments) : unit =
    match Surface.validateAssignments assignments with
    | Error _ -> ()
    | Ok () -> do Zone.previewPartAssignments (GameplayState.activeZone state) layerId partName submeshIndex submeshCount assignments

let previewPropAssignments (state: byref<GameplayState.GameplayState>) (ref: EntityRef) (assignments: Surface.Assignments) : unit =
    match Surface.validateAssignments assignments with
    | Error _ -> ()
    | Ok () -> do Zone.previewPropAssignments (GameplayState.activeZone state) ref assignments

/// Restore live slices from the committed authored state after a preview.
let restoreSurfacePreview (state: byref<GameplayState.GameplayState>) : unit =
    do Zone.refreshSurfaces (GameplayState.activeZone state)

/// Remove one authored layer-part surface entry without requiring a live part (unresolved cleanup).
let removePartAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) : unit =
    let zone = GameplayState.activeZone state
    let layer = Zone.tryLayer zone layerId
    match layer with
    | ValueNone -> ()
    | ValueSome layer ->
    let surfaces = Surface.removePart layer.Settings.PartSurfaces partName submeshIndex submeshCount
    if surfaces = layer.Settings.PartSurfaces then () else
    do setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = surfaces }

/// Negate every window inside direction on one layer part (one LayerSettingsSet step).
let flipPartInside (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) : unit =
    let zone = GameplayState.activeZone state
    let layer = Zone.tryLayer zone layerId
    match layer with
    | ValueNone -> ()
    | ValueSome layer ->
    let found = Surface.findPart layer.Settings.PartSurfaces partName submeshIndex submeshCount
    match found with
    | ValueNone ->
        do Diagnostics.reportf "zone '%s' layer '%s': part '%s' (submeshes %d..%d) has no surface assignments" state.ActiveZone layer.Name partName submeshIndex (submeshIndex + submeshCount - 1)
    | ValueSome entry ->
        let flipped = SurfaceResolver.flipAssignments zone.Library (Some layer.Settings.Shader) false entry.Assignments
        if flipped <> entry.Assignments then
            do commitPartAssignments shared &state layerId layer partName submeshIndex submeshCount flipped

/// Negate every window inside direction on one standalone prop (one PropSurfacesSet step).
let flipPropInside (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (ref: EntityRef) : unit =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    if ref.Kind <> EntityKind.Prop then () else
    let zone = GameplayState.activeZone state
    if not (zone.Props.IsAlive(handleOf ref)) then () else
    let before = (Zone.captureProp zone ref).Surfaces
    let after = SurfaceResolver.flipAssignments zone.Library None true before
    if after = before then () else
    do Undo.commit shared &state (PropSurfacesSet (state.ActiveZone, ref, before, after))

let makeLayerEditable (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer when layer.Link = Editable -> ()
    | ValueSome layer when layer.State <> Active -> Diagnostics.reportf "layer '%s' must finish loading before it can be made editable" layer.Name
    | ValueSome layer ->
        do Undo.commit shared &state (LayerLinkSet (state.ActiveZone, layerId, layer.Link, Editable))

let resetLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome _ ->
    match Zone.buildResetLayer zone shared.Assets layerId with
    | None -> ()
    | Some (before, next) ->
    do Undo.commit shared &state (LayerReset (state.ActiveZone, before, next))
    do dropStaleSelections &state

let removeLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    match Zone.tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
    do Undo.commit shared &state (LayerRemove (state.ActiveZone, index, layer))
    do dropStaleSelections &state

// ── project shader library (spec 124) ──

let private zoneRegions (state: GameplayState.GameplayState) : (string * Zone.Zone) list =
    [ for KeyValue (name, zone) in state.Zones -> name, zone ]

let private withScope (scope: int option) (assignment: Surface.StaticAssignment) (assignments: Surface.Assignments) : Surface.Assignments =
    match scope with
    | None -> { assignments with Whole = Some assignment }
    | Some index -> Surface.setSlot index assignment assignments

/// Validate a shared library change against every live and registered target, preflight the
/// proposed layered/paint requirements and commit the role metadata and library together as one
/// undoable step.
let private commitLibraryCandidate (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (next: ShaderLibrary.ShaderLibrary) : bool =
    match ShaderUses.planLibraryChange state.Shaders next (zoneRegions state) state.Scenarios shared.Assets with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok plan ->
    let requirements = requirementsFor state next None Map.empty Map.empty Map.empty
    if not (preflightRequirements state state.Textures next requirements) then false else
    let commands = ResizeArray<Command>()
    for update in plan.LiveUpdates do
        match update with
        | ShaderUses.PropRoleUpdate (zoneName, ref, before, after) ->
            commands.AddRange(changedPaintCommands before after (fun mapId beforePaint afterPaint -> PropPaintSet (zoneName, ref, mapId, beforePaint, afterPaint)))
        | ShaderUses.PartRoleUpdate (zoneName, layerId, name, submeshIndex, submeshCount, before, after) ->
            commands.AddRange(changedPaintCommands before after (fun mapId beforePaint afterPaint -> PartPaintSet (zoneName, layerId, name, submeshIndex, submeshCount, mapId, beforePaint, afterPaint)))
    if plan.ScenariosChanged then
        commands.Add(SetScenario (state.Scenarios, plan.Scenarios))
    commands.Add(SetShaderLibrary (state.Shaders, next))
    let cmd =
        if commands.Count = 1 then commands.[0]
        else Batch (List.ofSeq commands)
    do Undo.commit shared &state cmd
    true

/// Validate a candidate library against textures, live/registered uses and paint requirements, then commit.
let private commitEditedLibrary (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (edited: Result<ShaderLibrary.ShaderLibrary, string>) : bool =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    match edited with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok next when obj.ReferenceEquals(next, state.Shaders) -> true
    | Ok next ->
    match ShaderLibrary.validateTextureReferences state.Textures next with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok () ->
    let validation = ShaderUses.validateLibraryChange state.Shaders next (zoneRegions state) state.Scenarios shared.Assets state.DefaultActorShader
    match validation with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok () -> commitLibraryCandidate shared &state next

/// Create a definition in the project library (one undo step; persisted on the next frame).
let createShaderDefinition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (program: Surface.Program) : bool =
    commitEditedLibrary shared &state (ShaderLibrary.tryCreate name program state.Shaders)

/// Edit a definition's program, refusing as a whole when live or registered uses would be invalidated.
let editShaderDefinition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (program: Surface.Program) : bool =
    commitEditedLibrary shared &state (ShaderLibrary.tryEdit name program state.Shaders)

/// In-place Standard → Grass conversion (one undo step, identity and ground/paint preserved).
let convertShaderToGrass (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) : bool =
    commitEditedLibrary shared &state (ShaderLibrary.convertToGrass name state.Shaders)

/// In-place Grass → Standard conversion (discards only the grass effect; one undo step).
let convertShaderToStandard (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) : bool =
    commitEditedLibrary shared &state (ShaderLibrary.convertToStandard name state.Shaders)

/// Duplicate a definition under a new unique name (no placements).
let duplicateShaderDefinition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (newName: string) : bool =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    match ShaderLibrary.tryDuplicate name newName state.Shaders with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok next ->
    match ShaderLibrary.validateTextureReferences state.Textures next with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok () -> commitLibraryCandidate shared &state next

/// Rename a definition and rewrite every live and registered reference in one undo step.
let renameShaderDefinition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (newName: string) : bool =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    match ShaderLibrary.tryRename name newName state.Shaders with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok next ->
    let nextScenarios = ShaderUses.rewriteRegistry name newName state.Scenarios
    let nextDefault = ShaderUses.rewriteDefaultActorShader name newName state.DefaultActorShader
    let pairs = PaintRequirements.renamePairs name newName (livePaintPairs state)
    if not (preflightLayeredPairs state state.Textures next pairs) then false else
        do Undo.commit shared &state (ShaderRename (name, newName, state.Shaders, next, state.Scenarios, nextScenarios, state.DefaultActorShader, nextDefault))
        true

/// Delete an unused definition; refuse while any live or registered reference remains.
let deleteShaderDefinition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) : bool =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    let uses = ShaderUses.usesOfDefinition name (zoneRegions state) state.Scenarios state.DefaultActorShader
    if not uses.IsEmpty then
        let contexts =
            uses
            |> List.map (fun u ->
                let where = match u.Origin, u.Scenario, u.Zone with
                            | ShaderUses.Live, _, zone -> zone |> Option.defaultValue "live"
                            | ShaderUses.Scenario, scenario, zone -> sprintf "scenario '%s' zone '%s'" (Option.defaultValue "" scenario) (Option.defaultValue "" zone)
                            | ShaderUses.Project, _, _ -> "project"
                sprintf "%s %s" where u.Owner)
            |> String.concat "; "
        do Diagnostics.reportf "shader library: cannot delete '%s': it is used by %s" name contexts
        false
    else
    match ShaderLibrary.tryRemove name state.Shaders with
    | Error reason ->
        do Diagnostics.reportf "shader library: %s" reason
        false
    | Ok next -> commitLibraryCandidate shared &state next

// ── project texture library (spec 126) ──

let private validateAssignedMaps (store: ProjectTextures.Store) (previous: TextureLibrary.TextureResource option) (proposed: TextureLibrary.TextureResource) : Result<unit, string> =
    let roles = [ TextureLibrary.Albedo; TextureLibrary.Normal; TextureLibrary.Roughness; TextureLibrary.Metallic; TextureLibrary.Emissive ]
    roles
    |> List.tryPick (fun role ->
        let next = TextureLibrary.mapPath role proposed
        let before = match previous with Some r -> TextureLibrary.mapPath role r | None -> None
        if next = before then None else
        match next with
        | None -> None
        | Some path ->
            if ProjectTextures.hasImage store path then None
            else Some (sprintf "texture '%s' %s '%s': %s" proposed.Name (TextureLibrary.roleLabel role) path (defaultArg (ProjectTextures.sourceError store path) "image is unavailable")))
    |> function
        | Some reason -> Error reason
        | None -> Ok ()

let private changedRoles (previous: TextureLibrary.TextureResource option) (proposed: TextureLibrary.TextureResource) : TextureLibrary.TextureRole list =
    [ TextureLibrary.Albedo; TextureLibrary.Normal; TextureLibrary.Roughness; TextureLibrary.Metallic; TextureLibrary.Emissive ]
    |> List.filter (fun role ->
        let next = TextureLibrary.mapPath role proposed
        let before = match previous with Some r -> TextureLibrary.mapPath role r | None -> None
        next <> before)

let private applyTextureCandidate (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (previous: TextureLibrary.TextureLibrary) (next: TextureLibrary.TextureLibrary) (proposed: TextureLibrary.TextureResource option) : bool =
    let resourceName = proposed |> Option.map (fun r -> r.Name) |> Option.defaultValue ""
    let changed = match proposed with Some resource -> changedRoles (TextureLibrary.tryFind resource.Name previous) resource | None -> []
    let snapshot = ProjectTextures.snapshot state.TextureStore
    match ProjectTextures.reconcileForEdit shared.Assets state.TextureStore next resourceName changed with
    | Ok () ->
        if not (preflightLayered state next state.Shaders) then
            ProjectTextures.rollback shared.Assets state.TextureStore snapshot
            false
        else
            do Undo.commit shared &state (SetTextureLibrary (previous, next))
            true
    | Error reasons ->
        for reason in reasons do Diagnostics.reportf "texture library: %s" reason
        false

let createTextureResource (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (albedo: string) (normal: string option) (roughness: string option) (metallic: string option) (emissive: string option) : bool =
    match TextureLibrary.tryCreate name albedo normal roughness metallic emissive state.Textures with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok next ->
    match TextureLibrary.tryFind name next with
    | None -> false
    | Some proposed ->
    match validateAssignedMaps state.TextureStore None proposed with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok () -> applyTextureCandidate shared &state state.Textures next (Some proposed)

let editTextureResource (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (albedo: string) (normal: string option) (roughness: string option) (metallic: string option) (emissive: string option) : bool =
    let previous = TextureLibrary.tryFind name state.Textures
    match TextureLibrary.tryEdit name albedo normal roughness metallic emissive state.Textures with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok next when obj.ReferenceEquals(next, state.Textures) -> true
    | Ok next ->
    match TextureLibrary.tryFind name next with
    | None -> false
    | Some proposed ->
    match validateAssignedMaps state.TextureStore previous proposed with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok () -> applyTextureCandidate shared &state state.Textures next (Some proposed)

let setTextureMap (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (role: TextureLibrary.TextureRole) (path: string option) : bool =
    let previous = TextureLibrary.tryFind name state.Textures
    match TextureLibrary.trySetMap name role path state.Textures with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok next when obj.ReferenceEquals(next, state.Textures) -> true
    | Ok next ->
    match TextureLibrary.tryFind name next with
    | None -> false
    | Some proposed ->
    match validateAssignedMaps state.TextureStore previous proposed with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok () -> applyTextureCandidate shared &state state.Textures next (Some proposed)

let clearTextureMap (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (role: TextureLibrary.TextureRole) : bool =
    setTextureMap shared &state name role None

let renameTextureResource (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (newName: string) : bool =
    match TextureLibrary.tryRename name newName state.Textures with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok nextTextures ->
    let nextShaders = ShaderLibrary.rewriteTextureName name newName state.Shaders
    match ShaderLibrary.validateTextureReferences nextTextures nextShaders with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok () ->
    let snapshot = ProjectTextures.snapshot state.TextureStore
    match ProjectTextures.reconcileTransactional shared.Assets state.TextureStore nextTextures with
    | Error errors ->
        for reason in errors do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok () ->
    if not (preflightLayered state nextTextures nextShaders) then
        ProjectTextures.rollback shared.Assets state.TextureStore snapshot
        false
    else
        do Undo.commit shared &state (TextureRename (TextureLibrary.trimName name, TextureLibrary.trimName newName, state.Textures, nextTextures, state.Shaders, nextShaders))
        true

let deleteTextureResource (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) : bool =
    let uses = ShaderLibrary.definitionsUsingTexture name state.Shaders
    if not uses.IsEmpty then
        do Diagnostics.reportf "texture library: cannot delete '%s': it is used by %s" (TextureLibrary.trimName name) (String.concat ", " uses)
        false
    else
    match TextureLibrary.tryRemove name state.Textures with
    | Error reason ->
        do Diagnostics.reportf "texture library: %s" reason
        false
    | Ok next -> applyTextureCandidate shared &state state.Textures next None

