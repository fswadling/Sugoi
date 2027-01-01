module PaintToolTests

open System.Numerics
open Xunit
open Entity
open SplatMap
open TestSupport

let private brush channel : EditorState.PaintBrush =
    { Radius = 0.6f; Strength = 0.5f; Hardness = 0.5f; Channel = channel; Erase = false; TargetCoverage = 1.0f }


let private propPaint (zone: Zone.Zone) (ref: EntityRef) : SplatMap.Paint option =
    TestSupport.paintOf (Zone.getPropPaint zone ref)

let private setPropPaint (zone: Zone.Zone) (ref: EntityRef) (paint: SplatMap.Paint option) : Result<unit, string> =
    Zone.setPropPaint zone ref (TestSupport.paintSetOf paint)

let private partPaint (zone: Zone.Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) : SplatMap.Paint option =
    TestSupport.paintOf (Zone.getPartPaint zone layerId name submeshIndex submeshCount)

let private setPartPaint (zone: Zone.Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) (paint: SplatMap.Paint option) : Result<unit, string> =
    Zone.setPartPaint zone layerId name submeshIndex submeshCount (TestSupport.paintSetOf paint)

let private layeredLibrary () : ShaderLibrary.ShaderLibrary =
    let texture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let ground =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, texture; SplatMap.Green, texture ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
               TestSupport.declaration SplatMap.Green "Moss" SplatMap.Blend |]
            None None
    match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) testShaderLibrary with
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
    Assert.Contains(SplatMap.Red, PaintTarget.channelsFor SplatMap.Primary target)
    Assert.Contains(SplatMap.Green, PaintTarget.channelsFor SplatMap.Primary target)
    Assert.DoesNotContain(SplatMap.Blue, PaintTarget.channelsFor SplatMap.Primary target)
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone target stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.True(stroke.Changed)
    let map = stroke.Draft.Value
    Assert.True(sumWeights map > 0)
    Assert.Equal(Some (Painted map), propPaint zone ref)
    PaintTool.cancelStroke &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((propPaint zone ref).IsNone)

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
    | Some (Command.PropPaintPatch (_, _, _, _, _, _, changes)) ->
        Assert.True(changes.Length > 0)
        Assert.True(changes.Length < 32 * 32)
    | Some (Command.PropPaintSet _) -> Assert.Fail "ordinary stroke history must use compact patches"
    | _ -> Assert.Fail "expected a paint history step"
    match propPaint zone ref with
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
        Assert.Equal(Some (Painted first), propPaint zone ref)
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
    let committed = propPaint zone ref
    Assert.True(committed.IsSome)
    let depth = state.Editor.Undo.Applied.Length
    match PaintTool.resetPaint shared &state with
    | Error reason -> Assert.Fail reason
    | Ok () ->
        Assert.True((propPaint zone ref).IsNone)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        match Undo.tryUndoHistory shared &state with
        | Undo.HistoryChange -> Assert.Equal(committed, propPaint zone ref)
        | other -> Assert.Fail (sprintf "expected undo to restore paint, got %A" other)

