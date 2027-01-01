module MiscPanel

// The Miscellaneous panel (spec 059): the editor's home for game-wide, non-entity runtime tuning — values
// that belong to no zone and to no selection, so they cannot live in the Inspector. It docks in the right
// column beside the Inspector/Cue/Advent, with the other editing surfaces.
//
// Its first control is the screen's fade level: a slider over 0..1, the opacity of the black overlay the
// gameplay screen draws over the rendered game view. The write is in place — no `Command`, no `Undo`
// step — because the fade is live screen runtime state, not authored project data (spec 059, research D1).

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let visible = ImGui.beginWindow("Miscellaneous", System.IntPtr.Zero, 0)
    if visible then

        // The slider writes `state.Fade` by reference; the overlay reads it next frame, so dragging it previews
        // the fade while the panels stay readable above it.
        if ImGui.sliderFloat("Fade", &state.Fade, 0.0f, 1.0f, "%.2f", 0) then ()

        // The project file's live reload (spec 096): when on, an external edit to `project.manifest` is picked up
        // while editing (an agent's or the author's, without a restart). Transient editor state, not authored data,
        // so the write is in place — no `Command`, no `Undo` step (the `Snap` pattern, not the `Fade` byref one).
        let mutable live = state.Editor.LiveReload
        if ImGui.checkbox("Live reload", &live) then
            state.Editor <- { state.Editor with LiveReload = live }

        // Frustum culling (spec 113): a session-only direct write (no Command/Undo/persist), followed by
        // the last-completed-frame statistics readout cached while the value is unchanged.
        let mutable culling = state.Editor.FrustumCulling
        if ImGui.checkbox("Frustum culling", &culling) then
            state.Editor <- { state.Editor with FrustumCulling = culling }

        // Global grass quality (spec 129): session/runtime direct write (no Command/Undo/persist);
        // changing it updates all zones/shaders next frame, returning restores roots and settings.
        let qualityName (quality: Grass.Quality) =
            match quality with
            | Grass.Low -> "Low"
            | Grass.Medium -> "Medium"
            | Grass.High -> "High"
            | Grass.Ultra -> "Ultra"
        if ImGui.beginCombo("Grass quality", qualityName state.GrassQuality, 0) then
            for candidate in [ Grass.Low; Grass.Medium; Grass.High; Grass.Ultra ] do
                if ImGui.selectable (qualityName candidate) (candidate = state.GrassQuality) then
                    if candidate <> state.GrassQuality then state.GrassQuality <- candidate
            do ImGui.endCombo()
        if state.Editor.FrameStatsCache <> state.FrameStats || state.Editor.FrameStatsLines.Length = 0 then
            let lines = FrameStats.formatLines state.FrameStats
            state.Editor <- { state.Editor with FrameStatsCache = state.FrameStats; FrameStatsLines = lines }
        for line in state.Editor.FrameStatsLines do
            do ImGui.textUnformatted line

        // Texture report (spec 110 FR-005): the resident per-texture role, format, exact bytes and
        // bypass reason. Rows/lines are cached on the asset manager until the resident table changes.
        if ImGui.collapsingHeader("Texture report", 0) then
            let lines = Assets.textureReportLines shared.Assets
            do ImGui.textUnformatted (Assets.textureReportTotal shared.Assets)
            if ImGui.beginChild("texture_report_list", ImGui.ImVec2(0.0f, 220.0f), 0, 0) then
                if lines.Length = 0 then do ImGui.textUnformatted("(no resident textures)")
                else
                    for line in lines do
                        do ImGui.textUnformatted line
            do ImGui.endChild()

    do ImGui.endWindow()
