module SurfaceEditor

// Program editors for the Shaders panel (spec 132): each definition carries exactly one program,
// so the panel renders only that program's settings. Standard and Grass share the ground editor
// (base, four primary channel definitions, map controls, roughness/metallic bindings); Grass adds
// the grass effect rows. Standard ↔ Grass conversion is in place and keeps identity and paint.

open System
open System.Numerics
open SplatMap
open Surface

let private commitProgram (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (program: Surface.Program) : unit =
    do ignore (Selection.editShaderDefinition shared &state name program)

let private previewProgram (state: byref<GameplayState.GameplayState>) (name: string) (program: Surface.Program) : unit =
    match Surface.validateProgram program with
    | Error _ -> ()
    | Ok () ->
    match ShaderLibrary.tryEdit name program state.Shaders with
    | Ok draft -> do GameplayState.previewShaderLibrary draft &state
    | Error _ -> ()

let private clearPreview (state: byref<GameplayState.GameplayState>) : unit =
    do GameplayState.restoreShaderLibrary &state

let private standardProgram (ground: Ground) : Surface.Program =
    Surface.Static (Surface.Standard ground)

let private grassProgram (ground: Ground) (effect: Grass.GrassEffect) : Surface.Program =
    Surface.Static (Surface.Grass (ground, effect))

/// Reused drag helper for numeric fields: keeps an in-progress value across frames while a
/// drag is live and commits once on release (one shared-edit/undo step).
let private dragBindingValue
    (state: byref<GameplayState.GameplayState>)
    (keyName: string)
    (label: string)
    (value: float32)
    (speed: float32)
    (minimum: float32)
    (maximum: float32) : struct (float32 * bool * bool) =
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    let key : EditorState.TileEdit = { Name = keyName; Committed = value; History = history; Value = value }
    let working, clearTile, hasDraft =
        match state.Editor.TextureTileEdit with
        | Some current when current.Name = keyName && current.Committed = value && current.History = history -> current.Value, false, true
        | Some current when current.Name = keyName -> value, true, false
        | _ -> value, false, false
    if clearTile then state.Editor <- { state.Editor with TextureTileEdit = None }
    let mutable v = working
    let edited = ImGui.dragFloat(label, &v, speed, minimum, maximum, "%.3f", 0)
    let released = ImGui.isItemDeactivatedAfterEdit()
    if released then
        state.Editor <- { state.Editor with TextureTileEdit = None }
        struct (v, false, true)
    else
        if edited then state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = v } }
        struct (v, edited || hasDraft, false)

/// Per-field text buffers, keyed by the field's stable logical key; the panel reuses one buffer
/// per field so concurrent fields never overwrite an edit in progress.
let private declarationBuffers = System.Collections.Generic.Dictionary<string, byte[]>()

let private bufferForField (key: string) : byte[] =
    match declarationBuffers.TryGetValue key with
    | true, buffer -> buffer
    | _ ->
        let buffer = Array.zeroCreate EditorState.entityNameBufferSize
        declarationBuffers.[key] <- buffer
        buffer

/// Single-line text field keyed by `key`: re-seeds while it is not the live field, so an edit in
/// progress is never overwritten by the committed value. Returns the new trimmed text when finished.
let private inlineNameField (state: byref<GameplayState.GameplayState>) (key: string) (current: string) (label: string) : string option =
    let editing = state.Editor.ShaderDeclarationEditing && state.Editor.ShaderDeclarationKey = Some key
    let buffer = bufferForField key
    if not editing then do ImGui.seedText buffer EditorState.entityNameMaxChars current
    let submitted = ImGui.inputText(label, buffer, unativeint buffer.Length, ImGui.enterReturnsTrue ||| ImGui.autoSelectAll, IntPtr.Zero, IntPtr.Zero)
    let finished = submitted || ImGui.isItemDeactivatedAfterEdit()
    let active = ImGui.isItemActive()
    if active then
        state.Editor <- { state.Editor with ShaderDeclarationKey = Some key; ShaderDeclarationEditing = true }
    elif state.Editor.ShaderDeclarationEditing && state.Editor.ShaderDeclarationKey = Some key then
        state.Editor <- { state.Editor with ShaderDeclarationKey = None; ShaderDeclarationEditing = false }
    if finished then
        let text = (ImGui.bufferText buffer).Trim()
        if text <> "" && not (String.Equals(text, current, StringComparison.Ordinal)) then Some text else None
    else None

// ── active paint sources ──

/// Every active (map, channel) pair on a ground, in map then channel order, with a display label.
let activeSources (ground: Ground) : (PaintSource * string) list =
    let primary =
        PaintRoles.channelOrder
        |> Array.choose (fun channel ->
            match Surface.activeChannelName (Surface.channelDefinition ground.Channels channel) with
            | Some name -> Some ({ Map = SplatMap.Primary; Channel = channel }, sprintf "%s / %s" ground.PrimaryName name)
            | None -> None)
        |> Array.toList
    let extras =
        ground.ExtraMaps
        |> Array.toList
        |> List.collect (fun map ->
            PaintRoles.channelOrder
            |> Array.toList
            |> List.choose (fun channel ->
                let lane =
                    match channel with
                    | SplatMap.Red -> map.Channels.Red
                    | SplatMap.Green -> map.Channels.Green
                    | SplatMap.Blue -> map.Channels.Blue
                    | SplatMap.Alpha -> map.Channels.Alpha
                match lane with
                | Some name -> Some ({ Map = SplatMap.Extra map.Id; Channel = channel }, sprintf "%s / %s" map.Name name)
                | None -> None))
    primary @ extras

let private sourceDisplayLabel (sources: (PaintSource * string) list) (source: PaintSource) : string =
    match sources |> List.tryFind (fun (candidate, _) -> candidate = source) with
    | Some (_, label) -> label
    | None -> sprintf "%s %s" (SplatMap.mapIdName source.Map) (SplatMap.channelName source.Channel)

