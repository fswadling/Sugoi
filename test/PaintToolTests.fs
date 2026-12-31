module PaintToolTests

open System.Numerics
open Xunit
open Entity
open SplatMap
open TestSupport

let private brush channel : EditorState.PaintBrush =
    { Radius = 0.6f; Strength = 0.5f; Hardness = 0.5f; Channel = channel; Erase = false }

let private layeredLibrary () : ShaderLibrary.ShaderLibrary =
    let texture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let composition : Surface.Composition =
        { Lighting = Surface.Pbr
          Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = Some texture; Blue = None; Alpha = None } }
    match ShaderLibrary.tryCreate "LayeredGrass" composition testShaderLibrary with
    | Ok library -> library
    | Error reason -> failwith reason

let private rigWith (layered: bool) =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    if layered then
        let library = layeredLibrary ()
        zone.Library <- library
        state.Shaders <- library
    let ref = Zone.spawnProp zone state.Physics assets (entity "crate") "crate"
    if layered then
        do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "LayeredGrass"); Slots = [||] }
    state.Editor <- { state.Editor with Selection = Some ref; PaintBrush = brush Red; PaintDensity = 32.0f }
    shared, state, zone, ref

let private rig () = rigWith true

let private partRig () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let library = layeredLibrary ()
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "room" "room"
    Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let entry : Surface.PartSurface =
        { Name = "wall"
          SubmeshIndex = 0
          SubmeshCount = 1
          Assignments = { Whole = Some (testAssignment "LayeredGrass"); Slots = [||] } }
    let settings = { layer.Settings with Shader = testAssignment "LayeredGrass"; PartSurfaces = [| entry |] }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    let layer = (Zone.tryLayer zone layerId).Value
    let slots = layer.Parts.Slots
    let mutable index = -1
    for i in 0 .. slots.Length - 1 do
        if index < 0 && slots.[i].Alive then index <- i
    let ref = Entity.partRef layer.PartEpoch (uint32 index) slots.[index].Generation
    state.Editor <- { state.Editor with Selection = Some ref }
    shared, state, zone, layerId, ref

let private target (state: GameplayState.GameplayState) =
    match PaintTool.resolveTarget state with
    | Ok target -> target
    | Error reason -> failwith reason

let private startTarget (state: byref<GameplayState.GameplayState>) =
    match PaintTool.startStroke &state with
    | Error reason -> failwith reason
    | Ok () -> ()

let private paintInput (leftDown: bool) (leftPressed: bool) (leftReleased: bool) (x: float32) (y: float32) : Input.Input =
    { MouseX = x
      MouseY = y
      MouseDX = 0.0f
      MouseDY = 0.0f
      LeftDown = leftDown
      LeftPressed = leftPressed
      LeftReleased = leftReleased
      RightDown = false
      Held = Input.KeyMask.zero
      Pressed = Input.KeyMask.zero }

let private sumWeights (map: SplatMap.Map) : int =
    let mutable total = 0
    for value in map.Weights do total <- total + int value
    total

