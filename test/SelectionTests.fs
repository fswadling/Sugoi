module SelectionTests

// `Selection.renameRef` through the real command/undo path on a headless gameplay
// state. A rename is a scene edit, so what matters is the one command it records and
// what undo does with it — plus the cases it must refuse (an empty name) or ignore
// (an unchanged name, a ref that no longer resolves).

open Xunit
open System
open System.Collections.Generic
open Prime
open System.Numerics
open Command
open Entity
open SlotMap
open TestSupport

// A device-free shared state: a rename touches no asset and no body, so empty tables
// and a bare physics world are enough.
let private sharedState () : SharedState.SharedState =
    headlessShared ()

let private gameplayState (zone: Zone.Zone) : GameplayState.GameplayState =
    stateWithZone zone

// ── Rename ──

[<Fact>]
let ``renaming records one Rename step and undo and redo swap the names`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    ignore (Selection.renameRef shared &state ref "entrance")

    Assert.Equal("entrance", (Zone.tryEntityAt zone ref).Value.Name)
    // Exactly one step, carrying both sides of the change.
    match state.Editor.Undo.Applied with
    | [ Rename (_, r, before, after) ] ->
        Assert.Equal<EntityRef>(ref, r)
        Assert.Equal("start", before)
        Assert.Equal("entrance", after)
    | other -> Assert.Fail(sprintf "expected exactly one Rename command, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal("start", (Zone.tryEntityAt zone ref).Value.Name)

    do Undo.redoHistory shared &state
    Assert.Equal("entrance", (Zone.tryEntityAt zone ref).Value.Name)

[<Fact>]
let ``consecutive renames are separate undo steps and leave the selection alone`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone
    // A different entity is selected while the two renames happen.
    let selected = Zone.spawnWaypoint zone (entity "other")
    state.Editor <- { state.Editor with Selection = Some selected }

    ignore (Selection.renameRef shared &state ref "one")
    ignore (Selection.renameRef shared &state ref "two")

    // Most recent first, and not folded into one another (only transforms merge).
    match state.Editor.Undo.Applied with
    | [ Rename (_, _, "one", "two"); Rename (_, _, "start", "one") ] -> ()
    | other -> Assert.Fail(sprintf "expected two separate Rename commands, got %A" other)
    Assert.Equal(Some selected, state.Editor.Selection)

[<Fact>]
let ``a rename trims the name it commits`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    ignore (Selection.renameRef shared &state ref "  entrance  ")

    Assert.Equal("entrance", (Zone.tryEntityAt zone ref).Value.Name)

// ── The commit decision (pure) ──

[<Fact>]
let ``a finished edit commits to the entity it was typed for, not the selection`` () =
    let typedFor : EntityRef = { Kind = EntityKind.Waypoint; Index = 3u; Generation = 1u; Epoch = 0u }

    // The selection may have moved on, but the text belongs to `typedFor`.
    match Selection.renameTarget (Some typedFor) true "entrance" with
    | Some (target, name) ->
        Assert.Equal<EntityRef>(typedFor, target)
        Assert.Equal("entrance", name)
    | None -> Assert.Fail("expected the finished edit to commit")

[<Fact>]
let ``an unfinished, ownerless, or empty edit commits nothing`` () =
    let owner : EntityRef = { Kind = EntityKind.Waypoint; Index = 3u; Generation = 1u; Epoch = 0u }

    // Still typing: the field has neither been submitted nor left.
    Assert.True(Option.isNone (Selection.renameTarget (Some owner) false "entrance"))
    // Nothing was being edited.
    Assert.True(Option.isNone (Selection.renameTarget None true "entrance"))
    // An empty or whitespace-only edit is not a name.
    Assert.True(Option.isNone (Selection.renameTarget (Some owner) true ""))
    Assert.True(Option.isNone (Selection.renameTarget (Some owner) true "   "))

[<Fact>]
let ``a committed name is trimmed`` () =
    let owner : EntityRef = { Kind = EntityKind.Waypoint; Index = 3u; Generation = 1u; Epoch = 0u }

    Assert.Equal(Some (owner, "entrance"), Selection.renameTarget (Some owner) true "  entrance  ")

// ── Refusals and no-ops ──

[<Fact>]
let ``an empty or whitespace-only name is refused`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    for name in [ ""; "   "; "\t" ] do
        match Selection.renameRef shared &state ref name with
        | Error message -> Assert.Contains("the name is empty", message)
        | Ok _ -> Assert.Fail (sprintf "expected a blank rename %A to fail" name)

    Assert.Equal("start", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Empty(state.Editor.Undo.Applied)

[<Fact>]
let ``renaming to the name the entity already has records nothing`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    match Selection.renameRef shared &state ref "start" with
    | Ok false -> ()
    | other -> Assert.Fail (sprintf "expected unchanged rename to be Ok false, got %A" other)

    Assert.Equal("start", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Empty(state.Editor.Undo.Applied)

[<Fact>]
let ``renaming a ref that no longer resolves changes and records nothing`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    Zone.removeWaypoint zone ref

    match Selection.renameRef shared &state ref "ghost" with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected rename of a dead ref to fail"

    // Nothing is resurrected, nothing is created, and no step is recorded.
    Assert.True(Option.isNone (Zone.tryEntityAt zone ref))
    Assert.Equal(0u, zone.Waypoints.Count)
    Assert.Empty(state.Editor.Undo.Applied)

// ── Chain links ──

[<Fact>]
let ``linking pushes one Link step carrying both sides, and undo restores the previous`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let c = Zone.spawnWaypoint zone (entity "c")
    let mutable state = gameplayState zone

    Selection.linkRef shared &state a (Some b)

    Assert.Equal(Some b, Zone.waypointNext zone a)
    match state.Editor.Undo.Applied with
    | [ Link (_, r, None, Some after) ] ->
        Assert.Equal<EntityRef>(a, r)
        Assert.Equal<EntityRef>(b, after)
    | other -> Assert.Fail(sprintf "expected exactly one Link command, got %A" other)

    // Retargeting carries the previous next, so undo restores b rather than nothing.
    Selection.linkRef shared &state a (Some c)
    Assert.Equal(Some c, Zone.waypointNext zone a)

    do Undo.undoHistory shared &state
    Assert.Equal(Some b, Zone.waypointNext zone a)

[<Fact>]
let ``unlinking is one step and linking to the current next records nothing`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let mutable state = gameplayState zone

    Selection.linkRef shared &state a (Some b)
    // Already pointing there: no second step.
    Selection.linkRef shared &state a (Some b)
    Assert.Equal(1, state.Editor.Undo.Applied.Length)

    Selection.linkRef shared &state a None
    Assert.True(Option.isNone (Zone.waypointNext zone a))
    Assert.Equal(2, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``deleting a mid-chain waypoint and undoing restores the whole chain`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let c = Zone.spawnWaypoint zone (entity "c")
    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some c)
    let mutable state = gameplayState zone

    Selection.deleteRef shared &state b

    // The chain stops where the deleted waypoint was.
    Assert.Equal(2u, zone.Waypoints.Count)
    Assert.True(Option.isNone (Zone.waypointNext zone a))

    do Undo.undoHistory shared &state

    // Both links resolve again: the restored waypoint re-occupied its slot with the
    // generation the links recorded, and its own link came back with the record the
    // delete carried.
    Assert.True(Zone.isAlive zone b)
    Assert.Equal(Some b, Zone.waypointNext zone a)
    Assert.Equal(Some c, Zone.waypointNext zone b)

// ── Recorded state through the editor paths ──

[<Fact>]
let ``deleting a waypoint and undoing restores every authored field`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let moved = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    let ref = Zone.spawnWaypoint zone { entity "start" with Transform = moved }
    let next = Zone.spawnWaypoint zone (entity "next")
    do Zone.setWaypointNext zone ref (Some next)
    let mutable state = gameplayState zone

    Selection.deleteRef shared &state ref
    Assert.False(Zone.isAlive zone ref)

    do Undo.undoHistory shared &state

    // Name, transform, and the link are all back; none of them was reset to a default.
    let restored = (Zone.tryEntityAt zone ref).Value
    Assert.Equal("start", restored.Name)
    Assert.Equal(moved, restored.Transform)
    Assert.Equal(Some next, Zone.waypointNext zone ref)

[<Fact>]
let ``deleting a trigger and undoing restores its shape but not its runtime flag`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnTrigger zone (entity "area")
    let payload = Zone.captureTrigger zone ref
    do Zone.setTrigger zone ref
        { payload with
            Radius = 3.0f
            Height = 4.0f
            Prompt = "Open"
            Cues = { Enter = Cue.Wait 1.0; Exit = Cue.Print "exit"; Interact = Cue.Wait 2.0 } }
    // The flag is the trigger system's; nothing authors it through a command.
    let slot = &zone.Triggers.Get(handleOf ref)
    slot.Triggered <- true
    let mutable state = gameplayState zone

    Selection.deleteRef shared &state ref

    do Undo.undoHistory shared &state

    let restored = (Zone.tryTriggerAt zone ref).Value
    Assert.Equal(3.0f, restored.State.Radius)
    Assert.Equal(4.0f, restored.State.Height)
    Assert.Equal("Open", restored.State.Prompt)
    Assert.True(isTriggerInteractable restored.State.Cues)
    Assert.Equal("Wait 1", describe restored.State.Cues.Enter)
    Assert.Equal("Print(exit)", describe restored.State.Cues.Exit)
    Assert.Equal("Wait 2", describe restored.State.Cues.Interact)
    // Runtime state is the trigger system's to recompute.
    Assert.False(restored.Triggered)

[<Fact>]
let ``repeating delete, undo, and redo leaves the entity identical`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let ref = Zone.spawnWaypoint zone (entity "start")
    let mutable state = gameplayState zone

    for _ in 1 .. 50 do
        Selection.deleteRef shared &state ref
        Assert.False(Zone.isAlive zone ref)
        do Undo.undoHistory shared &state
        do Undo.redoHistory shared &state
        do Undo.undoHistory shared &state

    // Fifty cycles leave exactly the entity the first one did, with no drift.
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal("start", (Zone.tryEntityAt zone ref).Value.Name)
    Assert.Equal(1u, zone.Waypoints.Count)

[<Fact>]
let ``the collider overlay is recorded with the actor and is not an undo step`` () =
    let zone = TestSupport.newZone ()
    // Added straight to the slot map: an actor's renderer needs a GPU device both to build
    // and to release, so this test stops at what a delete records. Undoing an actor delete
    // is covered by the interactive walk in the quickstart.
    let handle = zone.Actors.Add(actor "hero")
    let ref = actorRef handle.Index handle.Generation
    let mutable state = gameplayState zone

    do Zone.setShowCollider zone ref true

    // The overlay is a visualisation preference rather than a scene edit, so toggling it
    // records nothing.
    Assert.Empty(state.Editor.Undo.Applied)

    // The overlay is part of the record a delete carries, which is what makes it
    // round-trip. The shared payload this feature removes held only the base entity, so
    // undoing a delete silently turned the overlay off.
    Assert.True((Zone.captureActor zone ref).ShowCollider)

// ── Undo granularity ──

[<Fact>]
let ``consecutive transforms on one ref merge into a single step`` () =
    let shared = sharedState ()
    let zone = TestSupport.newZone ()
    let a = Zone.spawnWaypoint zone (entity "a")
    let b = Zone.spawnWaypoint zone (entity "b")
    let mutable state = gameplayState zone

    let first = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    let second = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }

    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo (Command.Transform (GameplayState.startZone, a, transformIdentity, first)) }
    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo (Command.Transform (GameplayState.startZone, a, first, second)) }

    // One step spanning the whole gesture, from its first transform to its last.
    match state.Editor.Undo.Applied with
    | [ Transform (_, r, before, after) ] ->
        Assert.Equal<EntityRef>(a, r)
        Assert.Equal(transformIdentity, before)
        Assert.Equal(second, after)
    | other -> Assert.Fail(sprintf "expected one merged Transform, got %A" other)

    // Another ref's transform is a step of its own.
    state.Editor <- { state.Editor with Undo = UndoStack.push state.Editor.Undo (Command.Transform (GameplayState.startZone, b, transformIdentity, first)) }
    Assert.Equal(2, state.Editor.Undo.Applied.Length)

// ── Player designation (spec 045) ──

// An actor added straight to the slot map: a designation holds only a handle, so nothing here needs the
// renderer a spawn would build (the collider-overlay test above stops at the same line).
let private playerZone () : Zone.Zone * EntityRef * EntityRef =
    let add (name: string) (zone: Zone.Zone) =
        zone.Actors.Add(actor name)
    let zone = TestSupport.newZone ()
    let hero = add "hero" zone
    let rival = add "rival" zone
    (zone, actorRef hero.Index hero.Generation, actorRef rival.Index rival.Generation)

[<Fact>]
let ``setting the player records one SetPlayer step and undo puts the previous designation back`` () =
    let (zone, hero, rival) = playerZone ()
    let shared = sharedState ()
    let mutable state = gameplayState zone

    Selection.setPlayer shared &state hero
    match state.Editor.Undo.Applied with
    | [ SetPlayer (_, ValueNone, ValueSome designated) ] -> Assert.Equal(hero.Index, designated.Index)
    | other -> Assert.Fail(sprintf "expected exactly one SetPlayer command, got %A" other)

    // Re-designating carries the previous actor, so the first undo is the *previous actor*, not no player.
    Selection.setPlayer shared &state rival
    do Undo.undoHistory shared &state
    Assert.Equal(hero.Index, zone.Player.Value.Index)

    do Undo.undoHistory shared &state
    Assert.True(ValueOption.isNone zone.Player)

[<Fact>]
let ``binding the actor who is already the player records nothing`` () =
    let (zone, hero, _) = playerZone ()
    let shared = sharedState ()
    let mutable state = gameplayState zone

    Selection.setPlayer shared &state hero
    Selection.setPlayer shared &state hero

    // One step for the two clicks, and the state did not move (FR-004).
    Assert.Equal(1, state.Editor.Undo.Applied.Length)
    Assert.Equal(hero.Index, zone.Player.Value.Index)

// ── Commands carry the zone they act on (spec 077) ──

[<Fact>]
let ``transforms merge only within one place`` () =
    // US3. An `EntityRef` index is per-zone, so the same index in two places must not merge into one step.
    let a = actorRef 0u 0u
    let t1 = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }
    let t2 = { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }

    let mutable stack = UndoStack.create ()
    stack <- UndoStack.push stack (Command.Transform (GameplayState.startZone, a, transformIdentity, t1))
    stack <- UndoStack.push stack (Command.Transform (GameplayState.startZone, a, t1, t2))
    Assert.Equal(1, stack.Applied.Length)   // same place and ref: one step

    stack <- UndoStack.push stack (Command.Transform ("Island", a, transformIdentity, t1))
    Assert.Equal(2, stack.Applied.Length)   // a different place: a step of its own

