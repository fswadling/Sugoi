module Inspector

// Right panel: the single editing surface for the selection. The name is editable
// — committed on Enter or on leaving the field, as one undoable step — the transform
// is shown read-only, and actors additionally expose a toggle to visualize their
// capsule collider.

open System
open System.Numerics
open Entity

let private mobilityName (m: ActorMobility) : string =
    match m with
    | Dynamic -> "Dynamic"
    | Kinematic -> "Kinematic"
    | NoPhysics -> "NoPhysics"

let private transformLines (editor: byref<EditorState.EditorState>) (t: Transform) : string * string * string =
    match editor.TransformCache with
    | ValueSome cached when cached = t -> editor.TransformText
    | _ ->

    let p = t.Position
    let r = eulerDegrees t.Rotation
    let s = t.Scale
    editor.TransformText <-
        sprintf "Position: %.2f, %.2f, %.2f" p.X p.Y p.Z,
        sprintf "Rotation: %.1f, %.1f, %.1f" r.X r.Y r.Z,
        sprintf "Scale: %.2f, %.2f, %.2f" s.X s.Y s.Z
    editor.TransformCache <- ValueSome t
    editor.TransformText

// One committed text field: re-seeded, and re-pointed at `ref`, only while it is not live; committed once the
// widget is submitted or left. Returns the owner the text belongs to, the commit (if any), and liveness.
let private committedText
    (label: string)
    (buffer: byte[])
    (maxChars: int)
    (owner: EntityRef option)
    (editing: bool)
    (ref: EntityRef)
    (seed: string)
    : EntityRef option * (EntityRef * string) option * bool =
    let owner =
        if editing then owner
        else
            do ImGui.seedText buffer maxChars seed
            Some ref

    let submitted =
        ImGui.inputText(label, buffer, unativeint buffer.Length, ImGui.enterReturnsTrue ||| ImGui.autoSelectAll, System.IntPtr.Zero, System.IntPtr.Zero)
    let finished = submitted || ImGui.isItemDeactivatedAfterEdit()
    owner, Selection.renameTarget owner finished (ImGui.bufferText buffer), ImGui.isItemActive()

// One colour picker over a reused buffer, seeded from the authored colour while the picker is not live so a drag
// is never overwritten mid-gesture. Returns `(committed, live)` for the caller's own commit and state write.
let private colourPicker (label: string) (buffer: float32[]) (live: bool) (colour: Vector3) : bool * bool =
    if not live then
        buffer.[0] <- colour.X
        buffer.[1] <- colour.Y
        buffer.[2] <- colour.Z
    do ImGui.colorEdit3(label, buffer, 0) |> ignore
    ImGui.isItemDeactivatedAfterEdit(), ImGui.isItemActive()

#if SUGOI_MORPH_VALIDATION
// A display-only drag must preserve the actual fractional playback time.
let validationFrame (current: float32) frameCount edited requested =
    if edited && frameCount > 0 then float32 (max 0 (min requested (frameCount - 1)))
    else current
#endif

// The actor's animation slots: the clips it is blending, each with a weight, and the
// controls to add and remove them (spec 036, FR-014 to FR-020). A direct write to the
// runtime renderer — no command, nothing persisted (FR-019) — through the same
// `ActorRender.setClipWeight` the gameplay caller uses (FR-020). Only called for an
// actor, so no other kind of selection shows the section (FR-014).
let private drawAnimations (zone: Zone.Zone) (ref: EntityRef) : unit =
    let actor = &zone.Actors.Get(handleOf ref)
    let anims = actor.Renderer.Asset.Model.Model.Anims
    let span = actor.Renderer.AnimationSlots.Slots

    if not (ImGui.collapsingHeader("Animations", 0)) then () else

    if anims.Length = 0 then
        do ImGui.text("(asset has no clips)")
    else

    // ── held clips: a row each, with a weight drag and a remove ──
    let mutable held = 0
    for i in 0 .. span.Length - 1 do
        let slot = span.[i]
        if slot.Alive then
            held <- held + 1
            let anim = anims.[slot.Value.AnimIndex]
            do ImGui.pushId anim.Name
            do ImGui.textUnformatted anim.Name
            do ImGui.sameLine(0.0f, 8.0f)
#if SUGOI_MORPH_VALIDATION
            let mutable localFrame = int slot.Value.Frame
            let edited = anim.NumFrames > 0 && ImGui.dragInt("Local IQM frame", &localFrame, 1f, 0, anim.NumFrames - 1, "%d", 0)
            if edited then
                span.[i].Value.Frame <- validationFrame slot.Value.Frame anim.NumFrames edited localFrame
#endif
            let mutable weight = slot.Value.Weight
            if ImGui.dragFloat("Weight", &weight, 0.01f, 0.0f, 1.0f, "%.2f", 0) then
                do ActorRender.setClipWeight &actor.Renderer anim.Name weight
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.smallButton "Remove" then
                do ActorRender.removeClip &actor.Renderer anim.Name
            do ImGui.popId()

    if held = 0 then
        do ImGui.text("(holds no clips)")

    if held >= ActorRender.animationSlotCapacity then
        do ImGui.text("(maximum 8 clips)")
    else

    // ── add: a button per clip the asset defines and the actor does not hold ──
    let mutable addable = 0
    for a in 0 .. anims.Length - 1 do
        let mutable already = false
        for i in 0 .. span.Length - 1 do
            let slot = span.[i]
            if slot.Alive && slot.Value.AnimIndex = a then already <- true
        if not already then
            addable <- addable + 1
            if ImGui.smallButton anims.[a].Name then
                do ActorRender.setClipWeight &actor.Renderer anims.[a].Name 0.0f

    if addable = 0 then
        do ImGui.text("(all clips added)")

// Pure morph-row predicate shared by the Inspector and its tests (spec 107 FR-004).
let morphMatches (search: string) (ownership: EditorState.MorphOwnership) (activeOnly: bool) (name: string) (isAutomatic: bool) (effectiveWeight: float32) : bool =
    let ownershipMatches =
        match ownership with
        | EditorState.AllControls -> true
        | EditorState.ManualControls -> not isAutomatic
        | EditorState.AutomaticControls -> isAutomatic
    let searchMatches =
        String.IsNullOrEmpty search || name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
    ownershipMatches && searchMatches && (not activeOnly || effectiveWeight > 0.0f)

let private ownershipName = function
    | EditorState.AllControls -> "All"
    | EditorState.ManualControls -> "Manual"
    | EditorState.AutomaticControls -> "Automatic"

// The actor's morph controls (spec 037; filtering added by spec 107): every control is shown by
// name, automatic rows are read-only, manual rows are editable when held and addable when not.
// Filtering changes only visibility, so hidden edits survive; the reused filter state lives in
// `EditorState`. A direct write to the runtime renderer through the same `ActorRender` calls a
// gameplay caller uses.
let private drawMorphs (editor: byref<EditorState.EditorState>) (zone: Zone.Zone) (ref: EntityRef) : unit =
    let actor = &zone.Actors.Get(handleOf ref)

    if not (ImGui.collapsingHeader("Morphs", 0)) then () else

    match actor.Renderer.Asset.Morphs with
    | None -> do ImGui.text("(asset has no morphs)")
    | Some morphs ->

    do ImGui.inputText("Search", editor.MorphFilterBuffer, unativeint editor.MorphFilterBuffer.Length, 0, IntPtr.Zero, IntPtr.Zero) |> ignore
    if ImGui.beginCombo("Ownership", ownershipName editor.MorphOwnership, 0) then
        for choice in [ EditorState.AllControls; EditorState.ManualControls; EditorState.AutomaticControls ] do
            if ImGui.selectable (ownershipName choice) (editor.MorphOwnership = choice) then
                editor <- { editor with MorphOwnership = choice }
        do ImGui.endCombo()
    let mutable activeOnly = editor.MorphActiveOnly
    if ImGui.checkbox("Active", &activeOnly) then
        editor <- { editor with MorphActiveOnly = activeOnly }

    let search = ImGui.bufferText editor.MorphFilterBuffer
    let ownership = editor.MorphOwnership
    let activeOnly = editor.MorphActiveOnly
    let span = actor.Renderer.MorphSlots.Slots
    let mutable shown = 0
    // ── automatic controls (read-only) ──
    for i in 0 .. morphs.AutomaticCount - 1 do
        let weight = if i < actor.Renderer.AutomaticWeights.Length then actor.Renderer.AutomaticWeights.[i] else 0.0f
        if morphMatches search ownership activeOnly morphs.Names.[i] true weight then
            shown <- shown + 1
            ImGui.text(sprintf "%s (clip) %.6f" morphs.Names.[i] weight)

    // ── manual controls: held rows are editable, unheld names are still shown ──
    for m in morphs.AutomaticCount .. morphs.Count - 1 do
        let name = morphs.Names.[m]
        let mutable slotIndex = -1
        for i in 0 .. span.Length - 1 do
            let slot = span.[i]
            if slot.Alive && slot.Value.MorphIndex = m then slotIndex <- i
        let weight = if slotIndex >= 0 then span.[slotIndex].Value.Weight else 0.0f
        if morphMatches search ownership activeOnly name false weight then
            shown <- shown + 1
            do ImGui.pushId name
            do ImGui.textUnformatted name
            do ImGui.sameLine(0.0f, 8.0f)
            if slotIndex >= 0 then
                let mutable w = weight
                if ImGui.dragFloat("Weight", &w, 0.01f, 0.0f, 1.0f, "%.2f", 0) then
                    do ActorRender.setMorphWeight &actor.Renderer name w
                do ImGui.sameLine(0.0f, 8.0f)
                if ImGui.smallButton "Remove" then
                    do ActorRender.removeMorph &actor.Renderer name
            else
                if ImGui.smallButton "Add" then
                    do ActorRender.setMorphWeight &actor.Renderer name 0.0f
            do ImGui.popId()

    if shown = 0 then
        do ImGui.text("(no matches)")
        if ImGui.button("Clear filters", ImGui.ImVec2(0.0f, 0.0f)) then
            Array.Clear(editor.MorphFilterBuffer, 0, editor.MorphFilterBuffer.Length)
            editor <- { editor with MorphOwnership = EditorState.AllControls; MorphActiveOnly = false }

// The active zone's aggregate environment status (spec 114 FR-015; unloaded count spec 117 FR-009), shown
// above lighting when nothing else is selected. Failed entries identify zone/layer/source/reason.
let private drawEnvironment (zoneName: string) (zone: Zone.Zone) : unit =
    let unloaded = Zone.unloadedLayerCount zone
    let suffix = if unloaded > 0 then sprintf " (%d unloaded)" unloaded else ""
    match Zone.environmentStatus zoneName zone with
    | EnvironmentLayer.EnvironmentReady -> do ImGui.textUnformatted ("Environment: Ready" + suffix)
    | EnvironmentLayer.EnvironmentLoading -> do ImGui.textUnformatted ("Environment: Loading" + suffix)
    | EnvironmentLayer.EnvironmentUnloaded -> do ImGui.textUnformatted ("Environment: Unloaded" + suffix)
    | EnvironmentLayer.EnvironmentFailed failures ->
        do ImGui.textUnformatted ("Environment: Failed" + suffix)
        for failure in failures do
            do ImGui.textUnformatted (sprintf "  %s / %s (%s): %s" failure.Zone failure.Layer failure.Source failure.Reason)

type private StreamingChoice =
    | ChooseManual
    | ChooseProximity

let private streamingChoiceName (choice: StreamingChoice) : string =
    match choice with
    | ChooseManual -> "Manual"
    | ChooseProximity -> "Proximity"

let private streamingChoices : StreamingChoice list = [ ChooseManual; ChooseProximity ]

let private streamingChoiceOf (streaming: LayerStreaming) : StreamingChoice =
    match streaming with
    | Manual _ -> ChooseManual
    | Proximity _ -> ChooseProximity