[<Fact>]
let ``first stroke creates a draft and cancel restores unpainted state`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    do startTarget &state
    let target =
        match PaintTool.resolveTarget state with
        | Ok target -> target
        | Error reason -> failwith reason
    Assert.Contains(SplatMap.Red, target.Channels)
    Assert.Contains(SplatMap.Green, target.Channels)
    Assert.DoesNotContain(SplatMap.Blue, target.Channels)
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone target stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.True(stroke.Changed)
    let map = stroke.Draft.Value
    Assert.True(sumWeights map > 0)
    Assert.Equal(Some (Painted map), Zone.getPropPaint zone ref)
    PaintTool.cancelStroke &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)

[<Fact>]
let ``painting rejects ordinary surfaces and disabled channels`` () =
    let _, initial, _, _ = rigWith false
    let mutable state = initial
    match PaintTool.startStroke &state with
    | Error reason -> Assert.Contains("layered", reason)
    | Ok () -> Assert.Fail "an ordinary surface must not accept paint"
    let _, initial, _, _ = rig ()
    let mutable state = initial
    state.Editor <- { state.Editor with PaintBrush = brush Blue }
    match PaintTool.startStroke &state with
    | Error reason -> Assert.Contains("not enabled", reason)
    | Ok () -> Assert.Fail "a disabled channel must not accept paint"

[<Fact>]
let ``second stroke preserves existing channel coverage in the draft`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    do startTarget &state
    let target =
        match PaintTool.resolveTarget state with
        | Ok target -> target
        | Error reason -> failwith reason
    do PaintTool.applyHitToStroke zone target state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.completeStroke shared &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    match List.tryHead state.Editor.Undo.Applied with
    | Some (Command.PropPaintPatch (_, _, _, _, changes)) ->
        Assert.True(changes.Length > 0)
        Assert.True(changes.Length < 32 * 32)
    | Some (Command.PropPaintSet _) -> Assert.Fail "ordinary stroke history must use compact patches"
    | _ -> Assert.Fail "expected a paint history step"
    match Zone.getPropPaint zone ref with
    | Some (Painted first) ->
        let mutable red = 0
        for i in 0 .. first.Width * first.Height - 1 do red <- red + int first.Weights.[i * 4]
        Assert.True(red > 0)
        state.Editor <- { state.Editor with PaintBrush = brush Green }
        do startTarget &state
        let target =
            match PaintTool.resolveTarget state with
            | Ok target -> target
            | Error reason -> failwith reason
        do PaintTool.applyHitToStroke zone target state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
        let second = state.Editor.PaintStroke.Value.Draft.Value
        let mutable redAfter = 0
        let mutable greenAfter = 0
        for i in 0 .. second.Width * second.Height - 1 do
            redAfter <- redAfter + int second.Weights.[i * 4]
            greenAfter <- greenAfter + int second.Weights.[i * 4 + 1]
        // Painting Green proportionally reduces previously painted Red (replacement, not addition).
        Assert.InRange(redAfter, 1, red - 1)
        Assert.True(greenAfter > 0)
        PaintTool.cancelStroke &state
        Assert.Equal(Some (Painted first), Zone.getPropPaint zone ref)
    | _ -> Assert.Fail "expected committed paint"

[<Fact>]
let ``release after a miss still commits accumulated changes and Reset Paint undoes`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    do startTarget &state
    let target =
        match PaintTool.resolveTarget state with
        | Ok target -> target
        | Error reason -> failwith reason
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone target stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    // Cursor moves off the target before release: a miss clears the interpolation anchor only.
    do PaintTool.applyHitToStroke zone target stroke None
    Assert.True(stroke.Changed)
    Assert.True(stroke.LastHit.IsNone)
    PaintTool.completeStroke shared &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    let committed = Zone.getPropPaint zone ref
    Assert.True(committed.IsSome)
    let depth = state.Editor.Undo.Applied.Length
    match PaintTool.resetPaint shared &state with
    | Error reason -> Assert.Fail reason
    | Ok () ->
        Assert.True((Zone.getPropPaint zone ref).IsNone)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        match Undo.tryUndoHistory shared &state with
        | Undo.HistoryChange -> Assert.Equal(committed, Zone.getPropPaint zone ref)
        | other -> Assert.Fail (sprintf "expected undo to restore paint, got %A" other)

[<Fact>]
let ``damaged paint refuses painting and retry is refused for healthy paint`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    let reference : Reference =
        { Hash = String.replicate 64 "a"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1 }
    match Zone.setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match PaintTool.startStroke &state with
    | Error reason -> Assert.Contains("damaged", reason)
    | Ok () -> Assert.Fail "painting damaged paint must be refused"
    Assert.True(state.Editor.PaintStroke.IsNone)
    // A healthy map cannot be retried (Retry Load is offered only for damaged paint).
    let healthy = emptyMap 1 1
    ignore (Zone.setPropPaint zone ref (Some (Painted healthy)))
    match PaintTool.retryLoad shared &state with
    | Error reason -> Assert.Contains("not damaged", reason)
    | Ok () -> Assert.Fail "retry must not accept healthy paint"