// ── map controls ──

let private consumerDescription (source: PaintSource) (consumer: PaintRoles.ChannelConsumer) : string =
    let setting =
        match consumer with
        | PaintRoles.TextureLayer (_, resource) -> sprintf "texture '%s'" resource
        | PaintRoles.ScalarSetting (_, setting, _, _) -> sprintf "%s mapping" setting
        | PaintRoles.GrassSetting (_, setting, _, _) -> sprintf "grass %s" setting
    sprintf "%s (%s %s)" setting (SplatMap.mapIdName source.Map) (SplatMap.channelName source.Channel)

let private mapConsumers (ground: Ground) (effect: Grass.GrassEffect option) (mapId: SplatMap.PaintMapId) : string list =
    PaintRoles.consumersOf 0 ground effect
    |> List.choose (fun (source, consumer) ->
        if source.Map = mapId then Some (consumerDescription source consumer) else None)
    |> List.distinct

let private mapNameTaken (ground: Ground) (except: SplatMap.PaintMapId option) (name: string) : bool =
    let key = name.Trim().ToLowerInvariant()
    let primaryTaken =
        match except with
        | Some SplatMap.Primary -> false
        | _ -> String.Equals(ground.PrimaryName.Trim().ToLowerInvariant(), key, StringComparison.Ordinal)
    primaryTaken
    || ground.ExtraMaps
       |> Array.exists (fun map ->
           match except with
           | Some (SplatMap.Extra id) when id = map.Id -> false
           | _ -> String.Equals(map.Name.Trim().ToLowerInvariant(), key, StringComparison.Ordinal))

let private freshMapName (ground: Ground) : string =
    let mutable index = 1
    let mutable candidate = "Extra"
    while mapNameTaken ground None candidate do
        index <- index + 1
        candidate <- sprintf "Extra %d" index
    candidate

let private updateExtra (id: Guid) (change: SplatMap.ExtraMap -> SplatMap.ExtraMap) (ground: Ground) : Ground =
    { ground with ExtraMaps = ground.ExtraMaps |> Array.map (fun map -> if map.Id = id then change map else map) }

let private setExtraLane (channel: SplatMap.PaintChannel) (lane: string option) (map: SplatMap.ExtraMap) : SplatMap.ExtraMap =
    let channels =
        match channel with
        | SplatMap.Red -> { map.Channels with Red = lane }
        | SplatMap.Green -> { map.Channels with Green = lane }
        | SplatMap.Blue -> { map.Channels with Blue = lane }
        | SplatMap.Alpha -> { map.Channels with Alpha = lane }
    { map with Channels = channels }

let private extraLane (map: SplatMap.ExtraMap) (channel: SplatMap.PaintChannel) : string option =
    match channel with
    | SplatMap.Red -> map.Channels.Red
    | SplatMap.Green -> map.Channels.Green
    | SplatMap.Blue -> map.Channels.Blue
    | SplatMap.Alpha -> map.Channels.Alpha

let private drawMapControls
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (effect: Grass.GrassEffect option)
    (rebuild: Ground -> Surface.Program) : unit =
    do ImGui.separator()
    do ImGui.textUnformatted "Maps"
    do ImGui.pushId "maps_primary"
    do ImGui.textUnformatted (sprintf "Primary map: %s" ground.PrimaryName)
    match inlineNameField &state (sprintf "%s#map#primary" name) ground.PrimaryName "Primary name##map_primary_name" with
    | Some next ->
        if mapNameTaken ground (Some SplatMap.Primary) next then
            do Diagnostics.reportf "shader '%s': map name '%s' is duplicated" name next
        else
            commitProgram shared &state name (rebuild { ground with PrimaryName = next })
    | None -> ()
    do ImGui.textUnformatted "  The primary map cannot be removed."
    do ImGui.popId()
    for index in 0 .. ground.ExtraMaps.Length - 1 do
        let map = ground.ExtraMaps.[index]
        let id = map.Id
        do ImGui.pushId (sprintf "map_%s" (id.ToString("N")))
        do ImGui.separator()
        do ImGui.textUnformatted (sprintf "Map: %s" map.Name)
        match inlineNameField &state (sprintf "%s#map#%s" name (id.ToString("N"))) map.Name "Name##map_name" with
        | Some next ->
            if mapNameTaken ground (Some (SplatMap.Extra id)) next then
                do Diagnostics.reportf "shader '%s': map name '%s' is duplicated" name next
            else
                commitProgram shared &state name (rebuild (updateExtra id (fun current -> { current with Name = next }) ground))
        | None -> ()
        do ImGui.sameLine(0.0f, 8.0f)
        do ImGui.beginDisabled (index = 0)
        if ImGui.smallButton("Up##map_up") then
            let maps = Array.copy ground.ExtraMaps
            maps.[index - 1] <- ground.ExtraMaps.[index]
            maps.[index] <- ground.ExtraMaps.[index - 1]
            commitProgram shared &state name (rebuild { ground with ExtraMaps = maps })
        do ImGui.endDisabled()
        do ImGui.sameLine(0.0f, 8.0f)
        do ImGui.beginDisabled (index = ground.ExtraMaps.Length - 1)
        if ImGui.smallButton("Down##map_down") then
            let maps = Array.copy ground.ExtraMaps
            maps.[index + 1] <- ground.ExtraMaps.[index]
            maps.[index] <- ground.ExtraMaps.[index + 1]
            commitProgram shared &state name (rebuild { ground with ExtraMaps = maps })
        do ImGui.endDisabled()
        let blockers = mapConsumers ground effect (SplatMap.Extra id)
        do ImGui.sameLine(0.0f, 8.0f)
        do ImGui.beginDisabled (not blockers.IsEmpty)
        if ImGui.smallButton("Remove##map_remove") then
            commitProgram shared &state name (rebuild { ground with ExtraMaps = ground.ExtraMaps |> Array.filter (fun current -> current.Id <> id) })
        do ImGui.endDisabled()
        if not blockers.IsEmpty then
            do ImGui.setItemTooltip ("Used by: " + String.concat ", " blockers)
            do ImGui.textUnformatted (sprintf "  Cannot remove: used by %s" (String.concat ", " blockers))
        for channel in PaintRoles.channelOrder do
            do ImGui.pushId (sprintf "lane_%s" (SplatMap.channelName channel))
            let lane = extraLane map channel
            let mutable active = lane.IsSome
            if ImGui.checkbox(sprintf "%s##lane_active" (SplatMap.channelName channel), &active) then
                let nextLane = if active then Some (SplatMap.channelName channel) else None
                commitProgram shared &state name (rebuild (updateExtra id (setExtraLane channel nextLane) ground))
            match lane with
            | None -> ()
            | Some current ->
                do ImGui.sameLine(0.0f, 8.0f)
                match inlineNameField &state (sprintf "%s#map#%s#lane#%s" name (id.ToString("N")) (SplatMap.channelName channel)) current "Channel name##lane_name" with
                | Some next -> commitProgram shared &state name (rebuild (updateExtra id (setExtraLane channel (Some next)) ground))
                | None -> ()
            do ImGui.popId()
        do ImGui.popId()
    if ImGui.button("Add map##map_add", ImGui.ImVec2(0.0f, 0.0f)) then
        let extra : SplatMap.ExtraMap =
            { Id = Guid.NewGuid()
              Name = freshMapName ground
              Channels = { Red = None; Green = None; Blue = None; Alpha = None } }
        commitProgram shared &state name (rebuild { ground with ExtraMaps = Array.append ground.ExtraMaps [| extra |] })

