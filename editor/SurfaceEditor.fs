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
      Metallic = None
      Grass = None }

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

// ── grass effect controls (spec 129) ──

/// A layered surface created directly by Enabling grass: the existing base, default grass and NO
/// added channel declarations (never reuses `initialLayered`'s implicit Red).
let private grassLayeredBase (baseValue: Surface.LayeredBase) : Surface.LayeredSurface =
    { Base = baseValue
      Red = None
      Green = None
      Blue = None
      Alpha = None
      Channels = [||]
      Roughness = None
      Metallic = None
      Grass = Some Grass.defaultEffect }

let private withGrassBinding (setting: string) (binding: Grass.GrassBinding) (effect: Grass.GrassEffect) : Grass.GrassEffect =
    match setting with
    | "Density" -> { effect with Density = binding }
    | "Height" -> { effect with Height = binding }
    | "Width" -> { effect with Width = binding }
    | "Curvature" -> { effect with Curvature = binding }
    | "Variation" -> { effect with Variation = binding }
    | _ -> { effect with WindResponse = binding }

let private grassRange (setting: string) : float32 * float32 * float32 * string =
    match setting with
    | "Density" -> Grass.densityRange |> fun (lo, hi) -> lo, hi, 1.0f, "blades/m\u00b2 0\u2013400"
    | "Height" -> Grass.heightRange |> fun (lo, hi) -> lo, hi, 1.0f, "metres 0.02\u20132.0"
    | "Width" -> Grass.widthRange |> fun (lo, hi) -> lo, hi, 1.0f, "metres 0.005\u20130.25"
    | _ -> Grass.percentRange |> fun (lo, hi) -> lo, hi, 100.0f, "0\u2013100%"

let private commitGrass
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (effect: Grass.GrassEffect) : unit =
    do commitLayered shared &state name composition { layered with Grass = Some effect }

let private previewGrass
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (effect: Grass.GrassEffect) : unit =
    let next = { layered with Grass = Some effect }
    do previewComposition &state name (Some { composition with Surface = Surface.Layered next })

