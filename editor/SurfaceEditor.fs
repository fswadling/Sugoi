module SurfaceEditor

// Shared recursive composition controls (spec 123 extracted for spec 124): the Shaders panel edits
// a named definition's supported static composition, with live transient preview while dragging a
// shared default inside direction.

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
    do ImGui.popId()
