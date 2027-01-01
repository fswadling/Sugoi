module ShaderPanel

// The project Shaders panel (spec 124, programs spec 132): list, create, inspect, edit, duplicate,
// rename and delete definitions, edit the selected definition's program through SurfaceEditor, and
// show uses across live and saved scenes. The live scene is the sole preview.

let allUsesCached (state: byref<GameplayState.GameplayState>) : ShaderUses.ShaderUse list =
    ShaderUsage.allUsesCached &state

let usageDisplayCached (state: byref<GameplayState.GameplayState>) (name: string) : struct (string * string list) =
    ShaderUsage.usageDisplayCached &state name

let usageLinesCached (state: byref<GameplayState.GameplayState>) (name: string) : string list =
    ShaderUsage.usageLinesCached &state name

let private createPrograms : (string * Surface.Program) list =
    [ "Standard", Surface.defaultStandard
      "Window", Surface.defaultWindow
      "Grass", Surface.defaultGrass
      "AnimeActor", Surface.defaultActor ]

let mutable private createProgramChoice = 0

let private actorReferenceName (reference: Surface.ActorShaderReference option) : string =
    match reference with
    | Some (Surface.ActorShaderReference name) -> name
    | None -> "(none)"

let private drawWindow (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let visible = ImGui.beginWindow("Shaders", System.IntPtr.Zero, 0)
    if visible then
        let names = ShaderLibrary.names state.Shaders
        let selected =
            match state.Editor.SelectedShader with
            | Some name when ShaderLibrary.tryFind name state.Shaders |> Option.isSome -> Some name
            | _ ->
                match names with
                | first :: _ ->
                    state.Editor <- { state.Editor with SelectedShader = Some first }
                    Some first
                | [] ->
                    state.Editor <- { state.Editor with SelectedShader = None }
                    None
        do ImGui.textUnformatted "Shader library"
        if names.IsEmpty then
            do ImGui.textUnformatted "(no definitions)"
        else
            for name in names do
                do ImGui.pushId name
                if ImGui.selectable name (selected = Some name) then
                    state.Editor <- { state.Editor with SelectedShader = Some name }
                do ImGui.popId()
        do ImGui.separator()
        let defaultLabel = actorReferenceName state.DefaultActorShader
        if ImGui.beginCombo("Default actor shader##shader_default", defaultLabel, 0) then
            if ImGui.selectable "(none)" state.DefaultActorShader.IsNone then
                do ignore (Selection.setDefaultActorShader shared &state None)
                do ImGui.closeCurrentPopup()
            for definition in Selection.actorDefinitions state.Shaders do
                do ImGui.pushId (sprintf "default_%s" definition.Name)
                let reference = Some (Surface.ActorShaderReference definition.Name)
                if ImGui.selectable definition.Name (state.DefaultActorShader = reference) then
                    do ignore (Selection.setDefaultActorShader shared &state reference)
                    do ImGui.closeCurrentPopup()
                do ImGui.popId()
            do ImGui.endCombo()
        let buffer = state.Editor.ShaderNameBuffer
        do ImGui.inputText("New shader name", buffer, unativeint buffer.Length, 0, System.IntPtr.Zero, System.IntPtr.Zero) |> ignore
        let createName = (ImGui.bufferText buffer).Trim()
        let createProgram = createPrograms.[createProgramChoice]
        if ImGui.beginCombo("Program##shader_program", fst createProgram, 0) then
            for index in 0 .. createPrograms.Length - 1 do
                let label = fst createPrograms.[index]
                if ImGui.selectable label (index = createProgramChoice) then
                    createProgramChoice <- index
                    do ImGui.closeCurrentPopup()
            do ImGui.endCombo()
        if ImGui.button("Create##shader", ImGui.ImVec2(0.0f, 0.0f)) && createName <> "" then
            if Selection.createShaderDefinition shared &state createName (snd createPrograms.[createProgramChoice]) then
                state.Editor <- { state.Editor with SelectedShader = Some createName; ShaderNameBuffer = Array.zeroCreate EditorState.entityNameBufferSize }
        match selected with
        | None -> do ImGui.textUnformatted "(select a definition)"
        | Some name ->
        match ShaderLibrary.tryFind name state.Shaders with
        | None -> do ImGui.textUnformatted "(definition missing)"
        | Some definition ->
            do ImGui.textUnformatted (sprintf "Editing: %s" definition.Name)
            do SurfaceEditor.drawProgram shared &state definition.Name definition.Program
            let renameBuffer = state.Editor.ShaderRenameBuffer
            do ImGui.inputText("Name##shader", renameBuffer, unativeint renameBuffer.Length, 0, System.IntPtr.Zero, System.IntPtr.Zero) |> ignore
            let targetName = (ImGui.bufferText renameBuffer).Trim()
            if ImGui.button("Rename##shader", ImGui.ImVec2(0.0f, 0.0f)) && targetName <> "" then
                if Selection.renameShaderDefinition shared &state definition.Name targetName then
                    state.Editor <- { state.Editor with SelectedShader = Some targetName; ShaderRenameBuffer = Array.zeroCreate EditorState.entityNameBufferSize }
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.button("Duplicate##shader", ImGui.ImVec2(0.0f, 0.0f)) && targetName <> "" then
                if Selection.duplicateShaderDefinition shared &state definition.Name targetName then
                    state.Editor <- { state.Editor with SelectedShader = Some targetName; ShaderRenameBuffer = Array.zeroCreate EditorState.entityNameBufferSize }
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.button("Delete##shader", ImGui.ImVec2(0.0f, 0.0f)) then
                if Selection.deleteShaderDefinition shared &state definition.Name then
                    state.Editor <- { state.Editor with SelectedShader = None }
            do ImGui.separator()
            let struct (header, usages) = usageDisplayCached &state definition.Name
            do ImGui.textUnformatted header
            // Keep a long usage list in a bounded scroll region so the panel cannot cover the live scene.
            if ImGui.beginChild("shader_usage_list", ImGui.ImVec2(0.0f, 220.0f), 1, 0) then
                if usages.IsEmpty then do ImGui.textUnformatted "(unused)"
                else
                    for line in usages do
                        do ImGui.textUnformatted line
            do ImGui.endChild()
    do ImGui.endWindow()

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    drawWindow shared &state