let private drawGrassBindingRow
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (effect: Grass.GrassEffect)
    (setting: string)
    (binding: Grass.GrassBinding) : unit =
    let minimum, maximum, scale, units = grassRange setting
    let declarations = Surface.effectiveDeclarations layered
    do ImGui.pushId ("grass_" + setting)
    do ImGui.textUnformatted (sprintf "%s (%s)" setting units)
    let sourceLabel = match binding with Grass.Constant _ -> "Constant" | Grass.Painted _ -> "Painted"
    let mutable chosenSource : int option = None
    if ImGui.beginCombo("Source##grass_source", sourceLabel, 0) then
        if ImGui.selectable("Constant") (match binding with Grass.Constant _ -> true | _ -> false) then chosenSource <- Some 0
        if declarations.Length = 0 then do ImGui.beginDisabled true
        if ImGui.selectable("Painted") (match binding with Grass.Painted _ -> true | _ -> false) then chosenSource <- Some 1
        if declarations.Length = 0 then do ImGui.endDisabled()
        do ImGui.endCombo()
    match chosenSource with
    | Some 0 ->
        let value = match binding with Grass.Constant v -> v | Grass.Painted (_, _, full) -> full
        do commitGrass shared &state name composition layered (withGrassBinding setting (Grass.Constant value) effect)
    | Some 1 ->
        match binding with
        | Grass.Painted _ -> ()
        | Grass.Constant value ->
            match declarations |> Array.tryHead with
            | Some declaration -> do commitGrass shared &state name composition layered (withGrassBinding setting (Grass.Painted (declaration.Channel, value, value)) effect)
            | None -> ()
    | _ -> ()
    match binding with
    | Grass.Constant value ->
        let struct (working, draftActive, released) =
            dragBindingValue &state (sprintf "%s#Grass#%s#Constant" name setting) "Value##grass_value" (value * scale) 0.5f (minimum * scale) (maximum * scale)
        let next = withGrassBinding setting (Grass.Constant (working / scale)) effect
        if released then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered next
        elif draftActive then
            do previewGrass &state name composition layered next
    | Grass.Painted (channel, zero, full) ->
        let channelText =
            match declarations |> Array.tryFind (fun declaration -> declaration.Channel = channel) with
            | Some declaration -> sprintf "%s (%s)" declaration.Name (SplatMap.channelName declaration.Channel)
            | None -> SplatMap.channelName channel
        let mutable pickedChannel : SplatMap.PaintChannel option = None
        if ImGui.beginCombo("Channel##grass_channel", channelText, 0) then
            for declaration in declarations do
                let label = sprintf "%s##grass_ch_%s" declaration.Name (SplatMap.channelName declaration.Channel)
                if ImGui.selectable(label) (declaration.Channel = channel) then pickedChannel <- Some declaration.Channel
            do ImGui.endCombo()
        match pickedChannel with
        | Some nextChannel when nextChannel <> channel ->
            do commitGrass shared &state name composition layered (withGrassBinding setting (Grass.Painted (nextChannel, zero, full)) effect)
        | _ -> ()
        let struct (zeroWork, zeroDraft, zeroReleased) =
            dragBindingValue &state (sprintf "%s#Grass#%s#Zero" name setting) "Zero coverage##grass_zero" (zero * scale) 0.5f (minimum * scale) (maximum * scale)
        let nextZero = withGrassBinding setting (Grass.Painted (channel, zeroWork / scale, full)) effect
        if zeroReleased then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered nextZero
        elif zeroDraft then
            do previewGrass &state name composition layered nextZero
        let struct (fullWork, fullDraft, fullReleased) =
            dragBindingValue &state (sprintf "%s#Grass#%s#Full" name setting) "Full coverage##grass_full" (full * scale) 0.5f (minimum * scale) (maximum * scale)
        let nextFull = withGrassBinding setting (Grass.Painted (channel, zero, fullWork / scale)) effect
        if fullReleased then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered nextFull
        elif fullDraft then
            do previewGrass &state name composition layered nextFull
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
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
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
    | Some mode when mode <> effect.ColourMode -> do commitGrass shared &state name composition layered { effect with ColourMode = mode }
    | _ -> ()
    match effect.ColourMode with
    | Grass.Surface -> ()
    | Grass.Tinted ->
        let committed, live = grassColourPicker "Tint colour##grass_tint" state.Editor.GrassTintColorBuffer state.Editor.GrassTintColorEditing effect.Tint
        let buffer = state.Editor.GrassTintColorBuffer
        let next = { effect with Tint = Vector3(buffer.[0], buffer.[1], buffer.[2]) }
        if committed then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered next
        elif live then
            do previewGrass &state name composition layered next
        state.Editor <- { state.Editor with GrassTintColorEditing = live }
    | Grass.Custom ->
        let committed, live = grassColourPicker "Custom colour##grass_custom" state.Editor.GrassCustomColorBuffer state.Editor.GrassCustomColorEditing effect.Custom
        let buffer = state.Editor.GrassCustomColorBuffer
        let next = { effect with Custom = Vector3(buffer.[0], buffer.[1], buffer.[2]) }
        if committed then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered next
        elif live then
            do previewGrass &state name composition layered next
        state.Editor <- { state.Editor with GrassCustomColorEditing = live }

/// One authored contrast row: dragging previews the draft composition and release commits one
/// shared-definition undo step, exactly like the binding drags above.
let private drawContrastRow
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (effect: Grass.GrassEffect)
    (key: string)
    (label: string)
    (value: float32)
    ((minimum, maximum): float32 * float32)
    (set: float32 -> Grass.GrassContrast -> Grass.GrassContrast) : unit =
    do ImGui.pushId ("grass_contrast_" + key)
    let text = sprintf "%s (%.3g\u2013%.3g)##grass_contrast" label minimum maximum
    let struct (working, draftActive, released) =
        dragBindingValue &state (sprintf "%s#GrassContrast#%s" name key) text value 0.005f minimum maximum
    let next = { effect with Contrast = set working effect.Contrast }
    if released then
        do previewComposition &state name None
        do commitGrass shared &state name composition layered next
    elif draftActive then
        do previewGrass &state name composition layered next
    do ImGui.popId()