// ── ground editor ──

let private drawGroundBase
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (rebuild: Ground -> Surface.Program) : unit =
    let textures = TextureLibrary.names state.Textures
    do ImGui.textUnformatted "Base"
    if ImGui.button("Imported base##ground_base", ImGui.ImVec2(0.0f, 0.0f)) && (match ground.Base with ImportedBase -> false | ProjectBase _ -> true) then
        commitProgram shared &state name (rebuild { ground with Base = Surface.ImportedBase })
    do ImGui.sameLine(0.0f, 8.0f)
    let baseName = match ground.Base with ImportedBase -> "(imported)" | ProjectBase texture -> texture.Resource
    if ImGui.beginCombo("Project base texture##ground_base", baseName, 0) then
        for candidate in textures do
            if ImGui.selectable candidate (baseName = candidate) then
                let tile = match ground.Base with ProjectBase texture -> texture.TileMetres | ImportedBase -> 1.0f
                commitProgram shared &state name (rebuild { ground with Base = Surface.ProjectBase { Resource = candidate; TileMetres = tile } })
        do ImGui.endCombo()
    match ground.Base with
    | ImportedBase -> ()
    | ProjectBase texture ->
        let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
        let keyName = name + "#Base"
        let key : EditorState.TileEdit = { Name = keyName; Committed = texture.TileMetres; History = history; Value = texture.TileMetres }
        let working, clearTile =
            match state.Editor.TextureTileEdit with
            | Some current when current.Name = keyName && current.Committed = texture.TileMetres && current.History = history -> current.Value, false
            | Some current when current.Name = keyName -> texture.TileMetres, true
            | _ -> texture.TileMetres, false
        if clearTile then state.Editor <- { state.Editor with TextureTileEdit = None }
        let mutable value = working
        let edited = ImGui.dragFloat("Base tile metres##ground_base", &value, 0.05f, 0.01f, 1000.0f, "%.2f", 0)
        let released = ImGui.isItemDeactivatedAfterEdit()
        let nextGround = { ground with Base = Surface.ProjectBase { texture with TileMetres = value } }
        if released then
            state.Editor <- { state.Editor with TextureTileEdit = None }
            clearPreview &state
            commitProgram shared &state name (rebuild nextGround)
        elif edited then
            state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = value } }
            previewProgram &state name (rebuild nextGround)
        if ImGui.button("Open base in Textures##ground_base", ImGui.ImVec2(0.0f, 0.0f)) then
            state.Editor <- EditorState.openTexture texture.Resource state.Editor

