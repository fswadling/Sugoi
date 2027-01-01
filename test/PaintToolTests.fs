module PaintToolTests

open System.Numerics
open Xunit
open Entity
open SplatMap
open TestSupport

let private brush channel : EditorState.PaintBrush =
    { Radius = 0.6f; Strength = 0.5f; Hardness = 0.5f; Channel = channel; Erase = false; TargetCoverage = 1.0f }

let private layeredLibrary () : ShaderLibrary.ShaderLibrary =
    let texture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let composition : Surface.Composition =
        { Lighting = Surface.Pbr
          Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = Some texture; Blue = None; Alpha = None; Channels = [||]; Roughness = None; Metallic = None; Grass = None } }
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
    | Some (Command.PropPaintPatch (_, _, _, _, _, changes)) ->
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
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = allBlendRoles }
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
              Width = 1; Height = 1; Weights = [| 40uy; 0uy; 0uy; 0uy |]; Roles = allBlendRoles }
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
let ``Retry Load rejects recovered paint that exceeds the effective Blend budget`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, ref = rig ()
        let mutable state = initial
        let surface =
            TestSupport.noTextureLayered
                [| TestSupport.declaration Blue "Polish" Blend |]
                None None
        let library = addLayeredDefinition "Conflict" (TestSupport.layeredComposition Surface.Pbr surface) ShaderLibrary.empty
        zone.Library <- library
        state.Shaders <- library
        do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "Conflict"); Slots = [||] }
        let map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
              Width = 1; Height = 1
              Weights = [| 255uy; 0uy; 204uy; 0uy |]
              Roles = TestSupport.rolesOf Blend Blend Independent Blend }
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            ignore (Zone.setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))))
            match PaintTool.retryLoad shared &state with
            | Error reason ->
                Assert.Contains("Blend budget", reason)
                match Zone.getPropPaint zone ref with
                | Some (Damaged _) -> ()
                | _ -> Assert.Fail "failed recovery must preserve the damaged reference"
            | Ok () -> Assert.Fail "recovery exceeding the effective Blend budget must be rejected")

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
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 1.0f; Hardness = 1.0f; Channel = Red; Erase = false; TargetCoverage = 1.0f } }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    // Mutating the editor brush mid-stroke changes preview/subsequent strokes only.
    state.Editor <- { state.Editor with PaintBrush = { Radius = 5.0f; Strength = 1.0f; Hardness = 1.0f; Channel = Green; Erase = false; TargetCoverage = 1.0f } }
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
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 0.0f; Hardness = 0.5f; Channel = Red; Erase = false; TargetCoverage = 1.0f } }
    do startTarget &state
    let zeroStrength = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved zeroStrength (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.False(zeroStrength.Changed)
    Assert.True(zeroStrength.Draft.IsNone)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    PaintTool.cancelStroke &state
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 1.0f; Hardness = 0.5f; Channel = Red; Erase = true; TargetCoverage = 1.0f } }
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
let ``ambiguous live parts still validate stored paint against shared role edits`` () =
    let assets =
        managerWith [] [] [ "twins", residentAsset "twins" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |] ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let surface role =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" role |]
            None None
    let oldLibrary = addLayeredDefinition "L" (TestSupport.layeredComposition Surface.Pbr (surface Independent)) ShaderLibrary.empty
    let newLibrary = addLayeredDefinition "L" (TestSupport.layeredComposition Surface.Pbr (surface Blend)) ShaderLibrary.empty
    zone.Library <- oldLibrary
    state.Shaders <- oldLibrary
    let layerId = installLinked zone state.Physics assets "twins" "twins"
    Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let settings = { layer.Settings with Shader = testAssignment "L" }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    let map = mapWith 1 1 [| 255uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    match Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match ShaderUses.planLiveRoleUpdates oldLibrary newLibrary [ GameplayState.startZone, zone ] with
    | Error reason -> Assert.Contains("Blend budget", reason)
    | Ok _ -> Assert.Fail "ambiguous stored paint must participate in shared role validation"

[<Fact>]
let ``Retry Load recovers stored paint for missing and ambiguous parts`` () =
    withTempDir (fun _ ->
        let assets =
            managerWith [] []
                [ "twins",
                  residentAsset "twins" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |] ]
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
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            for name in [ "wall"; "ghost" ] do
                match Zone.setPartPaint zone layerId name 0 1 (Some (Damaged (reference, "payload is missing"))) with
                | Error reason -> Assert.Fail reason
                | Ok () -> ()
                match PaintTool.retryStoredPartPaint shared &state layerId name 0 1 with
                | Error reason -> Assert.Fail (sprintf "%s: %s" name reason)
                | Ok () ->
                    Assert.True(samePaint (Some (Painted map)) (Zone.getPartPaint zone layerId name 0 1)))

[<Fact>]
let ``layer reassignment and override removal validate ambiguous stored paint`` () =
    let assets =
        managerWith [] []
            [ "twins",
              residentAsset "twins" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |] ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let surface role =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" role |]
            None None
    let library =
        addLayeredDefinition "Ind" (TestSupport.layeredComposition Surface.Pbr (surface Independent)) ShaderLibrary.empty
        |> addLayeredDefinition "Blend" (TestSupport.layeredComposition Surface.Pbr (surface Blend))
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "twins" "twins"
    Zone.setLayerLink zone state.Physics layerId Editable
    let baseSettings = { (Zone.tryLayer zone layerId).Value.Settings with Shader = testAssignment "Ind" }
    do Zone.setLayerSettings zone state.Physics assets layerId baseSettings
    let overBudget = mapWith 1 1 [| 255uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    do ignore (Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted overBudget)))
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    Selection.setLayerSettings shared &state layerId { baseSettings with Shader = testAssignment "Blend" }
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("Blend budget", Diagnostics.lastMessage ())
    Assert.True(samePaint (Some (Painted overBudget)) (Zone.getPartPaint zone layerId "wall" 0 1))
    // A safe conversion within budget updates the retained role, including when removing a part override
    // exposes a Blend parent.
    let safeMap = mapWith 1 1 [| 0uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    do ignore (Zone.setPartPaint zone layerId "wall" 0 1 (Some (Painted safeMap)))
    let overrideEntry : Surface.PartSurface =
        { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = { Whole = Some (testAssignment "Ind"); Slots = [||] } }
    let currentSettings = (Zone.tryLayer zone layerId).Value.Settings
    let withOverride = { currentSettings with Shader = testAssignment "Blend"; PartSurfaces = [| overrideEntry |] }
    let withoutOverride = { currentSettings with Shader = testAssignment "Blend"; PartSurfaces = [||] }
    do Zone.setLayerSettings zone state.Physics assets layerId withOverride
    Selection.setLayerSettings shared &state layerId withoutOverride
    match Zone.getPartPaint zone layerId "wall" 0 1 with
    | Some (Painted updated) ->
        Assert.Equal(Blend, updated.Roles.Blue)
        Assert.Equal<byte array>(safeMap.Weights, updated.Weights)
    | _ -> Assert.Fail "safe override removal must preserve stored paint and update its retained role"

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

// ── spec 128 target coverage, mixed roles, no-map bindings and requirements refresh ──

let private brushWith (channel: PaintChannel) (erase: bool) (strength: float32) (targetCoverage: float32) : EditorState.PaintBrush =
    { Radius = 0.6f; Strength = strength; Hardness = 0.5f; Channel = channel; Erase = erase; TargetCoverage = targetCoverage }

let private libraryWithSurface (name: string) (surface: Surface.LayeredSurface) : ShaderLibrary.ShaderLibrary =
    addLayeredDefinition name (TestSupport.layeredComposition Surface.Pbr surface) testShaderLibrary

let private layeredRigWithProps
    (library: ShaderLibrary.ShaderLibrary)
    (shaderName: string)
    (density: float32)
    (count: int) : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * EntityRef array =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    zone.Library <- library
    state.Shaders <- library
    let refs =
        Array.init count (fun index ->
            let ref = Zone.spawnProp zone state.Physics assets (entity (sprintf "crate%d" index)) "crate"
            do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment shaderName); Slots = [||] }
            ref)
    state.Editor <- { state.Editor with Selection = Some refs.[0]; PaintBrush = brush Red; PaintDensity = density }
    shared, state, zone, refs

let private paintPoint (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) (point: Vector3) : unit =
    let target =
        match PaintTool.resolveTarget state with
        | Ok target -> target
        | Error reason -> failwith reason
    do PaintTool.applyHitToStroke zone target state.Editor.PaintStroke.Value (Some point)

let private commitAt (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) (point: Vector3) : unit =
    match PaintTool.startStroke &state with
    | Error reason -> failwith reason
    | Ok () -> ()
    do paintPoint &state zone point
    PaintTool.completeStroke shared &state

let private center = Vector3(0.5f, 0.5f, 0.5f)

let private propPaintOf (zone: Zone.Zone) (ref: EntityRef) : SplatMap.Map =
    match Zone.getPropPaint zone ref with
    | Some (Painted map) -> map
    | other -> failwithf "expected painted map, got %A" other

[<Fact>]
let ``painting refuses declared-but-unused channels and conflicting slot role targets`` () =
    let unused = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let library = libraryWithSurface "L" unused
    let _, initial, _, _ = layeredRigWithProps library "L" 1.0f 1
    let mutable state = initial
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 1.0f }
    match PaintTool.startStroke &state with
    | Error reason ->
        Assert.Contains("no consumer", reason)
        Assert.Contains("Blue", reason)
    | Ok () -> Assert.Fail "a declared-but-unused channel must not be paint-enabled"
    // Two-slot targets with conflicting roles refuse target resolution and naming both slots.
    let independent = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Old" Independent |] None None
    let blend = TestSupport.noTextureLayered [| TestSupport.declaration Blue "New" Blend |] None None
    let conflictLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Old" (TestSupport.layeredComposition Surface.Pbr independent)
        |> addLayeredDefinition "New" (TestSupport.layeredComposition Surface.Pbr blend)
    let assets = managerWith [] [ "twin", residentAsset "twin" [| { triangleSubmesh () with MaterialIndex = 0 }; { triangleSubmesh () with MaterialIndex = 1 } |] [||] ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    zone.Library <- conflictLibrary
    state.Shaders <- conflictLibrary
    let ref = Zone.spawnProp zone state.Physics assets (entity "twin") "twin"
    do Zone.setPropSurfaces zone ref
        { Whole = Some (testAssignment "Old")
          Slots = [| { MaterialIndex = 1; Assignment = testAssignment "New" } |] }
    state.Editor <- { state.Editor with Selection = Some ref; PaintBrush = brushWith Blue false 1.0f 1.0f }
    match PaintTool.startStroke &state with
    | Ok () -> Assert.Fail "a conflicting target must refuse to start a stroke"
    | Error reason ->
        Assert.Contains("Blue", reason)
        Assert.Contains("slot 0", reason)
        Assert.Contains("slot 1", reason)

[<Fact>]
let ``independent target coverage is captured per stroke and ignored by Blend and erase`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (Surface.Painted (Blue, Surface.Explicit 0.8f, 0.2f)))
            None
    let library = libraryWithSurface "L" surface
    let shared, initial, zone, refs = layeredRigWithProps library "L" 1.0f 1
    let mutable state = initial
    let ref = refs.[0]
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.2f }
    do startTarget &state
    Assert.Equal(0.2f, state.Editor.PaintStroke.Value.TargetCoverage)
    Assert.Equal(Independent, roleOf Blue state.Editor.PaintStroke.Value.Roles)
    // Mid-stroke brush changes update only the next stroke's captured target.
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.9f }
    do paintPoint &state zone center
    let draft = state.Editor.PaintStroke.Value.Draft.Value
    Assert.Equal(Independent, draft.Roles.Blue)
    Assert.InRange(float32 draft.Weights.[2] / 255.0f, 0.19f, 0.21f)
    PaintTool.completeStroke shared &state
    let first = propPaintOf zone ref
    Assert.InRange(float32 first.Weights.[2] / 255.0f, 0.19f, 0.21f)
    // The next stroke uses the updated target 0.9.
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.9f }
    do startTarget &state
    do paintPoint &state zone center
    PaintTool.completeStroke shared &state
    let second = propPaintOf zone ref
    Assert.InRange(float32 second.Weights.[2] / 255.0f, 0.88f, 0.92f)
    // Erase always targets zero regardless of the captured target coverage.
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue true 0.5f 0.9f }
    do startTarget &state
    do paintPoint &state zone center
    PaintTool.completeStroke shared &state
    let erased = propPaintOf zone ref
    Assert.InRange(float32 erased.Weights.[2] / 255.0f, 0.43f, 0.47f)
    // Blend channels ignore TargetCoverage.
    let dirt : Surface.LayeredTexture = { Resource = "dirt"; TileMetres = 1.0f }
    let blendSurface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ Red, dirt ])
            [| TestSupport.declaration Red "Dirt" Blend |]
            None None
    let blendLibrary = libraryWithSurface "L" blendSurface
    let blendShared, blendInitial, blendZone, blendRefs = layeredRigWithProps blendLibrary "L" 1.0f 1
    let mutable blendState = blendInitial
    blendState.Editor <- { blendState.Editor with PaintBrush = brushWith Red false 1.0f 0.2f }
    do commitAt blendShared &blendState blendZone center
    let blendMap = propPaintOf blendZone blendRefs.[0]
    Assert.Equal(255uy, blendMap.Weights.[0])