/// The contrast field a row edits, selected by its record field name.
let private withContrastField (field: string) (value: float32) (contrast: Grass.GrassContrast) : Grass.GrassContrast =
    match field with
    | "ClumpBrightness" -> { contrast with ClumpBrightness = value }
    | "ClumpContrast" -> { contrast with ClumpContrast = value }
    | "ColourGrouping" -> { contrast with ColourGrouping = value }
    | "ColourPatchScale" -> { contrast with ColourPatchScale = value }
    | "RootShadeSparse" -> { contrast with Shading = { contrast.Shading with RootShadeSparse = value } }
    | "RootShadeDense" -> { contrast with Shading = { contrast.Shading with RootShadeDense = value } }
    | "TipLighten" -> { contrast with Shading = { contrast.Shading with TipLighten = value } }
    | "Transmission" -> { contrast with Shading = { contrast.Shading with Transmission = value } }
    | "DiffuseFloor" -> { contrast with Shading = { contrast.Shading with DiffuseFloor = value } }
    | "BandLow" -> { contrast with Shading = { contrast.Shading with BandLow = value } }
    | "BandHigh" -> { contrast with Shading = { contrast.Shading with BandHigh = value } }
    | "BandSoftness" -> { contrast with Shading = { contrast.Shading with BandSoftness = value } }
    | "CurvatureLean" -> { contrast with Shading = { contrast.Shading with CurvatureLean = value } }
    | "ClumpLean" -> { contrast with Shading = { contrast.Shading with ClumpLean = value } }
    | "LeafGain" -> { contrast with Shading = { contrast.Shading with LeafGain = value } }
    | "PerBladeLean" -> { contrast with Shading = { contrast.Shading with PerBladeLean = value } }
    | _ -> { contrast with Shading = { contrast.Shading with SlopeBias = value } }

let private drawGrassContrast
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface)
    (effect: Grass.GrassEffect) : unit =
    let contrast = effect.Contrast
    let shading = contrast.Shading
    do ImGui.separator()
    do ImGui.textUnformatted "Colour contrast"
    do drawContrastRow shared &state name composition layered effect "brightness" "Average brightness" contrast.ClumpBrightness Grass.clumpBrightnessRange (withContrastField "ClumpBrightness")
    do drawContrastRow shared &state name composition layered effect "contrast" "Clump colour contrast" contrast.ClumpContrast Grass.clumpContrastRange (withContrastField "ClumpContrast")
    do drawContrastRow shared &state name composition layered effect "patch_scale" "Colour patch scale" contrast.ColourPatchScale Grass.colourPatchScaleRange (withContrastField "ColourPatchScale")
    do drawContrastRow shared &state name composition layered effect "grouping" "Shape grouping" contrast.ColourGrouping Grass.colourGroupingRange (withContrastField "ColourGrouping")
    do ImGui.separator()
    do ImGui.textUnformatted "Shading contrast"
    do drawContrastRow shared &state name composition layered effect "root_sparse" "Sparse root shade" shading.RootShadeSparse Grass.rootShadeRange (withContrastField "RootShadeSparse")
    do drawContrastRow shared &state name composition layered effect "root_dense" "Dense root shade" shading.RootShadeDense Grass.rootShadeRange (withContrastField "RootShadeDense")
    do drawContrastRow shared &state name composition layered effect "tip_lighten" "Tip lighten" shading.TipLighten Grass.tipLightenRange (withContrastField "TipLighten")
    do drawContrastRow shared &state name composition layered effect "transmission" "Transmission" shading.Transmission Grass.transmissionRange (withContrastField "Transmission")
    let committed, live = grassColourPicker "Backlight colour (0\u20131)##grass_contrast_backlight" state.Editor.GrassBacklightColorBuffer state.Editor.GrassBacklightColorEditing contrast.WarmTint
    let warmBuffer = state.Editor.GrassBacklightColorBuffer
    let nextWarm = { effect with Contrast = { contrast with WarmTint = Vector3(warmBuffer.[0], warmBuffer.[1], warmBuffer.[2]) } }
    if committed then
        do previewComposition &state name None
        do commitGrass shared &state name composition layered nextWarm
    elif live then
        do previewGrass &state name composition layered nextWarm
    state.Editor <- { state.Editor with GrassBacklightColorEditing = live }
    do drawContrastRow shared &state name composition layered effect "diffuse_floor" "Minimum direct light" shading.DiffuseFloor Grass.diffuseFloorRange (withContrastField "DiffuseFloor")
    do drawContrastRow shared &state name composition layered effect "band_low" "Band low" shading.BandLow Grass.bandThresholdRange (withContrastField "BandLow")
    do drawContrastRow shared &state name composition layered effect "band_high" "Band high" shading.BandHigh Grass.bandThresholdRange (withContrastField "BandHigh")
    let softnessRange = Grass.bandSoftnessMinimum, Grass.bandSoftnessMaximum shading
    do drawContrastRow shared &state name composition layered effect "band_softness" "Band softness" shading.BandSoftness softnessRange (withContrastField "BandSoftness")
    do ImGui.separator()
    do ImGui.textUnformatted "Lighting shaping"
    do drawContrastRow shared &state name composition layered effect "curvature_lean" "Curvature lean" shading.CurvatureLean Grass.leanRange (withContrastField "CurvatureLean")
    do drawContrastRow shared &state name composition layered effect "clump_lean" "Clump lean" shading.ClumpLean Grass.leanRange (withContrastField "ClumpLean")
    do drawContrastRow shared &state name composition layered effect "leaf_gain" "Leaf gain" shading.LeafGain Grass.leafGainRange (withContrastField "LeafGain")
    do drawContrastRow shared &state name composition layered effect "per_blade_lean" "Per-blade lean" shading.PerBladeLean Grass.perBladeLeanRange (withContrastField "PerBladeLean")
    do drawContrastRow shared &state name composition layered effect "slope_bias" "Slope bias" shading.SlopeBias Grass.slopeBiasRange (withContrastField "SlopeBias")
    if ImGui.button("Reset contrast to defaults##grass_contrast_reset", ImGui.ImVec2(0.0f, 0.0f)) && contrast <> Grass.defaultContrast then
        do commitGrass shared &state name composition layered { effect with Contrast = Grass.defaultContrast }