[<Fact>]
let ``Retry Load restores damaged paint without changing either history stack`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, ref = rig ()
        let mutable state = initial
        let map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
              Width = 1; Height = 1; Weights = [| 40uy; 0uy; 0uy; 0uy |] }
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            // Leave a non-empty redo stack to prove recovery preserves history.
            Undo.commit shared &state (Command.PropPaintSet (state.ActiveZone, ref, None, None))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to build redo, got %A" other)
            ignore (Zone.setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))))
            let before = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
            match PaintTool.retryLoad shared &state with
            | Error reason -> Assert.Fail reason
            | Ok () ->
                Assert.Equal(before, (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length))
                match Zone.getPropPaint zone ref with
                | Some (Painted restored) -> Assert.True(sameMap map restored)
                | _ -> Assert.Fail "expected restored paint")

[<Fact>]
let ``unrelated layer edit undo and redo preserve recovered paint`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, layerId, _ = partRig ()
        let mutable state = initial
        let map = emptyMap 1 1
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Damaged (reference, "payload is missing"))) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            let layer = (Zone.tryLayer zone layerId).Value
            let beforeSettings = layer.Settings
            let afterSettings = { beforeSettings with Visible = false }
            Undo.commit shared &state (Command.LayerSettingsSet (state.ActiveZone, layerId, beforeSettings, afterSettings))
            Assert.False((Zone.tryLayer zone layerId).Value.Settings.Visible)
            match PaintTool.retryLoad shared &state with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "wall" 0 1))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to restore visibility, got %A" other)
            Assert.True((Zone.tryLayer zone layerId).Value.Settings.Visible)
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "wall" 0 1))
            match Undo.tryRedoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected redo to restore visibility, got %A" other)
            Assert.False((Zone.tryLayer zone layerId).Value.Settings.Visible)
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "wall" 0 1)))

[<Fact>]
let ``undoing duplication preserves recovered paint on unrelated parts`` () =
    withTempDir (fun _ ->
        let assets =
            managerWith [] []
                [ "room", residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |] [| environmentPart "a" 0 1; environmentPart "b" 1 1 |] ]
        let shared = headlessSharedWith assets
        let zone = newZone ()
        let mutable state = stateWithZone zone
        let library = layeredLibrary ()
        zone.Library <- library
        state.Shaders <- library
        let layerId = installLinked zone state.Physics assets "room" "room"
        Zone.setLayerLink zone state.Physics layerId Editable
        let layer = (Zone.tryLayer zone layerId).Value
        let entry name submeshIndex : Surface.PartSurface =
            { Name = name
              SubmeshIndex = submeshIndex
              SubmeshCount = 1
              Assignments = { Whole = Some (testAssignment "LayeredGrass"); Slots = [||] } }
        let settings = { layer.Settings with Shader = testAssignment "LayeredGrass"; PartSurfaces = [| entry "a" 0; entry "b" 1 |] }
        do Zone.setLayerSettings zone state.Physics assets layerId settings
        let layer = (Zone.tryLayer zone layerId).Value
        let slots = layer.Parts.Slots
        let mutable bRef = Entity.partRef layer.PartEpoch 0u 0u
        for i in 0 .. slots.Length - 1 do
            if slots.[i].Alive then
                let r = Entity.partRef layer.PartEpoch (uint32 i) slots.[i].Generation
                if (Zone.tryEntityAt zone r).Value.Name = "b" then bRef <- r
        let map = emptyMap 1 1
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            match Zone.setPartPaint zone layerId "a" 0 1 (Some (Damaged (reference, "payload is missing"))) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            match Zone.setPartPaint zone layerId "b" 1 1 (Some (Painted map)) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Spawning.duplicate shared &state bRef (entity "b copy")
            Assert.Equal(3, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            match PaintTool.retryStoredPartPaint shared &state layerId "a" 0 1 with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "a" 0 1))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to remove the duplicate, got %A" other)
            Assert.Equal(2, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "a" 0 1))
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "b" 1 1))
            match Undo.tryRedoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected redo to restore the duplicate, got %A" other)
            Assert.Equal(3, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "a" 0 1))
            Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId "b" 1 1)))