[<Fact>]
let ``mixed role strokes keep Blend shares and Independent values separate`` () =
    let dirt : Surface.LayeredTexture = { Resource = "dirt"; TileMetres = 1.0f }
    let moss : Surface.LayeredTexture = { Resource = "moss"; TileMetres = 1.0f }
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ Red, dirt; Green, moss ])
            [| TestSupport.declaration Red "Dirt" Blend
               TestSupport.declaration Green "Moss" Blend
               TestSupport.declaration Blue "Polish" Independent
               TestSupport.declaration Alpha "Metallic" Independent |]
            (Some (Surface.Painted (Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (Surface.Painted (Alpha, Surface.Explicit 0.0f, 1.0f)))
    let library = libraryWithSurface "L" surface
    let shared, initial, zone, refs = layeredRigWithProps library "L" 1.0f 1
    let mutable state = initial
    let ref = refs.[0]
    // Four-channel 100% independence.
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 1.0f }
    do commitAt shared &state zone center
    state.Editor <- { state.Editor with PaintBrush = brushWith Alpha false 1.0f 1.0f }
    do commitAt shared &state zone center
    let independent = propPaintOf zone ref
    Assert.Equal(255uy, independent.Weights.[2])
    Assert.Equal(255uy, independent.Weights.[3])
    Assert.Equal(0uy, independent.Weights.[0])
    Assert.Equal(0uy, independent.Weights.[1])
    // Painting Red fully then Green at half strength shares the budget near 50/50.
    state.Editor <- { state.Editor with PaintBrush = brushWith Red false 1.0f 1.0f }
    do commitAt shared &state zone center
    let redOnly = propPaintOf zone ref
    Assert.Equal(255uy, redOnly.Weights.[0])
    Assert.Equal(0uy, redOnly.Weights.[1])
    state.Editor <- { state.Editor with PaintBrush = brushWith Green false 0.5f 1.0f }
    do commitAt shared &state zone center
    let sharedMap = propPaintOf zone ref
    let redShare = float32 sharedMap.Weights.[0] / 255.0f
    let greenShare = float32 sharedMap.Weights.[1] / 255.0f
    Assert.InRange(redShare, 0.49f, 0.51f)
    Assert.InRange(greenShare, 0.49f, 0.51f)
    Assert.Equal(255uy, sharedMap.Weights.[2])
    Assert.Equal(255uy, sharedMap.Weights.[3])
    // Erasing an Independent channel changes no other byte.
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue true 0.5f 1.0f }
    do startTarget &state
    do paintPoint &state zone center
    let erasedDraft = state.Editor.PaintStroke.Value.Draft.Value
    Assert.Equal(sharedMap.Weights.[0], erasedDraft.Weights.[0])
    Assert.Equal(sharedMap.Weights.[1], erasedDraft.Weights.[1])
    Assert.InRange(erasedDraft.Weights.[2], 126uy, 129uy)
    Assert.Equal(255uy, erasedDraft.Weights.[3])
    PaintTool.cancelStroke &state
    Assert.Equal(Some (Painted sharedMap), Zone.getPropPaint zone ref)