// ── Layer gates, conversion, placement, reset and stale selections (spec 114) ──

let private glassRig () : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * uint32 =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "glass" [| blendSub |] [| environmentPart "pane" 0 1 |]
    let assets = managerWith [] [] [ "glass", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let layerId = installLinked zone state.Physics assets "glass" "glass"
    shared, state, zone, layerId

let private ambiguousGlassRig () : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * uint32 =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset =
        residentAsset "glass" [| blendSub |] [| environmentPart "window" 0 1; environmentPart "window" 0 1 |]
    let assets = managerWith [] [] [ "glass", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let layerId = installLinked zone state.Physics assets "glass" "glass"
    shared, state, zone, layerId

let private roomRig () : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * uint32 * EntityRef =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let layerId = installLinked zone state.Physics assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    shared, state, zone, layerId, partRef layer.PartEpoch 0u 0u

[<Fact>]
let ``linked layers refuse part delete duplicate rename and transforms while make editable unlocks them`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    state.Editor <- { state.Editor with Selection = Some reference }

    // Linked: every part edit is refused with a reason and leaves the selection/parts alone.
    match Selection.renameRef shared &state reference "nope" with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected a linked part rename to be refused"
    Selection.deleteRef shared &state reference
    Selection.duplicateRef shared &state reference
    Assert.Equal("wall", (Zone.tryEntityAt zone reference).Value.Name)
    Assert.True(Zone.isAlive zone reference)
    Assert.Equal(1u, (Zone.tryLayer zone layerId).Value.Parts.Count)
    Assert.Equal(Some reference, state.Editor.Selection)
    Assert.Contains("linked", Diagnostics.lastMessage())
    Assert.False(Selection.partEditAllowed zone reference)

    // Make Editable records one step; undo restores linkage and redo makes it editable again.
    Selection.makeLayerEditable shared &state layerId
    Assert.Equal(Editable, (Zone.tryLayer zone layerId).Value.Link)
    do Undo.undoHistory shared &state
    Assert.Equal(Linked, (Zone.tryLayer zone layerId).Value.Link)
    do Undo.redoHistory shared &state
    Assert.Equal(Editable, (Zone.tryLayer zone layerId).Value.Link)
    ignore (Selection.renameRef shared &state reference "renamed")
    Assert.Equal("renamed", (Zone.tryEntityAt zone reference).Value.Name)

[<Fact>]
let ``invalid layer placement is refused without recording a step or moving the layer`` () =
    do Diagnostics.clear ()
    let shared, initial, _zone, layerId, _reference = roomRig ()
    let mutable state = initial
    let before = (Zone.tryLayer (GameplayState.activeZone state) layerId).Value.Placement
    let depth = state.Editor.Undo.Applied.Length

    Selection.setLayerPlacement shared &state layerId { transformIdentity with Scale = Vector3(1.0f, 2.0f, 1.0f) }
    Assert.Equal(before, (Zone.tryLayer (GameplayState.activeZone state) layerId).Value.Placement)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("uniform", Diagnostics.lastMessage())

[<Fact>]
let ``selections clear on layer selection and stale part or layer selections drop after removal undo and reset`` () =
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    let loadedResidency = shared.Assets.Environments.["room"].Residency
    do Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let reference = partRef layer.PartEpoch 0u 0u

    // Selecting a layer clears the entity selection.
    state.Editor <- { state.Editor with Selection = Some reference }
    Selection.selectLayer &state layerId
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)

    // Removing a layer drops both stale selections; undo restores the layer but not the selection.
    state.Editor <- { state.Editor with Selection = Some reference }
    Selection.removeLayer shared &state layerId
    Assert.True(state.Editor.Selection.IsNone)
    Assert.True(state.Editor.SelectedLayer.IsNone)
    do Undo.undoHistory shared &state
    Assert.Equal(1, zone.LayerCount)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.True(state.Editor.SelectedLayer.IsNone)
    // The removed source was released (no other zone referenced it); a later load brings it back.
    shared.Assets.Environments.["room"].Residency <- loadedResidency
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets

    // Reset keeps the layer subject selected but drops a stale part selection.
    Assert.Equal(Editable, (Zone.tryLayer zone layerId).Value.Link)
    Selection.selectLayer &state layerId
    Selection.resetLayer shared &state layerId
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)
    let reset = (Zone.tryLayer zone layerId).Value
    Assert.NotEqual(layer.PartEpoch, reset.PartEpoch)
    Assert.False(Zone.isAlive zone reference)
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = None }
    Selection.resetLayer shared &state layerId
    Assert.True(state.Editor.Selection.IsNone)

    // Undo/redo of the reset run the stale-selection drop too.
    state.Editor <- { state.Editor with Selection = Some reference }
    do Undo.undoHistory shared &state
    Assert.True(state.Editor.Selection.IsNone)
    do Undo.redoHistory shared &state
    Assert.True(state.Editor.Selection.IsNone)

[<Fact>]
let ``reset to source is refused for a linked layer or a non-resident source with no command recorded`` () =
    do Diagnostics.clear ()
    let shared, initial, _zone, layerId, _reference = roomRig ()
    let mutable state = initial
    let depth = state.Editor.Undo.Applied.Length
    Selection.resetLayer shared &state layerId
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("linked", Diagnostics.lastMessage())

    // An editable layer whose source is not resident is refused as well.
    let zone2 = TestSupport.newZone ()
    let mutable state2 = gameplayState zone2
    let layer = Zone.createLayer zone2 "missing-asset" "edited"
    let parts = SlotMap<Prop>(4u)
    let editable = { layer with Link = Editable; Parts = parts }
    do Zone.installLayerNamed GameplayState.startZone zone2 state2.Physics (headlessShared ()).Assets editable
    Assert.Contains("unknown environment asset", Diagnostics.lastMessage())
    let depth2 = state2.Editor.Undo.Applied.Length
    Selection.resetLayer shared &state2 editable.Id
    Assert.Equal(depth2, state2.Editor.Undo.Applied.Length)
    Assert.Contains("not resident", Diagnostics.lastMessage())

// ── Refused gizmo/nudge gestures (spec 114 FR-004/FR-007, contracts/editor) ──

let private gestureInput (held: Input.KeyMask) : Input.Input =
    { MouseX = 0.0f
      MouseY = 0.0f
      MouseDX = 0.0f
      MouseDY = 0.0f
      LeftDown = false
      LeftPressed = false
      LeftReleased = false
      RightDown = false
      Held = held
      Pressed = Input.KeyMask.zero }

let private frameWith (input: Input.Input) : Screen.Frame =
    { Dt = 1.0f / 60.0f; WindowW = 800.0f; WindowH = 600.0f; Input = input }

let private refusalHistory (reference: EntityRef) : UndoStack =
    { Applied = [ Command.Rename (GameplayState.startZone, reference, "wall", "kept") ]
      Redo = [ Command.Rename (GameplayState.startZone, reference, "old", "wall") ] }

let private checkRefusedGesture (shared: SharedState.SharedState) (zone: Zone.Zone) (reference: EntityRef) (state: byref<GameplayState.GameplayState>) : unit =
    let before = (Zone.tryEntityAt zone reference).Value.Transform
    let history = refusalHistory reference
    state.Editor <- { state.Editor with Selection = Some reference; Undo = history; NudgeBefore = None; Drag = None; Tool = EditorState.Move; Snap = false }
    do Diagnostics.clear ()
    let held = Input.Key.mask Input.Key.LeftShift ||| Input.Key.mask Input.Key.W
    for _ in 1 .. 5 do Editor.updateNudge state.Physics (gestureInput held) &state
    Editor.updateNudge state.Physics (gestureInput Input.KeyMask.zero) &state
    Assert.Equal(before, (Zone.tryEntityAt zone reference).Value.Transform)
    Assert.Equal(history.Applied.Length, state.Editor.Undo.Applied.Length)
    Assert.Equal(history.Redo.Length, state.Editor.Undo.Redo.Length)
    Assert.Equal(0, Diagnostics.errorCount ())

    state.Editor <- { state.Editor with Selection = Some reference; Undo = history; Drag = Some { Axis = EditorState.YAxis; Start = before; Grab = Vector3.Zero }; NudgeBefore = None }
    do Diagnostics.clear ()
    let down = gestureInput Input.KeyMask.zero
    do Editor.update shared (frameWith { down with LeftDown = true }) &state |> ignore
    do Editor.update shared (frameWith { down with LeftReleased = true }) &state |> ignore
    Assert.Equal(before, (Zone.tryEntityAt zone reference).Value.Transform)
    Assert.Equal(history.Applied.Length, state.Editor.Undo.Applied.Length)
    Assert.Equal(history.Redo.Length, state.Editor.Undo.Redo.Length)
    Assert.Equal(0, Diagnostics.errorCount ())

[<Fact>]
let ``refused drag and nudge on a linked part leave transform undo history and redo untouched`` () =
    let shared, initial, zone, _layerId, reference = roomRig ()
    let mutable state = initial
    // A no-op rename (the Inspector re-seeds the field every frame) must not report a refusal.
    do Diagnostics.clear ()
    ignore (Selection.renameRef shared &state reference "wall")
    Assert.Equal(0, Diagnostics.errorCount ())
    checkRefusedGesture shared zone reference &state

    // A permitted nudge still moves the part and records one Transform step.
    let shared3, initial3, zone3, layerId3, _ = roomRig ()
    let mutable state3 = initial3
    do Zone.setLayerLink zone3 state3.Physics layerId3 Editable
    let editable3 = (Zone.tryLayer zone3 layerId3).Value
    let reference3 = partRef editable3.PartEpoch 0u 0u
    state3.Editor <- { state3.Editor with Selection = Some reference3; Tool = EditorState.Move; Snap = false }
    let before3 = (Zone.tryEntityAt zone3 reference3).Value.Transform
    let held = Input.Key.mask Input.Key.LeftShift ||| Input.Key.mask Input.Key.W
    Editor.updateNudge state3.Physics (gestureInput held) &state3
    Editor.updateNudge state3.Physics (gestureInput Input.KeyMask.zero) &state3
    Assert.NotEqual(before3, (Zone.tryEntityAt zone3 reference3).Value.Transform)
    Assert.Equal(1, state3.Editor.Undo.Applied.Length)

// ── Layer removal undo restores the original order (spec 114 FR-007/FR-008) ──

let private layerNames (zone: Zone.Zone) : string list =
    [ for i in 0 .. zone.LayerCount - 1 -> zone.Layers.[i].Name ]

let private layerSignatures (zone: Zone.Zone) =
    [ for i in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[i]
        let parts = ResizeArray<string * Transform>()
        layer.Parts.IteriAlive (fun _ _ p -> parts.Add(p.State.Base.Name, p.State.Base.Transform))
        yield layer.Id, layer.Name, layer.PartEpoch, layer.Placement, layer.Settings, layer.Link, List.ofSeq parts ]

[<Theory>]
[<InlineData(0)>]
[<InlineData(1)>]
[<InlineData(2)>]
let ``undoing layer removal restores its original index through undo redo and reopen`` (removedIndex: int) =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let specs =
        [ "A", { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f) }, { TestSupport.testLayerSettings with Visible = false }
          "B", { transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }, { TestSupport.testLayerSettings with Collision = false }
          "C", { transformIdentity with Position = Vector3(3.0f, 0.0f, 0.0f) }, TestSupport.testLayerSettings ]
    let layers =
        [ for (name, placement, settings) in specs do
            let layer = Zone.createLayer zone "room" name
            yield { layer with Placement = placement; Settings = settings } ]
    for (index, layer) in List.indexed layers do
        GameplayState.addLayer shared &state GameplayState.startZone layer
        do Zone.setLayerLink zone state.Physics layer.Id Editable
        let installed = (Zone.tryLayer zone layer.Id).Value
        let partReference = partRef installed.PartEpoch 0u 0u
        do Zone.setName zone partReference ("part-" + layer.Name)
        do Zone.setTransform zone state.Physics partReference { transformIdentity with Position = Vector3(0.0f, float32 (index + 1), 0.0f) }
    let before = layerSignatures zone
    let removed = layers.[removedIndex]
    let remaining = [ for layer in layers do if layer.Id <> removed.Id then yield layer ]

    Selection.removeLayer shared &state removed.Id
    Assert.Equal<string list>([ for layer in remaining -> layer.Name ], layerNames zone)
    Assert.True((Zone.tryLayer zone removed.Id).IsNone)

    // Undo restores the layer at its original position, with identity/settings/authored parts intact.
    do Undo.undoHistory shared &state
    Assert.Equal<string list>([ "A"; "B"; "C" ], layerNames zone)
    if before <> layerSignatures zone then Assert.Fail "undo must restore layer identities, settings and parts at the original order"

    // Redo removes it again; a second undo restores the same order and values.
    do Undo.redoHistory shared &state
    Assert.Equal<string list>([ for layer in remaining -> layer.Name ], layerNames zone)
    Assert.True((Zone.tryLayer zone removed.Id).IsNone)
    do Undo.undoHistory shared &state
    if before <> layerSignatures zone then Assert.Fail "second undo must restore the same order and values"

    // Saving and reopening preserves the restored order and layer data.
    let contents : ScenarioRegistry.ScenarioContents =
        { Zones = Map.ofList [ GameplayState.startZone, ScenarioZone.capture zone ]; Cue = Cue.Fin }
    let text = Project.encodeContents contents
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        let staging = (Map.find GameplayState.startZone reloaded.Zones).Staging
        Assert.Equal<string list>([ "A"; "B"; "C" ], [ for layer in staging.Layers -> layer.Name ])
        let templates = List.ofArray staging.Layers
        for (template, (_, name, _, placement, settings, link, partStates)) in List.zip templates before do
            Assert.Equal(name, template.Name)
            Assert.Equal(placement, template.Placement)
            Assert.Equal(settings, template.Settings)
            Assert.Equal(link, template.Link)
            if partStates <> [ for part in template.Parts -> part.Base.Name, part.Base.Transform ] then
                Assert.Fail "saved layer parts must match the restored arrangement"

[<Fact>]
let ``a Loaded toggle records one step and undo and redo restore it`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, _reference = roomRig ()
    let mutable state = initial
    let depth = state.Editor.Undo.Applied.Length

    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    Assert.Equal(Manual false, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    do Undo.undoHistory shared &state
    Assert.Equal(Manual true, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layerId).Value.State)
    do Undo.redoHistory shared &state
    Assert.Equal(Manual false, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)

[<Fact>]
let ``part selection drops and part edits are refused when a layer becomes unloaded`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some layerId }
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    Assert.Equal(Manual false, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)

    Assert.False(Selection.partEditAllowedQuiet zone reference)
    match Selection.renameRef shared &state reference "nope" with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected an unloaded part rename to be refused"
    Assert.Contains("unloaded", Diagnostics.lastMessage ())
    Assert.Equal("wall", (Zone.tryEntityAt zone reference).Value.Name)
    Selection.deleteRef shared &state reference
    Assert.Contains("unloaded", Diagnostics.lastMessage ())
    Assert.True(Zone.isAlive zone reference)
    Selection.duplicateRef shared &state reference
    Assert.Contains("unloaded", Diagnostics.lastMessage ())
    Assert.Equal(1u, (Zone.tryLayer zone layerId).Value.Parts.Count)

    do Undo.undoHistory shared &state
    Assert.Equal(Manual true, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some layerId }
    do Undo.redoHistory shared &state
    Assert.Equal(Manual false, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)

    do Undo.undoHistory shared &state
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    Selection.setLayerSettings shared &state layerId TestSupport.testLayerSettings
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some layerId }
    do Undo.undoHistory shared &state
    Assert.Equal(Manual false, (Zone.tryLayer zone layerId).Value.Settings.Streaming)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)

[<Fact>]
let ``layer-level edits on an unloaded layer commit`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, _reference = roomRig ()
    let mutable state = initial
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)

    Selection.renameLayer shared &state layerId "parked"
    Selection.setLayerPlacement shared &state layerId { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    let settings = { TestSupport.testLayerSettings with Streaming = Manual false; Visible = false; Collision = false }
    Selection.setLayerSettings shared &state layerId settings
    let stored = (Zone.tryLayer zone layerId).Value
    Assert.Equal("parked", stored.Name)
    Assert.Equal({ transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }, stored.Placement)
    Assert.Equal(settings, stored.Settings)

// ── Streaming mode switching and proximity validation (spec 118 US1) ──

[<Fact>]
let ``switching streaming modes commits one step with destination defaults and undo restores the payload`` () =
    let shared, initial, zone, layerId, _reference = roomRig ()
    let mutable state = initial
    let settingsOf () = (Zone.tryLayer zone layerId).Value.Settings
    let assertNoStep block =
        let depth = state.Editor.Undo.Applied.Length
        block ()
        Assert.Equal(depth, state.Editor.Undo.Applied.Length)

    // Manual -> Proximity carries the deterministic default thresholds and increments the step count once.
    let depth0 = state.Editor.Undo.Applied.Length
    Selection.setLayerSettings shared &state layerId { settingsOf () with Streaming = Proximity defaultLayerProximity }
    Assert.Equal(depth0 + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(Proximity defaultLayerProximity, (settingsOf ()).Streaming)
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)

    // Proximity -> Manual defaults to Manual true, never sampled from runtime residency.
    Selection.setLayerSettings shared &state layerId { settingsOf () with Streaming = Manual true }
    Assert.Equal(Manual true, (settingsOf ()).Streaming)

    // Back to Manual resets to the deterministic default even after a custom proximity payload.
    let custom = { LoadDistance = 3.0f; UnloadDistance = 6.0f; DwellSeconds = 0.5f }
    Selection.setLayerSettings shared &state layerId { settingsOf () with Streaming = Proximity custom }
    Selection.setLayerSettings shared &state layerId { settingsOf () with Streaming = Manual true }
    Assert.Equal(Manual true, (settingsOf ()).Streaming)

    // Undo restores the previous custom proximity payload exactly; redo restores Manual true.
    do Undo.undoHistory shared &state
    Assert.Equal(Proximity custom, (settingsOf ()).Streaming)
    do Undo.redoHistory shared &state
    Assert.Equal(Manual true, (settingsOf ()).Streaming)

    // A no-op mode assignment (same settings) records nothing.
    assertNoStep (fun () -> Selection.setLayerSettings shared &state layerId (settingsOf ()))

[<Fact>]
let ``invalid proximity settings are refused with a diagnostic and leave state and history unchanged`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, _reference = roomRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    let before = (Zone.tryLayer zone layerId).Value.Settings
    let depth = state.Editor.Undo.Applied.Length
    let invalid =
        [ { defaultLayerProximity with LoadDistance = -1.0f }
          { defaultLayerProximity with UnloadDistance = -1.0f }
          { defaultLayerProximity with DwellSeconds = -1.0f }
          { defaultLayerProximity with LoadDistance = Single.NaN }
          { defaultLayerProximity with LoadDistance = 12.0f; UnloadDistance = 8.0f } ]
    for proximity in invalid do
        Selection.setLayerSettings shared &state layerId { before with Streaming = Proximity proximity }
        Assert.Equal(before, (Zone.tryLayer zone layerId).Value.Settings)
        Assert.Equal(depth, state.Editor.Undo.Applied.Length)
        Assert.False(String.IsNullOrEmpty(Diagnostics.lastMessage ()))

[<Fact>]
let ``proximity-unwanted layers refuse part edits and drop part selection while keeping the layer selected`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some layerId }
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Proximity { LoadDistance = 1.0f; UnloadDistance = 2.0f; DwellSeconds = 0.0f } }
    let layer = (Zone.tryLayer zone layerId).Value
    zone.Layers.[0] <- { layer with Wanted = false }
    Selection.dropStaleSelections &state
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)
    Assert.False(Selection.partEditAllowedQuiet zone reference)
    match Selection.renameRef shared &state reference "nope" with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected an unwanted part rename to be refused"
    Assert.Contains("unloaded", Diagnostics.lastMessage ())
    Assert.Equal("wall", (Zone.tryEntityAt zone reference).Value.Name)
    // Layer-level edits still commit while the layer is not wanted.
    Selection.renameLayer shared &state layerId "parked"
    Assert.Equal("parked", (Zone.tryLayer zone layerId).Value.Name)