let private drawChannelRow
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (rebuild: Ground -> Surface.Program)
    (channel: SplatMap.PaintChannel) : unit =
    let textures = TextureLibrary.names state.Textures
    let label = SplatMap.channelName channel
    let definition = Surface.channelDefinition ground.Channels channel
    let channelProgram (next: ChannelDefinition) =
        let channels = Surface.withChannelDefinition ground.Channels channel next
        rebuild { ground with Channels = channels }
    do ImGui.pushId ("channel_" + label)
    do ImGui.textUnformatted label
    let roleLabel =
        match definition with
        | Unused -> "Unused"
        | Blend _ -> "Blend"
        | Independent _ -> "Independent"
    let mutable chosenRole : int option = None
    if ImGui.beginCombo("Role##channel_role", roleLabel, 0) then
        if ImGui.selectable("Unused") (definition = Unused) then chosenRole <- Some 0
        if ImGui.selectable("Blend") (match definition with Blend _ -> true | _ -> false) then chosenRole <- Some 1
        if ImGui.selectable("Independent") (match definition with Independent _ -> true | _ -> false) then chosenRole <- Some 2
        do ImGui.endCombo()
    match chosenRole with
    | Some 0 -> commitProgram shared &state name (channelProgram Unused)
    | Some 1 ->
        match definition with
        | Blend _ -> ()
        | _ ->
            let defaultName = match Surface.activeChannelName definition with Some current -> current | None -> label
            commitProgram shared &state name (channelProgram (Blend (defaultName, None)))
    | Some 2 ->
        match definition with
        | Independent _ -> ()
        | _ ->
            let defaultName = match Surface.activeChannelName definition with Some current -> current | None -> label
            commitProgram shared &state name (channelProgram (Independent defaultName))
    | _ -> ()
    match definition with
    | Unused -> ()
    | Blend (currentName, texture) ->
        do ImGui.sameLine(0.0f, 8.0f)
        match inlineNameField &state (sprintf "%s#channel#%s#name" name label) currentName "Name##channel_name" with
        | Some next -> commitProgram shared &state name (channelProgram (Blend (next, texture)))
        | None -> ()
        let textureName = match texture with Some value -> value.Resource | None -> "(none)"
        if ImGui.beginCombo("Blend texture##channel_texture", textureName, 0) then
            if ImGui.selectable "(none)" texture.IsNone then commitProgram shared &state name (channelProgram (Blend (currentName, None)))
            for candidate in textures do
                if ImGui.selectable candidate (textureName = candidate) then
                    let tile = match texture with Some value -> value.TileMetres | None -> 1.0f
                    commitProgram shared &state name (channelProgram (Blend (currentName, Some { Resource = candidate; TileMetres = tile })))
            do ImGui.endCombo()
        match texture with
        | None -> ()
        | Some value ->
            let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
            let keyName = sprintf "%s#channel#%s#tile" name label
            let key : EditorState.TileEdit = { Name = keyName; Committed = value.TileMetres; History = history; Value = value.TileMetres }
            let working, clearTile =
                match state.Editor.TextureTileEdit with
                | Some current when current.Name = keyName && current.Committed = value.TileMetres && current.History = history -> current.Value, false
                | Some current when current.Name = keyName -> value.TileMetres, true
                | _ -> value.TileMetres, false
            if clearTile then state.Editor <- { state.Editor with TextureTileEdit = None }
            let mutable tile = working
            let edited = ImGui.dragFloat("Tile metres##channel_tile", &tile, 0.05f, 0.01f, 1000.0f, "%.2f", 0)
            let released = ImGui.isItemDeactivatedAfterEdit()
            let nextGround = { ground with Channels = Surface.withChannelDefinition ground.Channels channel (Blend (currentName, Some { value with TileMetres = tile })) }
            if released then
                state.Editor <- { state.Editor with TextureTileEdit = None }
                clearPreview &state
                commitProgram shared &state name (rebuild nextGround)
            elif edited then
                state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = tile } }
                previewProgram &state name (rebuild nextGround)
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.button("Open in Textures##channel_open", ImGui.ImVec2(0.0f, 0.0f)) then
                state.Editor <- EditorState.openTexture value.Resource state.Editor
    | Independent currentName ->
        do ImGui.sameLine(0.0f, 8.0f)
        match inlineNameField &state (sprintf "%s#channel#%s#name" name label) currentName "Name##channel_name" with
        | Some next -> commitProgram shared &state name (channelProgram (Independent next))
        | None -> ()
    do ImGui.popId()

type private GroundBinding =
    { Label : string
      Range : float32 * float32
      Get : Ground -> Surface.ScalarBinding option
      Set : Surface.ScalarBinding option -> Ground -> Ground }

let private roughnessBinding : GroundBinding =
    { Label = "Roughness"
      Range = 0.05f, 1.0f
      Get = fun ground -> ground.Roughness
      Set = fun binding ground -> { ground with Roughness = binding } }

let private metallicBinding : GroundBinding =
    { Label = "Metallic"
      Range = 0.0f, 1.0f
      Get = fun ground -> ground.Metallic
      Set = fun binding ground -> { ground with Metallic = binding } }