[<Fact>]
let ``independent target strokes move 20 and 80 percent to 30 and 60 percent and a full stroke is a no-op`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (Surface.Painted (Blue, Surface.Explicit 0.8f, 0.2f)))
            None
    let library = libraryWithSurface "L" surface
    let shared, initial, zone, refs = layeredRigWithProps library "L" 1.0f 2
    let mutable state = initial
    let select ref = state.Editor <- { state.Editor with Selection = Some ref }
    // 20% patch on prop A and 80% patch on prop B.
    select refs.[0]
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.2f }
    do commitAt shared &state zone center
    select refs.[1]
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.8f }
    do commitAt shared &state zone center
    Assert.InRange(float32 (propPaintOf zone refs.[0]).Weights.[2] / 255.0f, 0.19f, 0.21f)
    Assert.InRange(float32 (propPaintOf zone refs.[1]).Weights.[2] / 255.0f, 0.79f, 0.81f)
    // Target 40% at half strength over both: 20->30, 80->60; retracing does not compound.
    for ref in refs do
        select ref
        state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 0.5f 0.4f }
        do startTarget &state
        do paintPoint &state zone center
        let once = SplatMap.sampleUInt32 state.Editor.PaintStroke.Value.Draft.Value.Weights 0
        do paintPoint &state zone center
        Assert.Equal(once, SplatMap.sampleUInt32 state.Editor.PaintStroke.Value.Draft.Value.Weights 0)
        PaintTool.completeStroke shared &state
    Assert.InRange(float32 (propPaintOf zone refs.[0]).Weights.[2] / 255.0f, 0.29f, 0.31f)
    Assert.InRange(float32 (propPaintOf zone refs.[1]).Weights.[2] / 255.0f, 0.59f, 0.61f)
    // A new full-strength stroke with target 40% reaches 40%.
    select refs.[0]
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 0.4f }
    do commitAt shared &state zone center
    Assert.InRange(float32 (propPaintOf zone refs.[0]).Weights.[2] / 255.0f, 0.39f, 0.41f)
    // Painting full strength at the existing target creates no history entry.
    let depth = state.Editor.Undo.Applied.Length
    let before = Zone.getPropPaint zone refs.[0]
    do startTarget &state
    do paintPoint &state zone center
    Assert.False(state.Editor.PaintStroke.Value.Changed)
    PaintTool.completeStroke shared &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal(before, Zone.getPropPaint zone refs.[0])

[<Fact>]
let ``no-map binding painting undo redo and Reset Paint keep the layered zero-coverage path`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (Surface.Painted (Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (Surface.Painted (Blue, Surface.OriginalMaterial, 0.0f)))
    let library = libraryWithSurface "L" surface
    let shared, initial, zone, refs = layeredRigWithProps library "L" 1.0f 1
    let mutable state = initial
    let ref = refs.[0]
    let slice () =
        let prop = zone.Props.Get { Index = ref.Index; Generation = ref.Generation }
        prop.Renderer.Slice.[0]
    let sliceBefore = slice ()
    Assert.Equal(Surface.StaticLayeredPbr, sliceBefore.Technique)
    Assert.Equal("L", sliceBefore.LayeredKey)
    Assert.Equal("", sliceBefore.PaintKey)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    state.Editor <- { state.Editor with PaintBrush = brushWith Blue false 1.0f 1.0f }
    do startTarget &state
    Assert.Equal(Independent, state.Editor.PaintStroke.Value.Roles.Blue)
    do paintPoint &state zone center
    let draft = state.Editor.PaintStroke.Value.Draft.Value
    Assert.Equal(Independent, draft.Roles.Blue)
    PaintTool.completeStroke shared &state
    let painted = propPaintOf zone ref
    Assert.Equal(Independent, painted.Roles.Blue)
    Assert.Equal(255uy, painted.Weights.[2])
    let slicePainted = slice ()
    Assert.Equal(Surface.StaticLayeredPbr, slicePainted.Technique)
    Assert.NotEqual("", slicePainted.PaintKey)
    // Undo the first stroke: back to zero coverage with no map, still layered.
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected first-stroke undo, got %A" other)
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    let sliceUndone = slice ()
    Assert.Equal(Surface.StaticLayeredPbr, sliceUndone.Technique)
    Assert.Equal("", sliceUndone.PaintKey)
    // Redo restores paint and its paint key.
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected redo, got %A" other)
    Assert.True(samePaint (Some (Painted painted)) (Zone.getPropPaint zone ref))
    Assert.NotEqual("", (slice ()).PaintKey)
    // Reset Paint removes the map and returns to zero coverage with no map.
    match PaintTool.resetPaint shared &state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.True((Zone.getPropPaint zone ref).IsNone)
    let sliceReset = slice ()
    Assert.Equal(Surface.StaticLayeredPbr, sliceReset.Technique)
    Assert.Equal("", sliceReset.PaintKey)

[<Fact>]
let ``requirements cache refreshes when a binding is added and removed on a never-painted layer`` () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let inactive =
        TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let active = { inactive with Roughness = Some (Surface.Constant 0.7f) }
    let library = libraryWithSurface "L" inactive
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    do Zone.setLayerSettings zone state.Physics assets layerId { layer.Settings with Shader = testAssignment "L" }
    let layerAfter = (Zone.tryLayer zone layerId).Value
    Assert.Empty(layerAfter.Settings.PartPaints)
    let before = PaintRequirements.cached zone
    Assert.DoesNotContain(struct ("L", ""), before.Pairs)
    match Selection.editShaderDefinition shared &state "L" (TestSupport.layeredComposition Surface.Pbr active) with
    | false -> Assert.Fail "adding a binding to a shared definition should succeed"
    | true -> ()
    let afterAdd = PaintRequirements.cached zone
    Assert.False(obj.ReferenceEquals(before, afterAdd))
    Assert.Contains(struct ("L", ""), afterAdd.Pairs)
    // Removing the binding invalidates the cache again and drops the empty-key pair.
    match Selection.editShaderDefinition shared &state "L" (TestSupport.layeredComposition Surface.Pbr inactive) with
    | false -> Assert.Fail "removing the binding should succeed"
    | true -> ()
    let afterRemove = PaintRequirements.cached zone
    Assert.False(obj.ReferenceEquals(afterAdd, afterRemove))
    Assert.DoesNotContain(struct ("L", ""), afterRemove.Pairs)

[<Fact>]
let ``dormant Blend channels are replaced proportionally while dormant Independent values survive`` () =
    let green : Surface.LayeredTexture = { Resource = "green"; TileMetres = 1.0f }
    let dormantSurface =
        TestSupport.layeredSurface Surface.ImportedBase (Map.ofList [ Green, green ]) [||] None None
    let library = libraryWithSurface "L" dormantSurface
    let shared, initial, zone, refs = layeredRigWithProps library "L" 1.0f 1
    let mutable state = initial
    let textures =
        match TextureLibrary.tryCreate "green" "textures/green.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    state.Textures <- textures
    let ref = refs.[0]
    let map = mapWith 1 1 [| 255uy; 0uy; 255uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    match Zone.setPropPaint zone ref (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let initialTarget = target state
    Assert.Equal<PaintChannel list>([ Green ], initialTarget.Channels)
    Assert.Equal(Blend, initialTarget.RoleVector.Red)
    Assert.Equal(Independent, initialTarget.RoleVector.Blue)
    state.Editor <- { state.Editor with PaintBrush = brushWith Green false 1.0f 1.0f }
    do commitAt shared &state zone center
    let after = propPaintOf zone ref
    Assert.Equal(0uy, after.Weights.[0])
    Assert.Equal(255uy, after.Weights.[1])
    Assert.Equal(255uy, after.Weights.[2])
    // Restoring declarations and consumers exposes both dormant controls with retained values.
    let restoredSurface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ Green, green ])
            [| TestSupport.declaration Red "Dirt" Blend
               TestSupport.declaration Blue "Polish" Independent |]
            (Some (Surface.Painted (Blue, Surface.OriginalMaterial, 0.2f)))
            (Some (Surface.Painted (Red, Surface.OriginalMaterial, 0.2f)))
    match Selection.editShaderDefinition shared &state "L" (TestSupport.layeredComposition Surface.Pbr restoredSurface) with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    let restoredTarget = target state
    Assert.Equal<PaintChannel list>([ Red; Green; Blue ], restoredTarget.Channels)
    let restored = propPaintOf zone ref
    Assert.Equal(0uy, restored.Weights.[0])
    Assert.Equal(255uy, restored.Weights.[2])
    state.Editor <- { state.Editor with PaintBrush = brushWith Red false 1.0f 1.0f }
    do commitAt shared &state zone center
    let repainted = propPaintOf zone ref
    Assert.Equal(255uy, repainted.Weights.[0])
    Assert.Equal(0uy, repainted.Weights.[1])
    Assert.Equal(255uy, repainted.Weights.[2])

[<Fact>]
let ``proposed-state requirements collect no-map bindings for candidate libraries assignments and paints`` () =
    let active =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (Surface.Constant 0.7f))
            None
    let candidate = libraryWithSurface "L" active
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let inactive = { active with Roughness = None }
    let library = libraryWithSurface "L" inactive
    zone.Library <- library
    state.Shaders <- library
    let ref = Zone.spawnProp zone state.Physics assets (entity "crate") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "L"); Slots = [||] }
    let requirements = PaintRequirements.collectWith candidate Map.empty Map.empty Map.empty zone
    Assert.Equal<struct (string * string) array>([| struct ("L", "") |], requirements.Pairs)
    Assert.Empty(requirements.Targets)
    let assignment : Surface.Assignments = { Whole = Some (testAssignment "L"); Slots = [||] }
    let assigned = PaintRequirements.collectWith candidate (Map.ofList [ ref, assignment ]) Map.empty Map.empty zone
    Assert.Contains(struct ("L", ""), assigned.Pairs)
    let map = mapWith 1 1 [| 0uy; 0uy; 40uy; 0uy |] allBlendRoles
    let key = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope ref)
    let painted =
        PaintRequirements.collectWith candidate (Map.ofList [ ref, assignment ]) (Map.ofList [ ref, Some (Painted map) ]) Map.empty zone
    Assert.Single(painted.Targets) |> ignore
    Assert.Equal(key, painted.Targets.[0].Key)
    Assert.Contains(struct ("L", key), painted.Pairs)