[<Fact>]
let ``editable proximity layer allows part edits while wanted and editing toggle preserves streaming state`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    state.Editing <- true
    Selection.makeLayerEditable shared &state layerId
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Proximity { LoadDistance = 1.0f; UnloadDistance = 2.0f; DwellSeconds = 0.0f } }
    let handle = zone.Actors.Add(actor "player")
    let playerRef = actorRef handle.Index handle.Generation
    do Zone.setTransform zone state.Physics playerRef { transformIdentity with Position = Vector3(100.0f, 0.0f, 0.0f) }
    zone.Player <- ValueSome handle

    // Editing mode does not force Proximity layers wanted: a far player leaves it unloaded and read-only.
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer zone layerId).Value.Wanted)
    match Selection.renameRef shared &state reference "nope" with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected an unwanted proximity part rename to be refused"
    Assert.Contains("unloaded", Diagnostics.lastMessage ())
    Assert.Equal("wall", (Zone.tryEntityAt zone reference).Value.Name)

    // A player in range makes it wanted, unlocking part edits even while editing.
    do Zone.setTransform zone state.Physics playerRef { transformIdentity with Position = Vector3(0.5f, 0.5f, 0.5f) }
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)
    Assert.True(Selection.partEditAllowedQuiet zone reference)
    ignore (Selection.renameRef shared &state reference "renamed")
    Assert.Equal("renamed", (Zone.tryEntityAt zone reference).Value.Name)

    // Switching play/edit with the player in range leaves it wanted.
    state.Editing <- false
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)
    state.Editing <- true
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)
    Selection.deleteRef shared &state reference
    Assert.False(Zone.isAlive zone reference)
    Assert.Equal(0u, (Zone.tryLayer zone layerId).Value.Parts.Count)

[<Fact>]
let ``streaming unload drops a selected part while keeping the layer selected`` () =
    let shared, initial, zone, layerId, reference = roomRig ()
    let mutable state = initial
    state.Editing <- false
    Selection.makeLayerEditable shared &state layerId
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Proximity { LoadDistance = 1.0f; UnloadDistance = 2.0f; DwellSeconds = 0.0f } }
    let handle = zone.Actors.Add(actor "player")
    let playerRef = actorRef handle.Index handle.Generation
    do Zone.setTransform zone state.Physics playerRef { transformIdentity with Position = Vector3(0.5f, 0.5f, 0.5f) }
    zone.Player <- ValueSome handle
    state.Editor <- { state.Editor with Selection = Some reference; SelectedLayer = Some layerId }

    // In range the part stays wanted and selected.
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.True((Zone.tryLayer zone layerId).Value.Wanted)
    Assert.Equal(Some reference, state.Editor.Selection)

    // Leaving the region clears wanted on the streaming update and drops the stale part selection.
    do Zone.setTransform zone state.Physics playerRef { transformIdentity with Position = Vector3(100.0f, 0.0f, 0.0f) }
    do GameplayState.updateLayerStreaming shared &state 0.1f
    Assert.False((Zone.tryLayer zone layerId).Value.Wanted)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Equal(Some layerId, state.Editor.SelectedLayer)

[<Fact>]
let ``resetLayer preserves proximity mode and payload`` () =
    let shared, initial, zone, layerId, _reference = roomRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    let custom = { LoadDistance = 3.0f; UnloadDistance = 5.0f; DwellSeconds = 1.5f }
    Selection.setLayerSettings shared &state layerId { TestSupport.testLayerSettings with Streaming = Proximity custom }
    let handle = zone.Actors.Add(actor "player")
    let playerRef = actorRef handle.Index handle.Generation
    do Zone.setTransform zone state.Physics playerRef { transformIdentity with Position = Vector3(0.5f, 0.5f, 0.5f) }
    zone.Player <- ValueSome handle
    let before = (Zone.tryLayer zone layerId).Value

    Selection.resetLayer shared &state layerId
    let reset = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Proximity custom, reset.Settings.Streaming)
    Assert.Equal(before.Settings, reset.Settings)
    Assert.Equal(before.Placement, reset.Placement)
    Assert.NotEqual(before.PartEpoch, reset.PartEpoch)
    Assert.True reset.Wanted
    Assert.Equal(LayerState.Active, reset.State)

    // Undo and redo both carry the Proximity payload through the reset.
    do Undo.undoHistory shared &state
    let undone = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Proximity custom, undone.Settings.Streaming)
    Assert.Equal(before.PartEpoch, undone.PartEpoch)
    do Undo.redoHistory shared &state
    let redone = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Proximity custom, redone.Settings.Streaming)
    Assert.Equal(reset.PartEpoch, redone.PartEpoch)

// ── Part surface assignment authoring (spec 123) ──

let private fadeAssignments (inside: Vector3) : Surface.Assignments =
    { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass"))
      Slots = [||] }

let private assignedWhole (layer: EnvironmentLayer) : Surface.PartSurface option =
    layer.Settings.PartSurfaces
    |> Array.tryFind (Surface.samePartKey "pane" 0 1)

[<Fact>]
let ``assigning a fading window part commits one step and clearing removes it in one step`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let depth = state.Editor.Undo.Applied.Length
    let inside = Vector3(0.0f, 0.0f, -1.0f)

    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments inside)
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(1, layer.Settings.PartSurfaces.Length)
    let entry = layer.Settings.PartSurfaces.[0]
    Assert.Equal("pane", entry.Name)
    Assert.Equal(0, entry.SubmeshIndex)
    Assert.Equal(1, entry.SubmeshCount)
    let surface =
        match entry.Assignments.Whole with
        | Some assignment -> assignment.Shader, assignment.Overrides.Inside
        | None -> None, None
    Assert.Equal(Some (Surface.StaticShaderReference "SchoolGlass"), fst surface)
    Assert.Equal(Some inside, snd surface)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.True(zone.Batch.Dirty)

    // Re-assigning the same value is a no-op.
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments inside)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

    do Undo.undoHistory shared &state
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    do Undo.redoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| entry |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

    Selection.setPartAssignments shared &state layerId "pane" 0 1 Surface.emptyAssignments
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth + 2, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal(1, (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces.Length)

[<Fact>]
let ``a suggested direction commits as a local override preserving the shared layer selection`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let fade = TestSupport.withInside (Vector3(0.0f, 0.0f, -1.0f)) (TestSupport.testAssignment "SchoolGlass")
    Selection.setLayerSettings shared &state layerId { (Zone.tryLayer zone layerId).Value.Settings with Shader = fade }
    let layer = (Zone.tryLayer zone layerId).Value
    let part = layer.Parts.Get { Index = 0u; Generation = 0u }
    let world = part.Renderer.OrientationMatrix * EnvironmentLayer.placementMatrix layer
    let roomBounds = EnvironmentLayer.worldBounds layer shared.Assets.Environments.["glass"]
    let suggested =
        match EnvironmentLayer.proposeInsideDirection part.Renderer.Bounds world roomBounds with
        | ValueSome direction -> direction
        | ValueNone -> Vector3.UnitZ
    let overrideOnly : Surface.Assignments =
        { Whole = Some { Surface.emptyStaticAssignment with Overrides = { Inside = Some suggested } }
          Slots = [||] }
    let depth = state.Editor.Undo.Applied.Length
    Selection.setPartAssignments shared &state layerId "pane" 0 1 overrideOnly
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    let updated = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Some fade, Some updated.Settings.Shader)
    let assignment = (assignedWhole updated).Value.Assignments.Whole.Value
    Assert.Equal(None, assignment.Shader)
    Assert.Equal(Some suggested, assignment.Overrides.Inside)
    Assert.Equal(Surface.StaticWindowPbr, (updated.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)
    do Undo.undoHistory shared &state
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``flipPartInside negates the fade direction in one step and undo redo restore it`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let depth0 = state.Editor.Undo.Applied.Length

    Selection.flipPartInside shared &state layerId "pane" 0 1
    Assert.Equal(depth0, state.Editor.Undo.Applied.Length)
    Assert.Contains("no surface assignments", Diagnostics.lastMessage ())
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

    let inside = Vector3(0.0f, 0.0f, -1.0f)
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments inside)
    let before = (assignedWhole (Zone.tryLayer zone layerId).Value).Value
    let depth = state.Editor.Undo.Applied.Length
    Selection.flipPartInside shared &state layerId "pane" 0 1
    let flipped = (assignedWhole (Zone.tryLayer zone layerId).Value).Value
    let flippedInside =
        match flipped.Assignments.Whole with
        | Some assignment ->
            match assignment.Overrides.Inside with
            | Some direction -> direction
            | None -> failwith "expected an inside override"
        | None -> failwith "expected a whole assignment"
    assertVec3 0.0001f (-inside) flippedInside
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| before |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    do Undo.redoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| flipped |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``part assignment authoring works on editable layers as well as linked layers`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    let depth = state.Editor.Undo.Applied.Length
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitX)
    Assert.Equal(Editable, (Zone.tryLayer zone layerId).Value.Link)
    Assert.Equal(1, (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces.Length)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Selection.flipPartInside shared &state layerId "pane" 0 1
    Assert.Equal(depth + 2, state.Editor.Undo.Applied.Length)
    Selection.setPartAssignments shared &state layerId "pane" 0 1 Surface.emptyAssignments
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth + 3, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``ineligible and invalid part assignments are refused with diagnostics and no step`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId, _ = roomRig ()
    let mutable state = initial
    let depth = state.Editor.Undo.Applied.Length

    // The opaque room wall has no blended glass submesh.
    Selection.setPartAssignments shared &state layerId "wall" 0 1 (fadeAssignments Vector3.UnitZ)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("blended glass", Diagnostics.lastMessage ())

    // A part that is not present in the layer cannot receive a new assignment.
    Selection.setPartAssignments shared &state layerId "missing" 0 1 (fadeAssignments Vector3.UnitZ)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("not present", Diagnostics.lastMessage ())

    // Invalid assignment values are refused without recording a step.
    let invalidAssignments : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.Zero (TestSupport.testAssignment "SchoolGlass"))
          Slots = [||] }
    Selection.setPartAssignments shared &state layerId "wall" 0 1 invalidAssignments
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.False(String.IsNullOrEmpty(Diagnostics.lastMessage ()), "expected a diagnostic")