let private drawGroundBinding
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (rebuild: Ground -> Surface.Program)
    (field: GroundBinding) : unit =
    let binding = field.Get ground
    let minimum, maximum = field.Range
    let sources = activeSources ground
    let programWith (next: Surface.ScalarBinding option) = rebuild (field.Set next ground)
    do ImGui.pushId ("ground_binding_" + field.Label)
    do ImGui.textUnformatted field.Label
    let sourceLabel =
        match binding with
        | None -> "None"
        | Some (ConstantValue _) -> "Constant"
        | Some (PaintedValue _) -> "Painted"
    let mutable chosenSource : int option = None
    if ImGui.beginCombo("Source##ground_binding_source", sourceLabel, 0) then
        if ImGui.selectable("None") binding.IsNone then chosenSource <- Some 0
        if ImGui.selectable("Constant") (match binding with Some (ConstantValue _) -> true | _ -> false) then chosenSource <- Some 1
        if sources.IsEmpty then do ImGui.beginDisabled true
        if ImGui.selectable("Painted") (match binding with Some (PaintedValue _) -> true | _ -> false) then chosenSource <- Some 2
        if sources.IsEmpty then do ImGui.endDisabled()
        do ImGui.endCombo()
    match chosenSource with
    | Some 0 -> commitProgram shared &state name (programWith None)
    | Some 1 ->
        let value =
            match binding with
            | Some (ConstantValue current) -> min maximum (max minimum current)
            | Some (PaintedValue (_, _, full)) -> min maximum (max minimum full)
            | None -> min maximum (max minimum 0.5f)
        commitProgram shared &state name (programWith (Some (ConstantValue value)))
    | Some 2 ->
        match binding with
        | Some (PaintedValue _) -> ()
        | _ ->
            match sources with
            | (source, _) :: _ ->
                let full =
                    match binding with
                    | Some (ConstantValue current) -> min maximum (max minimum current)
                    | _ -> min maximum (max minimum 0.5f)
                commitProgram shared &state name (programWith (Some (PaintedValue (source, Surface.OriginalMaterial, full))))
            | [] -> ()
    | _ -> ()
    match binding with
    | None -> ()
    | Some (ConstantValue value) ->
        let struct (working, draftActive, released) =
            dragBindingValue &state (sprintf "%s#ground#%s#Constant" name field.Label) "Value##ground_binding_value" value 0.01f minimum maximum
        let next = Some (ConstantValue working)
        if released then
            clearPreview &state
            commitProgram shared &state name (programWith next)
        elif draftActive then
            previewProgram &state name (programWith next)
    | Some (PaintedValue (source, zero, full)) ->
        let mutable pickedSource : PaintSource option = None
        if ImGui.beginCombo("Source channel##ground_binding_channel", sourceDisplayLabel sources source, 0) then
            for (candidate, label) in sources do
                do ImGui.pushId label
                if ImGui.selectable(label) (candidate = source) then pickedSource <- Some candidate
                do ImGui.popId()
            do ImGui.endCombo()
        match pickedSource with
        | Some nextSource when nextSource <> source ->
            commitProgram shared &state name (programWith (Some (PaintedValue (nextSource, zero, full))))
        | _ -> ()
        let zeroLabel = match zero with Surface.OriginalMaterial -> "OriginalMaterial" | Surface.Explicit _ -> "Explicit"
        let mutable pickedZero : Surface.ScalarEndpoint option = None
        if ImGui.beginCombo("Zero##ground_binding_zero", zeroLabel, 0) then
            if ImGui.selectable("OriginalMaterial") (match zero with Surface.OriginalMaterial -> true | _ -> false) then
                match zero with
                | Surface.OriginalMaterial -> ()
                | Surface.Explicit _ -> pickedZero <- Some Surface.OriginalMaterial
            if ImGui.selectable("Explicit") (match zero with Surface.Explicit _ -> true | _ -> false) then
                match zero with
                | Surface.Explicit _ -> ()
                | Surface.OriginalMaterial -> pickedZero <- Some (Surface.Explicit (min maximum (max minimum 0.5f)))
            do ImGui.endCombo()
        match pickedZero with
        | Some nextZero -> commitProgram shared &state name (programWith (Some (PaintedValue (source, nextZero, full))))
        | None -> ()
        match zero with
        | Surface.OriginalMaterial -> ()
        | Surface.Explicit zeroValue ->
            let struct (working, draftActive, released) =
                dragBindingValue &state (sprintf "%s#ground#%s#Zero" name field.Label) "Zero value##ground_binding_zero_value" zeroValue 0.01f minimum maximum
            let next = Some (PaintedValue (source, Surface.Explicit working, full))
            if released then
                clearPreview &state
                commitProgram shared &state name (programWith next)
            elif draftActive then
                previewProgram &state name (programWith next)
        let struct (workingFull, draftFull, releasedFull) =
            dragBindingValue &state (sprintf "%s#ground#%s#Full" name field.Label) "Full value##ground_binding_full_value" full 0.01f minimum maximum
        let nextFull = Some (PaintedValue (source, zero, workingFull))
        if releasedFull then
            clearPreview &state
            commitProgram shared &state name (programWith nextFull)
        elif draftFull then
            previewProgram &state name (programWith nextFull)
    do ImGui.popId()

let private drawGround
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (effect: Grass.GrassEffect option)
    (rebuild: Ground -> Surface.Program) : unit =
    do drawGroundBase shared &state name ground rebuild
    do ImGui.separator()
    do ImGui.textUnformatted "Channels (Red, Green, Blue, Alpha)"
    for channel in PaintRoles.channelOrder do
        do drawChannelRow shared &state name ground rebuild channel
    do drawMapControls shared &state name ground effect rebuild
    do ImGui.separator()
    do ImGui.textUnformatted "Parameter bindings (PBR)"
    do drawGroundBinding shared &state name ground rebuild roughnessBinding
    do drawGroundBinding shared &state name ground rebuild metallicBinding

// ── grass effect controls ──

let private withGrassBinding (field: string) (binding: Grass.GrassBinding) (effect: Grass.GrassEffect) : Grass.GrassEffect =
    match field with
    | "Density" -> { effect with Density = binding }
    | "Height" -> { effect with Height = binding }
    | "Width" -> { effect with Width = binding }
    | "Curvature" -> { effect with Curvature = binding }
    | "Variation" -> { effect with Variation = binding }
    | "WindResponse" -> { effect with WindResponse = binding }
    | "MaxSlopeDegrees" -> { effect with MaxSlopeDegrees = binding }
    | "ClumpBrightness" -> { effect with Contrast = { effect.Contrast with ClumpBrightness = binding } }
    | "ClumpContrast" -> { effect with Contrast = { effect.Contrast with ClumpContrast = binding } }
    | "ColourGrouping" -> { effect with Contrast = { effect.Contrast with ColourGrouping = binding } }
    | "ColourPatchScale" -> { effect with Contrast = { effect.Contrast with ColourPatchScale = binding } }
    | "RootShadeSparse" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with RootShadeSparse = binding } } }
    | "RootShadeDense" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with RootShadeDense = binding } } }
    | "TipLighten" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with TipLighten = binding } } }
    | "Transmission" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with Transmission = binding } } }
    | "LeafGain" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with LeafGain = binding } } }
    | "PerBladeLean" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with PerBladeLean = binding } } }
    | "CurvatureLean" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with CurvatureLean = binding } } }
    | "ClumpLean" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with ClumpLean = binding } } }
    | "DiffuseFloor" -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with DiffuseFloor = binding } } }
    | _ -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with SlopeBias = binding } } }