let private streamingForChoice (choice: StreamingChoice) : LayerStreaming =
    match choice with
    | ChooseManual -> Manual true
    | ChooseProximity -> Proximity defaultLayerProximity

/// Apply the "Open in Shaders" action: select the definition and queue focus for the Shaders panel.
let openDefinition (editor: EditorState.EditorState) (name: string) : EditorState.EditorState =
    { editor with SelectedShader = Some name; PendingFocus = Some "Shaders" }

let private staticReferenceName (reference: Surface.StaticShaderReference option) (fallback: string) : string =
    match reference with
    | Some (Surface.StaticShaderReference name) -> name
    | None -> fallback

let private actorReferenceName (reference: Surface.ActorShaderReference option) (fallback: string) : string =
    match reference with
    | Some (Surface.ActorShaderReference name) -> name
    | None -> fallback

/// Where a resolved scope's shader selection and inside direction came from, reported separately
/// because shader selection and parameter inheritance are independent.
[<Struct>]
type ScopeSource =
    { Selection : string
      Parameters : string }

/// Classify a nearest-first chain of labelled assignment scopes: the first scope naming a shader
/// owns the selection, and the nearest override up to that scope owns the inside direction.
let shaderOwnership (scopes: (string * Surface.StaticAssignment option) list) : Result<ScopeSource, string> =
    let mutable selectionIndex = None
    scopes |> List.iteri (fun i (_, assignment) ->
        if selectionIndex.IsNone then
            match assignment with
            | Some entry when entry.Shader.IsSome -> selectionIndex <- Some i
            | _ -> ())
    match selectionIndex with
    | None -> Error "no shader definition selected"
    | Some selectionIndex ->
        let labelAt index = fst (List.item index scopes)
        let selection =
            if selectionIndex = 0 then "explicit selection"
            else sprintf "inherited from %s" (labelAt selectionIndex)
        let mutable overrideIndex = None
        scopes |> List.iteri (fun i (_, assignment) ->
            if i <= selectionIndex && overrideIndex.IsNone then
                match assignment with
                | Some entry when entry.Overrides.Inside.IsSome -> overrideIndex <- Some i
                | _ -> ())
        let parameters =
            match overrideIndex with
            | None -> "definition default"
            | Some 0 -> "local override"
            | Some index -> sprintf "inherited from %s" (labelAt index)
        Ok { Selection = selection; Parameters = parameters }

/// Decide how a stored layer shader draft applies to the layer currently drawn. A draft for this
/// layer whose committed basis or history changed is cleared; another layer's draft is left alone.
let layerShaderDraft (edit: EditorState.LayerShaderEdit option) (key: EditorState.LayerShaderEdit) (committedInside: Vector3) : struct (Vector3 * bool) =
    match edit with
    | Some current when current.LayerId = key.LayerId && current.Committed = key.Committed && current.History = key.History ->
        struct (current.Inside, false)
    | Some current when current.LayerId = key.LayerId -> struct (committedInside, true)
    | _ -> struct (committedInside, false)

let private drawLayer (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) (layerId: uint32) : unit =
    match Zone.tryLayer zone layerId with
    | ValueNone ->
        if state.Editor.LayerEdit.IsSome || state.Editor.LayerShaderEdit.IsSome then
            state.Editor <- { state.Editor with LayerEdit = None; LayerShaderEdit = None }
        do ImGui.text("(layer not found)")
    | ValueSome layer ->

    // ── Name (committed text field with re-seed rule) ──
    let editing = state.Editor.LayerNameEditing && state.Editor.LayerNameEditLayer = Some layerId
    if not editing then do ImGui.seedText state.Editor.LayerNameBuffer EditorState.entityNameMaxChars layer.Name
    let submitted = ImGui.inputText("Layer Name", state.Editor.LayerNameBuffer, unativeint state.Editor.LayerNameBuffer.Length, ImGui.enterReturnsTrue ||| ImGui.autoSelectAll, IntPtr.Zero, IntPtr.Zero)
    let finished = submitted || ImGui.isItemDeactivatedAfterEdit()
    if finished then
        let name = (ImGui.bufferText state.Editor.LayerNameBuffer).Trim()
        if name <> "" && name <> layer.Name then do Selection.renameLayer shared &state layerId name
    state.Editor <- { state.Editor with LayerNameEditLayer = Some layerId; LayerNameEditing = ImGui.isItemActive() }

    do ImGui.textUnformatted (sprintf "Source: %s" layer.AssetId)
    let stateText = EnvironmentLayer.stateLabel layer
    do ImGui.textUnformatted (sprintf "State: %s" stateText)
    do ImGui.textUnformatted (sprintf "Link: %s" (match layer.Link with Linked -> "Linked" | Editable -> "Editable"))
    do ImGui.textUnformatted (sprintf "Parts: %d / %d" layer.Parts.Count layer.Parts.Capacity)

    // ── Layer shader selection (spec 124): required explicit selection, inherited by parts. ──
    do ImGui.separator()
    do ImGui.textUnformatted "Shader"
    let layerShader = layer.Settings.Shader
    let layerShaderName = staticReferenceName layerShader.Shader "(unselected)"
    if ImGui.beginCombo("Layer shader", layerShaderName, 0) then
        for definition in Selection.staticDefinitions zone.Library do
            let candidate = { layer.Settings with Shader = { layerShader with Shader = Some (Surface.StaticShaderReference definition.Name) } }
            let warnings = if candidate.Shader = layer.Settings.Shader then [] else Selection.layerSwitchWarnings zone.Library candidate
            let label =
                if warnings.IsEmpty then definition.Name
                else sprintf "%s (removes %d incompatible override%s)" definition.Name warnings.Length (if warnings.Length = 1 then "" else "s")
            do ImGui.pushId definition.Name
            if ImGui.selectable label (layerShaderName = definition.Name) then
                do Selection.setLayerSettings shared &state layerId candidate
                do ImGui.closeCurrentPopup()
            if not warnings.IsEmpty then
                do ImGui.setItemTooltip (String.concat "\n" warnings)
            do ImGui.popId()
        do ImGui.endCombo()
    match ShaderLibrary.resolveLayer zone.Library layerShader with
    | Error reason -> do ImGui.textUnformatted (sprintf "  Missing: %s" reason)
    | Ok resolved ->
        do ImGui.textUnformatted (sprintf "  Effective: %s" resolved.Definition.Name)
        if ImGui.smallButton("Open in Shaders##layer") then
            state.Editor <- openDefinition state.Editor resolved.Definition.Name
        let ownership = shaderOwnership [ ("layer", Some layerShader) ]
        match ownership with
        | Error _ -> ()
        | Ok ownership ->
            do ImGui.textUnformatted (sprintf "  Selection: %s" ownership.Selection)
            do ImGui.textUnformatted (sprintf "  Parameters: %s" ownership.Parameters)
        match Surface.windowInside resolved.Effective with
        | ValueSome inside ->
            do ImGui.pushId (sprintf "layer_shader_%u" layerId)
            do ImGui.textUnformatted (sprintf "  Inside: %.3f, %.3f, %.3f" inside.X inside.Y inside.Z)
            let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
            let key : EditorState.LayerShaderEdit =
                { LayerId = layerId
                  Committed = inside
                  History = history
                  Inside = inside }
            let draftOwned =
                match state.Editor.LayerShaderEdit with
                | Some current -> current.LayerId = key.LayerId && current.Committed = key.Committed && current.History = key.History
                | None -> false
            let struct (working, clearDraft) = layerShaderDraft state.Editor.LayerShaderEdit key inside
            if clearDraft then state.Editor <- { state.Editor with LayerShaderEdit = None }
            let mutable vx = working.X
            let mutable vy = working.Y
            let mutable vz = working.Z
            let mutable edited = false
            let mutable released = false
            if ImGui.dragFloat("Inside X##layer", &vx, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            if ImGui.dragFloat("Inside Y##layer", &vy, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            if ImGui.dragFloat("Inside Z##layer", &vz, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            let draft = Vector3(vx, vy, vz)
            if edited && not released then
                state.Editor <- { state.Editor with LayerShaderEdit = Some { key with Inside = draft } }
                match Surface.validateInside draft with
                | Ok () -> do Selection.previewLayerSettings &state layerId { layer.Settings with Shader = { layerShader with Overrides = { Inside = Some draft } } }
                | Error reason -> do Diagnostics.reportf "layer '%s': %s" layer.Name reason
            if released then
                state.Editor <- { state.Editor with LayerShaderEdit = None }
                if not clearDraft && (draftOwned || edited) then
                    match Surface.validateInside draft with
                    | Ok () -> do Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = { layerShader with Overrides = { Inside = Some draft } } }
                    | Error reason ->
                        do Selection.restoreSurfacePreview &state
                        do Diagnostics.reportf "layer '%s': %s" layer.Name reason
                else
                    do Selection.restoreSurfacePreview &state
            if ImGui.button("Flip inside##layer", ImGui.ImVec2(0.0f, 0.0f)) then
                do Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = { layerShader with Overrides = { Inside = Some -inside } } }
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.button("Reset direction##layer", ImGui.ImVec2(0.0f, 0.0f)) then
                do Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = { layerShader with Overrides = Surface.emptyOverrides } }
            do ImGui.popId()
        | ValueNone -> ()
    do ImGui.separator()

    // ── Unresolved authored surface entries (missing or ambiguous) remain removable; a linked
    // layer whose source layout has not materialised yet defers validation instead of offering removals. ──
    let layoutPending = EnvironmentLayer.partLayoutPending layer
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    let unresolved =
        if layoutPending then Array.empty else
        match state.Editor.LayerSurfaceDiagnostics with
        | Some cache when cache.LayerId = layerId
                          && cache.PartEpoch = layer.PartEpoch
                          && cache.SourceRevision = layer.SourceRevision
                          && cache.State = layer.State
                          && cache.PartCount = layer.Parts.Count
                          && cache.History = history
                          && obj.ReferenceEquals(cache.Surfaces, layer.Settings.PartSurfaces) ->
            cache.Entries
        | _ ->
            let index = EnvironmentLayer.buildPartIndex layer.Parts
            let entries =
                layer.Settings.PartSurfaces
                |> Array.filter (fun entry ->
                    match EnvironmentLayer.partResolution index entry.Name entry.SubmeshIndex entry.SubmeshCount with
                    | EnvironmentLayer.Unique -> false
                    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> true)
            let cache : EditorState.LayerSurfaceDiagnostics =
                { LayerId = layerId
                  PartEpoch = layer.PartEpoch
                  SourceRevision = layer.SourceRevision
                  State = layer.State
                  PartCount = layer.Parts.Count
                  History = history
                  Surfaces = layer.Settings.PartSurfaces
                  Entries = entries }
            state.Editor <- { state.Editor with LayerSurfaceDiagnostics = Some cache }
            entries
    if layoutPending then
        if layer.Settings.PartSurfaces.Length > 0 then
            do ImGui.textUnformatted "Surface assignments: pending validation until the source layout loads"
    elif unresolved.Length > 0 then
        do ImGui.separator()
        do ImGui.textUnformatted "Unresolved surface assignments"
        for entry in unresolved do
            let range = sprintf "%d..%d" entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
            do ImGui.textUnformatted (sprintf "  %s (submeshes %s)" entry.Name range)
            let label = sprintf "Remove##%s:%d:%d" entry.Name entry.SubmeshIndex entry.SubmeshCount
            if ImGui.button(label, ImGui.ImVec2(0.0f, 0.0f)) then
                do Selection.removePartAssignments shared &state layerId entry.Name entry.SubmeshIndex entry.SubmeshCount

    // ── Stored paint entries whose part is missing or ambiguous stay recoverable by stored identity. ──
    let unresolvedPaints =
        layer.Settings.PartPaints
        |> Array.filter (fun entry ->
            match EnvironmentLayer.partResolutionIn layer.Parts entry.Name entry.SubmeshIndex entry.SubmeshCount with
            | EnvironmentLayer.Unique -> false
            | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> true)
        |> Array.filter (fun entry -> not (Map.isEmpty entry.Paints))
    if unresolvedPaints.Length > 0 then
        do ImGui.separator()
        do ImGui.textUnformatted "Stored paint (unresolved parts)"
        for entry in unresolvedPaints do
            let range = sprintf "%d..%d" entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
            for KeyValue (mapId, paint) in entry.Paints do
                let status =
                    match paint with
                    | SplatMap.Painted map -> sprintf "%dx%d" map.Width map.Height
                    | SplatMap.Damaged (_, reason) -> sprintf "damaged - %s" reason
                do ImGui.textUnformatted (sprintf "  %s (submeshes %s) map %s: %s" entry.Name range (SplatMap.mapIdName mapId) status)
                do ImGui.pushId (sprintf "stored_paint_%s_%d_%d_%s" entry.Name entry.SubmeshIndex entry.SubmeshCount (SplatMap.mapIdKey mapId))
                if ImGui.button("Reset Paint##stored", ImGui.ImVec2(0.0f, 0.0f)) then
                    match PaintTool.resetStoredPartPaint shared &state layerId entry.Name entry.SubmeshIndex entry.SubmeshCount mapId with
                    | Ok () -> ()
                    | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                match paint with
                | SplatMap.Damaged _ ->
                    if ImGui.button("Retry Load##stored", ImGui.ImVec2(0.0f, 0.0f)) then
                        match PaintTool.retryStoredPartPaint shared &state layerId entry.Name entry.SubmeshIndex entry.SubmeshCount mapId with
                        | Ok () -> ()
                        | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                | SplatMap.Painted _ -> ()
                do ImGui.popId()

    // ── Working copy (spec 118): bind the numeric controls to one retained layer value so an
    // active drag accumulates (or a text edit finishes) before the single commit on release. ──
    let prior =
        match state.Editor.LayerEdit with
        | Some edit when edit.LayerId = layerId -> Some edit
        | Some _ ->
            state.Editor <- { state.Editor with LayerEdit = None }
            None
        | None -> None
    let fresh : EditorState.LayerEdit =
        { LayerId = layerId
          Placement = layer.Placement
          Euler = eulerDegrees layer.Placement.Rotation
          Settings = layer.Settings }
    let mutable working =
        match prior with
        | Some edit -> edit
        | None -> fresh
    let mutable live = false
    let drag (label: string) (get: EditorState.LayerEdit -> float32) (set: EditorState.LayerEdit -> float32 -> EditorState.LayerEdit) (speed: float32) (minimum: float32) (maximum: float32) (format: string) : bool =
        let mutable value = get working
        do ImGui.dragFloat(label, &value, speed, minimum, maximum, format, 0) |> ignore
        let active = ImGui.isItemActive()
        let committed = ImGui.isItemDeactivatedAfterEdit()
        if active then live <- true
        if active || committed then working <- set working value
        committed
    let proximityOf (edit: EditorState.LayerEdit) : LayerProximity =
        match edit.Settings.Streaming with
        | Proximity proximity -> proximity
        | Manual _ -> defaultLayerProximity
    let setProximity (change: LayerProximity -> float32 -> LayerProximity) (edit: EditorState.LayerEdit) (value: float32) : EditorState.LayerEdit =
        { edit with Settings = { edit.Settings with Streaming = Proximity (change (proximityOf edit) value) } }
    let position (axis: int) (edit: EditorState.LayerEdit) (value: float32) : EditorState.LayerEdit =
        let p = edit.Placement.Position
        let next =
            match axis with
            | 0 -> Vector3(value, p.Y, p.Z)
            | 1 -> Vector3(p.X, value, p.Z)
            | _ -> Vector3(p.X, p.Y, value)
        { edit with Placement = { edit.Placement with Position = next } }
    let rotation (edit: EditorState.LayerEdit) (euler: Vector3) : EditorState.LayerEdit =
        { edit with
            Euler = euler
            Placement = { edit.Placement with Rotation = quaternionFromEulerDegrees euler } }
    let scale (edit: EditorState.LayerEdit) (value: float32) : EditorState.LayerEdit =
        { edit with Placement = { edit.Placement with Scale = Vector3(value, value, value) } }

    // ── Placement (validated, one step per released drag) ──
    if drag "Pos X" (fun e -> e.Placement.Position.X) (position 0) 0.05f 0.0f 0.0f "%.3f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Pos Y" (fun e -> e.Placement.Position.Y) (position 1) 0.05f 0.0f 0.0f "%.3f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Pos Z" (fun e -> e.Placement.Position.Z) (position 2) 0.05f 0.0f 0.0f "%.3f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Rot X" (fun e -> e.Euler.X) (fun e v -> rotation e (Vector3(v, e.Euler.Y, e.Euler.Z))) 0.5f 0.0f 0.0f "%.1f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Rot Y" (fun e -> e.Euler.Y) (fun e v -> rotation e (Vector3(e.Euler.X, v, e.Euler.Z))) 0.5f 0.0f 0.0f "%.1f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Rot Z" (fun e -> e.Euler.Z) (fun e v -> rotation e (Vector3(e.Euler.X, e.Euler.Y, v))) 0.5f 0.0f 0.0f "%.1f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement
    if drag "Scale" (fun e -> e.Placement.Scale.X) scale 0.01f 0.001f 1000.0f "%.3f" then
        do Selection.setLayerPlacement shared &state layerId working.Placement

    // ── Settings ──
    let mutable visible = working.Settings.Visible
    if ImGui.checkbox("Visible", &visible) then
        working <- { working with Settings = { working.Settings with Visible = visible } }
        do Selection.setLayerSettings shared &state layerId working.Settings
    let mutable collision = working.Settings.Collision
    if ImGui.checkbox("Collision", &collision) then
        working <- { working with Settings = { working.Settings with Collision = collision } }
        do Selection.setLayerSettings shared &state layerId working.Settings

    // ── Streaming mode (spec 118): mode switch carries deterministic destination defaults ──
    let currentChoice = streamingChoiceOf working.Settings.Streaming
    if ImGui.beginCombo("Streaming", streamingChoiceName currentChoice, 0) then
        for candidate in streamingChoices do
            if ImGui.selectable (streamingChoiceName candidate) (candidate = currentChoice) then
                if candidate <> currentChoice then
                    working <- { working with Settings = { working.Settings with Streaming = streamingForChoice candidate } }
                    do Selection.setLayerSettings shared &state layerId working.Settings
        do ImGui.endCombo()

    match working.Settings.Streaming with
    | Manual loaded ->
        let mutable l = loaded
        if ImGui.checkbox("Loaded", &l) then
            working <- { working with Settings = { working.Settings with Streaming = Manual l } }
            do Selection.setLayerSettings shared &state layerId working.Settings
    | Proximity _ ->
        if drag "Load distance" (fun e -> (proximityOf e).LoadDistance) (setProximity (fun p v -> { p with LoadDistance = v })) 0.1f 0.0f 10000.0f "%.2f" then
            do Selection.setLayerSettings shared &state layerId working.Settings
        if drag "Unload distance" (fun e -> (proximityOf e).UnloadDistance) (setProximity (fun p v -> { p with UnloadDistance = v })) 0.1f 0.0f 10000.0f "%.2f" then
            do Selection.setLayerSettings shared &state layerId working.Settings
        if drag "Dwell seconds" (fun e -> (proximityOf e).DwellSeconds) (setProximity (fun p v -> { p with DwellSeconds = v })) 0.05f 0.0f 3600.0f "%.2f" then
            do Selection.setLayerSettings shared &state layerId working.Settings

    // ── Link / compatibility actions ──
    if layer.Link = Linked && layer.State = Active then
        if ImGui.button("Make Editable", ImGui.ImVec2(0.0f, 0.0f)) then do Selection.makeLayerEditable shared &state layerId
    if layer.Link = Editable then
        if ImGui.button("Reset to Source", ImGui.ImVec2(0.0f, 0.0f)) then do Selection.resetLayer shared &state layerId
    if ImGui.button("Remove Layer", ImGui.ImVec2(0.0f, 0.0f)) then do Selection.removeLayer shared &state layerId

    // Retain the working copy only while a numeric control is live; finishing or leaving the layer drops it
    // so the controls re-seed from the committed layer next frame.
    if live then
        state.Editor <- { state.Editor with LayerEdit = Some working }
    else
        match state.Editor.LayerEdit with
        | Some edit when edit.LayerId = layerId -> state.Editor <- { state.Editor with LayerEdit = None }
        | _ -> ()