[<Fact>]
let ``damaged paint refuses painting and retry is refused for healthy paint`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    let reference : Reference =
        { Hash = String.replicate 64 "a"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = allBlendRoles }
    match setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match PaintTool.startStroke &state with
    | Error reason -> Assert.Contains("damaged", reason)
    | Ok () -> Assert.Fail "painting damaged paint must be refused"
    Assert.True(state.Editor.PaintStroke.IsNone)
    // A healthy map cannot be retried (Retry Load is offered only for damaged paint).
    let healthy = emptyMap 1 1
    ignore (setPropPaint zone ref (Some (Painted healthy)))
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
            Undo.commit shared &state (Command.PropPaintSet (state.ActiveZone, ref, SplatMap.Primary, None, None))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to build redo, got %A" other)
            ignore (setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))))
            let before = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
            match PaintTool.retryLoad shared &state with
            | Error reason -> Assert.Fail reason
            | Ok () ->
                Assert.Equal(before, (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length))
                match propPaint zone ref with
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
        let library = addLayeredDefinition "Conflict" (TestSupport.standardProgram surface) ShaderLibrary.empty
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
            ignore (setPropPaint zone ref (Some (Damaged (reference, "payload is missing"))))
            match PaintTool.retryLoad shared &state with
            | Error reason ->
                Assert.Contains("Blend budget", reason)
                match propPaint zone ref with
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
            match setPartPaint zone layerId "wall" 0 1 (Some (Damaged (reference, "payload is missing"))) with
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
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "wall" 0 1))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to restore visibility, got %A" other)
            Assert.True((Zone.tryLayer zone layerId).Value.Settings.Visible)
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "wall" 0 1))
            match Undo.tryRedoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected redo to restore visibility, got %A" other)
            Assert.False((Zone.tryLayer zone layerId).Value.Settings.Visible)
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "wall" 0 1)))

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
            match setPartPaint zone layerId "a" 0 1 (Some (Damaged (reference, "payload is missing"))) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            match setPartPaint zone layerId "b" 1 1 (Some (Painted map)) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Spawning.duplicate shared &state bRef (entity "b copy")
            Assert.Equal(3, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            match PaintTool.retryStoredPartPaint shared &state layerId "a" 0 1 SplatMap.Primary with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "a" 0 1))
            match Undo.tryUndoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected undo to remove the duplicate, got %A" other)
            Assert.Equal(2, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "a" 0 1))
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "b" 1 1))
            match Undo.tryRedoHistory shared &state with
            | Undo.HistoryChange -> ()
            | other -> Assert.Fail (sprintf "expected redo to restore the duplicate, got %A" other)
            Assert.Equal(3, (Zone.tryLayer zone layerId).Value.Settings.PartPaints.Length)
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "a" 0 1))
            Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId "b" 1 1)))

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
    match setPartPaint zone layerId "a" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match setPartPaint zone layerId "b" 1 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let original = ScenarioZone.captureStaging zone
    match PaintTool.resetStoredPartPaint shared &state layerId "a" 0 1 SplatMap.Primary with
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
    match setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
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
    match setPartPaint zone layerId "wall" 0 1 (Some (Painted original)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    state.Editor <- { state.Editor with PaintBrush = brush Red }
    do startTarget &state
    let resolved = target state
    let stroke = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.True(stroke.Changed)
    Assert.False(samePaint (Some (Painted original)) (partPaint zone layerId "wall" 0 1))
    match PaintTool.resetStoredPartPaint shared &state layerId "wall" 0 1 SplatMap.Primary with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((partPaint zone layerId "wall" 0 1).IsNone)
    match Undo.tryUndoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected undo to restore the pre-stroke paint, got %A" other)
    Assert.True(samePaint (Some (Painted original)) (partPaint zone layerId "wall" 0 1))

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
            match setPartPaint zone layerId "a" 0 1 (Some (Damaged (reference, "payload is missing"))) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            match setPartPaint zone layerId "b" 1 1 (Some (Painted original)) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            state.Editor <- { state.Editor with Selection = Some bRef; PaintBrush = brush Red }
            do startTarget &state
            let resolved = target state
            let stroke = state.Editor.PaintStroke.Value
            do PaintTool.applyHitToStroke zone resolved stroke (Some (Vector3(0.5f, 0.5f, 0.5f)))
            Assert.True(stroke.Changed)
            Assert.False(samePaint (Some (Painted original)) (partPaint zone layerId "b" 1 1))
            let depth = state.Editor.Undo.Applied.Length
            match PaintTool.retryStoredPartPaint shared &state layerId "a" 0 1 SplatMap.Primary with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True(state.Editor.PaintStroke.IsNone)
            Assert.Equal(depth, state.Editor.Undo.Applied.Length)
            Assert.True(samePaint (Some (Painted original)) (partPaint zone layerId "b" 1 1))
            Assert.True(samePaint (Some (Painted recovered)) (partPaint zone layerId "a" 0 1)))

[<Fact>]
let ``stored paint names block part rename and duplication reuse`` () =
    let shared, initial, zone, layerId, ref = partRig ()
    let mutable state = initial
    let map = emptyMap 1 1
    match setPartPaint zone layerId "ghost" 0 1 (Some (Painted map)) with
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
    GameplayScreen.handlePaintFailure &state store key SplatMap.Primary "upload failed"
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((propPaint zone ref).IsNone)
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
    Assert.True((propPaint zone ref).IsNone)

[<Fact>]
let ``an initial miss does not start a stroke and dragging onto the target does not paint`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    state.Editor <- { state.Editor with PaintMode = true }
    PaintTool.update shared (paintInput false true false 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((propPaint zone ref).IsNone)
    // Dragging onto the surface without a fresh press still does not begin a stroke.
    PaintTool.update shared (paintInput true false false 400.0f 300.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True((propPaint zone ref).IsNone)
    // A fresh press on the target starts and paints normally.
    PaintTool.update shared (paintInput true true false 400.0f 300.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsSome)
    Assert.True((propPaint zone ref).IsSome)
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
    Assert.True((propPaint zone ref).IsSome)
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
    Assert.True((propPaint zone ref).IsSome)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``unpainted density is tracked per target and planned footprint reports reduction`` () =
    let _, initial, _, _ = rig ()
    let mutable state = initial
    let resolved = target state
    state.Editor <- { state.Editor with PaintDensities = Map.add (PaintStore.paintKeyOf resolved.Key SplatMap.Primary) 8.0f state.Editor.PaintDensities; PaintDensity = 16.0f }
    let plan =
        match PaintTool.plannedFootprint state resolved SplatMap.Primary with
        | Ok plan -> plan
        | Error reason -> failwith reason
    Assert.Equal(8.0f, plan.Density)
    Assert.Equal(8, max plan.Width plan.Height)
    let other = { resolved with Key = PaintTarget.targetKey 99UL (PaintTarget.PropScope (Entity.propRef 9u 0u)) }
    Assert.Equal(16.0f, PaintTool.targetDensity state other SplatMap.Primary)
    do startTarget &state
    Assert.Equal(8.0f, state.Editor.PaintStroke.Value.Density)
    PaintTool.cancelStroke &state
    let largeBounds : Gltf.Bounds = { Min = Vector3.Zero; Max = Vector3(200.0f, 1.0f, 200.0f) }
    let large = { other with Bounds = largeBounds; WorldTransform = Matrix4x4.Identity }
    let largeState = { state with Editor = { state.Editor with PaintDensities = Map.empty; PaintDensity = 32.0f } }
    match PaintTool.plannedFootprint largeState large SplatMap.Primary with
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
    Assert.True((propPaint zone ref).IsNone)
    PaintTool.cancelStroke &state
    state.Editor <- { state.Editor with PaintBrush = { Radius = 0.6f; Strength = 1.0f; Hardness = 0.5f; Channel = Red; Erase = true; TargetCoverage = 1.0f } }
    do startTarget &state
    let eraseEmpty = state.Editor.PaintStroke.Value
    do PaintTool.applyHitToStroke zone resolved eraseEmpty (Some (Vector3(0.5f, 0.5f, 0.5f)))
    Assert.False(eraseEmpty.Changed)
    Assert.True(eraseEmpty.Draft.IsNone)
    Assert.True((propPaint zone ref).IsNone)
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
    match setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let updated = (Zone.tryLayer zone layerId).Value
    match EnvironmentLayer.findPartPaint updated.Settings.PartPaints "wall" 0 1 with
    | ValueSome entry -> Assert.Equal(Some (SplatMap.Painted map), TestSupport.paintOf entry.Paints)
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
    let oldLibrary = addLayeredDefinition "L" (TestSupport.standardProgram (surface Independent)) ShaderLibrary.empty
    let newLibrary = addLayeredDefinition "L" (TestSupport.standardProgram (surface Blend)) ShaderLibrary.empty
    zone.Library <- oldLibrary
    state.Shaders <- oldLibrary
    let layerId = installLinked zone state.Physics assets "twins" "twins"
    Zone.setLayerLink zone state.Physics layerId Editable
    let layer = (Zone.tryLayer zone layerId).Value
    let settings = { layer.Settings with Shader = testAssignment "L" }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    let map = mapWith 1 1 [| 255uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    match setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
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
                match setPartPaint zone layerId name 0 1 (Some (Damaged (reference, "payload is missing"))) with
                | Error reason -> Assert.Fail reason
                | Ok () -> ()
                match PaintTool.retryStoredPartPaint shared &state layerId name 0 1 SplatMap.Primary with
                | Error reason -> Assert.Fail (sprintf "%s: %s" name reason)
                | Ok () ->
                    Assert.True(samePaint (Some (Painted map)) (partPaint zone layerId name 0 1)))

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
        addLayeredDefinition "Ind" (TestSupport.standardProgram (surface Independent)) ShaderLibrary.empty
        |> addLayeredDefinition "Blend" (TestSupport.standardProgram (surface Blend))
    zone.Library <- library
    state.Shaders <- library
    let layerId = installLinked zone state.Physics assets "twins" "twins"
    Zone.setLayerLink zone state.Physics layerId Editable
    let baseSettings = { (Zone.tryLayer zone layerId).Value.Settings with Shader = testAssignment "Ind" }
    do Zone.setLayerSettings zone state.Physics assets layerId baseSettings
    let overBudget = mapWith 1 1 [| 255uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    do ignore (setPartPaint zone layerId "wall" 0 1 (Some (Painted overBudget)))
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    Selection.setLayerSettings shared &state layerId { baseSettings with Shader = testAssignment "Blend" }
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("Blend budget", Diagnostics.lastMessage ())
    Assert.True(samePaint (Some (Painted overBudget)) (partPaint zone layerId "wall" 0 1))
    // A safe conversion within budget updates the retained role, including when removing a part override
    // exposes a Blend parent.
    let safeMap = mapWith 1 1 [| 0uy; 0uy; 204uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    do ignore (setPartPaint zone layerId "wall" 0 1 (Some (Painted safeMap)))
    let overrideEntry : Surface.PartSurface =
        { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = { Whole = Some (testAssignment "Ind"); Slots = [||] } }
    let currentSettings = (Zone.tryLayer zone layerId).Value.Settings
    let withOverride = { currentSettings with Shader = testAssignment "Blend"; PartSurfaces = [| overrideEntry |] }
    let withoutOverride = { currentSettings with Shader = testAssignment "Blend"; PartSurfaces = [||] }
    do Zone.setLayerSettings zone state.Physics assets layerId withOverride
    Selection.setLayerSettings shared &state layerId withoutOverride
    match partPaint zone layerId "wall" 0 1 with
    | Some (Painted updated) ->
        Assert.Equal(Blend, updated.Roles.Blue)
        Assert.Equal<byte array>(safeMap.Weights, updated.Weights)
    | _ -> Assert.Fail "safe override removal must preserve stored paint and update its retained role"

[<Fact>]
let ``paint GPU targets exclude orphaned and unloaded layer entries`` () =
    let shared, initial, zone, layerId, ref = partRig ()
    let mutable state = initial
    let map = emptyMap 1 1
    match setPartPaint zone layerId "wall" 0 1 (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match setPartPaint zone layerId "ghost" 0 1 (Some (Painted map)) with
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
    match PaintTool.resetStoredPartPaint shared &state layerId "wall" 0 1 SplatMap.Primary with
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
    | Ok target -> Assert.Equal(Some (SplatMap.Painted map), TestSupport.paintOf target.Paint)
    | Error reason -> Assert.Fail reason
    let restored = PaintRequirements.cached zone
    Assert.Equal<string list>([ wallKey ], restored.Targets |> Array.map (fun target -> target.Key) |> Array.toList)
    Assert.Equal<struct (string * string) array>([| struct ("LayeredGrass", wallKey) |], restored.Pairs)

// ── spec 128 target coverage, mixed roles, no-map bindings and requirements refresh ──

let private brushWith (channel: PaintChannel) (erase: bool) (strength: float32) (targetCoverage: float32) : EditorState.PaintBrush =
    { Radius = 0.6f; Strength = strength; Hardness = 0.5f; Channel = channel; Erase = erase; TargetCoverage = targetCoverage }

let private libraryWithSurface (name: string) (surface: Surface.Ground) : ShaderLibrary.ShaderLibrary =
    addLayeredDefinition name (TestSupport.standardProgram surface) testShaderLibrary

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
    match propPaint zone ref with
    | Some (Painted map) -> map
    | other -> failwithf "expected painted map, got %A" other

[<Fact>]
let ``painting refuses declared-but-unused channels and conflicting slot role targets`` () =
    let unused = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] (Some (ConstantValue 0.5f)) None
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
    let independent = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Old" Independent |] (Some (ConstantValue 0.5f)) None
    let blend = TestSupport.noTextureLayered [| TestSupport.declaration Blue "New" Blend |] (Some (ConstantValue 0.5f)) None
    let conflictLibrary =
        testShaderLibrary
        |> addLayeredDefinition "Old" (TestSupport.standardProgram independent)
        |> addLayeredDefinition "New" (TestSupport.standardProgram blend)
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
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.8f, 0.2f)))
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
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource Alpha, Surface.Explicit 0.0f, 1.0f)))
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
    Assert.Equal(Some (Painted sharedMap), propPaint zone ref)