[<Fact>]
let ``active stroke region is local paint space on a tilted translated and scaled placement`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    let placed : Entity.Transform =
        { Position = Vector3(120.0f, 0.0f, 140.0f)
          Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, System.MathF.PI / 6.0f)
          Scale = Vector3(2.0f, 1.0f, 0.5f) }
    let prop = &zone.Props.Get(Entity.handleOf ref)
    let current = prop.State
    prop <- { prop with State = { current with Base = { current.Base with Transform = placed } } }
    state.Editor <- { state.Editor with PaintBrush = { brush Red with Radius = 12.0f } }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    let localHit = Vector3(0.5f, 0.5f, 0.5f)
    do PaintTool.applyHitToStroke zone resolved stroke (Some localHit)
    match PaintTool.activeStrokeRegion state with
    | None -> Assert.Fail "expected an active stroke region"
    | Some (key, bounds, brush) ->
        Assert.Equal(resolved.Key, key)
        let worldHit = Vector3.Transform(localHit, resolved.WorldTransform)
        Assert.Equal(Some worldHit, brush)
        // The stroke region is in the paint map's local XZ, matching patch local bounds.
        Assert.True(bounds.Min.X <= localHit.X && bounds.Max.X >= localHit.X)
        Assert.True(bounds.Min.Z <= localHit.Z && bounds.Max.Z >= localHit.Z)
        // World coordinates must not be mistaken for local paint coordinates.
        Assert.False(bounds.Min.X <= worldHit.X && bounds.Max.X >= worldHit.X)
        Assert.False(bounds.Min.Z <= worldHit.Z && bounds.Max.Z >= worldHit.Z)
        let size = 16.0f
        let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
        let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
        let indices = [| 0; 1; 2; 0; 2; 3 |]
        let grassSource : GrassBatch.GrassSource =
            { Key = resolved.Key + "|0"
              Transform = resolved.WorldTransform
              GeometryRevision = 1UL
              Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
              Technique = Surface.StaticLayeredPbr
              LayeredKey = "GrassShader"
              PaintKey = ""
              Effect = { Grass.defaultEffect with Density = Grass.Constant 400.0f }
              Footprint = Vector4(0.0f, 0.0f, size, size)
              PaintMap = None }
        let batch = GrassBatch.create ()
        let camera = worldHit + Vector3(0.0f, 5.0f, -20.0f)
        GrassBatch.sync System.IntPtr.Zero batch [| grassSource |] camera ValueNone Grass.High Grass.defaultWind (Some resolved.Key) (Some bounds)
        let interactive = batch.Candidates |> Seq.filter (fun candidate -> candidate.Interactive) |> Seq.length
        Assert.True(interactive > 0)
        Assert.True(batch.PatchesBuilt > 1)
        PaintTool.cancelStroke &state

[<Fact>]
let ``stroke region and invalidation cover the one-texel filtering margin`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    state.Editor <- { state.Editor with PaintBrush = { brush Red with Radius = 0.03f } }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let plan = stroke.Plan.Value
    let texelX = plan.ExtentX / float32 (max 1 plan.Width)
    let texelZ = plan.ExtentZ / float32 (max 1 plan.Height)
    let dirtyMinX = plan.OriginX + float32 stroke.DirtyMinX * texelX
    let dirtyMaxX = plan.OriginX + float32 (stroke.DirtyMaxX + 1) * texelX
    let dirtyMinZ = plan.OriginZ + float32 stroke.DirtyMinZ * texelZ
    let dirtyMaxZ = plan.OriginZ + float32 (stroke.DirtyMaxZ + 1) * texelZ
    match PaintTool.activeStrokeRegion state with
    | None -> Assert.Fail "expected an active stroke region"
    | Some (_, bounds, _) ->
        Assert.True(bounds.Min.X < dirtyMinX)
        Assert.True(bounds.Max.X > dirtyMaxX)
        Assert.True(bounds.Min.Z < dirtyMinZ)
        Assert.True(bounds.Max.Z > dirtyMaxZ)
    let invalidations = zone.Grass.PaintInvalidations
    Assert.True(invalidations.Count > 0)
    let invalidation = invalidations.[invalidations.Count - 1]
    Assert.True(invalidation.MinX < dirtyMinX)
    Assert.True(invalidation.MaxX > dirtyMaxX)
    Assert.True(invalidation.MinZ < dirtyMinZ)
    Assert.True(invalidation.MaxZ > dirtyMaxZ)
    PaintTool.cancelStroke &state