let private getGrassBinding (field: string) (effect: Grass.GrassEffect) : Grass.GrassBinding =
    let contrast = effect.Contrast
    let shading = contrast.Shading
    match field with
    | "Density" -> effect.Density
    | "Height" -> effect.Height
    | "Width" -> effect.Width
    | "Curvature" -> effect.Curvature
    | "Variation" -> effect.Variation
    | "WindResponse" -> effect.WindResponse
    | "MaxSlopeDegrees" -> effect.MaxSlopeDegrees
    | "ClumpBrightness" -> contrast.ClumpBrightness
    | "ClumpContrast" -> contrast.ClumpContrast
    | "ColourGrouping" -> contrast.ColourGrouping
    | "ColourPatchScale" -> contrast.ColourPatchScale
    | "RootShadeSparse" -> shading.RootShadeSparse
    | "RootShadeDense" -> shading.RootShadeDense
    | "TipLighten" -> shading.TipLighten
    | "Transmission" -> shading.Transmission
    | "LeafGain" -> shading.LeafGain
    | "PerBladeLean" -> shading.PerBladeLean
    | "CurvatureLean" -> shading.CurvatureLean
    | "ClumpLean" -> shading.ClumpLean
    | "DiffuseFloor" -> shading.DiffuseFloor
    | _ -> shading.SlopeBias

type private GrassRow =
    { Field : string
      Label : string
      Units : string
      Range : float32 * float32
      Scale : float32 }

let private grassRow (field: string) (label: string) (units: string) (rangeValue: float32 * float32) (scale: float32) : GrassRow =
    { Field = field; Label = label; Units = units; Range = rangeValue; Scale = scale }

let private appearanceRows =
    [ grassRow "Density" "Density" "blades/m\u00b2 0\u2013400" Grass.densityRange 1.0f
      grassRow "Height" "Height" "metres 0.02\u20132.0" Grass.heightRange 1.0f
      grassRow "Width" "Width" "metres 0.005\u20130.25" Grass.widthRange 1.0f
      grassRow "Curvature" "Curvature" "0\u2013100%" Grass.percentRange 100.0f
      grassRow "Variation" "Variation" "0\u2013100%" Grass.percentRange 100.0f
      grassRow "WindResponse" "WindResponse" "0\u2013100%" Grass.percentRange 100.0f
      grassRow "MaxSlopeDegrees" "Max slope degrees" "" Grass.maxSlopeRange 1.0f ]

let private contrastRows =
    [ grassRow "ClumpBrightness" "Average brightness" "0.5\u20131.25" Grass.clumpBrightnessRange 1.0f
      grassRow "ClumpContrast" "Clump colour contrast" "0\u20130.75" Grass.clumpContrastRange 1.0f
      grassRow "ColourPatchScale" "Colour patch scale" "0.02\u20131" Grass.colourPatchScaleRange 1.0f
      grassRow "ColourGrouping" "Shape grouping" "0\u20131" Grass.colourGroupingRange 1.0f ]

let private shadingContrastRows =
    [ grassRow "RootShadeSparse" "Sparse root shade" "0.01\u20131" Grass.rootShadeRange 1.0f
      grassRow "RootShadeDense" "Dense root shade" "0.01\u20131" Grass.rootShadeRange 1.0f
      grassRow "TipLighten" "Tip lighten" "1.01\u20133" Grass.tipLightenRange 1.0f
      grassRow "Transmission" "Transmission" "0\u20132" Grass.transmissionRange 1.0f ]

let private diffuseRow =
    grassRow "DiffuseFloor" "Minimum direct light" "0\u20130.95" Grass.diffuseFloorRange 1.0f

let private shapingRows =
    [ grassRow "CurvatureLean" "Curvature lean" "0\u20132" Grass.leanRange 1.0f
      grassRow "ClumpLean" "Clump lean" "0\u20132" Grass.leanRange 1.0f
      grassRow "LeafGain" "Leaf gain" "0.01\u20138" Grass.leafGainRange 1.0f
      grassRow "PerBladeLean" "Per-blade lean" "0\u20130.5" Grass.perBladeLeanRange 1.0f
      grassRow "SlopeBias" "Slope bias" "0\u20138" Grass.slopeBiasRange 1.0f ]

