module DebugOverlay

// On-screen debug overlay, drawn every frame on top of the active screen. Grows as more readouts are
// needed (frame time, draw calls, the error tally, …).

// IM_COL32 packed style colour for the error read-out (a soft red). `ImGuiCol_Text` is 0.
let private errorColour = (255u <<< 24) ||| (80u <<< 16) ||| (80u <<< 8) ||| 255u

/// The overlay's mutable display state: escalation and the cached lines/rows, owned by `ScreenManager`.
type State =
    { // As the tally first crosses the threshold, draw attention to the panel once (escalation).
      mutable Escalated : bool
      // The overlay is rebuilt every frame, but its text is not: the fps line changes only when the
      // displayed whole number changes, and the tally/rows only when the report list changes (F-19).
      mutable CachedFps : int
      mutable FpsLine : string
      mutable CachedErrors : int
      mutable ErrorLine : string
      mutable CachedReports : Diagnostics.Report list
      mutable ReportRows : string array }

let createState () : State =
    { Escalated = false
      CachedFps = System.Int32.MinValue
      FpsLine = ""
      CachedErrors = System.Int32.MinValue
      ErrorLine = ""
      CachedReports = []
      ReportRows = [||] }

let draw (state: State) (fps: float) =
    let errors = Diagnostics.errorCount()
    if Diagnostics.isLoud() && not state.Escalated then
        do ImGui.setWindowFocus "Debug"
        state.Escalated <- true
    if not (Diagnostics.isLoud()) then state.Escalated <- false

    // ── refresh the cached strings only when their source changed ──
    let shownFps = int (fps + 0.5)
    if shownFps <> state.CachedFps then
        state.CachedFps <- shownFps
        state.FpsLine <- sprintf "%.0f fps" fps

    if errors <> state.CachedErrors then
        state.CachedErrors <- errors
        state.ErrorLine <- sprintf "%d error(s): %s" errors (Diagnostics.lastMessage())

    let reports = Diagnostics.recent()
    if not (obj.ReferenceEquals(reports, state.CachedReports)) then
        state.CachedReports <- reports
        state.ReportRows <- [| for report in reports -> sprintf "  x%d  %s" report.Count report.Message |]

    let visible = ImGui.beginWindow("Debug", System.IntPtr.Zero, 0)
    if visible then
        do ImGui.textUnformatted state.FpsLine

        // The error tally: shown only when something has been reported, so a clean run is unchanged. The count
        // stays in the body, never the title, so the window keeps a stable ImGui identity.
        if errors > 0 then
            do ImGui.separator()
            do ImGui.pushStyleColorU32(0, errorColour)
            do ImGui.textUnformatted state.ErrorLine
            do ImGui.popStyleColor(1)
            // De-duplicated: a repeat reads as one entry with its count, not N lines.
            for row in state.ReportRows do
                do ImGui.textUnformatted row

    do ImGui.endWindow()