[<Fact>]
let ``undoing Reset Paint preserves staging equality regardless of paint entry order`` () =
    let assets =
        managerWith [] []
            [ "room", residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |] [| environmentPart "a" 0 1; environmentPart "b" 1 1 |] ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let library = layeredLibrary ()
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "room" "room"
    Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let entry name submeshIndex : Surface.PartSurface =
        { Name = name
          SubmeshIndex = submeshIndex
          SubmeshCount = 1
          Assignments = { Whole = Some (testAssignment "LayeredGrass"); Slots = [||] } }
    let settings = { layer.Settings with Shader = testAssignment "LayeredGrass"; PartSurfaces = [| entry "a" 0; entry "b" 1 |] }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    let map = emptyMap 1 1
    match Zone.setPartPaint zone layerId "a" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match Zone.setPartPaint zone layerId "b" 1 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let original = ScenarioZone.captureStaging zone
    match PaintTool.resetStoredPartPaint shared &state layerId "a" 0 1 with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo to restore paint, got %A" other)
    let restored = ScenarioZone.captureStaging zone
    let names = restored.Layers.[0].Settings.PartPaints |> Array.map (fun entry -> entry.Name) |> Array.toList
    Assert.Equal<string list>([ "b"; "a" ], names)
    Assert.True(ScenarioZone.sameStaging original restored)

[<Fact>]
let ``deleting and undoing a painted part restores surfaces paint and rendered slice`` () =
    let shared, initial, zone, layerId, ref = partRig ()
    let mutable state = initial
    let map = emptyMap 1 1
    match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Selection.deleteRef shared &state ref
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(0u, layer.Parts.Count)
    Assert.True((Zone.tryEntityAt zone ref).IsNone)
    Assert.Empty(layer.Settings.PartSurfaces)
    Assert.Empty(layer.Settings.PartPaints)
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo to restore the part, got %A" other)
    let restoredLayer = (Zone.tryLayer zone layerId).Value
    Assert.Contains(restoredLayer.Settings.PartSurfaces, fun entry -> entry.Name = "wall")
    Assert.Contains(restoredLayer.Settings.PartPaints, fun entry -> entry.Name = "wall")
    let mutable restored = None
    restoredLayer.Parts.IteriAlive (fun _ _ part -> if restored.IsNone then restored <- Some part)
    match restored with
    | Some part ->
        Assert.True(part.Renderer.Slice.Length > 0)
        let entry = part.Renderer.Slice.[0]
        Assert.Equal("LayeredGrass", entry.LayeredKey)
        Assert.True(entry.PaintKey.Length > 0)
        Assert.Equal(Surface.Technique.StaticLayeredPbr, entry.Technique)
    | None -> Assert.Fail "expected the restored part"

[<Fact>]
let ``Reset Paint of stored part cancels an active stroke before capturing its paint`` () =
    let shared, initial, zone, layerId, _ = partRig ()
    let mutable state = initial
    let original = emptyMap 1 1
    match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted original)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    state.Editor <- { state.Editor with PaintBrush = brush Red }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.True(stroke.Changed)
    Assert.False(samePaint (Some (Painted original)) (Zone.getPartPaint zone layerId "wall" 0 1))
    match PaintTool.resetStoredPartPaint shared &state layerId "wall" 0 1 with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPartPaint zone layerId "wall" 0 1).IsNone)
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo to restore the pre-stroke paint, got %A" other)
    Assert.True(samePaint (Some (Painted original)) (Zone.getPartPaint zone layerId "wall" 0 1))

