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

        // The narrative clock (spec 104): the day and period are writable selectors, so a beat can be reached
        // directly rather than stepped; the weekday is a read of the day number. Every write is in place — the
        // clock is runtime state, neither authored nor on the undo history — and the panel is drawn only while
        // editing, so there is no play HUD. `Advance period` stays for one-click stepping.
        let mutable day = state.Clock.Day
        do ImGui.dragInt("Day##clock", &day, 0.1f, 1, 1_000_000, "%d", 0) |> ignore
        if day <> state.Clock.Day then
            state.Clock <- { state.Clock with Day = day }
        do ImGui.sameLine(0.0f, 8.0f)
        do ImGui.textUnformatted(Clock.weekdayName (Clock.weekday state.Clock))

        if ImGui.beginCombo("Period##clock", Clock.periodName state.Clock.Period, 0) then
            for candidate in Clock.periods do
                if ImGui.selectable(Clock.periodName candidate + "##clock" + Clock.periodName candidate) (candidate = state.Clock.Period) then
                    state.Clock <- { state.Clock with Period = candidate }
            do ImGui.endCombo()

        if ImGui.button("Advance period", ImGui.ImVec2(0.0f, 0.0f)) then
            state.Clock <- Clock.advance state.Clock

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