let private drawGrassBindingRow
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (effect: Grass.GrassEffect)
    (row: GrassRow) : unit =
    let binding = getGrassBinding row.Field effect
    let minimum, maximum = row.Range
    let scale = row.Scale
    let sources = activeSources ground
    let programWith (b: Grass.GrassBinding) = grassProgram ground (withGrassBinding row.Field b effect)
    do ImGui.pushId ("grass_" + row.Field)
    let label = if row.Units = "" then row.Label else sprintf "%s (%s)" row.Label row.Units
    do ImGui.textUnformatted label
    let sourceLabel = match binding with ConstantValue _ -> "Constant" | PaintedValue _ -> "Painted"
    let mutable changedMode = false
    if ImGui.beginCombo("Source##grass_source", sourceLabel, 0) then
        if ImGui.selectable("Constant") (match binding with ConstantValue _ -> true | _ -> false) then
            match binding with
            | ConstantValue _ -> ()
            | PaintedValue (_, zero, _) ->
                // Switching back proposes the zero endpoint; the whole definition must stay valid.
                let candidate = withGrassBinding row.Field (ConstantValue zero) effect
                match Surface.validateProgram (grassProgram ground candidate) with
                | Ok () ->
                    clearPreview &state
                    commitProgram shared &state name (grassProgram ground candidate)
                    changedMode <- true
                | Error reason ->
                    do Diagnostics.reportf "shader '%s': %s" name reason
        if sources.IsEmpty then do ImGui.beginDisabled true
        if ImGui.selectable("Painted") (match binding with PaintedValue _ -> true | _ -> false) then
            match binding with
            | PaintedValue _ -> ()
            | ConstantValue value ->
                match sources with
                | (source, _) :: _ ->
                    clearPreview &state
                    commitProgram shared &state name (programWith (PaintedValue (source, value, value)))
                    changedMode <- true
                | [] -> ()
        if sources.IsEmpty then do ImGui.endDisabled()
        do ImGui.endCombo()
    if not changedMode then
        match binding with
        | ConstantValue value ->
            let struct (working, draftActive, released) =
                dragBindingValue &state (sprintf "%s#Grass#%s#Constant" name row.Field) "Value##grass_value" (value * scale) 0.5f (minimum * scale) (maximum * scale)
            let next = ConstantValue (working / scale)
            if released then
                clearPreview &state
                commitProgram shared &state name (programWith next)
            elif draftActive then
                previewProgram &state name (programWith next)
        | PaintedValue (source, zero, full) ->
            let mutable pickedSource : PaintSource option = None
            if ImGui.beginCombo("Source channel##grass_channel", sourceDisplayLabel sources source, 0) then
                for (candidate, label) in sources do
                    do ImGui.pushId label
                    if ImGui.selectable(label) (candidate = source) then pickedSource <- Some candidate
                    do ImGui.popId()
                do ImGui.endCombo()
            match pickedSource with
            | Some nextSource when nextSource <> source ->
                clearPreview &state
                commitProgram shared &state name (programWith (PaintedValue (nextSource, zero, full)))
            | _ -> ()
            let struct (zeroWork, zeroDraft, zeroReleased) =
                dragBindingValue &state (sprintf "%s#Grass#%s#Zero" name row.Field) "Zero coverage##grass_zero" (zero * scale) 0.5f (minimum * scale) (maximum * scale)
            let nextZero = PaintedValue (source, zeroWork / scale, full)
            if zeroReleased then
                clearPreview &state
                commitProgram shared &state name (programWith nextZero)
            elif zeroDraft then
                previewProgram &state name (programWith nextZero)
            let struct (fullWork, fullDraft, fullReleased) =
                dragBindingValue &state (sprintf "%s#Grass#%s#Full" name row.Field) "Full coverage##grass_full" (full * scale) 0.5f (minimum * scale) (maximum * scale)
            let nextFull = PaintedValue (source, zero, fullWork / scale)
            if fullReleased then
                clearPreview &state
                commitProgram shared &state name (programWith nextFull)
            elif fullDraft then
                previewProgram &state name (programWith nextFull)
    do ImGui.popId()

/// One grass colour picker over a reused buffer (spec 129/131): seeded from the authored colour
/// while the picker is not live, so a drag or open picker popup is never overwritten mid-gesture.
/// Returns `(committed, live)` for the caller's own commit, preview and state write.
let grassColourPicker (label: string) (buffer: float32 array) (live: bool) (colour: Vector3) : bool * bool =
    if not live then
        buffer.[0] <- colour.X
        buffer.[1] <- colour.Y
        buffer.[2] <- colour.Z
    do ImGui.colorEdit3(label, buffer, 0) |> ignore
    ImGui.isItemDeactivatedAfterEdit(), ImGui.isItemActive()

let private drawGrassColour
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (effect: Grass.GrassEffect) : unit =
    let modeLabel =
        match effect.ColourMode with
        | Grass.Surface -> "Surface"
        | Grass.Tinted -> "Tinted"
        | Grass.Custom -> "Custom"
    let mutable chosenMode : Grass.GrassColourMode option = None
    if ImGui.beginCombo("Colour mode##grass_mode", modeLabel, 0) then
        if ImGui.selectable("Surface") (effect.ColourMode = Grass.Surface) then chosenMode <- Some Grass.Surface
        if ImGui.selectable("Tinted") (effect.ColourMode = Grass.Tinted) then chosenMode <- Some Grass.Tinted
        if ImGui.selectable("Custom") (effect.ColourMode = Grass.Custom) then chosenMode <- Some Grass.Custom
        do ImGui.endCombo()
    match chosenMode with
    | Some mode when mode <> effect.ColourMode -> commitProgram shared &state name (grassProgram ground { effect with ColourMode = mode })
    | _ -> ()
    match effect.ColourMode with
    | Grass.Surface -> ()
    | Grass.Tinted ->
        let committed, live = grassColourPicker "Tint colour##grass_tint" state.Editor.GrassTintColorBuffer state.Editor.GrassTintColorEditing effect.Tint
        let buffer = state.Editor.GrassTintColorBuffer
        let next = { effect with Tint = Vector3(buffer.[0], buffer.[1], buffer.[2]) }
        if committed then
            clearPreview &state
            commitProgram shared &state name (grassProgram ground next)
        elif live then
            previewProgram &state name (grassProgram ground next)
        state.Editor <- { state.Editor with GrassTintColorEditing = live }
    | Grass.Custom ->
        let committed, live = grassColourPicker "Custom colour##grass_custom" state.Editor.GrassCustomColorBuffer state.Editor.GrassCustomColorEditing effect.Custom
        let buffer = state.Editor.GrassCustomColorBuffer
        let next = { effect with Custom = Vector3(buffer.[0], buffer.[1], buffer.[2]) }
        if committed then
            clearPreview &state
            commitProgram shared &state name (grassProgram ground next)
        elif live then
            previewProgram &state name (grassProgram ground next)
        state.Editor <- { state.Editor with GrassCustomColorEditing = live }