// The active zone's lighting (spec 043, FR-003): the Inspector's fallback subject, drawn when no
// entity is selected. Each control commits one `SetLight` step when it is released or left — the
// rule the trigger fields below use — so tuning the sun is reversible (FR-006) without putting a
// step on the stack per frame.
let private drawLighting (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) : unit =
    if not (ImGui.collapsingHeader("Lighting", 0)) then () else

    // ── Bind the numeric controls to one retained working light so an active drag accumulates
    // before the single commit on release (the same pattern as the Layer Inspector). ──
    let zoneName = state.ActiveZone
    let prior =
        match state.Editor.LightEdit with
        | Some edit when edit.Zone = zoneName -> Some edit
        | Some _ ->
            state.Editor <- { state.Editor with LightEdit = None }
            None
        | None -> None
    let mutable working =
        match prior with
        | Some edit -> edit.Working
        | None -> zone.Light
    let mutable live = false
    let drag (label: string) (get: Texture.LightSettings -> float32) (set: Texture.LightSettings -> float32 -> Texture.LightSettings) (speed: float32) (minimum: float32) (maximum: float32) (format: string) : bool =
        let mutable value = get working
        do ImGui.dragFloat(label, &value, speed, minimum, maximum, format, 0) |> ignore
        let active = ImGui.isItemActive()
        let committed = ImGui.isItemDeactivatedAfterEdit()
        if active then live <- true
        if active || committed then working <- set working value
        committed

    // ── the sun's angles: bounded, so the derived direction is never degenerate (FR-009) ──
    if drag "Sun Pitch" (fun light -> light.Pitch) (fun light value -> { light with Pitch = value }) 0.5f 10.0f 90.0f "%.1f" then
        do Selection.setLight shared &state (fun _ -> working)

    if drag "Sun Yaw" (fun light -> light.Yaw) (fun light value -> { light with Yaw = value }) 1.0f 0.0f 360.0f "%.1f" then
        do Selection.setLight shared &state (fun _ -> working)

    // ── the light colour: a shared picker over the reused buffer ──
    let committed, colourLive = colourPicker "Light Colour" state.Editor.LightColorBuffer state.Editor.LightColorEditing zone.Light.Color
    if committed then
        let buffer = state.Editor.LightColorBuffer
        do Selection.setLight shared &state (fun light -> { light with Color = Vector3(buffer.[0], buffer.[1], buffer.[2]) })
    state.Editor <- { state.Editor with LightColorEditing = colourLive }

    if drag "Ambient" (fun light -> light.Ambient) (fun light value -> { light with Ambient = value }) 0.01f 0.1f 1.5f "%.2f" then
        do Selection.setLight shared &state (fun _ -> working)

    if live then
        state.Editor <- { state.Editor with LightEdit = Some { Zone = zoneName; Working = working } }
    else
        match state.Editor.LightEdit with
        | Some edit when edit.Zone = zoneName -> state.Editor <- { state.Editor with LightEdit = None }
        | _ -> ()

// The active zone's sky (spec 092, spec 112): the Inspector's fallback subject, beside the lighting.
// The mode combo commits one `SetSkydome` step; procedural colours use the shared scaffold and its
// reused buffers. Choosing Panoramic without a reference waits for a valid picker selection.
let private skyModeName (mode: Skydome.SkyMode) : string =
    match mode with
    | Skydome.Disabled -> "Disabled"
    | Skydome.Procedural -> "Procedural"
    | Skydome.Panoramic -> "Panoramic"

let private skyModes : Skydome.SkyMode list = [ Skydome.Disabled; Skydome.Procedural; Skydome.Panoramic ]