// ── Part motion authoring, rename and duplicate (spec 122) ──

let private motionRig () =
    let shared = headlessSharedWith (managerWith [] [] [ "room", motionRoomAsset () ])
    let mutable state = headlessState ()
    let layer = installMotionLayer shared &state "room" "room" Map.empty
    let zone = GameplayState.activeZone state
    shared, state, zone, layer

let private slideDef = Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))

[<Fact>]
let ``setPartMotion allows a linked active part validates and records one undo step`` () =
    let shared, initial, zone, layer = motionRig ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    do Zone.setLayerLink zone state.Physics layer.Id Linked
    let depth = state.Editor.Undo.Applied.Length
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected a committed definition, got %A" other)
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind "left")
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    match state.Editor.Undo.Applied with
    | PartMotionSet (_, layerId, "left", None, Some def) :: _ ->
        Assert.Equal(layer.Id, layerId)
        Assert.Equal(slideDef, def)
    | other -> Assert.Fail(sprintf "expected one PartMotionSet step, got %A" other)
    // Repeating the same value is a no-op.
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Ok false -> ()
    | other -> Assert.Fail(sprintf "expected no-op definition edit, got %A" other)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal(None, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind "left")
    do Undo.redoHistory shared &state
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind "left")

    // Invalid definitions are refused with diagnostics and record nothing.
    let depthInvalid = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    match Selection.setPartMotion shared &state left (Some (Entity.Slide Vector3.Zero)) with
    | Error message -> Assert.Contains("non-zero", message)
    | Ok _ -> Assert.Fail "expected a zero slide offset to be refused"
    Assert.Equal(depthInvalid, state.Editor.Undo.Applied.Length)
    Assert.NotEqual("", Diagnostics.lastMessage ())

[<Fact>]
let ``setPartMotion refuses an ambiguously named live part`` () =
    let shared, initial, zone, layer = motionRig ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    let binding = { AssetId = None; SubmeshIndex = 0; SubmeshCount = 1 }
    ignore (Zone.spawnPartBinding zone state.Physics shared.Assets layer.PartEpoch (entity "left") binding)
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Error message -> Assert.Contains("ambiguous", message)
    | Ok _ -> Assert.Fail "expected an ambiguous part name to be refused"
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("ambiguous", Diagnostics.lastMessage ())

[<Fact>]
let ``rename moves the definition and refuses live or retained definition collisions`` () =
    let shared, initial, zone, layer = motionRig ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected definition, got %A" other)
    let depth = state.Editor.Undo.Applied.Length
    match Selection.renameRef shared &state left "left-renamed" with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected a free rename, got %A" other)
    let current = (Zone.tryLayer zone layer.Id).Value
    Assert.True(current.PartMotions.ContainsKey "left-renamed")
    Assert.False(current.PartMotions.ContainsKey "left")
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left")
    do Undo.redoHistory shared &state
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left-renamed")

    // Retained definition collision (no live part) and live part collision are refused.
    Zone.setPartMotion zone layer.Id "ghost" (Some slideDef)
    let depthCollision = state.Editor.Undo.Applied.Length
    match Selection.renameRef shared &state left "ghost" with
    | Error message -> Assert.Contains("ghost", message)
    | Ok _ -> Assert.Fail "expected retained definition collision refusal"
    match Selection.renameRef shared &state left "right" with
    | Error message -> Assert.Contains("right", message)
    | Ok _ -> Assert.Fail "expected live part collision refusal"
    Assert.Equal(depthCollision, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``duplicating a part with a definition applies it initially and undo redo each behave independently`` () =
    let shared, initial, zone, layer = motionRig ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected definition, got %A" other)
    let depth = state.Editor.Undo.Applied.Length
    Selection.duplicateRef shared &state left
    let copyRef = state.Editor.Selection.Value
    let copyName = (Zone.tryEntityAt zone copyRef).Value.Name
    Assert.Equal("left (copy)", copyName)
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind copyName)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.True(Zone.isAlive zone copyRef)

    do Undo.undoHistory shared &state
    Assert.False(Zone.isAlive zone copyRef)
    Assert.Equal(None, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind copyName)
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind "left")

    do Undo.redoHistory shared &state
    Assert.True(Zone.isAlive zone copyRef)
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind copyName)

[<Fact>]
let ``reset to source and link changes preserve authored definitions`` () =
    let shared, initial, zone, layer = motionRig ()
    let mutable state = initial
    let left = motionRef zone "room" "left"
    match Selection.setPartMotion shared &state left (Some slideDef) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected definition, got %A" other)
    do Zone.setLayerLink zone state.Physics layer.Id Linked
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left")
    do Zone.setLayerLink zone state.Physics layer.Id Editable
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left")
    ignore (Zone.resetLayerToSource zone state.Physics shared.Assets layer.Id)
    Assert.True((Zone.tryLayer zone layer.Id).Value.PartMotions.ContainsKey "left")
    Assert.Equal(Some slideDef, (Zone.tryLayer zone layer.Id).Value.PartMotions.TryFind "left")

[<Fact>]
let ``prop surface assignments commit one PropSurfacesSet step and update the resolved slice`` () =
    do Diagnostics.clear ()
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "glassprop" [| blendSub |] [||]
    let assets = managerWith [] [ "glassprop", asset ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let ref = Zone.spawnProp zone state.Physics assets (entity "glass prop") "glassprop"
    let inside = Vector3.UnitZ
    let depth = state.Editor.Undo.Applied.Length
    Selection.setPropAssignments shared &state ref (fadeAssignments inside)
    let prop = zone.Props.Get(handleOf ref)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    match prop.State.Surfaces.Whole with
    | Some assignment ->
        Assert.Equal(Some (Surface.StaticShaderReference "SchoolGlass"), assignment.Shader)
        match assignment.Overrides.Inside with
        | Some direction -> assertVec3 0.0001f inside direction
        | None -> Assert.Fail "expected an inside override"
    | None -> Assert.Fail "expected the whole prop assignment"
    Assert.Equal(Surface.StaticWindowPbr, prop.Renderer.Slice.[0].Technique)
    Assert.True zone.Batch.Dirty

    // Re-assigning the same value is a no-op.
    Selection.setPropAssignments shared &state ref (fadeAssignments inside)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

    do Undo.undoHistory shared &state
    let undone = zone.Props.Get(handleOf ref)
    Assert.Equal(Surface.emptyAssignments, undone.State.Surfaces)
    Assert.Empty(undone.Renderer.Slice)
    Assert.Equal(Surface.StaticDiagnostic, (SurfaceResolver.entryAt undone.Renderer 0).Technique)
    do Undo.redoHistory shared &state
    Assert.True((zone.Props.Get(handleOf ref)).State.Surfaces.Whole.IsSome)

[<Fact>]
let ``duplicating during a shader preview cancels the preview before selecting the copy`` () =
    do Diagnostics.clear ()
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "glassprop" [| blendSub |] [||]
    let assets = managerWith [] [ "glassprop", asset ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let ref = Zone.spawnProp zone state.Physics assets (entity "glass prop") "glassprop"
    Selection.setPropAssignments shared &state ref (fadeAssignments Vector3.UnitZ)
    state.Editor <- { state.Editor with Selection = Some ref }
    let preview : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitX (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.previewPropAssignments &state ref preview
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data2)
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    state.Editor <-
        { state.Editor with
            SurfaceEdit =
                Some { Owner = ref
                       LayerId = 0u
                       PartEpoch = 0u
                       Scope = None
                       NodePath = []
                       Committed = Vector3.UnitZ
                       History = history
                       Inside = Vector3.UnitX } }
    let input : Input.Input =
        { MouseX = 0.0f
          MouseY = 0.0f
          MouseDX = 0.0f
          MouseDY = 0.0f
          LeftDown = false
          LeftPressed = false
          LeftReleased = false
          RightDown = false
          Held = Input.Key.mask Input.Key.LeftCtrl
          Pressed = Input.Key.mask Input.Key.D }
    do Diagnostics.clear ()
    do Editor.update shared (frameWith input) &state |> ignore
    Assert.True state.Editor.SurfaceEdit.IsNone
    Assert.Equal(0, Diagnostics.errorCount ())
    let restored = zone.Props.Get(handleOf ref)
    Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), restored.Renderer.Slice.[0].InstanceData.Data2)
    match state.Editor.Selection with
    | Some copy when copy <> ref ->
        let duplicated = zone.Props.Get(handleOf copy)
        Assert.Equal<Surface.Assignments>(restored.State.Surfaces, duplicated.State.Surfaces)
        Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), duplicated.Renderer.Slice.[0].InstanceData.Data2)
    | _ -> Assert.Fail "expected the duplicate selected"
    do Undo.undoHistory shared &state
    Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data2)

[<Fact>]
let ``ambiguous part identities refuse assignments and resolve to the imported default`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = ambiguousGlassRig ()
    let mutable state = initial
    let depth = state.Editor.Undo.Applied.Length
    Selection.setPartAssignments shared &state layerId "window" 0 1 (fadeAssignments Vector3.UnitZ)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("ambiguous", Diagnostics.lastMessage ())

    // An assignment authored directly still never binds to either neighbouring part.
    let surface : Surface.PartSurface =
        { Name = "window"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = fadeAssignments Vector3.UnitZ }
    do Diagnostics.clear ()
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { TestSupport.testLayerSettings with PartSurfaces = [| surface |] }
    Assert.Contains("ambiguous", Diagnostics.lastMessage ())
    let layer = (Zone.tryLayer zone layerId).Value
    for index in 0u .. 1u do
        let part = layer.Parts.Get { Index = index; Generation = 0u }
        Assert.Equal(1, part.Renderer.Slice.Length)
        Assert.Equal(Surface.StaticPbr, part.Renderer.Slice.[0].Technique)
    let issues = SurfaceResolver.unresolvedPartSurfaces zone.Library layer shared.Assets.Environments.["glass"] layer.Parts
    Assert.Equal(1, issues.Length)
    Assert.Contains("ambiguous", snd issues.[0])
    Assert.Contains("Whole > Shader 'SchoolGlass'", snd issues.[0])

    // Deleting one twin preserves the authored key and promotes the remaining part to unique.
    let first = partRef layer.PartEpoch 0u 0u
    let second = partRef layer.PartEpoch 1u 0u
    do Zone.removePart zone state.Physics first
    let afterDelete = (Zone.tryLayer zone layerId).Value
    Assert.Equal<Surface.PartSurface array>([| surface |], afterDelete.Settings.PartSurfaces)
    Assert.Equal(Surface.StaticWindowPbr, (afterDelete.Parts.Get(handleOf second)).Renderer.Slice.[0].Technique)

[<Fact>]
let ``renaming an ambiguous part refreshes both renamed and remaining renderers and undo restores`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = ambiguousGlassRig ()
    let mutable state = initial
    let layer = (Zone.tryLayer zone layerId).Value
    let first = partRef layer.PartEpoch 0u 0u
    let second = partRef layer.PartEpoch 1u 0u
    let surface : Surface.PartSurface =
        { Name = "window"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = fadeAssignments Vector3.UnitZ }
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { TestSupport.testLayerSettings with PartSurfaces = [| surface |] }
    let cmd = Rename (GameplayState.startZone, first, "window", "renamed")
    do Command.apply zone state.Physics shared.Assets cmd
    let renamed = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Surface.StaticPbr, (SurfaceResolver.entryAt (renamed.Parts.Get(handleOf first)).Renderer 0).Technique)
    Assert.Equal(Surface.StaticWindowPbr, (renamed.Parts.Get(handleOf second)).Renderer.Slice.[0].Technique)
    match Surface.findPart renamed.Settings.PartSurfaces "window" 0 1 with
    | ValueSome _ -> ()
    | ValueNone -> Assert.Fail "expected the authored key to remain on the original name"
    do Command.undo zone state.Physics shared.Assets cmd
    let reverted = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Surface.StaticPbr, (reverted.Parts.Get(handleOf first)).Renderer.Slice.[0].Technique)
    Assert.Equal(Surface.StaticPbr, (reverted.Parts.Get(handleOf second)).Renderer.Slice.[0].Technique)

