module ScenarioPanel

// The Scenario panel (spec 070; string-keyed since spec 083): the game's scenarios, which the author names, files,
// forks and removes by hand. It is the right-column surface beside the Inspector, because a scenario is not a
// selectable item in the scene.
//
// A scenario is a plain string now (`world/ScenarioRegistry.fs`), so the panel offers a **text field** and an
// **Add** control to name a new one, and a **list** of the current scenarios, each row with **Register**, **Clear**,
// **Fork** and **Delete**. Add is disabled for a blank-after-trim name or one already present; a name is matched
// exactly (ordinal). Register **captures** rather than edits: it copies every present zone and the screen's cue into
// the library. Each add, delete, clear and register is one step on the one undo history (`docs/EDITOR_DESIGN.md`,
// D-011) — the library is not a zone's, so `Command.SetScenario` carries it before and after the edit and
// `state/Undo.fs` writes `GameplayState.Scenarios`. The panel keeps no history of its own; `Ctrl+Z` reaches the
// step (the same class as the Advent panel).

open Command
open Cue
open ScenarioRegistry

// ── the write path ──

/// Write `next` as one step on the one history, reading the entry's `before` here so a control is a single call.
/// Keeps no history of its own; `Ctrl+Z` reaches the step. Public like `AdventPanel.commit`, so the write path is
/// drivable headlessly.
let commit (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (next: Registry) : unit =
    if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
    let before = state.Scenarios
    do Undo.commit shared &state (SetScenario (before, next))

/// Fork a registered scenario into the scene as **one** step on the one history (spec 078): the commands that
/// reverse the materialised entities, plus — when the scenario's cue is not `Fin` — the cue forked into the
/// screen's cue. The scene work is already done by `materialise`, so the step is pushed without re-applying (the
/// `Spawning.instantiateZone` pattern). The active place, camera and selection are untouched (FR-004). Public so
/// it is drivable headlessly, like `commit`.
let fork (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) : unit =
    if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
    match tryContents name state.Scenarios with
    | None -> () // the control is disabled when unregistered (FR-008); the write path does nothing
    | Some contents ->
    match ScenarioFork.materialiseWith (Some name) shared &state contents with
    | None -> () // a target zone lacks room: the materialiser logged it and changed nothing (FR-010)
    | Some commands ->

    // An empty cue (`Fin`) forks nothing, so the running cue is genuinely untouched (US1 #4).
    let before = state.Cue
    let cueSteps =
        if contents.Cue.IsFin then []
        else
            let next = Cue.forkInto contents.Cue before
            state.Cue <- next
            [ SetCue (before, next) ]

    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo (Batch (commands @ cueSteps)) }

/// Whether the current scene may be filed under a scenario: a cue that is still mid-run — one holding a
/// `…State` op, run progress rather than authoring — cannot round-trip through the project file, so Register is
/// refused (spec 095 FR-018). Reuses the editor's existing executing-cue predicate (spec 047) rather than a
/// second notion of "in progress".
let canFile (cue: Cue) : bool = not (CueTree.executing cue)

let rec private resourcesOf (expression: Surface.Expression) : string list =
    match expression with
    | Surface.Texture (resource, _) -> [ resource ]
    | Surface.WindowFade (inner, _) -> resourcesOf inner
    | Surface.Imported -> []
    | Surface.Layered layered ->
        let baseResources =
            match layered.Base with
            | Surface.ImportedBase -> []
            | Surface.ProjectBase texture -> [ texture.Resource ]
        baseResources @ (Surface.layeredChannels layered |> List.map (fun (_, texture) -> texture.Resource))

let private useContext (item: ShaderUses.ShaderUse) : string =
    let parts = ResizeArray<string>()
    match item.Scenario with
    | Some scenario -> parts.Add(sprintf "scenario '%s'" scenario)
    | None -> ()
    match item.Zone with
    | Some zone -> parts.Add(sprintf "zone '%s'" zone)
    | None -> ()
    parts.Add item.Owner
    match item.Scope with
    | ValueSome index -> parts.Add(sprintf "slot %d" index)
    | ValueNone -> ()
    String.concat " " parts

/// Validate that every texture referenced by `uses` exists and has no unavailable representation.
let private textureUseFailure (shaders: ShaderLibrary.ShaderLibrary) (textures: TextureLibrary.TextureLibrary) (store: ProjectTextures.Store) (uses: ShaderUses.ShaderUse seq) : string option =
    uses
    |> Seq.tryPick (fun item ->
        match ShaderLibrary.tryFind item.Definition shaders with
        | None -> None
        | Some definition ->
            let context = useContext item
            resourcesOf definition.Composition.Surface
            |> List.tryPick (fun resource ->
                match TextureLibrary.tryFind resource textures with
                | None -> Some (sprintf "texture use %s: unknown texture resource '%s'" context resource)
                | Some _ ->
                    match ProjectTextures.status resource store with
                    | Some (ProjectTextures.Ready _) -> None
                    | Some (ProjectTextures.Unavailable failures) ->
                        let (role, path, reason) = List.head failures
                        Some (sprintf "texture use %s: texture '%s' %s '%s': %s" context resource (TextureLibrary.roleLabel role) path reason)
                    | None -> Some (sprintf "texture use %s: texture '%s' is not ready" context resource)))