let private drawSkydome (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zoneName: string) (zone: Zone.Zone) : unit =
    if not (ImGui.collapsingHeader("Sky", 0)) then () else

    if state.Editor.SkyUiZone <> Some zoneName then
        state.Editor <- { state.Editor with SkyUiZone = Some zoneName; SkyPickError = None; SkyPendingPanoramic = false; SkyGesture = None }

    let currentMode = zone.Skydome.Mode
    if ImGui.beginCombo("Mode", skyModeName currentMode, 0) then
        for candidate in skyModes do
            if ImGui.selectable (skyModeName candidate) (candidate = currentMode) && candidate <> currentMode then
                if candidate = Skydome.Panoramic && zone.Skydome.Panorama.IsNone then
                    state.Editor <- { state.Editor with SkyPendingPanoramic = true; SkyPickError = None }
                else
                    state.Editor <- { state.Editor with SkyPendingPanoramic = false; SkyPickError = None }
                    do Selection.setSkydome shared &state (fun sky -> { sky with Mode = candidate })
        do ImGui.endCombo()

    if zone.Skydome.Mode = Skydome.Panoramic || state.Editor.SkyPendingPanoramic then
        let currentReference =
            match zone.Skydome.Panorama with
            | Some reference -> reference
            | None -> "(none)"
        if ImGui.beginCombo("Panorama", currentReference, 0) then
            if shared.Assets.Skies.Length = 0 then do ImGui.textUnformatted("(no images in assets/skies/)")
            for reference in shared.Assets.Skies do
                if ImGui.selectable reference (Some reference = zone.Skydome.Panorama) then
                    match Assets.validateSkyReference shared.Assets reference with
                    | Ok () ->
                        state.Editor <- { state.Editor with SkyPendingPanoramic = false; SkyPickError = None }
                        do Selection.setSkydome shared &state (fun sky -> { sky with Mode = Skydome.Panoramic; Panorama = Some reference })
                    | Error message ->
                        state.Editor <- { state.Editor with SkyPickError = Some message }
            do ImGui.endCombo()
        if state.Editor.SkyPendingPanoramic then
            if ImGui.smallButton("Cancel Panoramic") then
                state.Editor <- { state.Editor with SkyPendingPanoramic = false; SkyPickError = None }
        match state.Editor.SkyPickError with
        | Some message -> do ImGui.textUnformatted message
        | None -> ()
        // Preparation (decode + BC7 encode + cache write) runs off the frame thread so a large
        // panorama never freezes the editor; show that it is still in flight.
        match zone.SkyResidency with
        | Skydome.Unloaded when zone.Skydome.Mode = Skydome.Panoramic -> do ImGui.textUnformatted("Preparing panorama...")
        | _ -> ()

    if zone.Skydome.Mode = Skydome.Panoramic then
        let mutable rotation = zone.Skydome.Rotation
        let changed = ImGui.dragFloat("Rotation", &rotation, 1.0f, 0.0f, 360.0f, "%.0f", 0)
        if changed then
            match Skydome.normalizeRotation rotation with
            | Some wrapped -> do Selection.previewSkydome &state (fun sky -> { sky with Rotation = wrapped })
            | None -> ()
        if ImGui.isItemDeactivatedAfterEdit() then
            do Selection.commitSkydomeGesture shared &state

        let mutable brightness = zone.Skydome.Brightness
        let changed = ImGui.dragFloat("Brightness", &brightness, 0.01f, 0.0f, 2.0f, "%.2f", 0)
        if changed then
            match Skydome.trySetBrightness brightness with
            | Some value -> do Selection.previewSkydome &state (fun sky -> { sky with Brightness = value })
            | None -> ()
        if ImGui.isItemDeactivatedAfterEdit() then
            do Selection.commitSkydomeGesture shared &state

    if zone.Skydome.Mode = Skydome.Procedural then
        let committed, live = colourPicker "Zenith Colour" state.Editor.ZenithColorBuffer state.Editor.ZenithColorEditing zone.Skydome.Zenith
        let buffer = state.Editor.ZenithColorBuffer
        if live then
            do Selection.previewSkydome &state (fun sky -> { sky with Zenith = Vector3(buffer.[0], buffer.[1], buffer.[2]) })
        if committed then
            do Selection.commitSkydomeGesture shared &state
        state.Editor <- { state.Editor with ZenithColorEditing = live }

        let committed, live = colourPicker "Horizon Colour" state.Editor.HorizonColorBuffer state.Editor.HorizonColorEditing zone.Skydome.Horizon
        let buffer = state.Editor.HorizonColorBuffer
        if live then
            do Selection.previewSkydome &state (fun sky -> { sky with Horizon = Vector3(buffer.[0], buffer.[1], buffer.[2]) })
        if committed then
            do Selection.commitSkydomeGesture shared &state
        state.Editor <- { state.Editor with HorizonColorEditing = live }

// The active zone's grass wind (spec 129): direction/speed/strength beside Lighting and Sky.
// Dragging previews live; releasing commits one `SetWind` step; invalid edits are rejected.
let private drawWind (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) : unit =
    if not (ImGui.collapsingHeader("Wind", 0)) then () else
    let mutable direction = zone.Wind.DirectionDegrees
    if ImGui.dragFloat("Direction (degrees)", &direction, 1.0f, 0.0f, 360.0f, "%.0f", 0) then
        do Selection.previewWind &state (fun wind -> { wind with DirectionDegrees = direction })
    if ImGui.isItemDeactivatedAfterEdit() then
        do Selection.commitWindGesture shared &state
    let mutable speed = zone.Wind.SpeedMetresPerSecond
    if ImGui.dragFloat("Speed (m/s)", &speed, 0.05f, 0.0f, 20.0f, "%.2f", 0) then
        do Selection.previewWind &state (fun wind -> { wind with SpeedMetresPerSecond = speed })
    if ImGui.isItemDeactivatedAfterEdit() then
        do Selection.commitWindGesture shared &state
    let mutable strengthPercent = zone.Wind.Strength * 100.0f
    if ImGui.dragFloat("Strength (%)", &strengthPercent, 0.5f, 0.0f, 100.0f, "%.0f", 0) then
        do Selection.previewWind &state (fun wind -> { wind with Strength = strengthPercent / 100.0f })
    if ImGui.isItemDeactivatedAfterEdit() then
        do Selection.commitWindGesture shared &state
    if zone.Wind.Strength <= 0.0f then do ImGui.textUnformatted "No wind motion (strength 0)"

// The selected waypoint's chain: its next (any other live waypoint, or no next) and an add-next menu. The
// chain is a property of the waypoint, so it lives in the Inspector; the Outliner only creates and lists.
let private drawWaypointChain
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (zone: Zone.Zone)
    (ref: EntityRef) : unit =
    do ImGui.separator()

    // ── the next waypoint: every other live waypoint, plus "(end)" which breaks the chain ──
    let options = ResizeArray<EntityRef option * string>()
    do options.Add((None, "(end)"))
    let slots = zone.Waypoints.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let candidate = waypointRef (uint32 i) slot.Generation
            if candidate <> ref then options.Add((Some candidate, slot.Value.Base.Name))

    let next = Zone.waypointNext zone ref
    // `waypointNext` yields only a live waypoint other than this one, so it is always among the options.
    let current = options |> Seq.find (fun (candidate, _) -> candidate = next)
    // The picker reports through a local rather than a closure over `state`, which is a byref.
    let mutable picked = next
    do CueTree.filteredCombo
        state.Editor.ComboFilter
        "Next##waypoint_next"
        (snd current)
        (List.ofSeq options)
        snd
        current
        (fun (candidate, _) -> picked <- candidate)
    if picked <> next then
        do Selection.linkRef shared &state ref picked

    // ── extend: stamp a new waypoint at an anchor and insert it, in one `LinkSpawn` step ──
    let waypointRoom = zone.Waypoints.Count < zone.Waypoints.Capacity
    do ImGui.beginDisabled(not waypointRoom)
    if ImGui.button("Add Next...", ImGui.ImVec2(0.0f, 0.0f)) then
        do ImGui.openPopup("##waypoint_add_next", 0)
    do ImGui.endDisabled()

    if ImGui.beginPopup("##waypoint_add_next", 0) then
        do ImGui.beginDisabled(not waypointRoom)
        for anchor in EditorState.spawnAnchors do
            if ImGui.menuItem(EditorState.anchorName anchor, null, false, Spawning.anchorAvailable zone anchor) then
                do Spawning.spawnNextWaypointAt &state ref anchor
                do ImGui.closeCurrentPopup()
        do ImGui.endDisabled()
        do ImGui.endPopup()

// Part-level authored motion (spec 122): static, slide offset, or swing axis and signed degrees.
let private drawMotion (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) (ref: EntityRef) : unit =
    match Zone.tryLayerForPart zone ref with
    | ValueNone -> ()
    | ValueSome layer ->
    let handle = handleOf ref
    if layer.State <> Active || not (layer.Parts.IsAlive handle) then
        if state.Editor.PartMotionEdit.IsSome then state.Editor <- { state.Editor with PartMotionEdit = None }
        do ImGui.textUnformatted "Motion: (layer not loaded)"
    else
    let part = layer.Parts.Get handle
    let partName = part.State.Base.Name
    let current = layer.PartMotions.TryFind partName
    // Retain the working definition across frames while a drag is live so ImGui's accumulator
    // is not reset from the committed definition; clear it on release so the controls re-seed.
    let prior =
        match state.Editor.PartMotionEdit with
        | Some edit when edit.Ref = ref -> Some edit
        | Some _ ->
            state.Editor <- { state.Editor with PartMotionEdit = None }
            None
        | None -> None
    let mutable working =
        match prior with
        | Some edit -> edit.Definition
        | None -> current
    let kindOf (definition: PartMotionDefinition option) : string =
        match definition with
        | None -> "None"
        | Some (Entity.Slide _) -> "Slide"
        | Some (Entity.Swing _) -> "Swing"
    let kind = kindOf working
    do ImGui.textUnformatted "Motion"
    if ImGui.beginCombo("Kind##motion", kind, 0) then
        for candidate in [ "None"; "Slide"; "Swing" ] do
            if ImGui.selectable (candidate + "##motionKind" + candidate) (candidate = kind) then
                if candidate <> kind then
                    let next =
                        match candidate with
                        | "None" -> None
                        | "Slide" -> Some PartMotion.defaultSlide
                        | _ -> Some PartMotion.defaultSwing
                    match Selection.setPartMotion shared &state ref next with
                    | Ok _ -> working <- next
                    | Error _ -> ()
                do ImGui.closeCurrentPopup()
        do ImGui.endCombo()
    let mutable live = false
    let drag (label: string) (value: float32) (apply: float32 -> unit) (speed: float32) (minimum: float32) (maximum: float32) : bool =
        let mutable v = value
        do ImGui.dragFloat(label, &v, speed, minimum, maximum, "%.3f", 0) |> ignore
        let active = ImGui.isItemActive()
        let committed = ImGui.isItemDeactivatedAfterEdit()
        if active then live <- true
        if active || committed then apply v
        committed
    match working with
    | None -> do ImGui.textUnformatted "Static"
    | Some (Entity.Slide offset) ->
        if drag "Offset X##motion" offset.X (fun v -> match working with Some (Entity.Slide o) -> working <- Some (Entity.Slide(Vector3(v, o.Y, o.Z))) | _ -> ()) 0.01f -1000.0f 1000.0f then
            Selection.setPartMotion shared &state ref working |> ignore
        if drag "Offset Y##motion" offset.Y (fun v -> match working with Some (Entity.Slide o) -> working <- Some (Entity.Slide(Vector3(o.X, v, o.Z))) | _ -> ()) 0.01f -1000.0f 1000.0f then
            Selection.setPartMotion shared &state ref working |> ignore
        if drag "Offset Z##motion" offset.Z (fun v -> match working with Some (Entity.Slide o) -> working <- Some (Entity.Slide(Vector3(o.X, o.Y, v))) | _ -> ()) 0.01f -1000.0f 1000.0f then
            Selection.setPartMotion shared &state ref working |> ignore
    | Some (Entity.Swing (axis, degrees)) ->
        if drag "Axis X##motion" axis.X (fun v -> match working with Some (Entity.Swing (a, d)) -> working <- Some (Entity.Swing(Vector3(v, a.Y, a.Z), d)) | _ -> ()) 0.01f -10.0f 10.0f then
            Selection.setPartMotion shared &state ref working |> ignore
        if drag "Axis Y##motion" axis.Y (fun v -> match working with Some (Entity.Swing (a, d)) -> working <- Some (Entity.Swing(Vector3(a.X, v, a.Z), d)) | _ -> ()) 0.01f -10.0f 10.0f then
            Selection.setPartMotion shared &state ref working |> ignore
        if drag "Axis Z##motion" axis.Z (fun v -> match working with Some (Entity.Swing (a, d)) -> working <- Some (Entity.Swing(Vector3(a.X, a.Y, v), d)) | _ -> ()) 0.01f -10.0f 10.0f then
            Selection.setPartMotion shared &state ref working |> ignore
        if drag "Degrees##motion" degrees (fun v -> match working with Some (Entity.Swing (a, _)) -> working <- Some (Entity.Swing(a, v)) | _ -> ()) 0.5f -180.0f 180.0f then
            Selection.setPartMotion shared &state ref working |> ignore
    if live then
        state.Editor <- { state.Editor with PartMotionEdit = Some { Ref = ref; Definition = working } }
    else
        match state.Editor.PartMotionEdit with
        | Some edit when edit.Ref = ref -> state.Editor <- { state.Editor with PartMotionEdit = None }
        | _ -> ()

