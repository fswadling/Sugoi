module SurfaceEditor

// Shared recursive composition controls (spec 123 extracted for spec 124): the Shaders panel edits
// a named definition's supported static composition, with live transient preview while dragging a
// shared default inside direction. Spec 128 adds layered channel declarations and PBR parameter
// bindings; a layered surface can now be created without any project texture resource.

open System
open System.Numerics
open Surface

let private applyComposition (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (next: Surface.Composition) : unit =
    do ignore (Selection.editShaderDefinition shared &state name next)

let private previewComposition (state: byref<GameplayState.GameplayState>) (name: string) (next: Surface.Composition option) : unit =
    match next with
    | Some draftComposition ->
        match ShaderLibrary.tryEdit name draftComposition state.Shaders with
        | Ok draft -> do GameplayState.previewShaderLibrary draft &state
        | Error _ -> ()
    | None -> do GameplayState.restoreShaderLibrary &state

let private layeredChannelOrder =
    [ SplatMap.Red; SplatMap.Green; SplatMap.Blue; SplatMap.Alpha ]

let private channelTexture (layered: Surface.LayeredSurface) (channel: SplatMap.PaintChannel) : Surface.LayeredTexture option =
    match channel with
    | SplatMap.Red -> layered.Red
    | SplatMap.Green -> layered.Green
    | SplatMap.Blue -> layered.Blue
    | SplatMap.Alpha -> layered.Alpha

let private withChannel (channel: SplatMap.PaintChannel) (texture: Surface.LayeredTexture option) (layered: Surface.LayeredSurface) : Surface.LayeredSurface =
    match channel with
    | SplatMap.Red -> { layered with Red = texture }
    | SplatMap.Green -> { layered with Green = texture }
    | SplatMap.Blue -> { layered with Blue = texture }
    | SplatMap.Alpha -> { layered with Alpha = texture }

let private withDeclaration (channel: SplatMap.PaintChannel) (declaration: Surface.ChannelDeclaration option) (layered: Surface.LayeredSurface) : Surface.LayeredSurface =
    let without = layered.Channels |> Array.filter (fun current -> current.Channel <> channel)
    match declaration with
    | None -> { layered with Channels = without }
    | Some value ->
        let combined = Array.append without [| value |]
        let ordered =
            layeredChannelOrder
            |> List.choose (fun candidate -> combined |> Array.tryFind (fun current -> current.Channel = candidate))
            |> List.toArray
        { layered with Channels = ordered }

/// A layered surface conversion never requires a project texture: imported bases start with one
/// default declared channel; a project texture base retains its base resource with layers optional.
let private initialLayered (baseValue: Surface.LayeredBase) : Surface.LayeredSurface =
    { Base = baseValue
      Red = None
      Green = None
      Blue = None
      Alpha = None
      Channels =
        [| { Channel = SplatMap.Red
             Name = SplatMap.channelName SplatMap.Red
             Role = SplatMap.Blend } |]
      Roughness = None
      Metallic = None }

let private commitLayered (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (composition: Surface.Composition) (next: Surface.LayeredSurface) : unit =
    match Surface.validateLayeredSurface next with
    | Ok () -> do applyComposition shared &state name { composition with Surface = Surface.Layered next }
    | Error reason -> do Diagnostics.reportf "shader '%s': %s" name reason

/// Reused drag helper for binding numeric fields: keeps an in-progress value across frames while a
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

let private declarationLabel
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (channel: SplatMap.PaintChannel)
    (currentRole: SplatMap.ChannelRole)
    (currentName: string) : unit =
    let key = sprintf "%s#%s" name (SplatMap.channelName channel)
    let editing = state.Editor.ShaderDeclarationEditing && state.Editor.ShaderDeclarationKey = Some key
    let buffer = state.Editor.ShaderDeclarationBuffers.[SplatMap.channelIndex channel]
    if not editing then do ImGui.seedText buffer EditorState.entityNameMaxChars currentName
    let submitted = ImGui.inputText("Label##layer_label", buffer, unativeint buffer.Length, ImGui.enterReturnsTrue ||| ImGui.autoSelectAll, IntPtr.Zero, IntPtr.Zero)
    let finished = submitted || ImGui.isItemDeactivatedAfterEdit()
    if finished then
        let text = (ImGui.bufferText buffer).Trim()
        if text = "" then
            do Diagnostics.reportf "shader '%s': %s declaration name must be nonblank" name (SplatMap.channelName channel)
        elif not (String.Equals(text, currentName, StringComparison.Ordinal)) then
            let declaration : Surface.ChannelDeclaration = { Channel = channel; Name = text; Role = currentRole }
            do commitLayered shared &state name composition (withDeclaration channel (Some declaration) layered)
    state.Editor <- { state.Editor with ShaderDeclarationKey = Some key; ShaderDeclarationEditing = ImGui.isItemActive() }

/// One layered resource row: enable toggle (guarding the last surface channel), resource picker,
/// tile and Open in Textures, followed by its channel declaration label/role controls.
let private drawLayeredChannel
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (channel: SplatMap.PaintChannel) : unit =
    let label = SplatMap.channelName channel
    let textures = TextureLibrary.names state.Textures
    let existing = channelTexture layered channel
    let explicitBefore = layered.Channels |> Array.tryFind (fun declaration -> declaration.Channel = channel)
    let independentDeclared = existing.IsNone && (match explicitBefore with Some declaration when declaration.Role = SplatMap.Independent -> true | _ -> false)
    let enabledCount = Surface.layeredChannels layered |> List.length
    do ImGui.pushId ("layer_" + label)
    let mutable enabled = existing.IsSome
    let lastChannel = existing.IsSome && enabledCount <= 1 && layered.Channels.Length = 0
    do ImGui.beginDisabled ((not enabled && textures.IsEmpty) || lastChannel || independentDeclared)
    if ImGui.checkbox(label + " texture layer##layer_enable", &enabled) && enabled <> existing.IsSome then
        if enabled then
            match textures with
            | first :: _ ->
                let withTexture = withChannel channel (Some { Resource = first; TileMetres = 1.0f }) layered
                let normalized =
                    if withTexture.Channels |> Array.exists (fun declaration -> declaration.Channel = channel && declaration.Role <> SplatMap.Blend) then
                        { withTexture with
                            Channels =
                                withTexture.Channels
                                |> Array.map (fun declaration ->
                                    if declaration.Channel = channel then { declaration with Role = SplatMap.Blend } else declaration) }
                    else withTexture
                commitLayered shared &state name composition normalized
            | [] -> ()
        else commitLayered shared &state name composition (withChannel channel None layered)
    do ImGui.endDisabled()
    if independentDeclared then
        do ImGui.textUnformatted (sprintf "%s is Independent: leave the texture layer off. Change its role to Blend first to enable a texture." label)
    match channelTexture layered channel with
    | None -> ()
    | Some texture ->
        do ImGui.sameLine(0.0f, 8.0f)
        let mutable picked = texture.Resource
        if ImGui.beginCombo("Resource##layer_resource", texture.Resource, 0) then
            for candidate in textures do
                if ImGui.selectable candidate (candidate = texture.Resource) then picked <- candidate
            do ImGui.endCombo()
        if picked <> texture.Resource then
            commitLayered shared &state name composition (withChannel channel (Some { texture with Resource = picked }) layered)
        let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
        let keyName = name + "#" + label
        let key : EditorState.TileEdit = { Name = keyName; Committed = texture.TileMetres; History = history; Value = texture.TileMetres }
        let working, clearTile =
            match state.Editor.TextureTileEdit with
            | Some current when current.Name = keyName && current.Committed = texture.TileMetres && current.History = history -> current.Value, false
            | Some current when current.Name = keyName -> texture.TileMetres, true
            | _ -> texture.TileMetres, false
        if clearTile then state.Editor <- { state.Editor with TextureTileEdit = None }
        let mutable value = working
        let edited = ImGui.dragFloat("Tile metres##layer_tile", &value, 0.05f, 0.01f, 1000.0f, "%.2f", 0)
        let released = ImGui.isItemDeactivatedAfterEdit()
        let nextLayered = withChannel channel (Some { texture with TileMetres = value }) layered
        let nextComposition = { composition with Surface = Surface.Layered nextLayered }
        if released then
            state.Editor <- { state.Editor with TextureTileEdit = None }
            do previewComposition &state name None
            do commitLayered shared &state name composition nextLayered
        elif edited then
            state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = value } }
            do previewComposition &state name (Some nextComposition)
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Open in Textures##layer_open", ImGui.ImVec2(0.0f, 0.0f)) then
            state.Editor <- EditorState.openTexture texture.Resource state.Editor

    // Declaration authoring: an explicit declaration can exist without a texture (a scalar-only
    // control); a textured channel's effective declaration is implicit Blend unless overridden.
    let explicitDeclaration = layered.Channels |> Array.tryFind (fun declaration -> declaration.Channel = channel)
    let effectiveDeclaration = Surface.declarationFor layered channel
    match explicitDeclaration, effectiveDeclaration with
    | Some declaration, _ ->
        do declarationLabel shared &state name composition layered channel declaration.Role declaration.Name
        if existing.IsSome then
            do ImGui.textUnformatted "Role: Blend (texture channel)"
        else
            let roleLabel = if declaration.Role = SplatMap.Blend then "Blend" else "Independent"
            let mutable chosenRole : SplatMap.ChannelRole option = None
            if ImGui.beginCombo("Role##layer_role", roleLabel, 0) then
                if ImGui.selectable("Blend") (declaration.Role = SplatMap.Blend) then chosenRole <- Some SplatMap.Blend
                if ImGui.selectable("Independent") (declaration.Role = SplatMap.Independent) then chosenRole <- Some SplatMap.Independent
                do ImGui.endCombo()
            match chosenRole with
            | Some role when role <> declaration.Role ->
                let next : Surface.ChannelDeclaration = { Channel = channel; Name = declaration.Name; Role = role }
                commitLayered shared &state name composition (withDeclaration channel (Some next) layered)
            | _ -> ()
        if ImGui.button("Remove declaration##layer_undeclare", ImGui.ImVec2(0.0f, 0.0f)) then
            commitLayered shared &state name composition (withDeclaration channel None layered)
    | None, Some declaration when existing.IsSome ->
        do declarationLabel shared &state name composition layered channel SplatMap.Blend declaration.Name
        do ImGui.textUnformatted "Role: Blend (texture channel)"
    | None, _ ->
        if ImGui.button("Add declaration##layer_declare", ImGui.ImVec2(0.0f, 0.0f)) then
            let declaration : Surface.ChannelDeclaration =
                { Channel = channel
                  Name = label
                  Role = SplatMap.Blend }
            commitLayered shared &state name composition (withDeclaration channel (Some declaration) layered)
    do ImGui.popId()

