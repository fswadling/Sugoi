module ShaderPanel

// The project Shaders panel (spec 124): list, create, inspect, edit, duplicate, rename and delete
// definitions, edit shared defaults through SurfaceEditor, and show uses across live and saved scenes.
// The live scene is the sole preview; no program list is shown.

let private zoneRegions (state: GameplayState.GameplayState) : (string * Zone.Zone) list =
    [ for KeyValue (name, zone) in state.Zones -> name, zone ]

/// All shader uses across live zones and registered scenarios, cached until a relevant authored
/// input changes (library, scenarios, undo stack or zone count).
let allUsesCached (state: byref<GameplayState.GameplayState>) : ShaderUses.ShaderUse list =
    match state.Editor.ShaderUsageCache with
    | Some current when
        obj.ReferenceEquals(current.Library, state.Shaders)
        && obj.ReferenceEquals(current.Scenarios, state.Scenarios)
        && obj.ReferenceEquals(current.Undo, state.Editor.Undo)
        && current.ZoneCount = state.Zones.Count -> current.Uses
    | _ ->
        let uses = ShaderUses.allUses (zoneRegions state) state.Scenarios
        state.Editor <-
            { state.Editor with
                ShaderUsageCache =
                    Some { Library = state.Shaders
                           Scenarios = state.Scenarios
                           Undo = state.Editor.Undo
                           ZoneCount = state.Zones.Count
                           Uses = uses
                           FormattedDefinition = None
                           FormattedLines = []
                           FormattedHeader = "" } }
        uses

let private formatUsage (u: ShaderUses.ShaderUse) : string =
    let where =
        match u.Origin, u.Scenario, u.Zone with
        | ShaderUses.Live, _, Some zone -> sprintf "live zone '%s'" zone
        | ShaderUses.Live, _, None -> "live"
        | ShaderUses.Scenario, Some scenario, Some zone -> sprintf "scenario '%s' zone '%s'" scenario zone
        | ShaderUses.Scenario, Some scenario, None -> sprintf "scenario '%s'" scenario
        | ShaderUses.Scenario, None, _ -> "scenario"
    sprintf "  %s %s (%s)" where u.Owner u.TargetStatus

/// Formatted header and usage display strings for one definition, cached alongside the usage
/// discovery until the definition selection or a relevant authored input changes.
let usageDisplayCached (state: byref<GameplayState.GameplayState>) (name: string) : struct (string * string list) =
    let uses = allUsesCached &state
    let trimmed = name.Trim()
    match state.Editor.ShaderUsageCache with
    | Some current when current.FormattedDefinition = Some trimmed -> struct (current.FormattedHeader, current.FormattedLines)
    | Some current ->
        let lines =
            uses
            |> List.filter (fun item -> System.String.Equals(item.Definition, trimmed, System.StringComparison.Ordinal))
            |> List.map formatUsage
        let header = sprintf "Used by %d reference(s)" lines.Length
        state.Editor <-
            { state.Editor with
                ShaderUsageCache =
                    Some { current with
                            FormattedDefinition = Some trimmed
                            FormattedLines = lines
                            FormattedHeader = header } }
        struct (header, lines)
    | None -> struct ("Used by 0 reference(s)", [])

let usageLinesCached (state: byref<GameplayState.GameplayState>) (name: string) : string list =
    let struct (_, lines) = usageDisplayCached &state name
    lines

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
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
        let buffer = state.Editor.ShaderNameBuffer
        do ImGui.inputText("New shader name", buffer, unativeint buffer.Length, 0, System.IntPtr.Zero, System.IntPtr.Zero) |> ignore
        let createName = (ImGui.bufferText buffer).Trim()
        if ImGui.button("Create##shader", ImGui.ImVec2(0.0f, 0.0f)) && createName <> "" then
            if Selection.createShaderDefinition shared &state createName Surface.importedPbr then
                state.Editor <- { state.Editor with SelectedShader = Some createName; ShaderNameBuffer = Array.zeroCreate EditorState.entityNameBufferSize }
        match selected with
        | None -> do ImGui.textUnformatted "(select a definition)"
        | Some name ->
        match ShaderLibrary.tryFind name state.Shaders with
        | None -> do ImGui.textUnformatted "(definition missing)"
        | Some definition ->
            do ImGui.textUnformatted (sprintf "Editing: %s" definition.Name)
            do SurfaceEditor.drawComposition shared &state definition.Name definition.Composition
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
