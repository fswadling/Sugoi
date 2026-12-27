module Outliner

// Left tree panel: a **Zones** section (the project's zones, add/select/delete) above
// the active zone's entities in collapsible sections — actors, props, waypoints, and
// triggers. Each entity row selects on click and carries inline Del/Dup buttons.

open System
open System.Collections.Generic
open Entity
open Command

let private entityRow (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (ref: EntityRef) : unit =
    if ImGui.button(name, ImGui.ImVec2(0.0f, 0.0f)) then
        state.Editor <- { state.Editor with Selection = Some ref; SelectedLayer = None }

    do ImGui.sameLine(0.0f, -1.0f)

    if ImGui.smallButton "Del" then
        Selection.deleteRef shared &state ref

    do ImGui.sameLine(0.0f, -1.0f)

    if ImGui.smallButton "Dup" then
        Selection.duplicateRef shared &state ref

/// One slot-map section: a row per live slot under its own pushed id, so the static row labels
/// (`Del`, `Dup`) stay unique without formatting an identifier per row.
let private slotRows
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (prefix: string)
    (slots: Span<SlotMap.Slot<'T>>)
    (nameOf: 'T -> string)
    (refOf: uint32 -> uint32 -> EntityRef) : unit =
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let ref = refOf (uint32 i) slot.Generation
            do ImGui.pushId (prefix + string i)
            entityRow shared &state (nameOf slot.Value) ref
            do ImGui.popId()

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let visible = ImGui.beginWindow("Outliner", System.IntPtr.Zero, 0)
    if visible then

        // ── Zones ──
        // The present zones, listed with the active one marked. A zone is named (spec 079), so adding is by typed
        // name — there is no closed vocabulary to choose from; a name already present is refused, because a zone's
        // name is its identity. Removing is refused for the active zone, which the author must switch away from first.
        if ImGui.collapsingHeader("Zones", 0) then
            for KeyValue (name, zone) in state.Zones do
                let marker = if name = state.ActiveZone then "* " else "  "
                // Aggregate environment status (spec 114 FR-015): `[+]` ready, `[~]` loading,
                // `[ ]` unloaded, `[x]` failed/incompatible.
                let residency =
                    match Zone.environmentStatus name zone with
                    | EnvironmentLayer.EnvironmentReady -> "[+]"
                    | EnvironmentLayer.EnvironmentLoading -> "[~]"
                    | EnvironmentLayer.EnvironmentUnloaded -> "[ ]"
                    | EnvironmentLayer.EnvironmentFailed _ -> "[x]"
                // A click always makes the zone the Inspector's subject, whether it switches or is already active; a
                // click that *changes* the zone is a step on the one history (spec 048).
                if ImGui.button(sprintf "%s%s%s##zone_%s" marker residency name name, ImGui.ImVec2(0.0f, 0.0f)) then
                    if name = state.ActiveZone then GameplayState.selectZone shared &state name
                    else Undo.commit shared &state (ZoneMove (state.ActiveZone, name))
                do ImGui.sameLine(0.0f, -1.0f)
                // The active zone cannot be made absent, so the control is refused rather than hidden.
                do ImGui.beginDisabled(name = state.ActiveZone)
                if ImGui.smallButton(sprintf "Del##delzone_%s" name) then
                    Undo.commit shared &state (ZoneDelete (state.ActiveZone, name, Zone.captureZone zone))
                do ImGui.endDisabled()

            do ImGui.text("")
            // Add a zone by name: a name that is not present is brought into existence by naming it (spec 079).
            let buffer = state.Editor.ZoneNameBuffer
            do ImGui.inputText("Name##addzone", buffer, unativeint buffer.Length, 0, System.IntPtr.Zero, System.IntPtr.Zero) |> ignore
            do ImGui.sameLine(0.0f, -1.0f)
            let newName = ImGui.bufferText buffer
            let canAdd = newName <> "" && not (state.Zones.ContainsKey newName)
            do ImGui.beginDisabled(not canAdd)
            if ImGui.smallButton("Add##addzone_btn") && canAdd then
                Undo.commit shared &state (ZoneAdd (state.ActiveZone, newName))
            do ImGui.endDisabled()
            do ImGui.text("")

        let zone = GameplayState.activeZone state

        if ImGui.collapsingHeader("Actors", 0) then
            if zone.Actors.Count = 0u then
                do ImGui.text("(none)")
            else
                slotRows shared &state "actor" zone.Actors.Slots (fun (a: Actor) -> a.State.Base.Name) actorRef

        if ImGui.collapsingHeader("Props", 0) then
            if zone.Props.Count = 0u then
                do ImGui.text("(none)")
            else
                slotRows shared &state "prop" zone.Props.Slots (fun (p: Prop) -> p.State.Base.Name) propRef

        if ImGui.collapsingHeader("Layers", 0) then
            if zone.LayerCount = 0 then
                do ImGui.text("(none)")
            else
                // Layers are tree nodes under the section, so each carries a same-line delete button and
                // its parts render as children. Removal is deferred past the loop so the layer list is not
                // mutated mid-iteration.
                let mutable pendingRemove : uint32 option = None
                do ImGui.indent(0.0f)
                for li in 0 .. zone.LayerCount - 1 do
                    let layer = zone.Layers.[li]
                    let stateText =
                        match layer.State with
                        | Active -> "Resident"
                        | Unloaded -> "Unloaded"
                        | Loading -> "Loading"
                        | Failed _ -> "Failed"
                        | Incompatible _ -> "Incompatible"
                    let selected = state.Editor.SelectedLayer = Some layer.Id
                    let label = sprintf "%sLayer: %s [%s] (%s)##layer_%d" (if selected then "* " else "") layer.Name stateText layer.AssetId layer.Id
                    let opened = ImGui.treeNodeEx(label, if selected then ImGui.treeNodeSelected else 0)

                    do ImGui.sameLine(0.0f, -1.0f)
                    do ImGui.beginDisabled(layer.Settings.Locked)
                    let visibilityLabel = if layer.Settings.Visible then "Hide" else "Show"
                    if ImGui.smallButton(sprintf "%s##visibilitylayer_%d" visibilityLabel layer.Id) then
                        do Selection.setLayerSettings shared &state layer.Id { layer.Settings with Visible = not layer.Settings.Visible }
                    do ImGui.sameLine(0.0f, -1.0f)
                    if ImGui.smallButton(sprintf "Del##dellayer_%d" layer.Id) then
                        pendingRemove <- Some layer.Id
                    do ImGui.endDisabled()

                    if opened then
                        do ImGui.pushId(sprintf "layerbody_%d" layer.Id)
                        if ImGui.button(sprintf "Select Layer##selectlayer_%d" layer.Id, ImGui.ImVec2(0.0f, 0.0f)) then
                            state.Editor <- { state.Editor with SelectedLayer = Some layer.Id; Selection = None; Drag = None }
                        if layer.Parts.Count = 0u then
                            do ImGui.text("(no parts)")
                        else
                            do ImGui.textUnformatted(sprintf "Parts (%d)" layer.Parts.Count)
                            slotRows shared &state "part" layer.Parts.Slots (fun (p: Prop) -> p.State.Base.Name) (partRef layer.PartEpoch)
                        do ImGui.popId()
                        do ImGui.treePop()
                do ImGui.unindent(0.0f)
                match pendingRemove with
                | Some layerId -> Selection.removeLayer shared &state layerId
                | None -> ()

        if ImGui.collapsingHeader("Triggers", 0) then
            let triggerRoom = zone.Triggers.Count < zone.Triggers.Capacity

            // One creation menu: every anchor is a row, so adding an anchor adds a row rather than a
            // button. Triggers have no chain or extend gesture, so the Inspector needs no new section.
            do ImGui.beginDisabled(not triggerRoom)
            if ImGui.button("Add Trigger", ImGui.ImVec2(0.0f, 0.0f)) then
                do ImGui.openPopup("##trigger_add", 0)
            do ImGui.endDisabled()

            if ImGui.beginPopup("##trigger_add", 0) then
                do ImGui.beginDisabled(not triggerRoom)
                for anchor in EditorState.spawnAnchors do
                    if ImGui.menuItem(EditorState.anchorName anchor, null, false, Spawning.anchorAvailable zone anchor) then
                        do Spawning.spawnTriggerAt &state anchor
                        do ImGui.closeCurrentPopup()
                do ImGui.endDisabled()
                do ImGui.endPopup()

            if zone.Triggers.Count = 0u then
                do ImGui.text("(none)")
            else
                slotRows shared &state "trigger" zone.Triggers.Slots (fun (t: Trigger) -> t.State.Base.Name) triggerRef

        if ImGui.collapsingHeader("Waypoints", 0) then
            let waypointRoom = zone.Waypoints.Count < zone.Waypoints.Capacity

            // One creation menu: every anchor is a row, so adding an anchor adds a row rather than a
            // button. Chain editing belongs to the selected waypoint and lives in the Inspector.
            do ImGui.beginDisabled(not waypointRoom)
            if ImGui.button("Add Waypoint", ImGui.ImVec2(0.0f, 0.0f)) then
                do ImGui.openPopup("##waypoint_add", 0)
            do ImGui.endDisabled()

            if ImGui.beginPopup("##waypoint_add", 0) then
                do ImGui.beginDisabled(not waypointRoom)
                for anchor in EditorState.spawnAnchors do
                    if ImGui.menuItem(EditorState.anchorName anchor, null, false, Spawning.anchorAvailable zone anchor) then
                        do Spawning.spawnWaypointAt &state anchor
                        do ImGui.closeCurrentPopup()
                do ImGui.endDisabled()
                do ImGui.endPopup()

            if zone.Waypoints.Count = 0u then
                do ImGui.text("(none)")
            else
                slotRows shared &state "waypoint" zone.Waypoints.Slots (fun (w: Waypoint) -> w.Base.Name) waypointRef

    do ImGui.endWindow()
