module TexturePanel

// The project Textures panel (spec 126): list, create, inspect, edit, rename and delete named
// texture resources, with per-role status and referencing shader definitions.

open System

let private rowRoles =
    [ TextureLibrary.Albedo
      TextureLibrary.Normal
      TextureLibrary.Roughness
      TextureLibrary.Metallic
      TextureLibrary.Emissive ]

let private roleDisplay (role: TextureLibrary.TextureRole) : string =
    match role with
    | TextureLibrary.Albedo -> "Base colour"
    | _ -> TextureLibrary.roleLabel role

let private imageOptionLabel (id: string) (path: string) : string =
    let mutable shown = path
    while shown.Contains "##" do shown <- shown.Replace("##", "# #")
    sprintf "%s##%s" shown id

let private drawRoleRow (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (resource: TextureLibrary.TextureResource) (role: TextureLibrary.TextureRole) : unit =
    do ImGui.pushId (TextureLibrary.roleLabel role)
    let current = TextureLibrary.mapPath role resource |> Option.defaultValue "(omitted)"
    do ImGui.textUnformatted (sprintf "%s: %s" (roleDisplay role) current)
    let images = ProjectTextures.imagePaths state.TextureStore
    if ImGui.beginCombo(sprintf "%s image##picker" (TextureLibrary.roleLabel role), current, 0) then
        if role <> TextureLibrary.Albedo && ImGui.selectable "(omitted)" (Option.isNone (TextureLibrary.mapPath role resource)) then
            ignore (Selection.clearTextureMap shared &state resource.Name role)
            do ImGui.closeCurrentPopup()
        for index in 0 .. images.Length - 1 do
            let path = images.[index]
            if ImGui.selectable (imageOptionLabel (sprintf "texture_pick_%d" index) path) (List.contains path [ match TextureLibrary.mapPath role resource with Some p -> p | None -> "" ]) then
                ignore (Selection.setTextureMap shared &state resource.Name role (Some path))
                do ImGui.closeCurrentPopup()
        do ImGui.endCombo()
    match TextureLibrary.mapPath role resource with
    | None -> do ImGui.textUnformatted "  Status: omitted"
    | Some path ->
        match ProjectTextures.sourceAvailability state.TextureStore path with
        | ProjectTextures.SourceMissing -> do ImGui.textUnformatted "  Status: missing"
        | ProjectTextures.SourceUnreadable reason -> do ImGui.textUnformatted (sprintf "  Status: unreadable (%s)" reason)
        | ProjectTextures.SourceReady ->
            match state.TextureStore |> ProjectTextures.problems resource.Name |> List.tryFind (fun (r, _, _) -> r = role) with
            | Some (_, _, reason) -> do ImGui.textUnformatted (sprintf "  Status: upload failed (%s)" reason)
            | None -> do ImGui.textUnformatted "  Status: ready"
    do ImGui.popId()

let private drawWindow (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let visible = ImGui.beginWindow("Textures", IntPtr.Zero, 0)
    if visible then
        let names = TextureLibrary.names state.Textures
        let selected =
            match state.Editor.SelectedTexture with
            | Some name when TextureLibrary.tryFind name state.Textures |> Option.isSome -> Some name
            | _ ->
                match names with
                | first :: _ ->
                    state.Editor <- { state.Editor with SelectedTexture = Some first }
                    Some first
                | [] ->
                    state.Editor <- { state.Editor with SelectedTexture = None }
                    None
        do ImGui.textUnformatted "Texture library"
        if names.IsEmpty then do ImGui.textUnformatted "(no texture resources)"
        else
            for name in names do
                do ImGui.pushId name
                if ImGui.selectable name (selected = Some name) then
                    state.Editor <- { state.Editor with SelectedTexture = Some name }
                do ImGui.popId()
        do ImGui.separator()
        let nameBuffer = state.Editor.TextureNameBuffer
        do ImGui.inputText("New texture name", nameBuffer, unativeint nameBuffer.Length, 0, IntPtr.Zero, IntPtr.Zero) |> ignore
        let createName = (ImGui.bufferText nameBuffer).Trim()
        let mutable albedo = state.Editor.TextureNewAlbedo |> Option.defaultValue ""
        let images = ProjectTextures.imagePaths state.TextureStore
        if ImGui.beginCombo("New base colour", (if albedo = "" then "(choose image)" else albedo), 0) then
            for index in 0 .. images.Length - 1 do
                let path = images.[index]
                if ImGui.selectable (imageOptionLabel (sprintf "texture_new_%d" index) path) (albedo = path) then
                    albedo <- path
                    state.Editor <- { state.Editor with TextureNewAlbedo = Some path }
                    do ImGui.closeCurrentPopup()
            do ImGui.endCombo()
        if ImGui.button("Create##texture", ImGui.ImVec2(0.0f, 0.0f)) && createName <> "" && albedo <> "" then
            if Selection.createTextureResource shared &state createName albedo None None None None then
                state.Editor <- { state.Editor with SelectedTexture = Some createName; TextureNameBuffer = Array.zeroCreate EditorState.entityNameBufferSize; TextureNewAlbedo = None }
        match selected with
        | None -> do ImGui.textUnformatted "(select a texture resource)"
        | Some name ->
        match TextureLibrary.tryFind name state.Textures with
        | None -> do ImGui.textUnformatted "(texture resource missing)"
        | Some resource ->
            do ImGui.textUnformatted (sprintf "Editing: %s" resource.Name)
            do ImGui.textUnformatted "Map changes affect every definition using this texture."
            for role in rowRoles do
                drawRoleRow shared &state resource role
            let uses = ShaderLibrary.definitionsUsingTexture resource.Name state.Shaders
            do ImGui.separator()
            if uses.IsEmpty then do ImGui.textUnformatted "Used by: (unused)"
            else
                do ImGui.textUnformatted "Used by:"
                for user in uses do ImGui.textUnformatted (sprintf "  %s" user)
            match ProjectTextures.status resource.Name state.TextureStore with
            | Some (ProjectTextures.Unavailable failures) ->
                for (role, path, reason) in failures do
                    do ImGui.textUnformatted (sprintf "  %s '%s': %s" (TextureLibrary.roleLabel role) path reason)
            | _ -> ()
            let renameBuffer = state.Editor.TextureRenameBuffer
            do ImGui.inputText("Rename to", renameBuffer, unativeint renameBuffer.Length, 0, IntPtr.Zero, IntPtr.Zero) |> ignore
            let target = (ImGui.bufferText renameBuffer).Trim()
            if ImGui.button("Rename##texture", ImGui.ImVec2(0.0f, 0.0f)) && target <> "" then
                if Selection.renameTextureResource shared &state resource.Name target then
                    state.Editor <- { state.Editor with SelectedTexture = Some target; TextureRenameBuffer = Array.zeroCreate EditorState.entityNameBufferSize }
            do ImGui.sameLine(0.0f, 8.0f)
            if ImGui.button("Delete##texture", ImGui.ImVec2(0.0f, 0.0f)) then
                if Selection.deleteTextureResource shared &state resource.Name then
                    state.Editor <- { state.Editor with SelectedTexture = None }
    do ImGui.endWindow()

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    drawWindow shared &state