let private drawGrass
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (composition: Surface.Composition)
    (layered: Surface.LayeredSurface) : unit =
    do ImGui.separator()
    do ImGui.textUnformatted "Grass"
    match layered.Grass with
    | None ->
        if ImGui.button("Enable grass##grass_enable", ImGui.ImVec2(0.0f, 0.0f)) then
            do commitLayered shared &state name composition { layered with Grass = Some Grass.defaultEffect }
    | Some effect ->
        let mutable enabled = effect.Enabled
        if ImGui.checkbox("Enabled##grass_enabled", &enabled) && enabled <> effect.Enabled then
            do commitGrass shared &state name composition layered { effect with Enabled = enabled }
        do ImGui.sameLine(0.0f, 8.0f)
        if ImGui.button("Remove grass##grass_remove", ImGui.ImVec2(0.0f, 0.0f)) then
            let nextExpression = Surface.removeGrass (Surface.Layered layered)
            do ignore (Selection.editShaderDefinitionRemovingGrass shared &state name { composition with Surface = nextExpression })
        for setting, binding in
            [ "Density", effect.Density
              "Height", effect.Height
              "Width", effect.Width
              "Curvature", effect.Curvature
              "Variation", effect.Variation
              "WindResponse", effect.WindResponse ] do
            do drawGrassBindingRow shared &state name composition layered effect setting binding
        let struct (slopeWork, slopeDraft, slopeReleased) =
            dragBindingValue &state (sprintf "%s#Grass#MaxSlope" name) "Max slope degrees##grass_slope" effect.MaxSlopeDegrees 0.5f 0.0f 90.0f
        let nextSlope = { effect with MaxSlopeDegrees = slopeWork }
        if slopeReleased then
            do previewComposition &state name None
            do commitGrass shared &state name composition layered nextSlope
        elif slopeDraft then
            do previewGrass &state name composition layered nextSlope
        do drawGrassColour shared &state name composition layered effect
        do drawGrassContrast shared &state name composition layered effect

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
    do drawGrass shared &state name composition layered
    do ImGui.separator()
    if ImGui.button("Remove layered (imported)##layered", ImGui.ImVec2(0.0f, 0.0f)) then
        if layered.Grass.IsSome then do Diagnostics.reportf "shader '%s': remove grass before switching away from a layered surface" name
        else do applyComposition shared &state name { composition with Surface = Surface.Imported }
    do ImGui.sameLine(0.0f, 8.0f)
    do ImGui.beginDisabled textures.IsEmpty
    if ImGui.button("Remove layered (texture)##layered", ImGui.ImVec2(0.0f, 0.0f)) then
        if layered.Grass.IsSome then do Diagnostics.reportf "shader '%s': remove grass before switching away from a layered surface" name
        else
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
        if ImGui.button("Enable grass##surface_grass", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.Layered (grassLayeredBase Surface.ImportedBase) }
        do ImGui.sameLine(0.0f, 8.0f)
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
        if ImGui.button("Enable grass##surface_grass", ImGui.ImVec2(0.0f, 0.0f)) then
            do applyComposition shared &state name { composition with Surface = Surface.Layered (grassLayeredBase (Surface.ProjectBase { Resource = resource; TileMetres = tileMetres })) }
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