// ── shader assignments (spec 124) ──

type private SurfaceTarget =
    { Ref : EntityRef
      Assignments : Surface.Assignments
      Renderer : EnvironmentRender.EnvironmentRender
      World : Matrix4x4
      RoomBounds : Gltf.Bounds voption
      LayerId : uint32
      LayerName : string
      PartEpoch : uint32
      Owner : string
      PartName : string
      SubmeshIndex : int
      SubmeshCount : int
      IsPart : bool
      Parent : Surface.StaticAssignment option
      Library : ShaderLibrary.ShaderLibrary }

let private makeSurfaceTarget (shared: SharedState.SharedState) (zone: Zone.Zone) (ref: EntityRef) : SurfaceTarget option =
    if ref.Kind = EntityKind.Part then
        let layer = Zone.tryLayerForPart zone ref
        match layer with
        | ValueNone -> None
        | ValueSome layer ->
        let handle = handleOf ref
        if layer.State <> Active || not (layer.Parts.IsAlive handle) then None else
        let part = layer.Parts.Get handle
        let state = part.State
        let renderer = part.Renderer
        let assignments = SurfaceResolver.partAssignments layer state.Base.Name state.SubmeshIndex state.SubmeshCount
        let world = Entity.modelMatrix (Entity.effectiveTransform part) * renderer.OrientationMatrix * EnvironmentLayer.placementMatrix layer
        let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
        let roomBounds =
            if shared.Assets.Environments.TryGetValue(layer.AssetId, &asset) then EnvironmentLayer.worldBounds layer asset
            else ValueNone
        Some
            { Ref = ref
              Assignments = assignments
              Renderer = renderer
              World = world
              RoomBounds = roomBounds
              LayerId = layer.Id
              LayerName = layer.Name
              PartEpoch = layer.PartEpoch
              Owner = state.Base.Name
              PartName = state.Base.Name
              SubmeshIndex = state.SubmeshIndex
              SubmeshCount = state.SubmeshCount
              IsPart = true
              Parent = Some layer.Settings.Shader
              Library = zone.Library }
    elif ref.Kind = EntityKind.Prop && zone.Props.IsAlive(handleOf ref) then
        let prop = zone.Props.Get(handleOf ref)
        let renderer = prop.Renderer
        Some
            { Ref = ref
              Assignments = prop.State.Surfaces
              Renderer = renderer
              World = Entity.modelMatrix (Entity.effectiveTransform prop) * renderer.OrientationMatrix
              RoomBounds = ValueNone
              LayerId = 0u
              LayerName = ""
              PartEpoch = 0u
              Owner = prop.State.Base.Name
              PartName = ""
              SubmeshIndex = 0
              SubmeshCount = 0
              IsPart = false
              Parent = None
              Library = zone.Library }
    else None