let private layeredWithBinding (setting: string) (next: Surface.ScalarBinding option) (layered: Surface.LayeredSurface) : Surface.LayeredSurface =
    if setting = "Roughness" then { layered with Roughness = next } else { layered with Metallic = next }

let private commitBinding
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (setting: string)
    (next: Surface.ScalarBinding option) : unit =
    do commitLayered shared &state name composition (layeredWithBinding setting next layered)

let private previewBinding
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (setting: string)
    (next: Surface.ScalarBinding option) : unit =
    let nextLayered = layeredWithBinding setting next layered
    do previewComposition &state name (Some { composition with Surface = Surface.Layered nextLayered })

/// One PBR scalar binding row: source (None/Constant/Painted), effective declared channel, zero
/// endpoint (OriginalMaterial or explicit) and numeric endpoints, range-checked by the shared
/// layered validation on commit.
let private drawBinding
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (setting: string) : unit =
    let binding =
        if setting = "Roughness" then layered.Roughness else layered.Metallic
    let minimum, maximum = if setting = "Roughness" then 0.05f, 1.0f else 0.0f, 1.0f
    do ImGui.pushId ("binding_" + setting)
    do ImGui.textUnformatted setting
    let declarations = Surface.effectiveDeclarations layered
    let sourceLabel =
        match binding with
        | None -> "None"
        | Some (Constant _) -> "Constant"
        | Some (Painted _) -> "Painted"
    let mutable chosenSource : int option = None
    if ImGui.beginCombo("Source##binding_source", sourceLabel, 0) then
        if ImGui.selectable("None") binding.IsNone then chosenSource <- Some 0
        if ImGui.selectable("Constant") (match binding with Some (Constant _) -> true | _ -> false) then chosenSource <- Some 1
        if declarations.Length = 0 then do ImGui.beginDisabled true
        if ImGui.selectable("Painted") (match binding with Some (Painted _) -> true | _ -> false) then chosenSource <- Some 2
        if declarations.Length = 0 then do ImGui.endDisabled()
        do ImGui.endCombo()
    match chosenSource with
    | Some 0 -> do commitBinding shared &state name composition layered setting None
    | Some 1 ->
        let value =
            match binding with
            | Some (Constant current) -> current
            | Some (Painted (_, _, full)) -> full
            | None -> 0.5f
        do commitBinding shared &state name composition layered setting (Some (Constant value))
    | Some 2 ->
        match binding with
        | Some (Painted _) -> ()
        | _ ->
            match declarations |> Array.tryHead with
            | Some declaration ->
                let full =
                    match binding with
                    | Some (Constant current) -> current
                    | _ -> 0.5f
                do commitBinding shared &state name composition layered setting (Some (Painted (declaration.Channel, OriginalMaterial, full)))
            | None -> ()
    | _ -> ()
    match binding with
    | None -> ()
    | Some (Constant value) ->
        let struct (working, draftActive, released) =
            dragBindingValue &state (sprintf "%s#%s#Constant" name setting) "Value##binding_value" value 0.01f minimum maximum
        let nextBinding = Some (Constant working)
        if released then
            do previewComposition &state name None
            do commitBinding shared &state name composition layered setting nextBinding
        elif draftActive then
            do previewBinding &state name composition layered setting nextBinding
    | Some (Painted (channel, zero, full)) ->
        let channelText =
            match declarations |> Array.tryFind (fun declaration -> declaration.Channel = channel) with
            | Some declaration -> sprintf "%s (%s)" declaration.Name (SplatMap.channelName channel)
            | None -> SplatMap.channelName channel
        let mutable pickedChannel : SplatMap.PaintChannel option = None
        if ImGui.beginCombo("Channel##binding_channel", channelText, 0) then
            for declaration in declarations do
                let label = sprintf "%s##ch_%s" declaration.Name (SplatMap.channelName declaration.Channel)
                if ImGui.selectable(label) (declaration.Channel = channel) then pickedChannel <- Some declaration.Channel
            do ImGui.endCombo()
        match pickedChannel with
        | Some nextChannel when nextChannel <> channel ->
            do commitBinding shared &state name composition layered setting (Some (Painted (nextChannel, zero, full)))
        | _ -> ()
        let zeroLabel = match zero with OriginalMaterial -> "OriginalMaterial" | Explicit _ -> "Explicit"
        let mutable pickedZero : Surface.ScalarEndpoint option = None
        if ImGui.beginCombo("Zero##binding_zero", zeroLabel, 0) then
            if ImGui.selectable("OriginalMaterial") (match zero with OriginalMaterial -> true | _ -> false) then
                match zero with
                | OriginalMaterial -> ()
                | Explicit _ -> pickedZero <- Some OriginalMaterial
            if ImGui.selectable("Explicit") (match zero with Explicit _ -> true | _ -> false) then
                match zero with
                | Explicit _ -> ()
                | OriginalMaterial -> pickedZero <- Some (Explicit 0.5f)
            do ImGui.endCombo()
        match pickedZero with
        | Some nextZero -> do commitBinding shared &state name composition layered setting (Some (Painted (channel, nextZero, full)))
        | None -> ()
        match zero with
        | OriginalMaterial -> ()
        | Explicit zeroValue ->
            let struct (working, draftActive, released) =
                dragBindingValue &state (sprintf "%s#%s#Zero" name setting) "Zero value##binding_zero_value" zeroValue 0.01f minimum maximum
            let nextBinding = Some (Painted (channel, Explicit working, full))
            if released then
                do previewComposition &state name None
                do commitBinding shared &state name composition layered setting nextBinding
            elif draftActive then
                do previewBinding &state name composition layered setting nextBinding
        let struct (workingFull, draftFull, releasedFull) =
            dragBindingValue &state (sprintf "%s#%s#Full" name setting) "Full value##binding_full_value" full 0.01f minimum maximum
        let nextFullBinding = Some (Painted (channel, zero, workingFull))
        if releasedFull then
            do previewComposition &state name None
            do commitBinding shared &state name composition layered setting nextFullBinding
        elif draftFull then
            do previewBinding &state name composition layered setting nextFullBinding
    do ImGui.popId()