let private drawGrass
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (ground: Ground)
    (effect: Grass.GrassEffect) : unit =
    do ImGui.separator()
    do ImGui.textUnformatted "Grass"
    let mutable enabled = effect.Enabled
    if ImGui.checkbox("Enabled##grass_enabled", &enabled) && enabled <> effect.Enabled then
        commitProgram shared &state name (grassProgram ground { effect with Enabled = enabled })
    for row in appearanceRows do
        do drawGrassBindingRow shared &state name ground effect row
    do drawGrassColour shared &state name ground effect
    let contrast = effect.Contrast
    do ImGui.separator()
    do ImGui.textUnformatted "Colour contrast"
    for row in contrastRows do
        do drawGrassBindingRow shared &state name ground effect row
    do ImGui.separator()
    do ImGui.textUnformatted "Shading contrast"
    for row in shadingContrastRows do
        do drawGrassBindingRow shared &state name ground effect row
    let committedBacklight, liveBacklight = grassColourPicker "Backlight colour (0\u20131)##grass_contrast_backlight" state.Editor.GrassBacklightColorBuffer state.Editor.GrassBacklightColorEditing contrast.WarmTint
    let warmBuffer = state.Editor.GrassBacklightColorBuffer
    let nextWarm = { effect with Contrast = { contrast with WarmTint = Vector3(warmBuffer.[0], warmBuffer.[1], warmBuffer.[2]) } }
    if committedBacklight then
        clearPreview &state
        commitProgram shared &state name (grassProgram ground nextWarm)
    elif liveBacklight then
        previewProgram &state name (grassProgram ground nextWarm)
    state.Editor <- { state.Editor with GrassBacklightColorEditing = liveBacklight }
    do drawGrassBindingRow shared &state name ground effect diffuseRow
    do ImGui.separator()
    do ImGui.textUnformatted "Lighting shaping"
    for row in shapingRows do
        do drawGrassBindingRow shared &state name ground effect row
    if ImGui.button("Reset contrast to defaults##grass_contrast_reset", ImGui.ImVec2(0.0f, 0.0f)) && contrast <> Grass.defaultContrast then
        clearPreview &state
        commitProgram shared &state name (grassProgram ground { effect with Contrast = Grass.defaultContrast })

// ── window editor ──

/// Decide how a stored shared shader draft applies to the definition currently drawn. A draft for
/// this definition whose committed basis or history changed is cleared; another definition's draft
/// is left alone.
let shaderDraft (edit: EditorState.ShaderEdit option) (key: EditorState.ShaderEdit) (committedInside: Vector3) : struct (Vector3 * bool) =
    match edit with
    | Some current when current.Name = key.Name && current.Committed = key.Committed && current.History = key.History ->
        struct (current.Inside, false)
    | Some current when current.Name = key.Name -> struct (committedInside, true)
    | _ -> struct (committedInside, false)

let private drawWindowInside
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (inside: Vector3) : unit =
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    let key : EditorState.ShaderEdit =
        { Name = name
          Committed = inside
          History = history
          Inside = inside }
    let draftOwned =
        match state.Editor.ShaderEdit with
        | Some current -> current.Name = key.Name && current.Committed = key.Committed && current.History = key.History
        | None -> false
    let struct (working, clearDraft) = shaderDraft state.Editor.ShaderEdit key inside
    if clearDraft then state.Editor <- { state.Editor with ShaderEdit = None }
    let mutable vx = working.X
    let mutable vy = working.Y
    let mutable vz = working.Z
    let mutable edited = false
    let mutable released = false
    if ImGui.dragFloat("Inside X##shared", &vx, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
    if ImGui.isItemDeactivatedAfterEdit() then released <- true
    if ImGui.dragFloat("Inside Y##shared", &vy, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
    if ImGui.isItemDeactivatedAfterEdit() then released <- true
    if ImGui.dragFloat("Inside Z##shared", &vz, 0.05f, -1.0f, 1.0f, "%.3f", 0) then edited <- true
    if ImGui.isItemDeactivatedAfterEdit() then released <- true
    let draft = Vector3(vx, vy, vz)
    if released && not (not clearDraft && (draftOwned || edited)) then
        state.Editor <- { state.Editor with ShaderEdit = None }
        clearPreview &state
    elif edited || released then
        match Surface.validateInside draft with
        | Ok () ->
            let draftProgram = Surface.Static (Surface.Window draft)
            if released then
                state.Editor <- { state.Editor with ShaderEdit = None }
                commitProgram shared &state name draftProgram
                clearPreview &state
            else
                state.Editor <- { state.Editor with ShaderEdit = Some { key with Inside = draft } }
                previewProgram &state name draftProgram
        | Error reason ->
            // Retain the draft (even invalid) so a release acts on the value the author sees;
            // preview only valid intermediates, leaving the last valid appearance otherwise.
            state.Editor <- { state.Editor with ShaderEdit = Some { key with Inside = draft } }
            if released then
                do Diagnostics.reportf "shader '%s': %s" name reason
                state.Editor <- { state.Editor with ShaderEdit = None }
                clearPreview &state
    if ImGui.button("Flip inside##shared", ImGui.ImVec2(0.0f, 0.0f)) then
        commitProgram shared &state name (Surface.Static (Surface.Window -inside))

// ── program host ──

let drawProgram
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (program: Surface.Program) : unit =
    do ImGui.pushId name
    match program with
    | Surface.Static (Surface.Standard ground) ->
        if ImGui.button("Add grass##surface_add_grass", ImGui.ImVec2(0.0f, 0.0f)) then
            do ignore (Selection.convertShaderToGrass shared &state name)
        do drawGround shared &state name ground None standardProgram
    | Surface.Static (Surface.Window inside) ->
        do drawWindowInside shared &state name inside
    | Surface.Static (Surface.Grass (ground, effect)) ->
        if ImGui.button("Remove grass##surface_remove_grass", ImGui.ImVec2(0.0f, 0.0f)) then
            do ignore (Selection.convertShaderToStandard shared &state name)
        do drawGround shared &state name ground (Some effect) (fun current -> grassProgram current effect)
        do drawGrass shared &state name ground effect
    | Surface.Actor Surface.AnimeActor ->
        do ImGui.textUnformatted "AnimeActor: skinned cel body with face-region lighting and outline pass, always. No settings."
    do ImGui.popId()