[<Fact>]
let ``Retry Load of stored part cancels an active stroke and restores its pre-stroke paint`` () =
    withTempDir (fun _ ->
        let assets =
            managerWith [] []
                [ "room", residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |] [| environmentPart "a" 0 1; environmentPart "b" 1 1 |] ]
        let shared = headlessSharedWith assets
        let zone = newZone ()
        let mutable state = stateWithZone zone
        let library = layeredLibrary ()
        zone.Library <- library
        state.Shaders <- library
        let layerId = installLinked zone state.Physics assets "room" "room"
        Zone.setLayerLink zone state.Physics layerId Editable
        let layer = (Zone.tryLayer zone layerId).Value
        let entry name submeshIndex : Surface.PartSurface =
            { Name = name
              SubmeshIndex = submeshIndex
              SubmeshCount = 1
              Assignments = { Whole = Some (testAssignment "LayeredGrass"); Slots = [||] } }
        let settings = { layer.Settings with Shader = testAssignment "LayeredGrass"; PartSurfaces = [| entry "a" 0; entry "b" 1 |] }
        do Zone.setLayerSettings zone state.Physics assets layerId settings
        let layer = (Zone.tryLayer zone layerId).Value
        let slots = layer.Parts.Slots
        let mutable bRef = Entity.partRef layer.PartEpoch 0u 0u
        for i in 0 .. slots.Length - 1 do
            if slots.[i].Alive then
                let r = Entity.partRef layer.PartEpoch (uint32 i) slots.[i].Generation
                if (Zone.tryEntityAt zone r).Value.Name = "b" then bRef <- r
        let recovered = { emptyMap 1 1 with Weights = [| 40uy; 0uy; 0uy; 0uy |] }
        let original = emptyMap 1 1
        match PaintStore.writeMap "." recovered with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            match Zone.setPartPaint zone layerId "a" 0 1 (Some (Damaged (reference, "payload is missing"))) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            match Zone.setPartPaint zone layerId "b" 1 1 (Some (Painted original)) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            state.Editor <- { state.Editor with Selection = Some bRef; PaintBrush = brush Red }
            do startTarget &state
            let resolved = target state
            let stroke = state.Editor.PaintStroke.Value
            do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
            Assert.True(stroke.Changed)
            Assert.False(samePaint (Some (Painted original)) (Zone.getPartPaint zone layerId "b" 1 1))
            let depth = state.Editor.Undo.Applied.Length
            match PaintTool.retryStoredPartPaint shared &state layerId "a" 0 1 with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True(state.Editor.PaintStroke.IsNone)
            Assert.Equal(depth, state.Editor.Undo.Applied.Length)
            Assert.True(samePaint (Some (Painted original)) (Zone.getPartPaint zone layerId "b" 1 1))
            Assert.True(samePaint (Some (Painted recovered)) (Zone.getPartPaint zone layerId "a" 0 1)))

[<Fact>]
let ``stored paint names block part rename and duplication reuse`` () =
    let shared, initial, zone, layerId, ref = partRig ()
    let mutable state = initial
    let map = emptyMap 1 1
    match Zone.setPartPaint zone layerId "ghost" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let layer = (Zone.tryLayer zone layerId).Value
    Assert.False(Zone.partNameAvailable layer "ghost")
    match Selection.renameRef shared &state ref "ghost" with
    | Error reason -> Assert.Contains("already used", reason)
    | Ok _ -> Assert.Fail "renaming onto an orphaned paint key must be refused"