let private drawLayered
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface) : unit =
    let textures = TextureLibrary.names state.Textures
    do ImGui.textUnformatted (sprintf "Layered surface (shared definition '%s'); placement paint weights stay on each target." name)
    // Base: imported or a project texture with its own tile.
    do ImGui.textUnformatted "Base"
    if ImGui.button("Imported base##layered", ImGui.ImVec2(0.0f, 0.0f)) && (match layered.Base with ImportedBase -> false | ProjectBase _ -> true) then
        do commitLayered shared &state name composition { layered with Base = Surface.ImportedBase }
    do ImGui.sameLine(0.0f, 8.0f)
    let baseName = match layered.Base with ImportedBase -> "(imported)" | ProjectBase texture -> texture.Resource
    if ImGui.beginCombo("Project base texture##layered", baseName, 0) then
        for candidate in textures do
            if ImGui.selectable candidate (baseName = candidate) then
                let tile = match layered.Base with ProjectBase texture -> texture.TileMetres | ImportedBase -> 1.0f
                do commitLayered shared &state name composition { layered with Base = Surface.ProjectBase { Resource = candidate; TileMetres = tile } }
        do ImGui.endCombo()
    match layered.Base with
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
        let edited = ImGui.dragFloat("Base tile metres##layered", &value, 0.05f, 0.01f, 1000.0f, "%.2f", 0)
        let released = ImGui.isItemDeactivatedAfterEdit()
        let nextComposition = { composition with Surface = Surface.Layered { layered with Base = Surface.ProjectBase { texture with TileMetres = value } } }
        if released then
            state.Editor <- { state.Editor with TextureTileEdit = None }
            do previewComposition &state name None
            do commitLayered shared &state name composition { layered with Base = Surface.ProjectBase { texture with TileMetres = value } }
        elif edited then
            state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = value } }
            do previewComposition &state name (Some nextComposition)
        if ImGui.button("Open base in Textures##layered", ImGui.ImVec2(0.0f, 0.0f)) then
            state.Editor <- EditorState.openTexture texture.Resource state.Editor
    do ImGui.separator()
    do ImGui.textUnformatted "Channels (Red, Green, Blue, Alpha)"
    for channel in layeredChannelOrder do
        do drawLayeredChannel shared &state name composition layered channel
    match composition.Lighting with
    | Surface.Cel ->
        do ImGui.separator()
        do ImGui.textUnformatted "Roughness/Metallic bindings are hidden under Cel lighting (retained)."
    | Surface.Pbr ->
        do ImGui.separator()
        do ImGui.textUnformatted "Parameter bindings (PBR)"
        do drawBinding shared &state name composition layered "Roughness"
        do drawBinding shared &state name composition layered "Metallic"
    do ImGui.separator()
    if ImGui.button("Remove layered (imported)##layered", ImGui.ImVec2(0.0f, 0.0f)) then
        do applyComposition shared &state name { composition with Surface = Surface.Imported }
    do ImGui.sameLine(0.0f, 8.0f)
    do ImGui.beginDisabled textures.IsEmpty
    if ImGui.button("Remove layered (texture)##layered", ImGui.ImVec2(0.0f, 0.0f)) then
        match textures with
        | first :: _ -> do applyComposition shared &state name { composition with Surface = Surface.Texture (first, 1.0f) }
        | [] -> ()
    do ImGui.endDisabled()