/// Validate mandatory shader selections and references, then capture the live scene for registration.
/// Temporarily unavailable geometry with valid references remains registrable.
let tryRegisterContents (state: GameplayState.GameplayState) : Result<ScenarioContents, string> =
    if state.Editor.PaintStroke.IsSome then
        Error "a paint stroke is active; finish or cancel it before registering"
    else
    let shaders = state.Shaders
    let zones = state.Zones
    let regions = seq { for KeyValue (name, zone) in zones do yield name, zone }
    match ShaderUses.validateLive shaders regions true with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderUses.validateLiveEligibility shaders regions with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderLibrary.validateTextureReferences state.Textures shaders with
    | Error reason -> Error reason
    | Ok () ->
    let liveUses =
        seq {
            for KeyValue (zoneName, zone) in state.Zones do
                yield! ShaderUses.usesInZone (Some zoneName) zone
        }
    match textureUseFailure shaders state.Textures state.TextureStore liveUses with
    | Some reason -> Error reason
    | None ->
        let contents = capture zones state.Cue
        match Project.damagedPaintInContents contents with
        | Some detail -> Error (sprintf "registration refused: damaged paint (%s); repair or reset it first" detail)
        | None ->
        let candidate = ScenarioRegistry.setContents "__registration__" (Some contents) (ScenarioRegistry.create ())
        match Project.ensureRegisteredPaintsWritten candidate with
        | Error reason -> Error (sprintf "registration refused: %s" reason)
        | Ok () -> Ok contents

/// Validate proposed scenario contents with the same shader, geometry eligibility and texture
/// availability rules as registering the live scene, scoped to that scenario.
let validateScenarioContents (shared: SharedState.SharedState) (state: GameplayState.GameplayState) (name: string) (contents: ScenarioContents) : Result<unit, string> =
    match Project.damagedPaintInContents contents with
    | Some detail -> Error (sprintf "damaged paint (%s); repair or reset it first" detail)
    | None ->
    let registry = ScenarioRegistry.setContents name (Some contents) (ScenarioRegistry.create ())
    match ShaderUses.validateRegistry state.Shaders registry with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderUses.validateRegistryEligibility state.Shaders registry shared.Assets with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderLibrary.validateTextureReferences state.Textures state.Shaders with
    | Error reason -> Error reason
    | Ok () ->
    match textureUseFailure state.Shaders state.Textures state.TextureStore (ShaderUses.allUses [] registry None) with
    | Some reason -> Error reason
    | None -> Ok ()

// ── the panel ──

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let visible = ImGui.beginWindow("Scenario", System.IntPtr.Zero, 0)
    if visible then

        // The field names a new scenario. Add is offered only for a name that survives trimming and is not already
        // present, and clears the field on success so the next name can be typed straight away (the Advent panel rule).
        let buffer = state.Editor.ScenarioNameBuffer
        do ImGui.inputText("Name##addscenario", buffer, unativeint buffer.Length, 0, System.IntPtr.Zero, System.IntPtr.Zero) |> ignore
        let typed = normalise (ImGui.bufferText buffer)
        do ImGui.sameLine(0.0f, -1.0f)
        let addable = canAdd typed state.Scenarios
        do ImGui.beginDisabled(not addable)
        if ImGui.smallButton("Add##addscenario_btn") && addable then
            do commit shared &state (add typed state.Scenarios)
            do System.Array.Clear(buffer, 0, buffer.Length)
        do ImGui.endDisabled()

        // The current scenarios, in the order they were added. Register files the current scene under the name; Clear
        // empties a registered scenario but keeps its name; Fork (enabled only when registered) materialises it; Delete
        // removes the name and its contents. The name is unique in the library, so it is a stable widget id.
        let scenarioNames = names state.Scenarios
        let fileable = canFile state.Cue
        if scenarioNames.IsEmpty then
            do ImGui.text "(none)"
        else
            for name in scenarioNames do
                do ImGui.pushId name

                let registered = tryContents name state.Scenarios

                // What the row reports: the number of zones filed, or that nothing is (yet). The cue is the screen's,
                // so it is the zone count that says a scenario is non-empty.
                let preview =
                    match registered with
                    | Some contents -> sprintf "%d zone(s)" contents.Zones.Count
                    | None -> "(none)"

                do ImGui.textUnformatted name
                do ImGui.sameLine(0.0f, 8.0f)
                do ImGui.textUnformatted preview

                // Register captures the current scene as the scenario's contents. Refused while the cue is still
                // mid-run — it cannot round-trip through the project file — and the control says why (spec 095 FR-018).
                do ImGui.sameLine(0.0f, 8.0f)
                do ImGui.beginDisabled (not fileable)
                if ImGui.smallButton "Register" then
                    match tryRegisterContents state with
                    | Ok contents -> do commit shared &state (setContents name (Some contents) state.Scenarios)
                    | Error reason -> do Diagnostics.reportf "scenario registration refused: %s" reason
                do ImGui.endDisabled()
                if not fileable then
                    do ImGui.setItemTooltip "The cue is still running — stop play first"

                // Clear empties a registered scenario, so it is offered only when there is something to clear; the
                // affordance is drawn where it becomes usable, not hidden. The name is kept.
                do ImGui.sameLine(0.0f, 8.0f)
                do ImGui.beginDisabled (Option.isNone registered)
                if ImGui.smallButton "Clear" then
                    do commit shared &state (setContents name None state.Scenarios)
                do ImGui.endDisabled()

                // Fork adds the scenario's entities to the scene and forks its cue, as one undoable step (spec 078).
                do ImGui.sameLine(0.0f, 8.0f)
                do ImGui.beginDisabled (Option.isNone registered)
                if ImGui.smallButton "Fork" then
                    do fork shared &state name
                do ImGui.endDisabled()

                // Delete removes the name and any contents filed under it, so the row leaves the list.
                do ImGui.sameLine(0.0f, 8.0f)
                if ImGui.smallButton "Delete" then
                    do commit shared &state (remove name state.Scenarios)

                do ImGui.popId()

    do ImGui.endWindow()