[<Fact>]
let ``a failed paint upload cancels the stroke without history or stored paint`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    let store = PaintStore.create System.IntPtr.Zero
    state.PaintStore <- Some store
    do startTarget &state
    let target =
        match PaintTool.resolveTarget state with
        | Ok target -> target
        | Error reason -> failwith reason
    do PaintTool.applyHitToStroke zone target state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let key = state.Editor.PaintStroke.Value.Key
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    GameplayScreen.handlePaintFailure &state store key "upload failed"
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("upload failed", Diagnostics.lastMessage ())

[<Fact>]
let ``brush settings are captured for the duration of a stroke`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 1.0f; Hardness = 1.0f; Channel = Red; Erase = false } }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    // Mutating the editor brush mid-stroke changes preview/subsequent strokes only.
    state.Editor <- { state.Editor with PaintBrush = { Radius = 5.0f; Strength = 1.0f; Hardness = 1.0f; Channel = Green; Erase = false } }
    do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let draft = stroke.Draft.Value
    let mutable red = 0
    let mutable green = 0
    for i in 0 .. draft.Width * draft.Height - 1 do
        red <- red + int draft.Weights.[i * 4]
        green <- green + int draft.Weights.[i * 4 + 1]
    Assert.True(red > 0)
    Assert.Equal(0, green)
    // The captured radius bounds coverage; the later 5m editor radius must not paint corners.
    Assert.Equal(0uy, draft.Weights.[0])
    Assert.Equal(0uy, draft.Weights.[1])
    PaintTool.cancelStroke &state
    Assert.True((Zone.getPropPaint zone ref).IsNone)