/// Decide how a stored shared shader draft applies to the definition currently drawn. A draft for
/// this definition whose committed basis or history changed is cleared; another definition's draft
/// is left alone.
let shaderDraft (edit: EditorState.ShaderEdit option) (key: EditorState.ShaderEdit) (committedInside: Vector3) : struct (Vector3 * bool) =
    match edit with
    | Some current when current.Name = key.Name && current.Committed = key.Committed && current.History = key.History ->
        struct (current.Inside, false)
    | Some current when current.Name = key.Name -> struct (committedInside, true)
    | _ -> struct (committedInside, false)

let drawComposition
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition) : unit =
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    do ImGui.pushId name
    // Cached per definition so drawing compatible composition controls allocates nothing per frame.
    let notices = ShaderUsage.conversionWarningLinesCached &state name
    if not notices.IsEmpty then
        do ImGui.pushTextWrapPos(0.0f)
        for notice in notices do
            do ImGui.textUnformatted notice
        do ImGui.popTextWrapPos()
    let lighting = composition.Lighting
    if ImGui.button("PBR##lighting", ImGui.ImVec2(0.0f, 0.0f)) && lighting <> Surface.Pbr then
        do applyComposition shared &state name { composition with Lighting = Surface.Pbr }
    do ImGui.sameLine(0.0f, 8.0f)
    if ImGui.button("Cel##lighting", ImGui.ImVec2(0.0f, 0.0f)) && lighting <> Surface.Cel then
        do applyComposition shared &state name { composition with Lighting = Surface.Cel }

    match composition.Surface with
    | Surface.Imported ->
        if ImGui.button("Use texture##surface", ImGui.ImVec2(0.0f, 0.0f)) then
            match TextureLibrary.names state.Textures with
            | first :: _ -> do applyComposition shared &state name { composition with Surface = Surface.Texture (first, 1.0f) }
            | [] -> state.Editor <- { state.Editor with PendingFocus = Some "Textures" }
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Use layered##surface", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.Layered (initialLayered Surface.ImportedBase) }
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Add window fade", ImGui.ImVec2(0.0f, 0.0f)) then
            match Surface.tryWrapFade Surface.canonicalInside Surface.Imported with
            | Ok wrapped -> do applyComposition shared &state name { composition with Surface = wrapped }
            | Error reason -> do Diagnostics.reportf "shader '%s': %s" name reason
    | Surface.Texture (resource, tileMetres) ->
        do ImGui.textUnformatted (sprintf "Shared resource '%s' (map edits affect all definitions); tile metres apply only to '%s'." resource name)
        let names = TextureLibrary.names state.Textures
        let mutable picked = resource
        if ImGui.beginCombo("Texture resource##surface", resource, 0) then
            for candidate in names do
                if ImGui.selectable candidate (candidate = resource) then picked <- candidate
            do ImGui.endCombo()
        if picked <> resource then
            do applyComposition shared &state name { composition with Surface = Surface.Texture (picked, tileMetres) }
        let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
        let key : EditorState.TileEdit = { Name = name; Committed = tileMetres; History = history; Value = tileMetres }
        let working, clearTile =
            match state.Editor.TextureTileEdit with
            | Some current when current.Name = name && current.Committed = tileMetres && current.History = history -> current.Value, false
            | Some current when current.Name = name -> tileMetres, true
            | _ -> tileMetres, false
        if clearTile then state.Editor <- { state.Editor with TextureTileEdit = None }
        let mutable value = working
        let edited = ImGui.dragFloat("Tile metres##surface", &value, 0.05f, 0.01f, 1000.0f, "%.2f", 0)
        let released = ImGui.isItemDeactivatedAfterEdit()
        let nextComposition = { composition with Surface = Surface.Texture (resource, value) }
        if released then
            state.Editor <- { state.Editor with TextureTileEdit = None }
            do previewComposition &state name None
            do applyComposition shared &state name nextComposition
        elif edited then
            state.Editor <- { state.Editor with TextureTileEdit = Some { key with Value = value } }
            do previewComposition &state name (Some nextComposition)
        if ImGui.button("Open in Textures##surface", ImGui.ImVec2(0.0f, 0.0f)) then
            state.Editor <- EditorState.openTexture resource state.Editor
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Use layered##surface", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.Layered (initialLayered (Surface.ProjectBase { Resource = resource; TileMetres = tileMetres })) }
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Restore imported##surface", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.Imported }
    | Surface.WindowFade (input, inside) ->
        do ImGui.textUnformatted "Window fade (shared default inside)"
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
            // A cancelled or stale gesture does not commit on release; restore the committed view.
            state.Editor <- { state.Editor with ShaderEdit = None }
            do previewComposition &state name None
        elif edited || released then
            match Surface.validateInside draft with
            | Ok () ->
                let draftComposition = { composition with Surface = Surface.WindowFade (input, draft) }
                if released then
                    do state.Editor <- { state.Editor with ShaderEdit = None }
                    do applyComposition shared &state name draftComposition
                    do previewComposition &state name None
                else
                    state.Editor <- { state.Editor with ShaderEdit = Some { key with Inside = draft } }
                    do previewComposition &state name (Some draftComposition)
            | Error reason ->
                // Retain the draft (even invalid) so a release acts on the value the author sees;
                // preview only valid intermediates, leaving the last valid appearance otherwise.
                state.Editor <- { state.Editor with ShaderEdit = Some { key with Inside = draft } }
                if released then
                    do Diagnostics.reportf "shader '%s': %s" name reason
                    state.Editor <- { state.Editor with ShaderEdit = None }
                    do previewComposition &state name None
        if ImGui.button("Flip inside##shared", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.WindowFade (input, -inside) }
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Remove fade##shared", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = input }
    | Surface.Layered layered ->
        do drawLayered shared &state name composition layered
    do ImGui.popId()