[<Fact>]
let ``independent target strokes move 20 and 80 percent to 30 and 60 percent and a full stroke is a no-op`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.8f, 0.2f)))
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
    let before = propPaint zone refs.[0]
    do startTarget &state
    do paintPoint &state zone center
    Assert.False(state.Editor.PaintStroke.Value.Changed)
    PaintTool.completeStroke shared &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Equal(before, propPaint zone refs.[0])

[<Fact>]
let ``no-map binding painting undo redo and Reset Paint keep the layered zero-coverage path`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.OriginalMaterial, 0.0f)))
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
    Assert.True((propPaint zone ref).IsNone)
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
    Assert.True((propPaint zone ref).IsNone)
    let sliceUndone = slice ()
    Assert.Equal(Surface.StaticLayeredPbr, sliceUndone.Technique)
    Assert.Equal("", sliceUndone.PaintKey)
    // Redo restores paint and its paint key.
    match Undo.tryRedoHistory shared &state with
    | Undo.HistoryChange -> ()
    | other -> Assert.Fail (sprintf "expected redo, got %A" other)
    Assert.True(samePaint (Some (Painted painted)) (propPaint zone ref))
    Assert.NotEqual("", (slice ()).PaintKey)
    // Reset Paint removes the map and returns to zero coverage with no map.
    match PaintTool.resetPaint shared &state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.True((propPaint zone ref).IsNone)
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
    let active = { inactive with Roughness = Some (ConstantValue 0.7f) }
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
    match Selection.editShaderDefinition shared &state "L" (TestSupport.standardProgram active) with
    | false -> Assert.Fail "adding a binding to a shared definition should succeed"
    | true -> ()
    let afterAdd = PaintRequirements.cached zone
    Assert.False(obj.ReferenceEquals(before, afterAdd))
    Assert.Contains(struct ("L", ""), afterAdd.Pairs)
    // Removing the binding invalidates the cache again and drops the empty-key pair.
    match Selection.editShaderDefinition shared &state "L" (TestSupport.standardProgram inactive) with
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
    match setPropPaint zone ref (Some (Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    let initialTarget = target state
    Assert.Equal<PaintChannel list>([ Green ], PaintTarget.channelsFor SplatMap.Primary initialTarget)
    Assert.Equal(Blend, (PaintTarget.roleVectorFor SplatMap.Primary initialTarget).Red)
    Assert.Equal(Independent, (PaintTarget.roleVectorFor SplatMap.Primary initialTarget).Blue)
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
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.OriginalMaterial, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource Red, Surface.OriginalMaterial, 0.2f)))
    match Selection.editShaderDefinition shared &state "L" (TestSupport.standardProgram restoredSurface) with
    | false -> Assert.Fail (Diagnostics.lastMessage ())
    | true -> ()
    let restoredTarget = target state
    Assert.Equal<PaintChannel list>([ Red; Green; Blue ], PaintTarget.channelsFor SplatMap.Primary restoredTarget)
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
            (Some (ConstantValue 0.7f))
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
        PaintRequirements.collectWith candidate (Map.ofList [ ref, assignment ]) (Map.ofList [ ref, TestSupport.paintSetOf (Some (SplatMap.Painted map)) ]) Map.empty zone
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
              Effect = { Grass.defaultEffect with Density = ConstantValue 400.0f }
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