[<Fact>]
let ``an initial miss does not start a stroke and dragging onto the target does not paint`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    state.Editor <- { state.Editor with PaintMode = true }
    PaintTool.update shared (paintInput false true false 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    // Dragging onto the surface without a fresh press still does not begin a stroke.
    PaintTool.update shared (paintInput true false false 400.0f 300.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    // A fresh press on the target starts and paints normally.
    PaintTool.update shared (paintInput true true false 400.0f 300.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsSome)
    Assert.True((Zone.getPropPaint zone ref).IsSome)
    PaintTool.cancelStroke &state

[<Fact>]
let ``release processes the final cursor position before committing`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    state.Editor <- { state.Editor with PaintMode = true }
    do startTarget &state
    let depth = state.Editor.Undo.Applied.Length
    PaintTool.update shared (paintInput false false true 400.0f 300.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsSome)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``release outside the target still commits accumulated changes`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    state.Editor <- { state.Editor with PaintMode = true }
    do startTarget &state
    let resolved = target state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let depth = state.Editor.Undo.Applied.Length
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsSome)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``unpainted density is tracked per target and planned footprint reports reduction`` () =
    let _, initial, _, _ = rig ()
    let mutable state = initial
    let resolved = target state
    state.Editor <- { state.Editor with PaintDensities = Map.add resolved.Key 8.0f state.Editor.PaintDensities; PaintDensity = 16.0f }
    let plan =
        match PaintTool.plannedFootprint state resolved with
        | Ok plan -> plan
        | Error reason -> failwith reason
    Assert.Equal(8.0f, plan.Density)
    Assert.Equal(8, max plan.Width plan.Height)
    let other = { resolved with Key = PaintTarget.targetKey 99UL (PaintTarget.PropScope (Entity.propRef 9u 0u)) }
    Assert.Equal(16.0f, PaintTool.targetDensity state other)
    do startTarget &state
    Assert.Equal(8.0f, state.Editor.PaintStroke.Value.Density)
    PaintTool.cancelStroke &state
    let largeBounds : Gltf.Bounds = { Min = Vector3.Zero; Max = Vector3(200.0f, 1.0f, 200.0f) }
    let large = { other with Bounds = largeBounds; WorldTransform = Matrix4x4.Identity }
    let largeState = { state with Editor = { state.Editor with PaintDensities = Map.empty; PaintDensity = 32.0f } }
    match PaintTool.plannedFootprint largeState large with
    | Ok largest ->
        Assert.True(largest.Reduced)
        Assert.Equal(4096, max largest.Width largest.Height)
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``ineffective strokes do not create or attach a paint map`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    let resolved = target state
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 0.0f; Hardness = 0.5f; Channel = Red; Erase = false } }
    do startTarget &state
    let zeroStrength = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved zeroStrength (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.False(zeroStrength.Changed)
    Assert.True(zeroStrength.Draft.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    PaintTool.cancelStroke &state
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 1.0f; Hardness = 0.5f; Channel = Red; Erase = true } }
    do startTarget &state
    let eraseEmpty = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved eraseEmpty (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.False(eraseEmpty.Changed)
    Assert.True(eraseEmpty.Draft.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    PaintTool.cancelStroke &state

[<Fact>]
let ``ambiguous parts retain stored paint without rendering it`` () =
    let assets =
        managerWith [] [] [ "twins", residentAsset "twins" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |] ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let library = layeredLibrary ()
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "twins" "twins"
    Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let settings = { layer.Settings with Shader = testAssignment "LayeredGrass" }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    let map = emptyMap 1 1
    match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let updated = (Zone.tryLayer zone layerId).Value
    match EnvironmentLayer.findPartPaint updated.Settings.PartPaints "wall" 0 1 with
    | ValueSome entry -> Assert.Equal(Some (Painted map), entry.Paint)
    | ValueNone -> Assert.Fail "stored paint entry was not retained"
    let slots = updated.Parts.Slots
    let mutable seen = 0
    for i in 0 .. slots.Length - 1 do
        if slots.[i].Alive then
            seen <- seen + 1
            let slice = slots.[i].Value.Renderer.Slice
            Assert.True(slice.Length > 0)
            Assert.Equal("LayeredGrass", slice.[0].LayeredKey)
            Assert.Equal("", slice.[0].PaintKey)
    Assert.Equal(2, seen)

[<Fact>]
let ``paint GPU targets exclude orphaned and unloaded layer entries`` () =
    let shared, initial, zone, layerId, ref = partRig ()
    let mutable state = initial
    let map = emptyMap 1 1
    match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match Zone.setPartPaint zone layerId "ghost" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let keys = ResizeArray<string>()
    let collect () =
        keys.Clear()
        let requirements = PaintRequirements.collect zone
        for target in requirements.Targets do keys.Add target.Key
    let wallKey = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layerId, "wall", 0, 1))
    let firstRequirements = PaintRequirements.cached zone
    let repeatedRequirements = PaintRequirements.cached zone
    Assert.True(obj.ReferenceEquals(firstRequirements, repeatedRequirements))
    Assert.Equal<string list>([ wallKey ], firstRequirements.Targets |> Array.map (fun target -> target.Key) |> Array.toList)
    Assert.Equal<struct (string * string) array>([| struct ("LayeredGrass", wallKey) |], firstRequirements.Pairs)
    // Unload through the real reconciliation path: renderer attachments clear while authored paint stays.
    let layer = (Zone.tryLayer zone layerId).Value
    let unloadedSettings = { layer.Settings with Streaming = Manual false }
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId unloadedSettings
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    let unloadedLayer = (Zone.tryLayer zone layerId).Value
    Assert.Equal(LayerState.Unloaded, unloadedLayer.State)
    let slots = unloadedLayer.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        if slots.[i].Alive then Assert.True(isNull (box slots.[i].Value.Renderer.Asset))
    match PaintTool.resolveTarget state with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "an unloaded layer must not resolve a paint target"
    collect ()
    Assert.Empty(keys)
    let unloaded = PaintRequirements.cached zone
    Assert.False(obj.ReferenceEquals(firstRequirements, unloaded))
    Assert.Empty(unloaded.Targets)
    Assert.Empty(unloaded.Pairs)
    Assert.Equal(2, unloadedLayer.Settings.PartPaints.Length)
    // Reset and undo mutate authored paint without touching cleared renderers.
    match PaintTool.resetStoredPartPaint shared &state layerId "wall" 0 1 with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.Equal(1, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo to restore paint, got %A" other)
    Assert.Equal(2, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
    // Re-enabling restores the layer and its GPU paint requirements.
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId layer.Settings
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone layerId).Value.State)
    state.Editor <- { state.Editor with Selection = Some ref }
    match PaintTool.resolveTarget state with
    | Ok target -> Assert.Equal(Some (Painted map), target.Paint)
    | Error reason -> Assert.Fail reason
    let restored = PaintRequirements.cached zone
    Assert.Equal<string list>([ wallKey ], restored.Targets |> Array.map (fun target -> target.Key) |> Array.toList)
    Assert.Equal<struct (string * string) array>([| struct ("LayeredGrass", wallKey) |], restored.Pairs)