[<Fact>]
let ``explicit part deletion removes its owned surface entry and undo restores it`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    let layer = (Zone.tryLayer zone layerId).Value
    let ref = partRef layer.PartEpoch 0u 0u
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    let withSurface = (Zone.tryLayer zone layerId).Value
    let before = (assignedWhole withSurface).Value
    let depth = state.Editor.Undo.Applied.Length
    Selection.deleteRef shared &state ref
    Assert.False(Zone.isAlive zone ref)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.True(Zone.isAlive zone ref)
    Assert.Equal<Surface.PartSurface array>([| before |], restored.Settings.PartSurfaces)

[<Fact>]
let ``undoing part deletion after source eviction restores authored state without resources`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.makeLayerEditable shared &state layerId
    let layer = (Zone.tryLayer zone layerId).Value
    let ref = partRef layer.PartEpoch 0u 0u
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    let withSurface = (Zone.tryLayer zone layerId).Value
    let before = (assignedWhole withSurface).Value
    Selection.deleteRef shared &state ref
    Assert.False(Zone.isAlive zone ref)

    // Unload the layer and evict its source before undoing the deletion.
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { withSurface.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    let original = shared.Assets.Environments.["glass"].Residency
    shared.Assets.Environments.["glass"].Residency <- EnvironmentAsset.NotLoaded

    do Undo.undoHistory shared &state
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.True(Zone.isAlive zone ref)
    Assert.True((restored.Parts.Get(handleOf ref)).Physics.IsNone)
    Assert.Equal<Surface.PartSurface array>([| before |], restored.Settings.PartSurfaces)

    // The source returns: re-enable attaches the restored part and resolves its slice.
    shared.Assets.Environments.["glass"].Residency <- original
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { restored.Settings with Streaming = Manual true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    let active = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, active.State)
    Assert.True((active.Parts.Get(handleOf ref)).Physics.IsSome)
    Assert.Equal(Surface.StaticWindowPbr, (active.Parts.Get(handleOf ref)).Renderer.Slice.[0].Technique)

[<Fact>]
let ``unresolved part assignments can be removed from the layer and undo restores them`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let entry : Surface.PartSurface =
        { Name = "ghost"; SubmeshIndex = 5; SubmeshCount = 2; Assignments = fadeAssignments Vector3.UnitZ }
    let settings = { (Zone.tryLayer zone layerId).Value.Settings with PartSurfaces = [| entry |] }
    do Selection.setLayerSettings shared &state layerId settings
    let depth = state.Editor.Undo.Applied.Length
    Selection.removePartAssignments shared &state layerId "ghost" 5 2
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| entry |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``surface draft resolution ignores a sibling node and clears only a stale same-node draft`` () =
    let owner = partRef 1u 0u 0u
    let key : EditorState.SurfaceEdit =
        { Owner = owner
          LayerId = 1u
          PartEpoch = 1u
          Scope = Some 0
          NodePath = [ 0 ]
          Committed = Vector3.UnitZ
          History = (1, 0)
          Inside = Vector3.UnitZ }
    let sibling = { key with Scope = Some 1; Inside = Vector3.UnitX }
    let struct (siblingWorking, clearSibling) = Inspector.surfaceDraft (Some sibling) key Vector3.UnitZ
    Assert.Equal(Vector3.UnitZ, siblingWorking)
    Assert.False(clearSibling)
    let stale = { key with Committed = Vector3.UnitX; Inside = Vector3.UnitY }
    let struct (staleWorking, clearStale) = Inspector.surfaceDraft (Some stale) key Vector3.UnitZ
    Assert.Equal(Vector3.UnitZ, staleWorking)
    Assert.True(clearStale)
    let active = { key with Inside = Vector3.UnitY }
    let struct (activeWorking, clearActive) = Inspector.surfaceDraft (Some active) key Vector3.UnitZ
    Assert.Equal(Vector3.UnitY, activeWorking)
    Assert.False(clearActive)

[<Fact>]
let ``switching a part to a shader without a fade warns and prunes the override in one step`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    let before = (assignedWhole (Zone.tryLayer zone layerId).Value).Value
    let depth = state.Editor.Undo.Applied.Length
    let next = { before.Assignments.Whole.Value with Shader = Some (Surface.StaticShaderReference "Standard") }
    Selection.switchPartAssignment shared &state layerId "pane" 0 1 None next
    let layer = (Zone.tryLayer zone layerId).Value
    match assignedWhole layer with
    | Some entry -> Assert.Equal(Some (TestSupport.testAssignment "Standard"), entry.Assignments.Whole)
    | None -> Assert.Fail "expected the switched part entry"
    Assert.Contains("inside override", Diagnostics.lastMessage ())
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| before |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``layer shader switch prunes incompatible part overrides with a warning in one step`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let fadeSettings =
        { (Zone.tryLayer zone layerId).Value.Settings with
            Shader = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass") }
    Selection.setLayerSettings shared &state layerId fadeSettings
    let overrideOnly : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.withInside Vector3.UnitX Surface.emptyStaticAssignment); Slots = [||] } }
    Selection.setLayerSettings shared &state layerId { fadeSettings with PartSurfaces = [| overrideOnly |] }
    let depth = state.Editor.Undo.Applied.Length
    let switched = { fadeSettings with Shader = TestSupport.testAssignment "Standard"; PartSurfaces = [| overrideOnly |] }
    Selection.setLayerSettings shared &state layerId switched
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Contains("inside override", Diagnostics.lastMessage ())
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Undo.undoHistory shared &state
    Assert.Equal<Surface.PartSurface array>([| overrideOnly |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``registration validates mandatory selections and references but allows unavailable targets`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let layer = (Zone.tryLayer zone layerId).Value
    let before = state.Scenarios
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { layer.Settings with Shader = Surface.emptyStaticAssignment }
    match ScenarioPanel.tryRegisterContents state with
    | Ok _ -> Assert.Fail "expected an unselected layer to refuse registration"
    | Error reason -> Assert.Contains("no shader definition selected", reason)
    let unknown : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.testAssignment "Missing"); Slots = [||] } }
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { layer.Settings with PartSurfaces = [| unknown |] }
    match ScenarioPanel.tryRegisterContents state with
    | Ok _ -> Assert.Fail "expected an unknown definition reference to refuse registration"
    | Error reason -> Assert.Contains("Missing", reason)
    let future : Surface.PartSurface =
        { Name = "future"; SubmeshIndex = 4; SubmeshCount = 2
          Assignments = { Whole = Some (TestSupport.testAssignment "SchoolGlass"); Slots = [||] } }
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { layer.Settings with PartSurfaces = [| future |] }
    match ScenarioPanel.tryRegisterContents state with
    | Error reason -> Assert.Fail reason
    | Ok contents ->
        let registeredLayer = (Map.find GameplayState.startZone contents.Zones).Staging.Layers.[0]
        Assert.Equal<Surface.PartSurface array>([| future |], registeredLayer.Settings.PartSurfaces)
    Assert.True((before = state.Scenarios), "expected the registry to stay unchanged")

[<Fact>]
let ``ambiguous part overrides do not affect layer fade eligibility`` () =
    do Diagnostics.clear ()
    let asset = residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |]
    let assets = managerWith [] [] [ "opaque", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "opaque" "opaque"
    let layer = (Zone.tryLayer zone layerId).Value
    let ambiguous : Surface.PartSurface =
        { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] } }
    Selection.setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = [| ambiguous |] }
    // Retained as authored, but rendering ignores it and inherits the layer shader.
    Assert.Equal<Surface.PartSurface array>([| ambiguous |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    let depth = state.Editor.Undo.Applied.Length
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    Selection.setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = [| ambiguous |]; Shader = fade }
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("blended glass", Diagnostics.lastMessage ())

[<Fact>]
let ``a child shader selection cannot invalidate its fading parent layer`` () =
    do Diagnostics.clear ()
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with MaterialIndex = 0; Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let opaqueSub = { baseSub with MaterialIndex = 1 }
    let asset = residentAsset "door" [| blendSub; opaqueSub |] [| environmentPart "pane" 0 1; environmentPart "frame" 1 1 |]
    let assets = managerWith [] [] [ "door", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "door" "door"
    let layer = (Zone.tryLayer zone layerId).Value
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = fade }
    let depth = state.Editor.Undo.Applied.Length
    let independent : Surface.Assignments =
        { Whole = Some (TestSupport.testAssignment "Standard"); Slots = [||] }
    Selection.setPartAssignments shared &state layerId "pane" 0 1 independent
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)
    Assert.Contains("blended glass", Diagnostics.lastMessage ())
    // The same holds for a child that selects a non-fade shader at slot scope.
    let slotOnly : Surface.Assignments =
        { Whole = None
          Slots = [| { Surface.MaterialIndex = 0; Assignment = TestSupport.testAssignment "Standard" } |] }
    Selection.setPartAssignments shared &state layerId "pane" 0 1 slotOnly
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Empty((Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``a parameter-only override on an opaque slot validates consistently across editing registration and reload`` () =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with MaterialIndex = 3; Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let opaqueSub = { baseSub with MaterialIndex = 4 }
    let asset = residentAsset "door" [| blendSub; opaqueSub |] [| environmentPart "door" 0 2 |]
    let assets = managerWith [] [] [ "door", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "door" "door"
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = TestSupport.testAssignment "SchoolGlass" }
    let overrideOnly : Surface.Assignments =
        { Whole = None
          Slots = [| { Surface.MaterialIndex = 4; Assignment = TestSupport.withInside Vector3.UnitX Surface.emptyStaticAssignment } |] }
    let depth = state.Editor.Undo.Applied.Length
    Selection.setPartAssignments shared &state layerId "door" 0 2 overrideOnly
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    // Registration accepts it, and reload validation agrees (a parameter-only override inherits
    // the parent fade scope rather than becoming an independent fade target).
    match ScenarioPanel.tryRegisterContents state with
    | Error reason -> Assert.Fail reason
    | Ok contents -> state.Scenarios <- ScenarioRegistry.setContents "Saved" (Some contents) (ScenarioRegistry.create ())
    match GameplayState.validateExternalReload state.Shaders None state.Scenarios assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``undoing a shader change after streaming restores an incompatible selection with a diagnostic`` () =
    do Diagnostics.clear ()
    let asset = residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |]
    let assets = managerWith [] [] [ "opaque", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "opaque" "opaque"
    let layer = (Zone.tryLayer zone layerId).Value
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    do Zone.setLayerSettings zone state.Physics assets layerId { layer.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    let unloaded = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Unloaded, unloaded.State)
    // Accepted while the geometry is unavailable: eligibility is deferred.
    Selection.setLayerSettings shared &state layerId { unloaded.Settings with Shader = fade }
    do Diagnostics.clear ()
    do Zone.setLayerSettings zone state.Physics assets layerId { (Zone.tryLayer zone layerId).Value.Settings with Streaming = Manual true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    let active = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, active.State)
    let messages = [ for report in Diagnostics.recent () -> report.Message ]
    Assert.True(messages |> List.exists (fun message -> message.Contains "blended glass" && message.Contains "opaque"), sprintf "expected a deferred diagnostic, got %A" messages)
    // Switching to a non-fade definition is accepted, and undo restores the historical fade state
    // without throwing, preserving it with a diagnostic.
    let depth = state.Editor.Undo.Applied.Length
    Selection.setLayerSettings shared &state layerId { active.Settings with Shader = TestSupport.testAssignment "Standard" }
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    do Diagnostics.clear ()
    do Undo.undoHistory shared &state
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Some fade, Some restored.Settings.Shader)
    let undoMessages = [ for report in Diagnostics.recent () -> report.Message ]
    Assert.True(undoMessages |> List.exists (fun message -> message.Contains "blended glass"), sprintf "expected the restored selection to be reported, got %A" undoMessages)
    Assert.Equal(Surface.StaticPbr, (restored.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].Technique)

[<Fact>]
let ``switching an incompatible loaded layer to another fade definition is refused`` () =
    do Diagnostics.clear ()
    let asset = residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |]
    let assets = managerWith [] [] [ "opaque", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    Assert.True(Selection.createShaderDefinition shared &state "SchoolGlass2" (TestSupport.windowProgram Surface.canonicalInside))
    let layerId = installLinked zone state.Physics assets "opaque" "opaque"
    let layer = (Zone.tryLayer zone layerId).Value
    let fade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")
    do Zone.setLayerSettings zone state.Physics assets layerId { layer.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    // Accepted while the geometry is unavailable, then reported when it loads.
    Selection.setLayerSettings shared &state layerId { (Zone.tryLayer zone layerId).Value.Settings with Shader = fade }
    do Zone.setLayerSettings zone state.Physics assets layerId { (Zone.tryLayer zone layerId).Value.Settings with Streaming = Manual true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    let active = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Active, active.State)
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    let celFade = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass2")
    Selection.setLayerSettings shared &state layerId { active.Settings with Shader = celFade }
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal(Some fade, Some (Zone.tryLayer zone layerId).Value.Settings.Shader)
    Assert.Contains("blended glass", Diagnostics.lastMessage ())

[<Fact>]
let ``layer shader draft retains the in-progress direction and clears only stale or other-layer drafts`` () =
    let key : EditorState.LayerShaderEdit =
        { LayerId = 2u; Committed = Vector3.UnitZ; History = 1, 0; Inside = Vector3.UnitZ }
    let active = { key with Inside = Vector3.UnitX }
    let struct (working, clear) = Inspector.layerShaderDraft (Some active) key Vector3.UnitZ
    assertVec3 0.0001f Vector3.UnitX working
    Assert.False clear
    let stale = { key with Committed = Vector3.UnitY; Inside = Vector3.UnitX }
    let struct (staleWorking, staleClear) = Inspector.layerShaderDraft (Some stale) key Vector3.UnitZ
    assertVec3 0.0001f Vector3.UnitZ staleWorking
    Assert.True staleClear
    let other = { key with LayerId = 3u; Inside = Vector3.UnitX }
    let struct (otherWorking, otherClear) = Inspector.layerShaderDraft (Some other) key Vector3.UnitZ
    assertVec3 0.0001f Vector3.UnitZ otherWorking
    Assert.False otherClear

[<Fact>]
let ``switch warnings are calculated before committing without changing state`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    let layer = (Zone.tryLayer zone layerId).Value
    let assignments = (assignedWhole layer).Value.Assignments
    let depth = state.Editor.Undo.Applied.Length
    let before = state.Shaders
    let candidate = { assignments.Whole.Value with Shader = Some (Surface.StaticShaderReference "Standard") }
    let warnings = Selection.switchWarnings zone.Library (Some layer.Settings.Shader) None candidate assignments
    Assert.Equal(1, warnings.Length)
    Assert.Contains("inside override", warnings.[0])
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.True((before = state.Shaders), "expected warnings to leave state unchanged")
    // Layer-level warning sees part overrides that would be dropped by a layer shader switch.
    let layerSettings =
        { layer.Settings with
            Shader = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass") }
    Selection.setLayerSettings shared &state layerId layerSettings
    let overrideOnly : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.withInside Vector3.UnitX Surface.emptyStaticAssignment); Slots = [||] } }
    Selection.setLayerSettings shared &state layerId { layerSettings with PartSurfaces = [| overrideOnly |] }
    let candidate = { layerSettings with Shader = TestSupport.testAssignment "Standard"; PartSurfaces = [| overrideOnly |] }
    let layerWarnings =
        Selection.layerSwitchWarnings zone.Library candidate
    Assert.Contains(layerWarnings, fun warning -> warning.Contains "inside override")

[<Fact>]
let ``part parameter preview updates the live slice without history and restore returns to authored`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.setPartAssignments shared &state layerId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    let depth = state.Editor.Undo.Applied.Length
    let layer = (Zone.tryLayer zone layerId).Value
    let authored = (assignedWhole layer).Value.Assignments
    let preview : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitX (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.previewPartAssignments &state layerId "pane" 0 1 preview
    let part = (Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), part.Renderer.Slice.[0].InstanceData.Data2)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal<Surface.Assignments>(authored, (assignedWhole (Zone.tryLayer zone layerId).Value).Value.Assignments)
    // An invalid intermediate direction retains the last valid appearance instead of diagnosing.
    let invalid : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.Zero (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.previewPartAssignments &state layerId "pane" 0 1 invalid
    let retained = (Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), retained.Renderer.Slice.[0].InstanceData.Data2)
    Assert.Equal(Surface.StaticWindowPbr, retained.Renderer.Slice.[0].Technique)
    Selection.restoreSurfacePreview &state
    let restored = (Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }
    Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), restored.Renderer.Slice.[0].InstanceData.Data2)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``shader ownership reports selection source and parameter source separately`` () =
    let explicitDefaults = TestSupport.testAssignment "SchoolGlass"
    let explicitWithOverride = TestSupport.withInside Vector3.UnitZ explicitDefaults
    let parameterOnly = TestSupport.withInside Vector3.UnitX Surface.emptyStaticAssignment
    let layer = Some (TestSupport.withInside Vector3.UnitY (TestSupport.testAssignment "SchoolGlass"))
    let check (scopes: (string * Surface.StaticAssignment option) list) (selection: string) (parameters: string) =
        match Inspector.shaderOwnership scopes with
        | Error reason -> Assert.Fail reason
        | Ok ownership ->
            Assert.Equal(selection, ownership.Selection)
            Assert.Equal(parameters, ownership.Parameters)
    check [ ("part", Some explicitDefaults); ("layer 'a'", layer) ] "explicit selection" "definition default"
    check [ ("part", Some explicitWithOverride); ("layer 'a'", layer) ] "explicit selection" "local override"
    check [ ("part", None); ("layer 'a'", layer) ] "inherited from layer 'a'" "inherited from layer 'a'"
    check [ ("part", Some parameterOnly); ("layer 'a'", layer) ] "inherited from layer 'a'" "local override"
    // An explicit selection stops parameter inheritance from below it.
    check [ ("slot 1", Some explicitDefaults); ("part", Some parameterOnly); ("layer 'a'", layer) ] "explicit selection" "definition default"
    check [ ("slot 1", Some parameterOnly); ("part", Some explicitWithOverride); ("layer 'a'", layer) ] "inherited from part" "local override"
    let unresolved = Inspector.shaderOwnership [ ("part", None); ("layer 'a'", None) ]
    Assert.True(Result.isError unresolved)