[<Fact>]
let ``a new map inherits the target's established layout even from a dormant map`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    let dormantId = System.Guid.NewGuid()
    let nextId = System.Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = nextId
          Name = "Lighting"
          Channels = { Red = Some "Transmission"; Green = None; Blue = None; Alpha = None } }
    let texture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let ground =
        { TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, texture; SplatMap.Green, texture ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
               TestSupport.declaration SplatMap.Green "Moss" SplatMap.Blend |]
            (Some (SplatMap.PaintedValue ({ Map = SplatMap.Extra nextId; Channel = SplatMap.Red }, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let library =
        match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) testShaderLibrary with
        | Ok library -> library
        | Error reason -> failwith reason
    zone.Library <- library
    state.Shaders <- library
    let dormantPlan : SplatMap.MapPlan =
        { OriginX = 2.0f; OriginZ = 3.0f; ExtentX = 4.0f; ExtentZ = 5.0f; Width = 32; Height = 40; Density = 8.0f; Reduced = false }
    let dormantRoles =
        TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent
    let dormant = SplatMap.createMapWithRoles dormantPlan dormantRoles
    match Zone.setPropPaint zone ref (Map.ofList [ SplatMap.Extra dormantId, SplatMap.Painted dormant ]) with
    | Ok () -> ()
    | Error reason -> failwith reason
    state.Editor <- { state.Editor with PaintMap = SplatMap.Extra nextId }
    let resolved = target state
    match PaintTool.plannedFootprint state resolved (SplatMap.Extra nextId) with
    | Ok plan ->
        Assert.Equal(2.0f, plan.OriginX)
        Assert.Equal(3.0f, plan.OriginZ)
        Assert.Equal(4.0f, plan.ExtentX)
        Assert.Equal(5.0f, plan.ExtentZ)
        Assert.Equal(32, plan.Width)
        Assert.Equal(40, plan.Height)
        Assert.Equal(8.0f, plan.Density)
    | Error reason -> Assert.Fail reason
    do startTarget &state
    let stroke = state.Editor.PaintStroke.Value
    Assert.Equal(SplatMap.Extra nextId, stroke.Map)
    Assert.Equal(32, stroke.Plan.Value.Width)
    Assert.Equal(40, stroke.Plan.Value.Height)
    PaintTool.cancelStroke &state


[<Fact>]
let ``a damaged map's recorded layout still fixes the target's shared layout`` () =
    let _, initial, zone, ref = rig ()
    let mutable state = initial
    let damagedId = System.Guid.NewGuid()
    let nextId = System.Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = nextId
          Name = "Lighting"
          Channels = { Red = Some "Transmission"; Green = None; Blue = None; Alpha = None } }
    let texture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let ground =
        { TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, texture; SplatMap.Green, texture ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
               TestSupport.declaration SplatMap.Green "Moss" SplatMap.Blend |]
            (Some (SplatMap.PaintedValue ({ Map = SplatMap.Extra nextId; Channel = SplatMap.Red }, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let library =
        match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) testShaderLibrary with
        | Ok library -> library
        | Error reason -> failwith reason
    zone.Library <- library
    state.Shaders <- library
    let independentRoles =
        TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent
    let reference : SplatMap.Reference =
        { Hash = String.replicate 64 "b"
          OriginX = 5.0f
          OriginZ = 6.0f
          ExtentX = 7.0f
          ExtentZ = 8.0f
          Width = 70
          Height = 80
          Roles = independentRoles }
    match Zone.setPropPaint zone ref (Map.ofList [ SplatMap.Extra damagedId, SplatMap.Damaged (reference, "payload is missing") ]) with
    | Ok () -> ()
    | Error reason -> failwith reason
    state.Editor <- { state.Editor with PaintMap = SplatMap.Extra nextId }
    let resolved = target state
    match PaintTool.plannedFootprint state resolved (SplatMap.Extra nextId) with
    | Ok plan ->
        Assert.Equal(5.0f, plan.OriginX)
        Assert.Equal(6.0f, plan.OriginZ)
        Assert.Equal(7.0f, plan.ExtentX)
        Assert.Equal(8.0f, plan.ExtentZ)
        Assert.Equal(70, plan.Width)
        Assert.Equal(80, plan.Height)
    | Error reason -> Assert.Fail reason


[<Fact>]
let ``a first-time additional map allocates its paint array before the stroke is committed`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    let store = PaintStore.create System.IntPtr.Zero
    state.PaintStore <- Some store
    let nextId = System.Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = nextId; Name = "Lighting"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let extraSource : SplatMap.PaintSource = { Map = SplatMap.Extra nextId; Channel = Red }
    let ground =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (extraSource, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let library =
        match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) testShaderLibrary with
        | Ok library -> library
        | Error reason -> failwith reason
    zone.Library <- library
    state.Shaders <- library
    state.Editor <- { state.Editor with PaintMode = true; PaintMap = SplatMap.Extra nextId; PaintBrush = brush Red }
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    do startTarget &state
    let resolved = target state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let depth = state.Editor.Undo.Applied.Length
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.True((Zone.getPropPaint zone ref).ContainsKey (SplatMap.Extra nextId))
    let pair = ("LayeredGrass", resolved.Key)
    Assert.True(store.Layered.ContainsKey pair)
    let binding = store.Layered.[pair]
    Assert.True(binding.Slices.ContainsKey (SplatMap.Extra nextId))
    Assert.True(store.PaintArrays.ContainsKey binding.PaintArrayKey)
    Assert.Equal(2, store.PaintArrays.[binding.PaintArrayKey].Layers)

[<Fact>]
let ``a first-time paint array creation failure rolls the stroke back before history`` () =
    let shared, initial, zone, ref = rig ()
    let mutable state = initial
    let store = PaintStore.create System.IntPtr.Zero
    state.PaintStore <- Some store
    state.Editor <- { state.Editor with PaintMode = true }
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    do startTarget &state
    let resolved = target state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    let depth = state.Editor.Undo.Applied.Length
    do Diagnostics.clear ()
    // The rig's layered definition names a Blend texture that this headless state does not carry,
    // so creating the layered binding (and its paint array) fails when the stroke is released.
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.True((propPaint zone ref).IsNone)
    Assert.Contains("missing", Diagnostics.lastMessage ())

[<Fact>]
let ``a completed stroke on an already resident map keeps its paint array`` () =
    let shared, initial, zone, _ = rig ()
    let mutable state = initial
    let store = PaintStore.create System.IntPtr.Zero
    state.PaintStore <- Some store
    let nextId = System.Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = nextId; Name = "Lighting"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let extraSource : SplatMap.PaintSource = { Map = SplatMap.Extra nextId; Channel = Red }
    let ground =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (extraSource, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let library =
        match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) testShaderLibrary with
        | Ok library -> library
        | Error reason -> failwith reason
    zone.Library <- library
    state.Shaders <- library
    state.Editor <- { state.Editor with PaintMode = true; PaintMap = SplatMap.Extra nextId; PaintBrush = brush Red }
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    do startTarget &state
    let resolved = target state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    let pair = ("LayeredGrass", resolved.Key)
    let firstKey = store.Layered.[pair].PaintArrayKey
    let firstArray = store.PaintArrays.[firstKey]
    let arraysBefore = store.PaintArrays.Count
    let depth = state.Editor.Undo.Applied.Length
    // A second stroke edits pixels on an already-resident map: the array is retained.
    state.Editor <- { state.Editor with PaintBrush = { brush Red with Erase = true } }
    do startTarget &state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(arraysBefore, store.PaintArrays.Count)
    Assert.Equal(firstKey, store.Layered.[pair].PaintArrayKey)
    Assert.True(obj.ReferenceEquals(firstArray, store.PaintArrays.[firstKey]))

[<Fact>]
let ``painting a map only one definition consumes keeps the other definitions' arrays`` () =
    let nextId = System.Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = nextId; Name = "Vegetation"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let extraSource : SplatMap.PaintSource = { Map = SplatMap.Extra nextId; Channel = Red }
    let withExtra =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (extraSource, Surface.Explicit 0.2f, 0.9f)))
            (Some (SplatMap.PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.0f, 1.0f))) with
            ExtraMaps = [| extra |] }
    let primaryOnly =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.2f, 0.9f)))
            (Some (SplatMap.PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.0f, 1.0f)))
    let library =
        testShaderLibrary
        |> addLayeredDefinition "WithExtra" (TestSupport.standardProgram withExtra)
        |> addLayeredDefinition "PrimaryOnly" (TestSupport.standardProgram primaryOnly)
    let assets =
        managerWith []
            [ "twin",
              residentAsset "twin" [| { triangleSubmesh () with MaterialIndex = 0 }; { triangleSubmesh () with MaterialIndex = 1 } |] [||] ]
            []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    zone.Library <- library
    state.Shaders <- library
    let ref = Zone.spawnProp zone state.Physics assets (entity "twin") "twin"
    do Zone.setPropSurfaces zone ref
        { Whole = Some (testAssignment "WithExtra")
          Slots = [| { MaterialIndex = 1; Assignment = testAssignment "PrimaryOnly" } |] }
    let store = PaintStore.create System.IntPtr.Zero
    state.PaintStore <- Some store
    state.Editor <- { state.Editor with Selection = Some ref; PaintMode = true; PaintBrush = brush Blue; PaintDensity = 32.0f }
    state.Camera <- Camera.create (Vector3(0.25f, 0.25f, 5.0f)) (Vector3(0.25f, 0.25f, 0.0f))
    // Paint Primary first so both definitions own resident arrays.
    do startTarget &state
    let resolved = target state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    let pairWithExtra = ("WithExtra", resolved.Key)
    let pairPrimaryOnly = ("PrimaryOnly", resolved.Key)
    Assert.True(store.Layered.ContainsKey pairWithExtra)
    Assert.True(store.Layered.ContainsKey pairPrimaryOnly)
    Assert.False(store.Layered.[pairPrimaryOnly].Slices.ContainsKey (SplatMap.Extra nextId))
    // The first extra stroke allocates only the consuming definition's array.
    state.Editor <- { state.Editor with PaintMap = SplatMap.Extra nextId; PaintBrush = brush Red }
    do startTarget &state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.True(store.Layered.[pairWithExtra].Slices.ContainsKey (SplatMap.Extra nextId))
    Assert.False(store.Layered.[pairPrimaryOnly].Slices.ContainsKey (SplatMap.Extra nextId))
    let withExtraKey = store.Layered.[pairWithExtra].PaintArrayKey
    let primaryOnlyKey = store.Layered.[pairPrimaryOnly].PaintArrayKey
    let arraysBefore = store.PaintArrays.Count
    let depth = state.Editor.Undo.Applied.Length
    // A further pixel edit on the extra map must not rebuild either definition's array.
    state.Editor <- { state.Editor with PaintBrush = { brush Red with Erase = true } }
    do startTarget &state
    do PaintTool.applyHitToStroke zone resolved state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(arraysBefore, store.PaintArrays.Count)
    Assert.Equal(withExtraKey, store.Layered.[pairWithExtra].PaintArrayKey)
    Assert.Equal(primaryOnlyKey, store.Layered.[pairPrimaryOnly].PaintArrayKey)

[<Fact>]
let ``recovery map selection lists stored maps while the target is hidden`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, ref = rig ()
        let mutable state = initial
        let extraId = System.Guid.NewGuid()
        let map = emptyMap 1 1
        match PaintStore.writeMap "." map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            match Zone.setPropPaint zone ref (Map.ofList [ SplatMap.Primary, Painted (emptyMap 1 1); SplatMap.Extra extraId, Damaged (reference, "payload is missing") ]) with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            // Hiding the target keeps stored paint while refusing normal target resolution.
            do Zone.setFlags zone ref { Enabled = true; Visible = false; Selectable = true; Draggable = true }
            match PaintTool.resolveTarget state with
            | Ok _ -> Assert.Fail "a hidden target must not resolve"
            | Error reason -> Assert.Contains("hidden", reason)
            Assert.Equal<SplatMap.PaintMapId list>([ SplatMap.Primary; SplatMap.Extra extraId ], PaintTool.storedPaintMaps state)
            // Selecting the stored additional map makes its recovery actions available.
            state.Editor <- { state.Editor with PaintMap = SplatMap.Extra extraId }
            match PaintTool.selectedPaint state with
            | Ok (_, mapId, Some (Damaged (_, reason))) ->
                Assert.Equal(SplatMap.Extra extraId, mapId)
                Assert.Contains("payload is missing", reason)
            | other -> Assert.Fail (sprintf "expected the damaged additional map, got %A" other)
            match PaintTool.retryLoad shared &state with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            Assert.True((Zone.getPropPaint zone ref).ContainsKey (SplatMap.Extra extraId)))

// ── spec 132 SC-008 multi-map acceptance ──

let private strokePart
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (zone: Zone.Zone)
    (ref: EntityRef)
    (mapId: SplatMap.PaintMapId)
    (brush: EditorState.PaintBrush) : unit =
    state.Editor <- { state.Editor with PaintMode = true; Selection = Some ref; PaintMap = mapId; PaintBrush = brush }
    let depth = state.Editor.Undo.Applied.Length
    match PaintTool.startStroke &state with
    | Error reason -> failwith reason
    | Ok () -> ()
    match PaintTool.resolveTarget state with
    | Error reason -> failwith reason
    | Ok target -> PaintTool.applyHitToStroke zone target state.Editor.PaintStroke.Value (Some (Vector3(0.5f, 0.5f, 0.5f)))
    PaintTool.update shared (paintInput false false true 0.0f 0.0f) 800.0f 600.0f &state
    Assert.True(state.Editor.PaintStroke.IsNone)
    // One completed stroke is exactly one history entry.
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)

let private sampleIndexAt (x: float32) (z: float32) (map: SplatMap.Map) : int =
    let ix = int (floor ((x - map.OriginX) / map.ExtentX * float32 map.Width)) |> max 0 |> min (map.Width - 1)
    let iz = int (floor ((z - map.OriginZ) / map.ExtentZ * float32 map.Height)) |> max 0 |> min (map.Height - 1)
    iz * map.Width + ix

let private paintedMapsOf (zone: Zone.Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) : Map<SplatMap.PaintMapId, SplatMap.Map> =
    Zone.getPartPaint zone layerId name submeshIndex submeshCount
    |> Map.toList
    |> List.choose (fun (id, paint) ->
        match paint with
        | SplatMap.Painted map -> Some (id, map)
        | _ -> None)
    |> Map.ofList

let private coverageFor (index: int) (maps: Map<SplatMap.PaintMapId, SplatMap.Map>) (source: SplatMap.PaintSource) : Vector4 =
    match Map.tryFind source.Map maps with
    | Some map when index >= 0 && index * 4 + 3 < map.Weights.Length ->
        let offset = index * 4
        Vector4(float32 map.Weights.[offset] / 255.0f, float32 map.Weights.[offset + 1] / 255.0f, float32 map.Weights.[offset + 2] / 255.0f, float32 map.Weights.[offset + 3] / 255.0f)
    | _ -> Vector4.Zero

let private groundScalarValue (binding: Surface.ScalarBinding option) (coverage: SplatMap.PaintSource -> Vector4) : float32 =
    match binding with
    | None -> 0.0f
    | Some (SplatMap.ConstantValue value) -> value
    | Some (SplatMap.PaintedValue (source, zero, full)) ->
        match zero with
        | Surface.Explicit value -> value + Grass.coverageOf (coverage source) source.Channel * (full - value)
        | Surface.OriginalMaterial -> failwith "the SC-008 bindings use explicit endpoints"

let private groundAndGrass (library: ShaderLibrary.ShaderLibrary) : Surface.Ground * Grass.GrassEffect =
    match (ShaderLibrary.tryFind "Lawn" library).Value.Program with
    | Surface.Static (Surface.Grass (ground, effect)) -> ground, effect
    | _ -> failwith "expected the Lawn grass program"

let private byteAt (maps: Map<SplatMap.PaintMapId, SplatMap.Map>) (mapId: SplatMap.PaintMapId) (channel: SplatMap.PaintChannel) : byte =
    match Map.tryFind mapId maps with
    | Some map ->
        let index = sampleIndexAt 0.5f 0.5f map
        map.Weights.[index * 4 + SplatMap.channelIndex channel]
    | None -> 0uy

[<Fact>]
let ``SC-008 multi-map painting isolates maps and placements and preserves samples across lifecycle edits`` () =
    withTempDir (fun _ ->
        let heightId = System.Guid.NewGuid()
        let shadeId = System.Guid.NewGuid()
        let heightMap : SplatMap.ExtraMap =
            { Id = heightId
              Name = "Vegetation"
              Channels = { Red = Some "Height"; Green = Some "Sheen"; Blue = Some "Bend"; Alpha = Some "Ridge" } }
        let shadeMap : SplatMap.ExtraMap =
            { Id = shadeId; Name = "Lighting"; Channels = { Red = Some "Shade"; Green = None; Blue = None; Alpha = None } }
        let dirt : Surface.LayeredTexture = { Resource = "Dirt"; TileMetres = 1.0f }
        let moss : Surface.LayeredTexture = { Resource = "Moss"; TileMetres = 1.0f }
        let pathTexture : Surface.LayeredTexture = { Resource = "Path"; TileMetres = 1.0f }
        let wear : Surface.LayeredTexture = { Resource = "Wear"; TileMetres = 1.0f }
        let heightSource : SplatMap.PaintSource = { Map = SplatMap.Extra heightId; Channel = Red }
        let shadeSource : SplatMap.PaintSource = { Map = SplatMap.Extra shadeId; Channel = Red }
        let ground =
            { TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ Red, dirt; Green, moss; Blue, pathTexture; Alpha, wear ])
                [| TestSupport.declaration Red "Dirt" SplatMap.Blend
                   TestSupport.declaration Green "Moss" SplatMap.Blend
                   TestSupport.declaration Blue "Path" SplatMap.Blend
                   TestSupport.declaration Alpha "Wear" SplatMap.Blend |]
                (Some (SplatMap.PaintedValue (heightSource, Surface.Explicit 0.2f, 0.9f)))
                (Some (SplatMap.PaintedValue (shadeSource, Surface.Explicit 0.0f, 1.0f))) with
                ExtraMaps = [| heightMap; shadeMap |] }
        let effect =
            { Grass.defaultEffect with
                Density = SplatMap.PaintedValue ({ Map = Primary; Channel = Red }, 0.0f, 400.0f)
                Height = SplatMap.PaintedValue (heightSource, 0.055f, 0.39f)
                Width = SplatMap.PaintedValue ({ Map = SplatMap.Extra heightId; Channel = Green }, 0.01f, 0.1f)
                Curvature = SplatMap.PaintedValue ({ Map = SplatMap.Extra heightId; Channel = Blue }, 0.1f, 0.9f)
                Variation = SplatMap.PaintedValue ({ Map = SplatMap.Extra heightId; Channel = Alpha }, 0.1f, 0.9f)
                MaxSlopeDegrees = SplatMap.PaintedValue (shadeSource, 10.0f, 60.0f) }
        let library =
            match ShaderLibrary.tryCreate "Lawn" (TestSupport.grassProgram ground effect) ShaderLibrary.empty with
            | Ok value -> value
            | Error reason -> failwith reason
        let textures =
            [ "Dirt", "textures/dirt.png"; "Moss", "textures/moss.png"; "Path", "textures/path.png"; "Wear", "textures/wear.png" ]
            |> List.fold (fun (acc: TextureLibrary.TextureLibrary) (name, path) ->
                match TextureLibrary.tryCreate name path None None None None acc with
                | Ok value -> value
                | Error reason -> failwith reason)
                TextureLibrary.empty
        let assets =
            managerWith [] []
                [ "grounds",
                  residentAsset "grounds" [| triangleSubmesh (); triangleSubmesh () |]
                      [| environmentPart "left" 0 1; environmentPart "right" 1 1 |] ]
        let shared = headlessSharedWith assets
        let zone = newZone ()
        let mutable state = stateWithZone zone
        state.Textures <- textures
        zone.Library <- library
        state.Shaders <- library
        let layerId = installLinked zone state.Physics assets "grounds" "grounds"
        do Zone.setLayerLink zone state.Physics layerId Editable
        let partSurface (name: string) (submeshIndex: int) : Surface.PartSurface =
            { Name = name
              SubmeshIndex = submeshIndex
              SubmeshCount = 1
              Assignments = { Whole = Some (testAssignment "Lawn"); Slots = [||] } }
        let layer = (Zone.tryLayer zone layerId).Value
        do Zone.setLayerSettings zone state.Physics assets layerId
            { layer.Settings with
                Shader = testAssignment "Lawn"
                PartSurfaces = [| partSurface "left" 0; partSurface "right" 1 |] }
        let partRefIn (layer: Entity.EnvironmentLayer) (name: string) : EntityRef =
            let mutable found = None
            let slots = layer.Parts.Slots
            let mutable i = 0
            while found.IsNone && i < slots.Length do
                let slot = &slots.[i]
                if slot.Alive then
                    let part = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                    if part.State.Base.Name = name then found <- Some (Entity.partRef layer.PartEpoch (uint32 i) slot.Generation)
                i <- i + 1
            match found with
            | Some value -> value
            | None -> failwithf "missing part '%s'" name
        let left = partRefIn (Zone.tryLayer zone layerId).Value "left"
        state.Editor <- { state.Editor with PaintDensity = 16.0f; PaintMode = true; Selection = Some left }
        let blendBrush (channel: SplatMap.PaintChannel) (strength: float32) : EditorState.PaintBrush =
            { Radius = 2.0f; Strength = strength; Hardness = 1.0f; Channel = channel; Erase = false; TargetCoverage = 1.0f }
        let coverageBrush (channel: SplatMap.PaintChannel) (coverage: float32) : EditorState.PaintBrush =
            { Radius = 2.0f; Strength = 1.0f; Hardness = 1.0f; Channel = channel; Erase = false; TargetCoverage = coverage }
        let eraseBrush (channel: SplatMap.PaintChannel) : EditorState.PaintBrush =
            { Radius = 2.0f; Strength = 1.0f; Hardness = 1.0f; Channel = channel; Erase = true; TargetCoverage = 1.0f }
        let leftMaps () = paintedMapsOf zone layerId "left" 0 1
        let rightMaps () = paintedMapsOf zone layerId "right" 1 1
        let valuesAt (library: ShaderLibrary.ShaderLibrary) (maps: Map<SplatMap.PaintMapId, SplatMap.Map>) =
            let ground, effect = groundAndGrass library
            let sample =
                match Map.tryFind Primary maps with
                | Some map -> sampleIndexAt 0.5f 0.5f map
                | None -> 0
            let coverage = coverageFor sample maps
            Grass.evaluateBinding coverage effect.Density,
            Grass.evaluateBinding coverage effect.Height,
            Grass.evaluateBinding coverage effect.MaxSlopeDegrees,
            groundScalarValue ground.Roughness coverage,
            groundScalarValue ground.Metallic coverage
        let oneStep (span: float32) = span / 255.0f + 0.001f
        // Zero coverage on both unpainted placements reads the zero endpoints.
        let density0, height0, slope0, rough0, metal0 = valuesAt state.Shaders (leftMaps ())
        Assert.Equal(0.0f, density0)
        Assert.Equal(0.055f, height0)
        Assert.Equal(10.0f, slope0)
        Assert.Equal(0.2f, rough0)
        Assert.Equal(0.0f, metal0)
        Assert.Empty(rightMaps ())
        // 0 %, 50 % and 100 % on same-colour sources across three maps: each reads its own coverage.
        do strokePart shared &state zone left Primary (blendBrush Red 0.5f)
        let maps = leftMaps ()
        let primaryRed50 = byteAt maps Primary Red
        Assert.InRange(primaryRed50, 127uy, 129uy)
        let weight = float32 primaryRed50 / 255.0f
        let density50, height50, slope50, rough50, metal50 = valuesAt state.Shaders maps
        Assert.InRange(abs (density50 - weight * 400.0f), 0.0f, oneStep 400.0f)
        Assert.Equal(0.055f, height50)
        Assert.Equal(10.0f, slope50)
        Assert.Equal(0.2f, rough50)
        Assert.Equal(0.0f, metal50)
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Red 0.5f)
        let maps = leftMaps ()
        let heightRed50 = byteAt maps (SplatMap.Extra heightId) Red
        Assert.InRange(heightRed50, 127uy, 129uy)
        let weight = float32 heightRed50 / 255.0f
        let _, height, _, rough, _ = valuesAt state.Shaders maps
        Assert.InRange(abs (height - (0.055f + weight * 0.335f)), 0.0f, oneStep 0.335f)
        Assert.InRange(abs (rough - (0.2f + weight * 0.7f)), 0.0f, oneStep 0.7f)
        Assert.Equal(primaryRed50, byteAt maps Primary Red)
        do strokePart shared &state zone left (SplatMap.Extra shadeId) (coverageBrush Red 0.5f)
        let maps = leftMaps ()
        let shadeRed50 = byteAt maps (SplatMap.Extra shadeId) Red
        Assert.InRange(shadeRed50, 127uy, 129uy)
        let weight = float32 shadeRed50 / 255.0f
        let _, _, slope, _, metal = valuesAt state.Shaders maps
        Assert.InRange(abs (slope - (10.0f + weight * 50.0f)), 0.0f, oneStep 50.0f)
        Assert.InRange(abs (metal - weight), 0.0f, oneStep 1.0f)
        Assert.Equal(primaryRed50, byteAt maps Primary Red)
        Assert.Equal(heightRed50, byteAt maps (SplatMap.Extra heightId) Red)
        // Full coverage on every map reaches every full endpoint independently.
        do strokePart shared &state zone left Primary (blendBrush Red 1.0f)
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Red 1.0f)
        do strokePart shared &state zone left (SplatMap.Extra shadeId) (coverageBrush Red 1.0f)
        let maps = leftMaps ()
        Assert.Equal(255uy, byteAt maps Primary Red)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Red)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra shadeId) Red)
        let density, height, slope, rough, metal = valuesAt state.Shaders maps
        Assert.InRange(abs (density - 400.0f), 0.0f, oneStep 400.0f)
        Assert.InRange(abs (height - 0.39f), 0.0f, oneStep 0.335f)
        Assert.InRange(abs (slope - 60.0f), 0.0f, oneStep 50.0f)
        Assert.InRange(abs (rough - 0.9f), 0.0f, oneStep 0.7f)
        Assert.InRange(abs (metal - 1.0f), 0.0f, oneStep 1.0f)
        // Erasing one source returns that map's value to its zero endpoint and nothing else.
        do strokePart shared &state zone left (SplatMap.Extra shadeId) (eraseBrush Red)
        let maps = leftMaps ()
        Assert.Equal(0uy, byteAt maps (SplatMap.Extra shadeId) Red)
        Assert.Equal(255uy, byteAt maps Primary Red)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Red)
        let _, _, slope, _, metal = valuesAt state.Shaders maps
        Assert.Equal(10.0f, slope)
        Assert.Equal(0.0f, metal)
        // All four independent channels of one extra map reach full strength together.
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Green 1.0f)
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Blue 1.0f)
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Alpha 1.0f)
        let maps = leftMaps ()
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Red)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Green)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Blue)
        Assert.Equal(255uy, byteAt maps (SplatMap.Extra heightId) Alpha)
        Assert.Equal(255uy, byteAt maps Primary Red)
        Assert.Equal(0uy, byteAt maps (SplatMap.Extra shadeId) Red)
        // The other placement stays untouched through every stroke.
        Assert.Empty(rightMaps ())
        let snapshot (maps: Map<SplatMap.PaintMapId, SplatMap.Map>) =
            maps |> Map.map (fun _ map -> Array.copy map.Weights)
        let sameBytes (expected: Map<SplatMap.PaintMapId, byte[]>) (actual: Map<SplatMap.PaintMapId, SplatMap.Map>) =
            Assert.Equal<SplatMap.PaintMapId list>(expected |> Map.toList |> List.map fst, actual |> Map.toList |> List.map fst)
            for KeyValue (id, weights) in expected do
                Assert.Equal<byte[]>(weights, actual.[id].Weights)
        let isolated = snapshot maps
        // A stroke on one map leaves every other map and placement byte-identical.
        do strokePart shared &state zone left (SplatMap.Extra heightId) (coverageBrush Green 0.25f)
        let maps = leftMaps ()
        Assert.Equal(64uy, byteAt maps (SplatMap.Extra heightId) Green)
        let others = maps |> Map.filter (fun id _ -> id <> SplatMap.Extra heightId)
        sameBytes (isolated |> Map.filter (fun id _ -> id <> SplatMap.Extra heightId)) others
        Assert.Equal(isolated.[SplatMap.Extra heightId].[sampleIndexAt 0.5f 0.5f maps.[SplatMap.Extra heightId] * 4 + 0], byteAt maps (SplatMap.Extra heightId) Red)
        Assert.Empty(rightMaps ())
        // Erase affects only the selected map.
        let beforeErase = snapshot (leftMaps ())
        do strokePart shared &state zone left (SplatMap.Extra heightId) (eraseBrush Blue)
        let maps = leftMaps ()
        Assert.Equal(0uy, byteAt maps (SplatMap.Extra heightId) Blue)
        sameBytes (beforeErase |> Map.remove (SplatMap.Extra heightId)) (maps |> Map.remove (SplatMap.Extra heightId))
        Assert.Empty(rightMaps ())
        // Reset affects only the selected map and records one history step.
        let beforeReset = leftMaps ()
        let resetDepth = state.Editor.Undo.Applied.Length
        state.Editor <- { state.Editor with Selection = Some left; PaintMap = SplatMap.Extra shadeId }
        match PaintTool.resetPaint shared &state with
        | Error reason -> Assert.Fail reason
        | Ok () -> ()
        Assert.Equal(resetDepth + 1, state.Editor.Undo.Applied.Length)
        let maps = leftMaps ()
        Assert.False(maps.ContainsKey (SplatMap.Extra shadeId))
        sameBytes (snapshot beforeReset |> Map.remove (SplatMap.Extra shadeId)) maps
        Assert.Empty(rightMaps ())
        // Recovery restores only the selected damaged map.
        let recoveredShade = beforeReset.[SplatMap.Extra shadeId]
        match PaintStore.writeMap "." recoveredShade with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            let damaged =
                Map.add (SplatMap.Extra shadeId) (Damaged (reference, "payload is missing")) (Zone.getPartPaint zone layerId "left" 0 1)
            match Zone.setPartPaint zone layerId "left" 0 1 damaged with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            match PaintTool.retryLoad shared &state with
            | Error reason -> Assert.Fail reason
            | Ok () -> ()
            let maps = leftMaps ()
            sameBytes (snapshot beforeReset) maps
            Assert.True(samePaint (Some (Painted recoveredShade)) (Map.tryFind (SplatMap.Extra shadeId) maps |> Option.map Painted))
            Assert.Empty(rightMaps ())
        let leftBytes () = leftMaps () |> Map.map (fun _ map -> Array.copy map.Weights)
        let assertLeftUnchanged (expected: Map<SplatMap.PaintMapId, byte[]>) =
            sameBytes expected (leftMaps ())
        let stable = leftBytes ()
        // Rename and reorder keep map identities, bindings and every sample.
        let renameDepth = state.Editor.Undo.Applied.Length
        match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
        | Surface.Static (Surface.Grass (currentGround, currentEffect)) ->
            let renamedMaps =
                currentGround.ExtraMaps
                |> Array.map (fun map -> if map.Id = heightId then { map with Name = "Canopy" } else map)
                |> Array.rev
            let renamedGround = { currentGround with PrimaryName = "Ground renamed"; ExtraMaps = renamedMaps }
            Assert.True(Selection.editShaderDefinition shared &state "Lawn" (TestSupport.grassProgram renamedGround currentEffect))
            Assert.Equal(renameDepth + 1, state.Editor.Undo.Applied.Length)
            assertLeftUnchanged stable
            match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
            | Surface.Static (Surface.Grass (editedGround, editedEffect)) ->
                Assert.Equal("Ground renamed", editedGround.PrimaryName)
                Assert.Equal<SplatMap.PaintMapId list>([ SplatMap.Extra shadeId; SplatMap.Extra heightId ], editedGround.ExtraMaps |> Array.map (fun map -> SplatMap.Extra map.Id) |> Array.toList)
                Assert.Equal(Some heightSource, Grass.bindingSource editedEffect.Height)
                Assert.Equal(Some shadeSource, Grass.bindingSource editedEffect.MaxSlopeDegrees)
            | _ -> Assert.Fail "expected the edited grass program"
            do Undo.undoHistory shared &state
            assertLeftUnchanged stable
            match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
            | Surface.Static (Surface.Grass (restoredGround, _)) ->
                Assert.Equal("Ground", restoredGround.PrimaryName)
                Assert.Equal<System.Guid list>([ heightId; shadeId ], restoredGround.ExtraMaps |> Array.map (fun map -> map.Id) |> Array.toList)
            | _ -> Assert.Fail "expected the restored grass program"
            do Undo.redoHistory shared &state
            assertLeftUnchanged stable
        | _ -> Assert.Fail "expected the Lawn grass program"
        // Standard <-> Grass conversion preserves ground identities and every sample.
        let convertDepth = state.Editor.Undo.Applied.Length
        Assert.True(Selection.convertShaderToStandard shared &state "Lawn")
        Assert.Equal(convertDepth + 1, state.Editor.Undo.Applied.Length)
        assertLeftUnchanged stable
        match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
        | Surface.Static (Surface.Standard convertedGround) ->
            Assert.Equal(Some heightSource, convertedGround.Roughness |> Option.bind (fun binding -> match binding with | SplatMap.PaintedValue (source, _, _) -> Some source | _ -> None))
            let expectedMaps = [ SplatMap.Primary; SplatMap.Extra heightId; SplatMap.Extra shadeId ] |> List.sortWith SplatMap.compareMapIds
            Assert.Equal<SplatMap.PaintMapId list>(expectedMaps, Surface.consumedMaps (TestSupport.standardProgram convertedGround))
        | _ -> Assert.Fail "expected a Standard program"
        do Undo.undoHistory shared &state
        assertLeftUnchanged stable
        do Undo.redoHistory shared &state
        assertLeftUnchanged stable
        Assert.True(Selection.convertShaderToGrass shared &state "Lawn")
        assertLeftUnchanged stable
        match (ShaderLibrary.tryFind "Lawn" state.Shaders).Value.Program with
        | Surface.Static (Surface.Grass (convertedGround, convertedEffect)) ->
            Assert.Equal(0.2f, groundScalarValue convertedGround.Roughness (fun _ -> Vector4.Zero))
            Assert.Equal(Grass.defaultEffect.Height, convertedEffect.Height)
            let expectedMaps = [ SplatMap.Primary; SplatMap.Extra heightId; SplatMap.Extra shadeId ] |> List.sortWith SplatMap.compareMapIds
            Assert.Equal<SplatMap.PaintMapId list>(expectedMaps, Surface.consumedMaps (TestSupport.grassProgram convertedGround convertedEffect))
        | _ -> Assert.Fail "expected a Grass program after conversion"
        // Streaming unload and reload preserve stored samples.
        let layer = (Zone.tryLayer zone layerId).Value
        let settings = layer.Settings
        do Zone.setLayerSettings zone state.Physics assets layerId { settings with Streaming = Manual false }
        do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
        Assert.Equal(Entity.LayerState.Unloaded, (Zone.tryLayer zone layerId).Value.State)
        assertLeftUnchanged stable
        do Zone.setLayerSettings zone state.Physics assets layerId settings
        do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
        Assert.Equal(Entity.LayerState.Active, (Zone.tryLayer zone layerId).Value.State)
        assertLeftUnchanged stable
        Assert.Empty(rightMaps ())
        // Save and reload keep definition identities and samples.
        let staging = ScenarioZone.captureStaging zone
        let zoneSnapshot : ScenarioZone.ScenarioZone = { Staging = staging; Actors = [||]; Waypoints = [||]; Triggers = [||] }
        let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", zoneSnapshot ]; Cue = Cue.Cue.Fin }
        let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
        let hashToWeights = System.Collections.Generic.Dictionary<string, byte[]>()
        for KeyValue (_, map) in leftMaps () do
            hashToWeights.[SplatMap.hashMap map] <- Array.copy map.Weights
        let text = Project.encodeWith textures state.Shaders state.DefaultActorShader registry
        let loader (reference: SplatMap.Reference) =
            match hashToWeights.TryGetValue reference.Hash with
            | true, weights -> Ok (Array.copy weights)
            | false, _ -> Error (sprintf "missing payload '%s'" reference.Hash)
        let decoded = Project.decodeWithLoader loader text
        match (ShaderLibrary.tryFind "Lawn" decoded.Shaders).Value.Program with
        | Surface.Static (Surface.Grass (decodedGround, _)) ->
            Assert.Equal<System.Guid list>([ shadeId; heightId ], decodedGround.ExtraMaps |> Array.map (fun map -> map.Id) |> Array.toList)
            Assert.Equal("Ground renamed", decodedGround.PrimaryName)
        | _ -> Assert.Fail "expected the decoded grass program"
        let decodedContents = (ScenarioRegistry.tryContents "Intro" decoded.Scenarios).Value
        let decodedLayer = (Map.find "start" decodedContents.Zones).Staging.Layers.[0]
        for name, submeshIndex in [ "left", 0; "right", 1 ] do
            let entry = EnvironmentLayer.findPartPaint decodedLayer.Settings.PartPaints name submeshIndex 1
            match name, entry with
            | "left", ValueSome stored ->
                let decodedMaps =
                    stored.Paints
                    |> Map.toList
                    |> List.choose (fun (id, paint) ->
                        match paint with
                        | SplatMap.Painted map -> Some (id, map)
                        | _ -> None)
                    |> Map.ofList
                sameBytes stable decodedMaps
            | "left", ValueNone -> Assert.Fail "part 'left' paint missing after decode"
            | _, ValueSome stored -> Assert.Empty stored.Paints
            | _, ValueNone -> ())