let private setTargetAssignments (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (target: SurfaceTarget) (assignments: Surface.Assignments) : unit =
    if target.IsPart then
        do Selection.setPartAssignments shared &state target.LayerId target.PartName target.SubmeshIndex target.SubmeshCount assignments
    else
        do Selection.setPropAssignments shared &state target.Ref assignments

let private explicitAt (scope: int option) (assignments: Surface.Assignments) : Surface.StaticAssignment option =
    match scope with
    | None -> assignments.Whole
    | Some index ->
    let slot = Surface.findSlot assignments index
    match slot with
    | ValueSome slot -> Some slot.Assignment
    | ValueNone -> None

let private withScope (scope: int option) (assignment: Surface.StaticAssignment) (assignments: Surface.Assignments) : Surface.Assignments =
    match scope with
    | None -> { assignments with Whole = Some assignment }
    | Some index -> Surface.setSlot index assignment assignments

let private clearScope (scope: int option) (assignments: Surface.Assignments) : Surface.Assignments =
    match scope with
    | None -> Surface.clearWhole assignments
    | Some index -> Surface.clearSlot index assignments

let private slotAssignmentAt (scope: int option) (assignments: Surface.Assignments) : Surface.StaticAssignment option =
    match scope with
    | None -> None
    | Some index ->
    let slot = Surface.findSlot assignments index
    match slot with
    | ValueSome slot -> Some slot.Assignment
    | ValueNone -> None

/// The labelled assignment chain resolved for a scope, nearest first.
let private scopeChain (target: SurfaceTarget) (scope: int option) : (string * Surface.StaticAssignment option) list =
    let slot =
        match scope with
        | Some index -> [ (sprintf "slot %d" index, slotAssignmentAt (Some index) target.Assignments) ]
        | None -> []
    if target.IsPart then
        slot @ [ ("part", target.Assignments.Whole); (sprintf "layer '%s'" target.LayerName, target.Parent) ]
    else
        slot @ [ ("prop", target.Assignments.Whole) ]

let private resolveScope (target: SurfaceTarget) (scope: int option) : Result<ShaderLibrary.ResolvedShader, string> =
    let slot = slotAssignmentAt scope target.Assignments
    if target.IsPart then
        match scope with
        | None -> ShaderLibrary.resolveChain target.Library [ target.Assignments.Whole; target.Parent ]
        | Some _ -> ShaderLibrary.resolveChain target.Library [ slot; target.Assignments.Whole; target.Parent ]
    else
        match scope with
        | None -> ShaderLibrary.resolvePropWhole target.Library target.Assignments.Whole
        | Some _ -> ShaderLibrary.resolvePropSlot target.Library target.Assignments.Whole slot

let private suggestedInside (target: SurfaceTarget) : Vector3 =
    let direction = EnvironmentLayer.proposeInsideDirection target.Renderer.Bounds target.World target.RoomBounds
    match direction with
    | ValueSome inside -> inside
    | ValueNone -> Vector3.UnitZ

let private targetSlots (renderer: EnvironmentRender.EnvironmentRender) (assignments: Surface.Assignments) : int array =
    let subs = EnvironmentAsset.submeshes renderer.Asset
    let first = max 0 renderer.SubmeshIndex
    let last = min (subs.Length - 1) (renderer.SubmeshIndex + renderer.SubmeshCount - 1)
    let collected = ResizeArray<int>()
    for i in first .. last do
        let index = subs.[i].MaterialIndex
        if not (collected.Contains index) then do collected.Add index
    for slot in assignments.Slots do
        if not (collected.Contains slot.MaterialIndex) then do collected.Add slot.MaterialIndex
    collected.ToArray()

let private slotPresent (renderer: EnvironmentRender.EnvironmentRender) (materialIndex: int) : bool =
    let subs = EnvironmentAsset.submeshes renderer.Asset
    let first = max 0 renderer.SubmeshIndex
    let last = min (subs.Length - 1) (renderer.SubmeshIndex + renderer.SubmeshCount - 1)
    let mutable found = false
    let mutable i = first
    while i <= last && not found do
        if subs.[i].MaterialIndex = materialIndex then found <- true
        i <- i + 1
    found

let private slotBlended (renderer: EnvironmentRender.EnvironmentRender) (materialIndex: int) : bool =
    let subs = EnvironmentAsset.submeshes renderer.Asset
    let first = max 0 renderer.SubmeshIndex
    let last = min (subs.Length - 1) (renderer.SubmeshIndex + renderer.SubmeshCount - 1)
    let mutable found = false
    let mutable i = first
    while i <= last && not found do
        if subs.[i].MaterialIndex = materialIndex && subs.[i].Material.AlphaMode = Gltf.Blend then found <- true
        i <- i + 1
    found

let private sameSurfaceNode (current: EditorState.SurfaceEdit) (key: EditorState.SurfaceEdit) : bool =
    current.Owner = key.Owner
    && current.LayerId = key.LayerId
    && current.PartEpoch = key.PartEpoch
    && current.Scope = key.Scope
    && current.NodePath = key.NodePath

let private activeSurfaceDraft (edit: EditorState.SurfaceEdit option) (key: EditorState.SurfaceEdit) : bool =
    match edit with
    | Some current -> sameSurfaceNode current key && current.Committed = key.Committed && current.History = key.History
    | None -> false

/// Decide how a stored surface draft applies to the node currently being drawn. A sibling node's
/// draft is left untouched; only a draft for this exact node whose committed basis or history
/// changed is cleared.
let surfaceDraft (edit: EditorState.SurfaceEdit option) (key: EditorState.SurfaceEdit) (committedInside: Vector3) : struct (Vector3 * bool) =
    match edit with
    | Some current when activeSurfaceDraft edit key -> struct (current.Inside, false)
    | Some current when sameSurfaceNode current key -> struct (committedInside, true)
    | _ -> struct (committedInside, false)

let private scopeValue (scope: int option) : int voption =
    match scope with
    | None -> ValueNone
    | Some material -> ValueSome material

let private commitOverride (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (target: SurfaceTarget) (scope: int option) (assignment: Surface.StaticAssignment) : unit =
    let assignments = withScope scope assignment target.Assignments
    do setTargetAssignments shared &state target assignments

let private drawSurfaceScope
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (target: SurfaceTarget)
    (scope: int option)
    (label: string)
    (note: string option) : unit =
    let kind =
        match target.Ref.Kind with
        | EntityKind.Actor -> "actor"
        | EntityKind.Environment -> "environment"
        | EntityKind.Prop -> "prop"
        | EntityKind.Part -> "part"
        | EntityKind.Waypoint -> "waypoint"
        | EntityKind.Trigger -> "trigger"
    let scopeName = match scope with Some index -> sprintf "slot%d" index | None -> "whole"
    do ImGui.pushId (sprintf "%s_%u_%u_%u_layer%u_epoch%u_%s" kind target.Ref.Index target.Ref.Generation target.Ref.Epoch target.LayerId target.PartEpoch scopeName)
    let explicit = explicitAt scope target.Assignments
    let resolved = resolveScope target scope
    do ImGui.textUnformatted(sprintf "%s (%s)" label (if explicit.IsSome then "explicit" else "inherited"))
    match note with
    | Some text -> do ImGui.textUnformatted(sprintf "  %s" text)
    | None -> ()
    match resolved with
    | Error reason ->
        do ImGui.textUnformatted(sprintf "  Missing: %s" reason)
    | Ok resolved ->
        do ImGui.textUnformatted(sprintf "  Effective: %s" resolved.Definition.Name)
        let ownership = shaderOwnership (scopeChain target scope)
        match ownership with
        | Error _ -> ()
        | Ok ownership ->
            do ImGui.textUnformatted(sprintf "  Selection: %s" ownership.Selection)
            do ImGui.textUnformatted(sprintf "  Parameters: %s" ownership.Parameters)
        if ImGui.smallButton("Open in Shaders") then
            state.Editor <- openDefinition state.Editor resolved.Definition.Name
        match Surface.windowInside resolved.Effective with
        | ValueSome inside -> do ImGui.textUnformatted (sprintf "  Inside: %.3f, %.3f, %.3f" inside.X inside.Y inside.Z)
        | ValueNone -> ()
        match resolved.Effective with
        | Surface.Static (Surface.Standard ground)
        | Surface.Static (Surface.Grass (ground, _)) ->
            match ground.Base with
            | Surface.ImportedBase -> ()
            | Surface.ProjectBase texture ->
                do ImGui.textUnformatted (sprintf "  Base texture: %s (%.2f m)" texture.Resource texture.TileMetres)
                do ImGui.textUnformatted "  Shared resource; this placement selection is local."
                if ImGui.smallButton("Open in Textures##inspector") then
                    state.Editor <- EditorState.openTexture texture.Resource state.Editor
        | Surface.Static (Surface.Window _) | Surface.Actor Surface.AnimeActor -> ()
    let currentName =
        match explicit with
        | Some assignment -> staticReferenceName assignment.Shader "(inherit)"
        | None -> "(inherit)"
    if ImGui.beginCombo("Shader", currentName, 0) then
        for definition in Selection.staticDefinitions target.Library do
            let baseAssignment = defaultArg explicit Surface.emptyStaticAssignment
            let next = { baseAssignment with Shader = Some (Surface.StaticShaderReference definition.Name) }
            let warnings = Selection.switchWarnings target.Library target.Parent scope next target.Assignments
            let label =
                if warnings.IsEmpty then definition.Name
                else sprintf "%s (removes %d incompatible override%s)" definition.Name warnings.Length (if warnings.Length = 1 then "" else "s")
            do ImGui.pushId definition.Name
            if ImGui.selectable label (currentName = definition.Name) then
                if target.IsPart then
                    do Selection.switchPartAssignment shared &state target.LayerId target.PartName target.SubmeshIndex target.SubmeshCount scope next
                else
                    do Selection.switchPropAssignment shared &state target.Ref scope next
                do ImGui.closeCurrentPopup()
            if not warnings.IsEmpty then
                do ImGui.setItemTooltip (String.concat "\n" warnings)
            do ImGui.popId()
        do ImGui.endCombo()
    let canClearShader = (scope.IsSome || target.IsPart)
    match explicit with
    | Some assignment when canClearShader && assignment.Shader.IsSome ->
        let next = { assignment with Shader = None }
        let warnings = Selection.switchWarnings target.Library target.Parent scope next target.Assignments
        let clearLabel =
            if warnings.IsEmpty then "Clear shader selection"
            else sprintf "Clear shader selection (removes %d incompatible override%s)" warnings.Length (if warnings.Length = 1 then "" else "s")
        if ImGui.button(clearLabel, ImGui.ImVec2(0.0f, 0.0f)) then
            if target.IsPart then
                do Selection.switchPartAssignment shared &state target.LayerId target.PartName target.SubmeshIndex target.SubmeshCount scope next
            else
                do Selection.switchPropAssignment shared &state target.Ref scope next
        if not warnings.IsEmpty then
            do ImGui.setItemTooltip (String.concat "\n" warnings)
    | _ -> ()
    match resolved with
    | Ok resolved ->
        match Surface.windowInside resolved.Effective with
        | ValueSome inside ->
            let key : EditorState.SurfaceEdit =
                { Owner = target.Ref
                  LayerId = target.LayerId
                  PartEpoch = target.PartEpoch
                  Scope = scope
                  NodePath = []
                  Committed = inside
                  History = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
                  Inside = inside }
            let draftOwned = activeSurfaceDraft state.Editor.SurfaceEdit key
            let struct (working, clearDraft) = surfaceDraft state.Editor.SurfaceEdit key inside
            if clearDraft then state.Editor <- { state.Editor with SurfaceEdit = None }
            let mutable vx = working.X
            let mutable vy = working.Y
            let mutable vz = working.Z
            let mutable edited = false
            let mutable released = false
            if ImGui.dragFloat("Inside X", &vx, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            if ImGui.dragFloat("Inside Y", &vy, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            if ImGui.dragFloat("Inside Z", &vz, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
            if ImGui.isItemDeactivatedAfterEdit() then released <- true
            let draft = Vector3(vx, vy, vz)
            let draftAssignment () =
                let baseAssignment = defaultArg explicit Surface.emptyStaticAssignment
                withScope scope { baseAssignment with Overrides = { Inside = Some draft } } target.Assignments
            if edited && not released then
                state.Editor <- { state.Editor with SurfaceEdit = Some { key with Inside = draft } }
                match Surface.validateInside draft with
                | Ok () ->
                    if target.IsPart then
                        do Selection.previewPartAssignments &state target.LayerId target.PartName target.SubmeshIndex target.SubmeshCount (draftAssignment ())
                    else
                        do Selection.previewPropAssignments &state target.Ref (draftAssignment ())
                | Error _ -> ()
            if released then
                if not clearDraft && (draftOwned || edited) then
                    match Surface.validateInside draft with
                    | Ok () ->
                        let baseAssignment = defaultArg explicit Surface.emptyStaticAssignment
                        do commitOverride shared &state target scope { baseAssignment with Overrides = { Inside = Some draft } }
                        state.Editor <- { state.Editor with SurfaceEdit = None }
                        do Selection.restoreSurfacePreview &state
                    | Error reason ->
                        do Diagnostics.reportf "zone '%s' %s: %s" state.ActiveZone target.Owner (Surface.staticAssignmentIssueLabel (scopeValue scope) (defaultArg explicit Surface.emptyStaticAssignment) reason)
                        state.Editor <- { state.Editor with SurfaceEdit = None }
                        do Selection.restoreSurfacePreview &state
                else
                    state.Editor <- { state.Editor with SurfaceEdit = None }
                    do Selection.restoreSurfacePreview &state
            if ImGui.button("Use suggested direction", ImGui.ImVec2(0.0f, 0.0f)) then
                let baseAssignment = defaultArg explicit Surface.emptyStaticAssignment
                do commitOverride shared &state target scope { baseAssignment with Overrides = { Inside = Some (suggestedInside target) } }
            if ImGui.button("Flip inside", ImGui.ImVec2(0.0f, 0.0f)) then
                let baseAssignment = defaultArg explicit Surface.emptyStaticAssignment
                do commitOverride shared &state target scope { baseAssignment with Overrides = { Inside = Some -inside } }
            if ImGui.button("Reset direction", ImGui.ImVec2(0.0f, 0.0f)) then
                match explicit with
                | Some assignment ->
                    let next = { assignment with Overrides = Surface.emptyOverrides }
                    if not (Surface.hasStaticAssignment next) then
                        do setTargetAssignments shared &state target (clearScope scope target.Assignments)
                    else
                        do commitOverride shared &state target scope next
                | None -> ()
        | ValueNone -> ()
    | Error _ -> ()
    do ImGui.popId()

let private drawSurfaces (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) (ref: EntityRef) : unit =
    let target = makeSurfaceTarget shared zone ref
    match target with
    | None -> ()
    | Some target ->
    match state.Editor.SurfaceEdit with
    | Some edit when edit.Owner <> target.Ref || edit.LayerId <> target.LayerId || edit.PartEpoch <> target.PartEpoch || edit.History <> (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length) ->
        do GameplayState.cancelShaderPreviews &state
    | _ -> ()
    do ImGui.textUnformatted "Surfaces"
    let wholeCanFade = EnvironmentLayer.hasBlendedGlass target.Renderer
    do drawSurfaceScope shared &state target None "Whole" (if wholeCanFade then None else Some "no blended glass submesh (fade disabled)")
    for index in targetSlots target.Renderer target.Assignments do
        let present = slotPresent target.Renderer index
        let canFade = present && slotBlended target.Renderer index
        let note =
            if not present then Some "slot not present in this target"
            elif not canFade then Some "no blended glass submesh for this slot"
            else None
        do drawSurfaceScope shared &state target (Some index) (sprintf "Slot %d" index) note

let private channelLabel (channel : SplatMap.PaintChannel) : string = SplatMap.channelName channel

/// Display label for a paint map on a target; extras include a short stable id suffix so equal
/// names on different maps cannot be confused while selection stays keyed by id.
let private paintMapName (target: PaintTarget.PaintTarget) (mapId: SplatMap.PaintMapId) : string =
    let nameOf (ground: Surface.Ground) =
        match mapId with
        | SplatMap.Primary -> Some ground.PrimaryName
        | SplatMap.Extra id ->
            ground.ExtraMaps
            |> Array.tryFind (fun map -> map.Id = id)
            |> Option.map (fun map -> map.Name)
    let name =
        target.Slots
        |> Array.tryPick (fun slot -> nameOf slot.Ground)
        |> Option.defaultValue (SplatMap.mapIdName mapId)
    match mapId with
    | SplatMap.Primary -> sprintf "%s (Primary)" name
    | SplatMap.Extra id -> sprintf "%s (%s)" name (id.ToString("N").Substring(0, 8))

/// Paint map selector shared by live target resolution and recovery: selecting a map cancels an
/// active stroke and makes it the editor's paint map; returns the map selected this frame.
let private paintMapCombo (state: byref<GameplayState.GameplayState>) (comboId: string) (mapIds: SplatMap.PaintMapId list) (label: SplatMap.PaintMapId -> string) (selectedMap: SplatMap.PaintMapId) : SplatMap.PaintMapId =
    let mutable selected = selectedMap
    if ImGui.beginCombo(comboId, label selected, 0) then
        for candidate in mapIds do
            let text = label candidate
            do ImGui.pushId text
            if ImGui.selectable(text) (candidate = selected) then
                if candidate <> selected then
                    if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
                    state.Editor <- { state.Editor with PaintMap = candidate }
                    selected <- candidate
                do ImGui.closeCurrentPopup()
            do ImGui.popId()
        do ImGui.endCombo()
    selected

/// Authored channel definition of one slot's ground for a map/channel (an extra lane is
/// Independent or Unused; the primary channel definition is authored directly).
let private mapChannelDefinition (ground: Surface.Ground) (mapId: SplatMap.PaintMapId) (channel: SplatMap.PaintChannel) : Surface.ChannelDefinition =
    match mapId with
    | SplatMap.Primary -> Surface.channelDefinition ground.Channels channel
    | SplatMap.Extra id ->
        match ground.ExtraMaps |> Array.tryFind (fun map -> map.Id = id) with
        | None -> Surface.Unused
        | Some map ->
            let lane =
                match channel with
                | SplatMap.Red -> map.Channels.Red
                | SplatMap.Green -> map.Channels.Green
                | SplatMap.Blue -> map.Channels.Blue
                | SplatMap.Alpha -> map.Channels.Alpha
            match lane with
            | Some name -> Surface.Independent name
            | None -> Surface.Unused

let private paintEndpointText (endpoint: Surface.ScalarEndpoint) : string =
    match endpoint with
    | Surface.OriginalMaterial -> "OriginalMaterial"
    | Surface.Explicit value -> sprintf "%.2f" value

let private scalarSettingRange (setting: string) : string =
    if setting = "Roughness" then "0.05..1" else "0..1"

let private drawPaintSection (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    do ImGui.separator()
    do ImGui.textUnformatted "Paint"
    let mutable paintMode = state.Editor.PaintMode
    if ImGui.checkbox("Paint mode", &paintMode) then
        if not paintMode then PaintTool.cancelStroke &state
        state.Editor <- { state.Editor with PaintMode = paintMode; PaintDiagnostic = None }
    match PaintTool.resolveTarget state with
    | Error reason ->
        do ImGui.textUnformatted (sprintf "Target: %s" reason)
        // Recovery remains available for a selected target with stored paint even when it is hidden,
        // non-resident or currently ineligible for painting. The selector lists the stored maps so a
        // damaged map stays reachable while another map is selected.
        match PaintTool.selectedPaint state with
        | Error _ -> ()
        | Ok (scope, selected, _) ->
        let stored = PaintTool.storedPaintMaps state
        // A selected map with no stored paint has nothing to recover, so fall back to the first
        // stored map (for example a lone damaged extra map while Primary is selected).
        let selected =
            if List.contains selected stored then selected else
            match stored with
            | [] -> selected
            | first :: _ ->
                if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
                state.Editor <- { state.Editor with PaintMap = first }
                first
        let selectedMap =
            if stored.Length > 1 then
                paintMapCombo &state "Map##paint_map_recovery" stored SplatMap.mapIdName selected
            else
                selected
        let paint = Map.tryFind selectedMap (Zone.getPaint (GameplayState.activeZone state) scope)
        match paint with
        | Some (SplatMap.Painted map) ->
            do ImGui.textUnformatted (sprintf "Map: %s" (SplatMap.mapIdName selectedMap))
            do ImGui.textUnformatted (sprintf "Status: %dx%d" map.Width map.Height)
            if ImGui.button("Reset Paint", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.resetPaint shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
        | Some (SplatMap.Damaged (_, damageReason)) ->
            do ImGui.textUnformatted (sprintf "Map: %s" (SplatMap.mapIdName selectedMap))
            do ImGui.textUnformatted (sprintf "Status: damaged - %s" damageReason)
            if ImGui.button("Retry Load", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.retryLoad shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
            if ImGui.button("Reset Paint", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.resetPaint shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
        | _ -> ()
    | Ok target ->
        do ImGui.textUnformatted (sprintf "Target: %s" target.Name)
        let mapIds = PaintTarget.mapIds target
        let available =
            if List.contains state.Editor.PaintMap mapIds then state.Editor.PaintMap
            else
                if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
                state.Editor <- { state.Editor with PaintMap = SplatMap.Primary }
                SplatMap.Primary
        let selectedMap = paintMapCombo &state "Map##paint_map" mapIds (paintMapName target) available
        let summaries = PaintTarget.channelSummariesFor selectedMap target
        let summaryFor channel = summaries |> Array.tryFind (fun summary -> summary.Channel = channel)
        let roles = PaintTarget.roleVectorFor selectedMap target
        // The role vector includes retained (possibly dormant) channels not present in the summaries.
        let roleText =
            PaintRoles.channelOrder
            |> Array.map (fun channel -> sprintf "%s %s" (channelLabel channel) (PaintRoles.roleName (SplatMap.roleOf channel roles)))
            |> Array.toList
            |> String.concat ", "
        do ImGui.textUnformatted (sprintf "Target roles: %s" roleText)
        do ImGui.textUnformatted "Channels:"
        for channel in PaintRoles.channelOrder do
            let declarations =
                target.Slots
                |> Array.map (fun slot -> slot.SubmeshIndex, mapChannelDefinition slot.Ground selectedMap channel)
            let labelled =
                declarations
                |> Array.choose (fun (slot, definition) ->
                    match Surface.activeChannelName definition with
                    | Some name -> Some (slot, name)
                    | None -> None)
            match summaryFor channel, labelled with
            | None, [||] ->
                do ImGui.textUnformatted (sprintf "  %s unbound" (channelLabel channel))
            | summaryOpt, _ ->
            let distinctNames = labelled |> Array.map snd |> Array.distinct
            let nameText =
                if distinctNames.Length = 0 then channelLabel channel
                elif distinctNames.Length = 1 then distinctNames.[0]
                else
                    labelled
                    |> Array.map (fun (slot, name) -> sprintf "'%s' (Slot %d)" name slot)
                    |> Array.distinct
                    |> String.concat " / "
            let role = SplatMap.roleOf channel roles
            let texture =
                declarations
                |> Array.tryPick (fun (_, definition) ->
                    match definition with
                    | Surface.Blend (_, Some value) -> Some value.Resource
                    | _ -> None)
            let textureText = match texture with Some resource -> sprintf " texture '%s'" resource | None -> ""
            let offered =
                match summaryOpt with
                | Some summary when not summary.Used -> " (declared, unused - not offered)"
                | _ -> ""
            do ImGui.textUnformatted (sprintf "  %s '%s' [%s]%s%s" (channelLabel channel) nameText (PaintRoles.roleName role) textureText offered)
            match summaryOpt with
            | None -> ()
            | Some summary ->
                for consumer in summary.Consumers do
                    match consumer with
                    | PaintRoles.TextureLayer (slot, resource) ->
                        do ImGui.textUnformatted (sprintf "    Slot %d texture '%s'" slot resource)
                    | PaintRoles.ScalarSetting (slot, setting, zero, full) ->
                        do ImGui.textUnformatted (sprintf "    Slot %d %s zero %s full %.2f (range %s)" slot setting (paintEndpointText zero) full (scalarSettingRange setting))
                    | PaintRoles.GrassSetting (slot, setting, zero, full) ->
                        do ImGui.textUnformatted (sprintf "    Slot %d grass %s zero %.3f full %.3f" slot setting zero full)
        let selectedChannel = state.Editor.PaintBrush.Channel
        for slot in target.Slots do
            let consumers =
                summaries
                |> Array.tryFind (fun summary -> summary.Channel = selectedChannel)
                |> Option.map (fun summary -> summary.Consumers |> List.filter (function | PaintRoles.TextureLayer (s, _) | PaintRoles.ScalarSetting (s, _, _, _) | PaintRoles.GrassSetting (s, _, _, _) -> s = slot.SubmeshIndex))
                |> Option.defaultValue []
            let uses =
                match consumers with
                | [] -> "does not use this channel"
                | values ->
                    values
                    |> List.map (function
                        | PaintRoles.TextureLayer (_, resource) -> sprintf "texture '%s'" resource
                        | PaintRoles.ScalarSetting (_, setting, zero, full) -> sprintf "%s %s..%.2f" setting (paintEndpointText zero) full
                        | PaintRoles.GrassSetting (_, setting, zero, full) -> sprintf "grass %s %.3f..%.3f" setting zero full)
                    |> String.concat ", "
            do ImGui.textUnformatted (sprintf "  Slot %d [%s]: %s" slot.SubmeshIndex slot.Definition uses)
        let mapPaint = PaintTarget.paintFor selectedMap target
        match mapPaint with
        | None -> do ImGui.textUnformatted "Status: unpainted"
        | Some (SplatMap.Painted map) ->
            do ImGui.textUnformatted (sprintf "Status: %dx%d" map.Width map.Height)
        | Some (SplatMap.Damaged (_, reason)) ->
            do ImGui.textUnformatted (sprintf "Status: damaged - %s" reason)
        match mapPaint with
        | Some (SplatMap.Painted _) ->
            if ImGui.button("Reset Paint", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.resetPaint shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
        | Some (SplatMap.Damaged _) ->
            if ImGui.button("Retry Load", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.retryLoad shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
            if ImGui.button("Reset Paint", ImGui.ImVec2(0.0f, 0.0f)) then
                match PaintTool.resetPaint shared &state with
                | Ok () -> ()
                | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
        | None -> ()
        let mutable brush = state.Editor.PaintBrush
        let mutable changed = false
        let mutable radius = brush.Radius
        if ImGui.dragFloat("Radius (m)", &radius, 0.05f, 0.05f, 100.0f, "%.2f", 0) then
            brush <- { brush with Radius = radius }; changed <- true
        let mutable strength = brush.Strength
        if ImGui.dragFloat("Strength", &strength, 0.01f, 0.0f, 1.0f, "%.2f", 0) then
            brush <- { brush with Strength = strength }; changed <- true
        let mutable hardness = brush.Hardness
        if ImGui.dragFloat("Hardness", &hardness, 0.01f, 0.0f, 1.0f, "%.2f", 0) then
            brush <- { brush with Hardness = hardness }; changed <- true
        let currentChannel = channelLabel brush.Channel
        let mapChannels = PaintTarget.channelsFor selectedMap target
        if ImGui.beginCombo("Channel", currentChannel, 0) then
            // Only channels with a consumer on the selected map are offered as brush choices.
            for channel in mapChannels do
                if ImGui.selectable(channelLabel channel) (channel = brush.Channel) then
                    brush <- { brush with Channel = channel }; changed <- true
                    do ImGui.closeCurrentPopup()
            do ImGui.endCombo()
        let mutable erase = brush.Erase
        if ImGui.checkbox("Erase", &erase) then
            brush <- { brush with Erase = erase }; changed <- true
        let selectedRole = SplatMap.roleOf brush.Channel roles
        if selectedRole = SplatMap.Independent && List.contains brush.Channel mapChannels then
            let mutable coverage = brush.TargetCoverage * 100.0f
            if ImGui.dragFloat("Target coverage", &coverage, 1.0f, 0.0f, 100.0f, "%.0f%%", 0) then
                brush <- { brush with TargetCoverage = max 0.0f (min 1.0f (coverage / 100.0f)) }; changed <- true
            if brush.Erase then
                do ImGui.textUnformatted "Erase targets zero; target coverage is ignored while erasing."
        elif selectedRole = SplatMap.Blend then
            // Name the other Blend weights (including dormant retained Blend channels) that can decrease.
            let decreased =
                PaintRoles.channelOrder
                |> Array.filter (fun channel -> channel <> brush.Channel && SplatMap.roleOf channel roles = SplatMap.Blend)
                |> Array.map (fun channel ->
                    match summaryFor channel with
                    | Some summary when summary.Used ->
                        let name = match summary.Names with name :: _ -> name | [] -> channelLabel channel
                        sprintf "%s '%s'" (channelLabel channel) name
                    | Some summary ->
                        let name = match summary.Names with name :: _ -> name | [] -> channelLabel channel
                        sprintf "%s '%s' (dormant)" (channelLabel channel) name
                    | None -> sprintf "%s (dormant)" (channelLabel channel))
            if decreased.Length > 0 then
                do ImGui.textUnformatted (sprintf "Blend stroke can decrease other Blend weights: %s" (String.concat ", " (Array.toList decreased)))
        if changed then state.Editor <- { state.Editor with PaintBrush = brush }
        match mapPaint with
        | Some (SplatMap.Painted map) ->
            let dx, dz = PaintTool.mapDensity target map
            let densityText = if abs (dx - dz) < 0.05f then sprintf "%.1f samples/m" dx else sprintf "%.1f x %.1f samples/m" dx dz
            do ImGui.textUnformatted (sprintf "Density: fixed at %s" densityText)
        | Some (SplatMap.Damaged _) -> ()
        | None ->
            match PaintTool.targetLayout target with
            | Some layout ->
                // The first painted map fixes the target's layout; later maps inherit it so every
                // map stays loadable and shares one sampling frame.
                let dx, dz = PaintTool.layoutDensity target layout
                let densityText = if abs (dx - dz) < 0.05f then sprintf "%.1f samples/m" dx else sprintf "%.1f x %.1f samples/m" dx dz
                do ImGui.textUnformatted (sprintf "Layout: fixed at %dx%d (%s) by this target's existing paint" layout.Width layout.Height densityText)
                do ImGui.textUnformatted "New maps inherit the target's established paint layout."
            | None ->
            let mutable density = PaintTool.targetDensity state target selectedMap
            let changedDensity = ImGui.dragFloat("Density (samples/m)", &density, 1.0f, 1.0f, 256.0f, "%.0f", 0)
            if changedDensity then
                state.Editor <- { state.Editor with PaintDensities = Map.add (PaintStore.paintKeyOf target.Key selectedMap) (max 1.0f density) state.Editor.PaintDensities }
            match PaintTool.plannedFootprint state target selectedMap with
            | Ok plan ->
                do ImGui.textUnformatted (sprintf "Planned: %dx%d at %.1f samples/m" plan.Width plan.Height plan.Density)
                if plan.Reduced then
                    do ImGui.textUnformatted (sprintf "Automatic density reduction (%.1f) applied to fit the 4096-longest limit" plan.Density)
            | Error reason ->
                do ImGui.textUnformatted (sprintf "Planned footprint: %s" reason)
    match state.Editor.PaintDiagnostic with
    | Some reason -> do ImGui.textUnformatted (sprintf "Paint: %s" reason)
    | None -> ()

let private drawWindow (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (afterContents: unit -> unit) : unit =
    if state.Editor.Selection.IsSome && (state.Editor.SkyPendingPanoramic || state.Editor.SkyPickError.IsSome) then
        state.Editor <- { state.Editor with SkyPendingPanoramic = false; SkyPickError = None; SkyUiZone = None }
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    match state.Editor.SurfaceEdit with
    | Some edit when state.Editor.Selection <> Some edit.Owner || edit.History <> history ->
        do GameplayState.cancelShaderPreviews &state
    | _ -> ()
    let visible = ImGui.beginWindow("Inspector", System.IntPtr.Zero, 0)
    if visible then

        let zone = GameplayState.activeZone state

        match state.Editor.Selection with
        | Some ref ->
            if state.Editor.LayerEdit.IsSome then state.Editor <- { state.Editor with LayerEdit = None }
            match state.Editor.PartMotionEdit with
            | Some edit when ref.Kind <> EntityKind.Part || edit.Ref <> ref ->
                state.Editor <- { state.Editor with PartMotionEdit = None }
            | _ -> ()
            let entity = Zone.tryEntityAt zone ref
            match entity with
            | None -> do ImGui.text("(no selection)")
            | Some e ->

            // ── Name (editable; disabled for a linked layer's part) ──
            // One buffer serves every selected entity, and `NameEditRef` records the entity its
            // text belongs to. The buffer is re-seeded — which is also what re-points that ref —
            // only while the field is *not* live: overwriting a field that is being edited would
            // both lose the edit and hand the commit below the newly selected entity's name, to be
            // applied to the old one. The panels draw outliner-first, so changing the selection
            // with the field live is one click away, and that ordering is what used to rename the
            // previous selection to the new one's name.
            let partEditable, refusal =
                if ref.Kind <> EntityKind.Part then true, None else
                match Zone.tryLayerForPart zone ref with
                | ValueSome layer when layer.Link <> Editable ->
                    false, Some (sprintf "Read-only: layer '%s' is linked; make it editable first" layer.Name)
                | ValueSome layer when not layer.Wanted ->
                    false, Some (sprintf "Read-only: layer '%s' is not loaded" layer.Name)
                | ValueSome _ -> true, None
                | ValueNone -> false, Some "Read-only: this part's layer is not loaded"
            do ImGui.beginDisabled(not partEditable)
            let owner, commit, editing =
                committedText "Name" state.Editor.NameBuffer EditorState.entityNameMaxChars state.Editor.NameEditRef state.Editor.NameEditing ref e.Name
            match commit with
            | Some (target, name) when Selection.partEditAllowedQuiet zone target ->
                match Selection.renameRef shared &state target name with
                | Ok _ -> ()
                | Error message -> do Diagnostics.reportf "%s" message
            | _ -> () // the read-only reason is shown below; do not spam diagnostics from the panel
            state.Editor <- { state.Editor with NameEditRef = owner; NameEditing = editing }
            do ImGui.endDisabled()
            match refusal with
            | Some reason -> do ImGui.textUnformatted reason
            | None -> ()

            let position, rotation, scale = transformLines &state.Editor e.Transform
            do ImGui.textUnformatted position
            do ImGui.textUnformatted rotation
            do ImGui.textUnformatted scale

            if ref.Kind = EntityKind.Part then
                do drawPaintSection shared &state
                do drawSurfaces shared &state zone ref
                do drawMotion shared &state zone ref
            elif ref.Kind = EntityKind.Prop then
                do drawPaintSection shared &state
                do drawSurfaces shared &state zone ref

            // Waypoint-only: its link in a chain, authored as a property of the selected waypoint.
            if ref.Kind = EntityKind.Waypoint then
                do drawWaypointChain shared &state zone ref

            // Trigger-only: the volume's shape and its interaction settings. Each committed
            // edit is one `TriggerSet` step — a drag commits when it is released or left, like
            // the text fields commit when they are submitted or left.
            if ref.Kind = EntityKind.Trigger then
                match Zone.tryTriggerAt zone ref with
                | ValueNone -> ()
                | ValueSome trigger ->

                let mutable radius = trigger.State.Radius
                do ImGui.dragFloat("Radius", &radius, 0.05f, 0.0f, 1000.0f, "%.2f", 0) |> ignore
                if ImGui.isItemDeactivatedAfterEdit() then
                    Selection.updateTriggerRef shared &state ref (fun t -> { t with Radius = radius })

                let mutable height = trigger.State.Height
                do ImGui.dragFloat("Height", &height, 0.05f, 0.0f, 1000.0f, "%.2f", 0) |> ignore
                if ImGui.isItemDeactivatedAfterEdit() then
                    Selection.updateTriggerRef shared &state ref (fun t -> { t with Height = height })

                // The prompt commits like the entity name and has the same seed rule: it is
                // re-seeded, and re-pointed at the selected trigger, only while it is not live.
                let owner, commit, editing =
                    committedText "Prompt" state.Editor.PromptBuffer EditorState.entityNameMaxChars state.Editor.PromptEditRef state.Editor.PromptEditing ref trigger.State.Prompt
                match commit with
                | Some (target, prompt) -> Selection.updateTriggerRef shared &state target (fun t -> { t with Prompt = prompt })
                | None -> ()
                state.Editor <- { state.Editor with PromptEditRef = owner; PromptEditing = editing }

                // The enabled flag is the shared entity one: for a trigger it means it can
                // detect the player.
                let mutable enabled = trigger.State.Base.Enabled
                if ImGui.checkbox("Enabled", &enabled) then
                    Selection.updateTriggerRef shared &state ref (fun t -> { t with Base = { t.Base with Enabled = enabled } })

                // The trigger's three event cues (spec 121), edited inline through the shared control.
                // Every accepted edit is one `TriggerSet` step via `Selection.updateTriggerRef`.
                do CueEditor.drawTrigger shared &state ref

            // Actor-only: bind this actor as the played character. It is a zone's own edit like the zone's
            // light (spec 045), so it is one undoable step and the control reads the designation back — an
            // undo with nothing to see would not be much of an undo. It still touches no physics.
            if ref.Kind = EntityKind.Actor then
                let actor = Zone.captureActor zone ref

                // ── Actor shader assignment and effective shared settings (spec 125) ──
                do ImGui.separator()
                do ImGui.textUnformatted "Actor shader (this actor)"
                let shaderLabel = actorReferenceName actor.Shader "(unassigned)"
                match ShaderLibrary.resolveActor zone.Library actor.Shader with
                | Error reason ->
                    do ImGui.textUnformatted (sprintf "  Selected: %s" shaderLabel)
                    do ImGui.textUnformatted (sprintf "  Missing: %s" reason)
                | Ok definition ->
                    do ImGui.textUnformatted (sprintf "  Selected: %s" definition.Name)
                    if ImGui.smallButton("Open in Shaders##actor") then
                        state.Editor <- openDefinition state.Editor definition.Name
                if ImGui.beginCombo("Assign actor shader##actor_shader", shaderLabel, 0) then
                    for definition in Selection.actorDefinitions zone.Library do
                        do ImGui.pushId (sprintf "actor_shader_%s" definition.Name)
                        let reference = Some (Surface.ActorShaderReference definition.Name)
                        if ImGui.selectable definition.Name (actor.Shader = reference) then
                            match Selection.setActorShader shared &state ref reference with
                            | Ok _ -> ()
                            | Error reason -> do Diagnostics.reportf "actor shader: %s" reason
                            do ImGui.closeCurrentPopup()
                        do ImGui.popId()
                    do ImGui.endCombo()

                let mutable show = actor.ShowCollider
                if ImGui.checkbox("Show Collider", &show) then
                    do Zone.setShowCollider zone ref show

                // Physics mode: the player is always dynamic, so the combo is not offered for her.
                let isPlayer = zone.Player = ValueSome (Systems.playerHandleOf ref)
                if isPlayer then
                    do ImGui.textUnformatted "Physics: Dynamic (the player is always dynamic)"
                else
                    if ImGui.beginCombo("Physics", mobilityName actor.Physics.Mobility, 0) then
                        for mode in [ Dynamic; Kinematic; NoPhysics ] do
                            if ImGui.selectable (mobilityName mode) (actor.Physics.Mobility = mode) then
                                do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Mobility = mode })
                                do ImGui.closeCurrentPopup()
                        do ImGui.endCombo()

                // The numeric properties are shown where they have an effect: all four for
                // Dynamic, the contact pair for Kinematic, none for NoPhysics.
                let drag label (value: float32) (speed: float32) (minimum: float32) (maximum: float32) : float32 option =
                    let mutable v = value
                    do ImGui.dragFloat(label, &v, speed, minimum, maximum, "%.2f", 0) |> ignore
                    if ImGui.isItemDeactivatedAfterEdit() then Some v else None

                match actor.Physics.Mobility with
                | Dynamic ->
                    match drag "Mass" actor.Physics.Mass 1.0f minMass maxMass with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Mass = v })
                    | None -> ()
                    match drag "Friction" actor.Physics.Friction 0.01f minFriction maxFriction with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Friction = v })
                    | None -> ()
                    match drag "Restitution" actor.Physics.Restitution 0.01f minRestitution maxRestitution with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Restitution = v })
                    | None -> ()
                    match drag "Gravity Factor" actor.Physics.GravityFactor 0.05f minGravityFactor maxGravityFactor with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with GravityFactor = v })
                    | None -> ()
                | Kinematic ->
                    match drag "Friction" actor.Physics.Friction 0.01f minFriction maxFriction with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Friction = v })
                    | None -> ()
                    match drag "Restitution" actor.Physics.Restitution 0.01f minRestitution maxRestitution with
                    | Some v -> do Selection.updateActorPhysicsRef shared &state ref (fun p -> { p with Restitution = v })
                    | None -> ()
                | NoPhysics -> ()

                if isPlayer then
                    // Already the player: say so rather than offering the action again.
                    do ImGui.beginDisabled(true)
                    do ImGui.text("This actor is the zone's player")
                    do ImGui.endDisabled()
                elif ImGui.button("Set as Player", ImGui.ImVec2(0.0f, 0.0f)) then
                    do Selection.setPlayer shared &state ref

                do drawAnimations zone ref
                do drawMorphs &state.Editor zone ref
        | None ->
            match state.Editor.SelectedLayer with
            | Some layerId ->
                do drawLayer shared &state zone layerId
            | None ->
                if state.Editor.LayerEdit.IsSome then state.Editor <- { state.Editor with LayerEdit = None }
                if state.Editor.PartMotionEdit.IsSome then state.Editor <- { state.Editor with PartMotionEdit = None }
                // No entity or layer selected: the Inspector falls back to the active zone's aggregate
                // environment status and lighting/sky (spec 043, spec 114).
                do drawEnvironment state.ActiveZone zone
                do drawLighting shared &state zone
                do drawSkydome shared &state state.ActiveZone zone
                do drawWind shared &state zone

        do afterContents ()
    do ImGui.endWindow()

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    do drawWindow shared &state ignore

/// Draw the Inspector and report the last submitted item's screen rectangle captured before the
/// window ends; native interaction tests use it to locate controls.
let drawCapturingLastItem (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : (ImGui.ImVec2 * ImGui.ImVec2) option =
    let mutable captured = None
    do drawWindow shared &state (fun () -> captured <- Some (ImGui.getItemRectMin(), ImGui.getItemRectMax()))
    captured