[<Fact>]
let ``two layers sharing a glass asset keep independent opposite fade directions`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, firstId = glassRig ()
    let mutable state = initial
    let secondId = installLinked zone state.Physics shared.Assets "glass" "second"
    Selection.setPartAssignments shared &state firstId "pane" 0 1 (fadeAssignments Vector3.UnitZ)
    Selection.setPartAssignments shared &state secondId "pane" 0 1 (fadeAssignments Vector3.UnitX)
    let insideOf (layerId: uint32) : Vector3 =
        let layer = (Zone.tryLayer zone layerId).Value
        match assignedWhole layer with
        | Some { Assignments = { Whole = Some assignment } } ->
            match assignment.Overrides.Inside with
            | Some inside -> inside
            | None -> failwith "expected an inside override"
        | _ -> failwith "expected a window fade assignment"
    assertVec3 0.0001f Vector3.UnitZ (insideOf firstId)
    assertVec3 0.0001f Vector3.UnitX (insideOf secondId)
    Selection.flipPartInside shared &state firstId "pane" 0 1
    assertVec3 0.0001f -Vector3.UnitZ (insideOf firstId)
    assertVec3 0.0001f Vector3.UnitX (insideOf secondId)

// ── Actor and default shader references (spec 125) ──

let private addActor (zone: Zone.Zone) (name: string) (shader: string option) : EntityRef =
    let handle =
        zone.Actors.Add
            { State = actorStateWithShader name shader
              Physics = None
              Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    actorRef handle.Index handle.Generation

let private actorState () : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone =
    let shared = headlessShared ()
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    shared, state, zone

[<Fact>]
let ``actor uses identify live placements and the project default`` () =
    let _, state, zone = actorState ()
    let first = addActor zone "Hero" (Some "Anime")
    let second = addActor zone "Hero" (Some "Anime")
    let defaultActor = Some (Surface.ActorShaderReference "Anime")
    let uses = ShaderUses.usesOfDefinition "Anime" [ "start", zone ] (ScenarioRegistry.create ()) defaultActor
    Assert.Equal(3, uses.Length)
    let actors = uses |> List.filter (fun item -> item.Origin = ShaderUses.Live)
    Assert.Equal(2, actors.Length)
    Assert.Contains(actors, fun item -> item.Owner = "actor 'Hero' (placement 0)")
    Assert.Contains(actors, fun item -> item.Owner = "actor 'Hero' (placement 1)")
    Assert.All(actors, fun item -> Assert.Equal(Some "start", item.Zone))
    let projects = uses |> List.filter (fun item -> item.Origin = ShaderUses.Project)
    Assert.Equal(1, projects.Length)
    Assert.Equal("default actor shader", projects.[0].Owner)
    Assert.Equal("Default", projects.[0].TargetStatus)
    Assert.True(Zone.isAlive zone first && Zone.isAlive zone second)
    // Saved actors keep their scenario, zone and placement identity too.
    let savedZone : ScenarioZone.ScenarioZone =
        { Staging = ZoneTemplate.empty
          Actors = actorStatesWithRepeatedName "Hero" [ Some "Anime"; Some "Anime" ]
          Waypoints = [||]
          Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", savedZone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Saved" (Some contents) (ScenarioRegistry.create ())
    let savedUses = ShaderUses.usesOfDefinition "Anime" [] registry None
    Assert.Equal(2, savedUses.Length)
    Assert.All(savedUses, fun item ->
        Assert.Equal(ShaderUses.Scenario, item.Origin)
        Assert.Equal(Some "Saved", item.Scenario)
        Assert.Equal(Some "start", item.Zone))
    Assert.Contains(savedUses, fun item -> item.Owner = "actor 'Hero' (placement 0)")
    Assert.Contains(savedUses, fun item -> item.Owner = "actor 'Hero' (placement 1)")

[<Fact>]
let ``default usage formatting and the usage cache track default changes`` () =
    let _, initial, zone = actorState ()
    let mutable state = initial
    do ignore (addActor zone "Hero" (Some "Anime"))
    let set = Selection.setDefaultActorShader (headlessShared ()) &state (Some (Surface.ActorShaderReference "Anime"))
    Assert.True(set)
    let lines = ShaderPanel.usageLinesCached &state "Anime"
    Assert.Contains(lines, fun line -> line.Contains "live zone 'start' actor 'Hero' (placement 0)")
    Assert.Contains(lines, fun line -> line.Contains "project default actor shader (Default)")
    state.DefaultActorShader <- None
    let after = ShaderPanel.usageLinesCached &state "Anime"
    Assert.DoesNotContain(after, fun line -> line.Contains "default actor shader")
    Assert.Contains(after, fun line -> line.Contains "actor 'Hero' (placement 0)")

[<Fact>]
let ``rename rewrites live saved actor references and the default atomically`` () =
    let shared, initial, zone = actorState ()
    let mutable state = initial
    let liveRef = addActor zone "Hero" (Some "Anime")
    let savedZone : ScenarioZone.ScenarioZone =
        { Staging = ZoneTemplate.empty
          Actors = actorStatesWithRepeatedName "Hero" [ Some "Anime" ]
          Waypoints = [||]
          Triggers = [||] }
    let savedContents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", savedZone ]; Cue = Cue.Fin }
    state.Scenarios <- ScenarioRegistry.setContents "Saved" (Some savedContents) (ScenarioRegistry.create ())
    state.DefaultActorShader <- Some (Surface.ActorShaderReference "Anime")
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(Selection.renameShaderDefinition shared &state "Anime" "CelRenamed")
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(Some (Surface.ActorShaderReference "CelRenamed"), (Zone.captureActor zone liveRef).Shader)
    Assert.Equal(Some (Surface.ActorShaderReference "CelRenamed"), state.DefaultActorShader)
    let savedActor = (Map.find "start" (ScenarioRegistry.tryContents "Saved" state.Scenarios |> Option.get).Zones).Actors.[0]
    Assert.Equal(Some (Surface.ActorShaderReference "CelRenamed"), savedActor.Shader)
    Assert.False((zone.Actors.Get(handleOf liveRef)).Renderer.Appearance.Diagnostic)
    do Undo.undoHistory shared &state
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), (Zone.captureActor zone liveRef).Shader)
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), state.DefaultActorShader)
    let restoredActor = (Map.find "start" (ScenarioRegistry.tryContents "Saved" state.Scenarios |> Option.get).Zones).Actors.[0]
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), restoredActor.Shader)
    Assert.False((zone.Actors.Get(handleOf liveRef)).Renderer.Appearance.Diagnostic)
    // The renamed default still protects the definition from deletion through the renamed name.
    do Undo.redoHistory shared &state
    Assert.False(Selection.deleteShaderDefinition shared &state "CelRenamed")
    Assert.Contains("default actor shader", Diagnostics.lastMessage ())

[<Fact>]
let ``deletion and conversion refuse actor and default uses with their contexts`` () =
    do Diagnostics.clear ()
    let shared, initial, zone = actorState ()
    let mutable state = initial
    do ignore (addActor zone "Hero" (Some "Anime"))
    do ignore (addActor zone "Hero" (Some "Anime"))
    state.DefaultActorShader <- Some (Surface.ActorShaderReference "Anime")
    Assert.False(Selection.deleteShaderDefinition shared &state "Anime")
    let deleteMessage = Diagnostics.lastMessage ()
    Assert.Contains("cannot delete", deleteMessage)
    Assert.Contains("actor 'Hero' (placement 0)", deleteMessage)
    Assert.Contains("actor 'Hero' (placement 1)", deleteMessage)
    Assert.Contains("project default actor shader", deleteMessage)
    let before = state.Shaders
    Assert.False(Selection.editShaderDefinition shared &state "Anime" Surface.defaultStandard)
    Assert.True(obj.ReferenceEquals(before, state.Shaders))
    Assert.Contains("cannot change program", Diagnostics.lastMessage ())

[<Fact>]
let ``history refuses undoing a definition removed while a gameplay actor still references it`` () =
    let shared, initial, zone = actorState ()
    let mutable state = initial
    Assert.True(Selection.createShaderDefinition shared &state "Extra" Surface.defaultActor)
    let depth = state.Editor.Undo.Applied.Length
    // A cue-created actor enters live state without an editor history step.
    let gameplayRef = addActor zone "CueHero" (Some "Extra")
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("Extra", reason)
        Assert.Contains("CueHero", reason)
    | other -> Assert.Fail(sprintf "expected refusal, got %A" other)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal(0, state.Editor.Undo.Redo.Length)
    Assert.True((ShaderLibrary.tryFind "Extra" state.Shaders).IsSome)
    Assert.True(Zone.isAlive zone gameplayRef)
    Assert.Equal(Some (Surface.ActorShaderReference "Extra"), (Zone.captureActor zone gameplayRef).Shader)
    // Redo of a removal is refused on the same live reference too.
    Assert.True(Selection.createShaderDefinition shared &state "Gone" Surface.defaultActor)
    Assert.True(Selection.deleteShaderDefinition shared &state "Gone")
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail(sprintf "expected the delete undo to succeed, got %A" other)
    let lateRef = addActor zone "LateHero" (Some "Gone")
    let appliedBefore = List.length state.Editor.Undo.Applied
    let redoBefore = List.length state.Editor.Undo.Redo
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryRefused reason -> Assert.Contains("Gone", reason)
    | other -> Assert.Fail(sprintf "expected redo refusal, got %A" other)
    Assert.Equal(appliedBefore, List.length state.Editor.Undo.Applied)
    Assert.Equal(redoBefore, List.length state.Editor.Undo.Redo)
    Assert.True((ShaderLibrary.tryFind "Gone" state.Shaders).IsSome)
    Assert.True(Zone.isAlive zone lateRef)

[<Fact>]
let ``history reports success empty and refusal outcomes without mutating on refusal`` () =
    let shared, initial, zone = actorState ()
    let mutable state = initial
    Assert.Equal(Undo.HistoryEmpty, Undo.tryUndoHistory shared &state)
    Assert.Equal(Undo.HistoryEmpty, Undo.tryRedoHistory shared &state)
    Assert.True(Selection.createShaderDefinition shared &state "CharacterCel" Surface.defaultActor)
    Assert.True(Selection.setDefaultActorShader shared &state (Some (Surface.ActorShaderReference "CharacterCel")))
    let gameplayRef = addActor zone "CueHero" (Some "CharacterCel")
    Assert.Equal(Undo.HistoryChange, Undo.tryUndoHistory shared &state)
    Assert.Equal(None, state.DefaultActorShader)
    Assert.Equal(Some (Surface.ActorShaderReference "CharacterCel"), (Zone.captureActor zone gameplayRef).Shader)
    let appliedBefore = state.Editor.Undo.Applied
    let redoBefore = state.Editor.Undo.Redo
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason -> Assert.Contains("CharacterCel", reason)
    | other -> Assert.Fail(sprintf "expected refusal, got %A" other)
    Assert.Equal<Command.Command list>(appliedBefore, state.Editor.Undo.Applied)
    Assert.Equal<Command.Command list>(redoBefore, state.Editor.Undo.Redo)
    Assert.Equal(None, state.DefaultActorShader)
    Assert.True((ShaderLibrary.tryFind "CharacterCel" state.Shaders).IsSome)

[<Fact>]
let ``history refuses shader assignment undo and redo when the actor is gone`` () =
    let shared, initial, zone = actorState ()
    let mutable state = initial
    let ref = addActor zone "Hero" None
    match Selection.setActorShader shared &state ref (Some (Surface.ActorShaderReference "Anime")) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected assignment, got %A" other)
    let appliedBefore = state.Editor.Undo.Applied
    let redoBefore = state.Editor.Undo.Redo
    // A cue or other gameplay path removes the actor outside editor history.
    do zone.Actors.Remove(handleOf ref, None)
    Assert.False(Zone.isAlive zone ref)
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryRefused reason ->
        Assert.Contains("no longer live", reason)
        Assert.Contains("start", reason)
    | other -> Assert.Fail(sprintf "expected missing-actor undo refusal, got %A" other)
    Assert.Equal<Command.Command list>(appliedBefore, state.Editor.Undo.Applied)
    Assert.Equal<Command.Command list>(redoBefore, state.Editor.Undo.Redo)
    Assert.False(Zone.isAlive zone ref)
    // Redo has the same guard after a live undo moved the assignment step to the redo stack.
    let secondShared, secondInitial, secondZone = actorState ()
    let mutable second = secondInitial
    let secondRef = addActor secondZone "Hero" None
    match Selection.setActorShader secondShared &second secondRef (Some (Surface.ActorShaderReference "Anime")) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected assignment, got %A" other)
    match Undo.tryUndoHistory secondShared &second with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail(sprintf "expected live undo, got %A" other)
    let appliedSecond = second.Editor.Undo.Applied
    let redoSecond = second.Editor.Undo.Redo
    do secondZone.Actors.Remove(handleOf secondRef, None)
    match Undo.tryRedoHistory secondShared &second with
    | Undo.HistoryRefused reason -> Assert.Contains("no longer live", reason)
    | other -> Assert.Fail(sprintf "expected missing-actor redo refusal, got %A" other)
    Assert.Equal<Command.Command list>(appliedSecond, second.Editor.Undo.Applied)
    Assert.Equal<Command.Command list>(redoSecond, second.Editor.Undo.Redo)
    Assert.False(Zone.isAlive secondZone secondRef)

// ── spec 128 role validation, retained-role ownership and history ──

let private roleTestLibrary () : ShaderLibrary.ShaderLibrary =
    let makeSurface name role =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue name role |]
            (Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            None
    testShaderLibrary
    |> TestSupport.addLayeredDefinition "Ind" (TestSupport.standardProgram (makeSurface "Polish" SplatMap.Independent))
    |> TestSupport.addLayeredDefinition "Blend" (TestSupport.standardProgram (makeSurface "Moss" SplatMap.Blend))
    |> TestSupport.addLayeredDefinition "Ind2" (TestSupport.standardProgram (makeSurface "Other" SplatMap.Independent))

let private roleTestPropRig () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let library = roleTestLibrary ()
    zone.Library <- library
    state.Shaders <- library
    let ref = Zone.spawnProp zone state.Physics assets (entity "painted") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "Ind"); Slots = [||] }
    shared, state, zone, ref

let private roleRegisteredPaint (state: GameplayState.GameplayState) (name: string) : SplatMap.Paint option =
    let contents = (ScenarioRegistry.tryContents "Intro" state.Scenarios).Value
    let prop =
        (Map.find GameplayState.startZone contents.Zones).Staging.Props
        |> Array.find (fun prop -> prop.Base.Name = name)
    TestSupport.paintOf prop.Paints

let private roleRegisterScene (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let contents = ScenarioRegistry.capture state.Zones state.Cue
    ScenarioPanel.commit shared &state (ScenarioRegistry.setContents "Intro" (Some contents) state.Scenarios)

let private groundOf (state: GameplayState.GameplayState) (name: string) : Surface.Ground =
    match (ShaderLibrary.tryFind name state.Shaders).Value.Program with
    | Surface.Static (Surface.Standard ground) -> ground
    | _ -> failwith "expected a Standard definition"

let private roleWithBlue (role: SplatMap.ChannelRole) (state: GameplayState.GameplayState) (name: string) : Surface.Program =
    let ground = groundOf state name
    let lane =
        match Surface.channelDefinition ground.Channels SplatMap.Blue with
        | Surface.Blend (label, texture) -> if role = SplatMap.Blend then Surface.Blend (label, texture) else Surface.Independent label
        | Surface.Independent label -> if role = SplatMap.Blend then Surface.Blend (label, None) else Surface.Independent label
        | Surface.Unused -> Surface.Unused
    TestSupport.standardProgram { ground with Channels = Surface.withChannelDefinition ground.Channels SplatMap.Blue lane }

let private roleWithLabelAndEndpoint (state: GameplayState.GameplayState) (name: string) : Surface.Program =
    let ground = groundOf state name
    let lane =
        match Surface.channelDefinition ground.Channels SplatMap.Blue with
        | Surface.Independent _ -> Surface.Independent "Dossier"
        | Surface.Blend (_, texture) -> Surface.Blend ("Dossier", texture)
        | Surface.Unused -> Surface.Unused
    let roughness = Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.Explicit 0.8f, 0.1f))
    TestSupport.standardProgram { ground with Channels = Surface.withChannelDefinition ground.Channels SplatMap.Blue lane; Roughness = roughness }

let private roleMap (weights: byte array) : SplatMap.Map =
    TestSupport.mapWith 1 1 weights (TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)

[<Fact>]
let ``shared role edit updates live and registered retained roles in one undoable step`` () =
    let shared, initial, zone, ref = roleTestPropRig ()
    let mutable state = initial
    let map = roleMap [| 100uy; 0uy; 50uy; 0uy |]
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    roleRegisterScene shared &state
    let depth = state.Editor.Undo.Applied.Length
    match Selection.editShaderDefinition shared &state "Ind" (roleWithBlue SplatMap.Blend state "Ind") with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) ->
        Assert.Equal(SplatMap.Blend, live.Roles.Blue)
        Assert.Equal<byte array>(map.Weights, live.Weights)
    | _ -> Assert.Fail "expected live painted roles updated"
    match roleRegisteredPaint state "painted" with
    | Some (SplatMap.Painted registered) ->
        Assert.Equal(SplatMap.Blend, registered.Roles.Blue)
        Assert.Equal<byte array>(map.Weights, registered.Weights)
    | _ -> Assert.Fail "expected registered painted roles updated"
    // Undo restores both the library role and the live/registered retained roles, bytes untouched.
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo, got %A" other)
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) -> Assert.Equal(SplatMap.Independent, live.Roles.Blue)
    | _ -> Assert.Fail "expected live paint after undo"
    match roleRegisteredPaint state "painted" with
    | Some (SplatMap.Painted registered) -> Assert.Equal(SplatMap.Independent, registered.Roles.Blue)
    | _ -> Assert.Fail "expected registered paint after undo"
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected redo, got %A" other)
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) -> Assert.Equal(SplatMap.Blend, live.Roles.Blue)
    | _ -> Assert.Fail "expected live paint after redo"

[<Fact>]
let ``over-budget role conversion rejects naming live and registered placements without changing state`` () =
    let shared, initial, zone, ref = roleTestPropRig ()
    let mutable state = initial
    let map = roleMap [| 150uy; 0uy; 150uy; 0uy |]
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    roleRegisterScene shared &state
    let libraryBefore = state.Shaders
    let scenariosBefore = state.Scenarios
    let paintBefore = Zone.getPropPaint zone ref
    let depth = state.Editor.Undo.Applied.Length
    match Selection.editShaderDefinition shared &state "Ind" (roleWithBlue SplatMap.Blend state "Ind") with
    | true -> Assert.Fail "an over-budget Independent->Blend conversion must be rejected"
    | false -> ()
    let message = Diagnostics.lastMessage ()
    Assert.Contains("Blue", message)
    Assert.Contains("Blend budget", message)
    Assert.Contains("zone 'start' prop 'painted'", message)
    Assert.Contains("scenario 'Intro' zone 'start' prop 'painted'", message)
    Assert.True(obj.ReferenceEquals(libraryBefore, state.Shaders))
    Assert.True(obj.ReferenceEquals(scenariosBefore, state.Scenarios))
    Assert.Equal<SplatMap.PaintSet>(paintBefore, Zone.getPropPaint zone ref)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``non-role label and binding edits succeed with damaged paint while role changes are refused`` () =
    let shared, initial, zone, ref = roleTestPropRig ()
    let mutable state = initial
    let reference : SplatMap.Reference =
        { Hash = String.replicate 64 "a"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1
          Roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend }
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Damaged (reference, "payload is missing")))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match Selection.editShaderDefinition shared &state "Ind" (roleWithLabelAndEndpoint state "Ind") with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    let ground = groundOf state "Ind"
    Assert.Equal(Some "Dossier", Surface.activeChannelName (Surface.channelDefinition ground.Channels SplatMap.Blue))
    Assert.Equal(Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.Explicit 0.8f, 0.1f)), ground.Roughness)
    Assert.True(SplatMap.samePaint (Some (SplatMap.Damaged (reference, "payload is missing"))) (TestSupport.paintOf (Zone.getPropPaint zone ref)))
    // A role-changing edit is refused because the stored paint is damaged.
    let libraryBefore = state.Shaders
    let depth = state.Editor.Undo.Applied.Length
    match Selection.editShaderDefinition shared &state "Ind" (roleWithBlue SplatMap.Blend state "Ind") with
    | true -> Assert.Fail "a role change on damaged paint must be refused"
    | false -> ()
    let message = Diagnostics.lastMessage ()
    Assert.Contains("damaged", message)
    Assert.Contains("Blue", message)
    Assert.True(obj.ReferenceEquals(libraryBefore, state.Shaders))
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``prop assignment updates only live roles and undo restores them while registered metadata stays`` () =
    let shared, initial, zone, ref = roleTestPropRig ()
    let mutable state = initial
    let map = roleMap [| 100uy; 0uy; 50uy; 0uy |]
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    roleRegisterScene shared &state
    do Selection.setPropAssignments shared &state ref { Whole = Some (testAssignment "Blend"); Slots = [||] }
    let prop = zone.Props.Get { Index = ref.Index; Generation = ref.Generation }
    Assert.Equal(Some (Surface.StaticShaderReference "Blend"), prop.State.Surfaces.Whole |> Option.map (fun assignment -> assignment.Shader.Value))
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) ->
        Assert.Equal(SplatMap.Blend, live.Roles.Blue)
        Assert.Equal<byte array>(map.Weights, live.Weights)
    | _ -> Assert.Fail "expected live roles updated"
    match roleRegisteredPaint state "painted" with
    | Some (SplatMap.Painted registered) -> Assert.Equal(SplatMap.Independent, registered.Roles.Blue)
    | _ -> Assert.Fail "registered role metadata must stay isolated from assignment changes"
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo, got %A" other)
    let restored = zone.Props.Get { Index = ref.Index; Generation = ref.Generation }
    Assert.Equal(Some (Surface.StaticShaderReference "Ind"), restored.State.Surfaces.Whole |> Option.map (fun assignment -> assignment.Shader.Value))
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) -> Assert.Equal(SplatMap.Independent, live.Roles.Blue)
    | _ -> Assert.Fail "expected live roles restored by undo"
    match roleRegisteredPaint state "painted" with
    | Some (SplatMap.Painted registered) -> Assert.Equal(SplatMap.Independent, registered.Roles.Blue)
    | _ -> Assert.Fail "registered role metadata unchanged"

[<Fact>]
let ``label rename and binding rebind undo without moving any sample bytes`` () =
    let shared, initial, zone, ref = roleTestPropRig ()
    let mutable state = initial
    let map = roleMap [| 10uy; 20uy; 30uy; 40uy |]
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    roleRegisterScene shared &state
    match Selection.editShaderDefinition shared &state "Ind" (roleWithLabelAndEndpoint state "Ind") with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) -> Assert.Equal<byte array>(map.Weights, live.Weights)
    | _ -> Assert.Fail "live paint must retain bytes"
    match roleRegisteredPaint state "painted" with
    | Some (SplatMap.Painted registered) -> Assert.Equal<byte array>(map.Weights, registered.Weights)
    | _ -> Assert.Fail "registered paint must retain bytes"
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo, got %A" other)
    let ground = groundOf state "Ind"
    Assert.Equal(Some "Polish", Surface.activeChannelName (Surface.channelDefinition ground.Channels SplatMap.Blue))
    Assert.Equal(Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)), ground.Roughness)
    match TestSupport.paintOf (Zone.getPropPaint zone ref) with
    | Some (SplatMap.Painted live) -> Assert.Equal<byte array>(map.Weights, live.Weights)
    | _ -> Assert.Fail "undo must not move live sample bytes"

let private layerRoleRig () =
    let assets =
        managerWith [] []
            [ "room", residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |] [| environmentPart "a" 0 1; environmentPart "b" 1 1 |] ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = gameplayState zone
    let library = roleTestLibrary ()
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    let overrideEntry : Surface.PartSurface =
        { Name = "b"; SubmeshIndex = 1; SubmeshCount = 1; Assignments = { Whole = Some (testAssignment "Ind"); Slots = [||] } }
    do Zone.setLayerSettings zone state.Physics assets layerId { layer.Settings with Shader = testAssignment "Ind"; PartSurfaces = [| overrideEntry |] }
    shared, state, zone, layerId

[<Fact>]
let ``whole-layer reassignment updates inheriting roles once leaves overrides and rejects atomically`` () =
    let shared, initial, zone, layerId = layerRoleRig ()
    let mutable state = initial
    let mapA = roleMap [| 100uy; 0uy; 50uy; 0uy |]
    let mapB = roleMap [| 100uy; 0uy; 60uy; 0uy |]
    match Zone.setPartPaint zone layerId "a" 0 1 (TestSupport.paintSetOf (Some (SplatMap.Painted mapA))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match Zone.setPartPaint zone layerId "b" 1 1 (TestSupport.paintSetOf (Some (SplatMap.Painted mapB))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let layer = (Zone.tryLayer zone layerId).Value
    let depth = state.Editor.Undo.Applied.Length
    do Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = testAssignment "Blend" }
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    let updated = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Some (Surface.StaticShaderReference "Blend"), updated.Settings.Shader.Shader)
    match TestSupport.paintOf (Zone.getPartPaint zone layerId "a" 0 1) with
    | Some (SplatMap.Painted paint) ->
        Assert.Equal(SplatMap.Blend, paint.Roles.Blue)
        Assert.Equal<byte array>(mapA.Weights, paint.Weights)
    | _ -> Assert.Fail "inheriting part role metadata should update"
    match TestSupport.paintOf (Zone.getPartPaint zone layerId "b" 1 1) with
    | Some (SplatMap.Painted paint) ->
        Assert.Equal(SplatMap.Independent, paint.Roles.Blue)
        Assert.Equal<byte array>(mapB.Weights, paint.Weights)
    | _ -> Assert.Fail "explicit override part role metadata should stay unchanged"
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo, got %A" other)
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Some (Surface.StaticShaderReference "Ind"), restored.Settings.Shader.Shader)
    match TestSupport.paintOf (Zone.getPartPaint zone layerId "a" 0 1) with
    | Some (SplatMap.Painted paint) -> Assert.Equal(SplatMap.Independent, paint.Roles.Blue)
    | _ -> Assert.Fail "expected inherited role restored"
    // Atomic rejection when any inheriting part would exceed the budget.
    let overMap = roleMap [| 150uy; 0uy; 150uy; 0uy |]
    match Zone.setPartPaint zone layerId "a" 0 1 (TestSupport.paintSetOf (Some (SplatMap.Painted overMap))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let beforeSettings = (Zone.tryLayer zone layerId).Value.Settings
    let beforeDepth = state.Editor.Undo.Applied.Length
    do Selection.setLayerSettings shared &state layerId { beforeSettings with Shader = testAssignment "Blend" }
    let message = Diagnostics.lastMessage ()
    Assert.Contains("Blend budget", message)
    Assert.Contains("Blue", message)
    let after = (Zone.tryLayer zone layerId).Value
    Assert.Equal(beforeSettings, after.Settings)
    Assert.Equal(beforeDepth, state.Editor.Undo.Applied.Length)
    match TestSupport.paintOf (Zone.getPartPaint zone layerId "a" 0 1) with
    | Some (SplatMap.Painted paint) -> Assert.Equal(SplatMap.Independent, paint.Roles.Blue)
    | _ -> Assert.Fail "no part role may change on rejection"

[<Fact>]
let ``unloaded layer role edits use stored metadata and reject unresolved candidate membership`` () =
    let shared, initial, zone, layerId = layerRoleRig ()
    let mutable state = initial
    // Make the layer unloaded while retaining its authored paint and settings.
    let layer = (Zone.tryLayer zone layerId).Value
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { layer.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
    let map = roleMap [| 100uy; 0uy; 50uy; 0uy |]
    match Zone.setPartPaint zone layerId "a" 0 1 (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    // A role-changing shared edit updates stored retained roles without residency.
    match Selection.editShaderDefinition shared &state "Ind" (roleWithBlue SplatMap.Blend state "Ind") with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    match TestSupport.paintOf (Zone.getPartPaint zone layerId "a" 0 1) with
    | Some (SplatMap.Painted paint) ->
        Assert.Equal(SplatMap.Blend, paint.Roles.Blue)
        Assert.Equal<byte array>(map.Weights, paint.Weights)
    | _ -> Assert.Fail "expected stored roles updated on the unloaded layer"
    // Candidate membership disagreement rejects a role change but allows a non-role edit.
    let shared2, initial2, zone2, layerId2 = layerRoleRig ()
    let mutable state2 = initial2
    let layer2 = (Zone.tryLayer zone2 layerId2).Value
    let entry : Surface.PartSurface =
        { Name = "a"
          SubmeshIndex = 0
          SubmeshCount = 1
          Assignments =
            { Whole = None
              Slots = [| { MaterialIndex = 0; Assignment = testAssignment "Ind2" } |] } }
    do Zone.setLayerSettings zone2 state2.Physics shared2.Assets layerId2 { layer2.Settings with Shader = testAssignment "Ind"; PartSurfaces = [| entry |] }
    let layer3 = (Zone.tryLayer zone2 layerId2).Value
    do Zone.setLayerSettings zone2 state2.Physics shared2.Assets layerId2 { layer3.Settings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone2 state2.Physics shared2.Assets
    match Zone.setPartPaint zone2 layerId2 "a" 0 1 (TestSupport.paintSetOf (Some (SplatMap.Painted map))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let libraryBefore = state2.Shaders
    match Selection.editShaderDefinition shared2 &state2 "Ind" (roleWithBlue SplatMap.Blend state2 "Ind") with
    | true -> Assert.Fail "unresolved candidate membership must reject the role change"
    | false -> ()
    let message = Diagnostics.lastMessage ()
    Assert.Contains("material-membership-unavailable", message)
    Assert.Contains("Blue", message)
    Assert.True(obj.ReferenceEquals(libraryBefore, state2.Shaders))
    // A label-only edit remains accepted on the same unloaded target.
    match Selection.editShaderDefinition shared2 &state2 "Ind" (roleWithLabelAndEndpoint state2 "Ind") with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()

// ── spec 131 grass contrast shared-definition edits ──

let private grassRig () : SharedState.SharedState * GameplayState.GameplayState =
    let shared = headlessShared ()
    let mutable state = stateWithZone (TestSupport.newZone ())
    let grass = TestSupport.grassSurface Surface.ImportedBase [||] Grass.defaultEffect
    Assert.True(Selection.createShaderDefinition shared &state "Grass" grass)
    shared, state

let private grassEffectOf (state: GameplayState.GameplayState) (name: string) : Grass.GrassEffect =
    match (ShaderLibrary.tryFind name state.Shaders).Value.Program with
    | Surface.Static (Surface.Grass (_, effect)) -> effect
    | _ -> failwith "expected a grass program"

let private editGrass
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (name: string)
    (change: Grass.GrassEffect -> Grass.GrassEffect) : bool =
    let definition = (ShaderLibrary.tryFind name state.Shaders).Value
    match definition.Program with
    | Surface.Static (Surface.Grass (ground, effect)) ->
        Selection.editShaderDefinition shared &state name (TestSupport.grassProgram ground (change effect))
    | _ -> failwith "expected a grass program"

[<Fact>]
let ``a grass contrast edit is one undo step and undo and redo restore it`` () =
    let shared, initial = grassRig ()
    let mutable state = initial
    let before = grassEffectOf state "Grass"
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = { effect.Contrast with ClumpContrast = SplatMap.ConstantValue 0.5f; Shading = { effect.Contrast.Shading with LeafGain = SplatMap.ConstantValue 4.0f } } }))
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    let edited = Grass.evaluateContrast Grass.zeroCoverage (grassEffectOf state "Grass").Contrast
    Assert.Equal(0.5f, edited.ClumpContrast)
    Assert.Equal(4.0f, edited.Shading.LeafGain)
    do Undo.undoHistory shared &state
    Assert.Equal(before, grassEffectOf state "Grass")
    do Undo.redoHistory shared &state
    Assert.Equal(edited, Grass.evaluateContrast Grass.zeroCoverage (grassEffectOf state "Grass").Contrast)

[<Fact>]
let ``a contrast-violating grass edit is refused naming the definition and setting`` () =
    let shared, initial = grassRig ()
    let mutable state = initial
    let library = state.Shaders
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    Assert.False(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = { effect.Contrast with ClumpContrast = SplatMap.ConstantValue 0.9f } }))
    let message = Diagnostics.lastMessage ()
    Assert.Contains("Grass", message)
    Assert.Contains("ClumpContrast", message)
    Assert.True(obj.ReferenceEquals(library, state.Shaders))
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    do Diagnostics.clear ()
    Assert.False(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = { effect.Contrast with Shading = { effect.Contrast.Shading with TipLighten = SplatMap.ConstantValue 0.7f } } }))
    let ordering = Diagnostics.lastMessage ()
    Assert.Contains("Grass", ordering)
    Assert.Contains("TipLighten", ordering)
    Assert.True(obj.ReferenceEquals(library, state.Shaders))
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``committing an unchanged contrast value records no history and changes no text`` () =
    let shared, initial = grassRig ()
    let mutable state = initial
    let program = (ShaderLibrary.tryFind "Grass" state.Shaders).Value.Program
    let text = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(Selection.editShaderDefinition shared &state "Grass" program)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal(text, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)

[<Fact>]
let ``contrast reset restores defaults in one step and is a no-op at defaults`` () =
    let shared, initial = grassRig ()
    let mutable state = initial
    let customised =
        { Grass.defaultEffect with
            Enabled = false
            Density = SplatMap.ConstantValue 300.0f
            MaxSlopeDegrees = SplatMap.ConstantValue 65.0f
            ColourMode = Grass.Tinted
            Tint = Vector3(0.9f, 0.8f, 0.7f)
            Custom = Vector3(0.2f, 0.4f, 0.6f)
            Contrast =
                { Grass.defaultContrast with
                    ClumpBrightness = SplatMap.ConstantValue 1.1f
                    ClumpContrast = SplatMap.ConstantValue 0.5f
                    ColourPatchScale = SplatMap.ConstantValue 0.4f
                    WarmTint = Vector3(0.9f, 0.7f, 0.4f)
                    Shading = { Grass.defaultShading with LeafGain = SplatMap.ConstantValue 4.0f; SlopeBias = SplatMap.ConstantValue 6.0f } } }
    let grass = TestSupport.grassSurface Surface.ImportedBase [||] customised
    Assert.True(Selection.editShaderDefinition shared &state "Grass" grass)
    Assert.Equal(customised, grassEffectOf state "Grass")
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = Grass.defaultContrast }))
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal({ customised with Contrast = Grass.defaultContrast }, grassEffectOf state "Grass")
    // Resetting again at the defaults records nothing and leaves the library reference alone.
    let before = state.Shaders
    Assert.True(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = Grass.defaultContrast }))
    Assert.True(obj.ReferenceEquals(before, state.Shaders))
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``duplicating a definition carries its contrast and renaming preserves it`` () =
    let shared, initial = grassRig ()
    let mutable state = initial
    let contrast =
        { Grass.defaultContrast with
            ClumpBrightness = SplatMap.ConstantValue 1.15f
            ClumpContrast = SplatMap.ConstantValue 0.6f
            Shading = { Grass.defaultShading with SlopeBias = SplatMap.ConstantValue 5.0f; TipLighten = SplatMap.ConstantValue 1.6f } }
    Assert.True(editGrass shared &state "Grass" (fun effect -> { effect with Contrast = contrast }))
    Assert.True(Selection.duplicateShaderDefinition shared &state "Grass" "Grass copy")
    Assert.Equal(contrast, (grassEffectOf state "Grass copy").Contrast)
    Assert.Equal(contrast, (grassEffectOf state "Grass").Contrast)
    // Editing the copy leaves the original untouched.
    Assert.True(editGrass shared &state "Grass copy" (fun effect -> { effect with Contrast = { contrast with ClumpContrast = SplatMap.ConstantValue 0.1f } }))
    Assert.Equal(contrast, (grassEffectOf state "Grass").Contrast)
    Assert.Equal(0.1f, (Grass.evaluateContrast Grass.zeroCoverage (grassEffectOf state "Grass copy").Contrast).ClumpContrast)
    Assert.True(Selection.renameShaderDefinition shared &state "Grass copy" "Grass renamed")
    Assert.Equal(0.1f, (Grass.evaluateContrast Grass.zeroCoverage (grassEffectOf state "Grass renamed").Contrast).ClumpContrast)

[<Fact>]
let ``standard to grass conversion is one undo step preserving ground bindings and paint`` () =
    let shared = headlessSharedWith (managerWith [] [ "crate", crateAsset () ] [])
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap = { Id = extraId; Name = "Height"; Channels = { SplatMap.Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let ground : Surface.Ground =
        { Base = Surface.ImportedBase
          PrimaryName = "Lawn"
          ExtraMaps = [| extra |]
          Channels = TestSupport.channelsOf
                        [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
                           TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
                        Map.empty
          Roughness = Some (SplatMap.PaintedValue ({ Map = SplatMap.Extra extraId; Channel = SplatMap.Red }, Surface.OriginalMaterial, 0.2f))
          Metallic = Some (SplatMap.ConstantValue 0.5f) }
    Assert.True(Selection.createShaderDefinition shared &state "Lawn" (TestSupport.standardProgram ground))
    let propRef = Zone.spawnProp zone state.Physics shared.Assets (entity "lawn") "crate"
    do Zone.setPropSurfaces zone propRef { Whole = Some (testAssignment "Lawn"); Slots = [||] }
    let primaryMap = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] SplatMap.allBlendRoles
    let extraMap = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] (TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent)
    let paints =
        Map.ofList
            [ SplatMap.Primary, SplatMap.Painted primaryMap
              SplatMap.Extra extraId, SplatMap.Painted extraMap ]
    match Zone.setPropPaint zone propRef paints with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(Selection.convertShaderToGrass shared &state "Lawn")
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
    | Surface.Static (Surface.Grass (keptGround, effect)) ->
        Assert.Equal(ground, keptGround)
        Assert.Equal(Grass.defaultEffect, effect)
    | _ -> Assert.Fail "expected a Grass program after conversion"
    let keptPaints = Zone.getPropPaint zone propRef
    match Map.tryFind SplatMap.Primary keptPaints, Map.tryFind (SplatMap.Extra extraId) keptPaints with
    | Some (SplatMap.Painted primary), Some (SplatMap.Painted extraPaint) ->
        Assert.Equal<byte array>(primaryMap.Weights, primary.Weights)
        Assert.Equal<byte array>(extraMap.Weights, extraPaint.Weights)
    | _ -> Assert.Fail "conversion must preserve paint samples byte-identically"
    // Undo restores the Standard program and redo returns the Grass program.
    do Undo.undoHistory shared &state
    Assert.Equal(Surface.Static (Surface.Standard ground), (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program)
    do Undo.redoHistory shared &state
    Assert.Equal(Surface.Static (Surface.Grass (ground, Grass.defaultEffect)), (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program)
    // Disabling is not a conversion; removing discards only the grass effect and keeps the ground.
    let disabled = { Grass.defaultEffect with Enabled = false; Density = SplatMap.ConstantValue 50.0f }
    match ShaderLibrary.tryEditGrass "Lawn" ground disabled state.Shaders with
    | Error reason -> Assert.Fail reason
    | Ok edited -> GameplayState.setShaderLibrary edited &state
    let beforeRemove = state.Editor.Undo.Applied.Length
    Assert.True(Selection.convertShaderToStandard shared &state "Lawn")
    Assert.Equal(beforeRemove + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(Surface.Static (Surface.Standard ground), (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program)
    do Undo.undoHistory shared &state
    Assert.Equal(Surface.Static (Surface.Grass (ground, disabled)), (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program)
    // Wrong-direction conversions are refused with no history step or library change.
    let libraryBefore = state.Shaders
    let depthBefore = state.Editor.Undo.Applied.Length
    Assert.False(Selection.convertShaderToGrass shared &state "Lawn")
    Assert.True(obj.ReferenceEquals(libraryBefore, state.Shaders))
    Assert.Equal(depthBefore, state.Editor.Undo.Applied.Length)
