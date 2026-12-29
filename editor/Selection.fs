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
        | EntityKind.Actor -> ActorDelete (state.ActiveZone, ref, Zone.captureActor zone ref)
        | EntityKind.Prop -> PropDelete (state.ActiveZone, ref, Zone.captureProp zone ref)
        | EntityKind.Part -> PartDelete (state.ActiveZone, ref, Zone.capturePart zone ref)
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
            Error (sprintf "rename refused: '%s' is already used by a live part or motion definition in layer '%s'" name layer.Name)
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

let setLayerSettings (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (settings: LayerSettings) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    let validation =
        match EnvironmentLayer.validatePanes settings.Panes with
        | Error reason -> Error reason
        | Ok () ->
            match settings.Streaming with
            | Proximity proximity -> EnvironmentLayer.validateProximity proximity
            | _ -> Ok ()
    match validation with
    | Error reason -> do Diagnostics.reportf "layer '%s': %s" layer.Name reason
    | Ok () when settings = layer.Settings -> ()
    | Ok () -> do Undo.commit shared &state (LayerSettingsSet (state.ActiveZone, layerId, layer.Settings, settings))

let private findPanePart (layer: EnvironmentLayer) (name: string) (submeshIndex: int) (submeshCount: int) : (PropState * Transform * EnvironmentRender.EnvironmentRender) option =
    let slots = layer.Parts.Slots
    let mutable found = None
    let mutable i = 0
    while found.IsNone && i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive then
            let part = slot.Value.State
            if part.SubmeshIndex = submeshIndex
               && part.SubmeshCount = submeshCount
               && System.String.Equals(part.Base.Name, name, System.StringComparison.Ordinal) then
                found <- Some (part, Entity.effectiveTransform slot.Value, slot.Value.Renderer)
        i <- i + 1
    found

/// Enable or disable one placed pane as a fade pane (one LayerSettingsSet step; linked/editable alike).
let setPaneFade (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) (enabled: bool) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    let range = submeshIndex + submeshCount - 1
    if enabled then
        match findPanePart layer partName submeshIndex submeshCount with
        | None ->
            do Diagnostics.reportf "layer '%s': selected pane '%s' (submeshes %d..%d) is not present" layer.Name partName submeshIndex range
        | Some (part, partTransform, renderer) ->
        if not (EnvironmentLayer.hasBlendedGlass renderer) then
            do Diagnostics.reportf "layer '%s': selected pane '%s' (submeshes %d..%d) has no blended glass surface" layer.Name partName submeshIndex range
        else
        match EnvironmentLayer.findSelectedPane layer.Settings.Panes part.Base.Name part.SubmeshIndex part.SubmeshCount with
        | ValueSome _ -> ()
        | ValueNone ->
            let paneWorld = Entity.modelMatrix partTransform * renderer.OrientationMatrix * EnvironmentLayer.placementMatrix layer
            let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
            let roomBounds =
                if shared.Assets.Environments.TryGetValue(layer.AssetId, &asset) then EnvironmentLayer.worldBounds layer asset
                else ValueNone
            match roomBounds with
            | ValueNone ->
                do Diagnostics.reportf "layer '%s': selected pane '%s' (submeshes %d..%d) has no layer bounds; using the pane's positive axis" layer.Name partName submeshIndex range
            | ValueSome _ -> ()
            match EnvironmentLayer.proposeInsideDirection renderer.Bounds paneWorld roomBounds with
            | ValueNone ->
                do Diagnostics.reportf "layer '%s': selected pane '%s' (submeshes %d..%d) has invalid bounds" layer.Name partName submeshIndex range
            | ValueSome inside ->
                let pane : SelectedPane =
                    { Name = part.Base.Name
                      SubmeshIndex = part.SubmeshIndex
                      SubmeshCount = part.SubmeshCount
                      Inside = inside }
                let panes = EnvironmentLayer.upsertPane layer.Settings.Panes pane
                do setLayerSettings shared &state layerId { layer.Settings with Panes = panes }
    else
        let panes = EnvironmentLayer.removePane layer.Settings.Panes partName submeshIndex submeshCount
        if panes <> layer.Settings.Panes then
            do setLayerSettings shared &state layerId { layer.Settings with Panes = panes }

/// Flip one selected pane's inside direction (one LayerSettingsSet step).
let flipPaneInside (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) : unit =
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    match EnvironmentLayer.findSelectedPane layer.Settings.Panes partName submeshIndex submeshCount with
    | ValueNone ->
        do Diagnostics.reportf "layer '%s': selected pane '%s' (submeshes %d..%d) is not enabled" layer.Name partName submeshIndex (submeshIndex + submeshCount - 1)
    | ValueSome pane ->
        let panes = EnvironmentLayer.upsertPane layer.Settings.Panes { pane with Inside = -pane.Inside }
        do setLayerSettings shared &state layerId { layer.Settings with Panes = panes }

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
