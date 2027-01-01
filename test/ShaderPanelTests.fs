module ShaderPanelTests

// The Shaders panel commit paths (spec 124): definition create/edit/duplicate/rename/delete validate
// before mutation, rewrite references atomically, undo/redo and persist, while shared-definition and
// local parameter drags preview live uses without recording history. Headless; one native-frame test
// drives the real ImGui drawing path through the bundled libcimgui to verify idle frames stay inert.

open System.IO
open System.Numerics
open System.Runtime.InteropServices
open Xunit
open Cue
open Entity
open Gltf
open TestSupport

module private NativeCimgui =
    [<DllImport("cimgui", EntryPoint = "ImGuiIO_AddMousePosEvent", CallingConvention = CallingConvention.Cdecl)>]
    extern void addMousePos(nativeint io, float32 x, float32 y)

    [<DllImport("cimgui", EntryPoint = "ImGuiIO_AddMouseButtonEvent", CallingConvention = CallingConvention.Cdecl)>]
    extern void addMouseButton(nativeint io, int button, [<MarshalAs(UnmanagedType.I1)>] bool down)

let private zeroInput : Input.Input =
    { MouseX = 0.0f
      MouseY = 0.0f
      MouseDX = 0.0f
      MouseDY = 0.0f
      LeftDown = false
      LeftPressed = false
      LeftReleased = false
      RightDown = false
      Held = Input.KeyMask.zero
      Pressed = Input.KeyMask.zero }

let private ctrlInput (key: Input.Key) : Input.Input =
    { zeroInput with Held = Input.Key.mask Input.Key.LeftCtrl; Pressed = Input.Key.mask key }

let private frameOf (input: Input.Input) : Screen.Frame =
    { Dt = 1.0f / 60.0f; WindowW = 1600.0f; WindowH = 2000.0f; Input = input }

/// Draw one real native ImGui frame through the editor's shortcut handler and the Inspector.
let private runFrame (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (input: Input.Input) : unit =
    do ImGui.newFrame()
    do Editor.update shared (frameOf input) &state |> ignore
    Inspector.draw shared &state
    ImGui.render()

/// Draw one frame and capture the Inspector's last item rectangle before the window ends.
let private runFrameCapturingRect (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (input: Input.Input) : (ImGui.ImVec2 * ImGui.ImVec2) option =
    do ImGui.newFrame()
    do Editor.update shared (frameOf input) &state |> ignore
    let rect = Inspector.drawCapturingLastItem shared &state
    ImGui.render()
    rect

/// A real headless ImGui context with a large display so the Inspector fits without scrolling.
let private withNativeImGui (body: nativeint -> unit) : unit =
    let context = ImGui.createContext(nativeint 0)
    try
        do ImGui.enableDocking()
        let io = ImGui.getIO()
        Marshal.WriteInt32(io + nativeint 4, 1 <<< 4)
        Marshal.WriteInt32(io + nativeint 8, System.BitConverter.SingleToInt32Bits 1600.0f)
        Marshal.WriteInt32(io + nativeint 12, System.BitConverter.SingleToInt32Bits 2000.0f)
        Marshal.WriteInt32(io + nativeint 24, System.BitConverter.SingleToInt32Bits (1.0f / 60.0f))
        body io
    finally
        do ImGui.destroyContext context

/// Screen position of the Whole-scope 'Inside X' drag field, derived from the last item rect
/// (the Reset direction button five rows below it) and the default ImGui style's ItemSpacing.
let private surfaceDragPoint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : float32 * float32 =
    do runFrame shared &state zeroInput
    let rect = runFrameCapturingRect shared &state zeroInput
    match rect with
    | None -> failwith "Inspector window was not visible"
    | Some (minRect, maxRect) ->
        let rowHeight = maxRect.y - minRect.y
        let style = ImGui.getStyle()
        let spacingY = System.BitConverter.Int32BitsToSingle(Marshal.ReadInt32(style + nativeint 96))
        let step = rowHeight + spacingY
        minRect.x + 30.0f, minRect.y - 5.0f * step + rowHeight * 0.5f

let private beginDrag (io: nativeint) (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (dragX: float32) (dragY: float32) : unit =
    do NativeCimgui.addMousePos(io, dragX, dragY)
    do runFrame shared &state zeroInput
    do NativeCimgui.addMouseButton(io, 0, true)
    do runFrame shared &state zeroInput
    do NativeCimgui.addMousePos(io, dragX + 40.0f, dragY)
    do runFrame shared &state zeroInput

let private glassPropRig (inside: Vector3) : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * EntityRef * Surface.Assignments =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "glassprop" [| blendSub |] [||]
    let assets = managerWith [] [ "glassprop", asset ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let ref = Zone.spawnProp zone state.Physics assets (entity "glass prop") "glassprop"
    let assignments : Surface.Assignments =
        { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    shared, state, zone, ref, assignments

let private glassRig () : SharedState.SharedState * GameplayState.GameplayState * Zone.Zone * uint32 =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Blend } }
    let asset = residentAsset "glass" [| blendSub |] [| environmentPart "pane" 0 1 |]
    let assets = managerWith [] [] [ "glass", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "glass" "glass"
    shared, state, zone, layerId

[<Fact>]
let ``definition create duplicate rename and delete commit undo and persist`` () =
    withTempDir (fun _ ->
        do Diagnostics.clear ()
        let shared, initial, zone, layerId = glassRig ()
        let mutable state = initial
        let depth = state.Editor.Undo.Applied.Length
        Assert.True(Selection.createShaderDefinition shared &state "Extra" Surface.importedPbr)
        Assert.True((ShaderLibrary.tryFind "Extra" state.Shaders).IsSome)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Contains("Extra", File.ReadAllText Project.projectPath)

        // Duplicate, select the copy on the layer and register a scenario that references it.
        Assert.True(Selection.duplicateShaderDefinition shared &state "Extra" "Copy")
        let layer = (Zone.tryLayer zone layerId).Value
        Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = Surface.shaderOnly "Copy" }
        match ScenarioPanel.tryRegisterContents state with
        | Error reason -> Assert.Fail reason
        | Ok contents -> state.Scenarios <- ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())

        // Rename rewrites both live and registered references in one undoable step.
        let depth = state.Editor.Undo.Applied.Length
        Assert.True(Selection.renameShaderDefinition shared &state "Copy" "Renamed")
        Assert.True((ShaderLibrary.tryFind "Copy" state.Shaders).IsNone)
        Assert.True((ShaderLibrary.tryFind "Renamed" state.Shaders).IsSome)
        Assert.Equal(Some "Renamed", (Zone.tryLayer zone layerId).Value.Settings.Shader.Shader)
        let registered = ScenarioRegistry.tryContents "Intro" state.Scenarios |> Option.get
        Assert.Equal(Some "Renamed", (Map.find "start" registered.Zones).Staging.Layers.[0].Settings.Shader.Shader)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        do Undo.undoHistory shared &state
        Assert.True((ShaderLibrary.tryFind "Copy" state.Shaders).IsSome)
        Assert.Equal(Some "Copy", (Zone.tryLayer zone layerId).Value.Settings.Shader.Shader)
        do Undo.redoHistory shared &state
        Assert.Equal(Some "Renamed", (Zone.tryLayer zone layerId).Value.Settings.Shader.Shader)
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Contains("Renamed", File.ReadAllText Project.projectPath)

        // Delete is refused while any live or registered reference remains.
        Assert.False(Selection.deleteShaderDefinition shared &state "Renamed")
        Assert.True((ShaderLibrary.tryFind "Renamed" state.Shaders).IsSome)
        Assert.Contains("cannot delete", Diagnostics.lastMessage ())
        Selection.setLayerSettings shared &state layerId { (Zone.tryLayer zone layerId).Value.Settings with Shader = Surface.shaderOnly "Standard" }
        Assert.False(Selection.deleteShaderDefinition shared &state "Renamed")
        Assert.True((ShaderLibrary.tryFind "Renamed" state.Shaders).IsSome)
        state.Scenarios <- ScenarioRegistry.setContents "Intro" None state.Scenarios
        Assert.True(Selection.deleteShaderDefinition shared &state "Renamed")
        Assert.True((ShaderLibrary.tryFind "Renamed" state.Shaders).IsNone)
        do Undo.undoHistory shared &state
        Assert.True((ShaderLibrary.tryFind "Renamed" state.Shaders).IsSome))

[<Fact>]
let ``an edit invalidating an explicit override is refused with no partial change`` () =
    do Diagnostics.clear ()
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let pane : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] } }
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = [| pane |] }
    let depth = state.Editor.Undo.Applied.Length
    let before = state.Shaders
    Assert.False(Selection.editShaderDefinition shared &state "SchoolGlass" Surface.importedPbr)
    Assert.True((before = state.Shaders), "expected the library to stay unchanged")
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.Contains("inside override", Diagnostics.lastMessage ())

[<Fact>]
let ``an ambiguous unresolved fade does not block an unrelated external reload`` () =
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
    let incoming =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Cel; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitZ) } state.Shaders with
        | Ok library -> library
        | Error reason -> failwith reason
    match GameplayState.validateExternalReload incoming None state.Scenarios assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    Assert.Equal<Surface.PartSurface array>([| ambiguous |], (Zone.tryLayer zone layerId).Value.Settings.PartSurfaces)

[<Fact>]
let ``ambiguous part references in a registered scenario are ignored for reload eligibility`` () =
    let asset = residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "wall" 0 1; environmentPart "wall" 0 1 |]
    let assets = managerWith [] [] [ "opaque", asset ]
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let ambiguous : Surface.PartSurface =
        { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] } }
    let template : ZoneTemplate.LayerTemplate =
        { Name = "room"; AssetId = "opaque"; Placement = transformIdentity
          Settings = { TestSupport.testLayerSettings with PartSurfaces = [| ambiguous |] }
          Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let registeredZone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Layers = [| template |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", registeredZone ]; Cue = Fin }
    state.Scenarios <- ScenarioRegistry.setContents "Saved" (Some contents) (ScenarioRegistry.create ())
    let incoming =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Cel; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitZ) } state.Shaders with
        | Ok library -> library
        | Error reason -> failwith reason
    match GameplayState.validateExternalReload incoming None state.Scenarios assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``usage entries distinguish repeated environment layers by layer name`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let secondId = installLinked zone state.Physics shared.Assets "glass" "second"
    let assignment : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.setPartAssignments shared &state layerId "pane" 0 1 assignment
    Selection.setPartAssignments shared &state secondId "pane" 0 1 assignment
    let struct (_, lines) = ShaderPanel.usageDisplayCached &state "SchoolGlass"
    Assert.Equal(2, lines.Length)
    Assert.NotEqual<string>(lines.[0], lines.[1])
    Assert.True(lines |> List.exists (fun line -> line.Contains "layer 'glass'"))
    Assert.True(lines |> List.exists (fun line -> line.Contains "layer 'second'"))

[<Fact>]
let ``shared shader draft retains invalid intermediates and clears only stale or other-definition drafts`` () =
    let key : EditorState.ShaderEdit =
        { Name = "SchoolGlass"; Committed = Vector3.UnitZ; History = 1, 0; Inside = Vector3.UnitZ }
    let invalid = { key with Inside = Vector3.Zero }
    let struct (working, clear) = SurfaceEditor.shaderDraft (Some invalid) key Vector3.UnitZ
    Assert.Equal(Vector3.Zero, working)
    Assert.False clear
    let stale = { key with Committed = Vector3.UnitY; Inside = Vector3.Zero }
    let struct (staleWorking, staleClear) = SurfaceEditor.shaderDraft (Some stale) key Vector3.UnitZ
    Assert.Equal(Vector3.UnitZ, staleWorking)
    Assert.True staleClear
    let other = { key with Name = "Standard"; Inside = Vector3.Zero }
    let struct (otherWorking, otherClear) = SurfaceEditor.shaderDraft (Some other) key Vector3.UnitZ
    Assert.Equal(Vector3.UnitZ, otherWorking)
    Assert.False otherClear

[<Fact>]
let ``a missing material slot with an independent fade does not block parent edits or reloads`` () =
    let baseSub = triangleSubmesh ()
    let blendSub = { baseSub with MaterialIndex = 3; Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "glass" [| blendSub |] [| environmentPart "pane" 0 1 |]
    let assets = managerWith [] [] [ "glass", asset ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "glass" "glass"
    let layer = (Zone.tryLayer zone layerId).Value
    let missing : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1
          Assignments =
            { Whole = None
              Slots = [| { Surface.MaterialIndex = 5
                           Assignment = TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass") } |] } }
    Selection.setLayerSettings shared &state layerId { layer.Settings with PartSurfaces = [| missing |] }
    let before = state.Shaders
    let edited : Surface.Composition = { Lighting = Surface.Cel; Surface = Surface.Imported }
    Assert.True(Selection.editShaderDefinition shared &state "Standard" edited)
    Assert.Equal(Some edited, ShaderLibrary.tryFind "Standard" state.Shaders |> Option.map (fun d -> d.Composition))
    // Reloading the previous library (an unrelated parent edit) is accepted despite the missing slot.
    match GameplayState.validateExternalReload before None state.Scenarios assets state with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()

[<Fact>]
let ``failed shader naming operations return false and leave the library unchanged`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let before = state.Shaders
    let depth = state.Editor.Undo.Applied.Length
    Assert.False(Selection.createShaderDefinition shared &state "Standard" Surface.importedPbr)
    Assert.False(Selection.duplicateShaderDefinition shared &state "Standard" "Standard")
    Assert.False(Selection.renameShaderDefinition shared &state "Standard" "SchoolGlass")
    // Names that cannot round-trip through manifest S-syntax are refused before committing.
    Assert.False(Selection.renameShaderDefinition shared &state "Standard" "Cloud \"Bright\"")
    Assert.False(Selection.duplicateShaderDefinition shared &state "Standard" "Line\nBreak")
    Assert.False(Selection.createShaderDefinition shared &state "Bad\"Name" Surface.importedPbr)
    // ImGui label separators are reserved even though they round-trip through the manifest.
    Assert.False(Selection.renameShaderDefinition shared &state "Standard" "Glass##Day")
    Assert.False(Selection.duplicateShaderDefinition shared &state "Standard" "Red###Glass")
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    Assert.True((before = state.Shaders))
    Assert.True(Selection.createShaderDefinition shared &state "Fresh" Surface.importedPbr)
    Assert.True((ShaderLibrary.tryFind "Fresh" state.Shaders).IsSome)

[<Fact>]
let ``shared edit refuses a fade on a resident registered opaque target`` () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "room"; AssetId = "room"; Placement = transformIdentity
          Settings = { TestSupport.testLayerSettings with Shader = Surface.shaderOnly "Standard" }
          Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let registeredZone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", registeredZone ]; Cue = Fin }
    state.Scenarios <- ScenarioRegistry.setContents "Saved" (Some contents) (ScenarioRegistry.create ())
    let before = state.Shaders
    do Diagnostics.clear ()
    Assert.False(Selection.editShaderDefinition shared &state "Standard" { Lighting = Surface.Pbr; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitZ) })
    Assert.True((before = state.Shaders), "expected the resident registered opaque target to block the edit")
    Assert.Contains("blended glass", Diagnostics.lastMessage ())

[<Fact>]
let ``an unassigned prop does not block unrelated definition edits`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = TestSupport.newZone ()
    let mutable state = stateWithZone zone
    do Zone.spawnProp zone state.Physics assets (entity "plain") "crate" |> ignore
    let depth = state.Editor.Undo.Applied.Length
    Assert.True(Selection.editShaderDefinition shared &state "StandardCel" Surface.importedPbr)
    Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
    Assert.Equal(Some Surface.importedPbr, ShaderLibrary.tryFind "StandardCel" state.Shaders |> Option.map (fun d -> d.Composition))

[<Fact>]
let ``usage discovery caches until authored state changes`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = TestSupport.testAssignment "SchoolGlass" }
    let first = ShaderPanel.allUsesCached &state
    let second = ShaderPanel.allUsesCached &state
    Assert.True(obj.ReferenceEquals(first, second))
    Assert.True(first |> List.exists (fun item -> item.Definition = "SchoolGlass"))
    let struct (header, lines) = ShaderPanel.usageDisplayCached &state "SchoolGlass"
    let struct (headerAgain, linesAgain) = ShaderPanel.usageDisplayCached &state "SchoolGlass"
    Assert.True(obj.ReferenceEquals(header, headerAgain))
    Assert.True(obj.ReferenceEquals(lines, linesAgain))
    Assert.Equal("Used by 1 reference(s)", header)
    Assert.Equal(1, lines.Length)
    Assert.Contains("layer 'glass'", lines.[0])
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = TestSupport.testAssignment "Standard" }
    let third = ShaderPanel.allUsesCached &state
    Assert.False(obj.ReferenceEquals(first, third))
    Assert.False(third |> List.exists (fun item -> item.Definition = "SchoolGlass"))

[<Fact>]
let ``shared preview re-resolves only placements using the changed definition`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let secondId = installLinked zone state.Physics shared.Assets "glass" "second"
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = TestSupport.testAssignment "SchoolGlass" }
    let sliceOf (id: uint32) = ((Zone.tryLayer zone id).Value.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice
    let beforeFirst = sliceOf layerId
    let beforeSecond = sliceOf secondId
    let unused =
        match ShaderLibrary.tryEdit "SchoolGlassCel" { Lighting = Surface.Pbr; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitX) } state.Shaders with
        | Ok library -> library
        | Error reason -> failwith reason
    GameplayState.previewShaderLibrary unused &state
    Assert.True((obj.ReferenceEquals(beforeFirst, sliceOf layerId)), "expected the unused definition preview to leave the first layer alone")
    Assert.True((obj.ReferenceEquals(beforeSecond, sliceOf secondId)), "expected the unused definition preview to leave the second layer alone")
    GameplayState.restoreShaderLibrary &state
    let used =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Cel; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitX) } state.Shaders with
        | Ok library -> library
        | Error reason -> failwith reason
    GameplayState.previewShaderLibrary used &state
    Assert.False(obj.ReferenceEquals(beforeFirst, sliceOf layerId))
    Assert.True((obj.ReferenceEquals(beforeSecond, sliceOf secondId)), "expected the unrelated Standard layer to stay resolved")

[<Fact>]
let ``accepted external reload restores an outstanding local layer preview`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = TestSupport.testAssignment "SchoolGlass" }
    let previewSettings =
        { (Zone.tryLayer zone layerId).Value.Settings with
            Shader = TestSupport.withInside Vector3.UnitX (TestSupport.testAssignment "SchoolGlass") }
    Selection.previewLayerSettings &state layerId previewSettings
    let previewed = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), (previewed.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)
    state.Editor <-
        { state.Editor with
            LayerShaderEdit =
                Some { LayerId = layerId
                       Committed = Surface.canonicalInside
                       History = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
                       Inside = Vector3.UnitX } }
    GameplayState.acceptExternalReload state.Shaders state.DefaultActorShader state.Scenarios &state
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), (restored.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)
    Assert.True state.Editor.LayerShaderEdit.IsNone

[<Fact>]
let ``opening a definition selects it and queues focus for the Shaders panel`` () =
    let shared, initial, zone, layerId = glassRig ()
    let editor = Inspector.openDefinition initial.Editor "SchoolGlass"
    Assert.Equal(Some "SchoolGlass", editor.SelectedShader)
    Assert.Equal(Some "Shaders", editor.PendingFocus)

[<Fact>]
let ``the default dock layout docks the Shaders panel beside the Inspector`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    withNativeImGui (fun io ->
        for _ in 1 .. 2 do
            do ImGui.newFrame()
            let dockspaceId = ImGui.dockSpaceOverViewport(0u, nativeint 0, ImGui.passthruCentralNode, nativeint 0)
            do ImGui.setupDockLayout dockspaceId
            Inspector.draw shared &state
            ShaderPanel.draw shared &state
            ImGui.render()
        Assert.True((ImGui.isWindowDocked "Inspector"), "expected the Inspector docked")
        Assert.True((ImGui.isWindowDocked "Shaders"), "expected the Shaders panel docked"))

[<Fact>]
let ``editing a shader definition to its existing composition records nothing`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let before = state.Shaders
    let depth = state.Editor.Undo.Applied.Length
    let composition = (ShaderLibrary.tryFind "SchoolGlass" state.Shaders).Value.Composition
    Assert.True(Selection.editShaderDefinition shared &state "SchoolGlass" composition)
    Assert.True((obj.ReferenceEquals(before, state.Shaders)), "expected the library reference to stay unchanged")
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``idle Inspector and Shaders frames preserve assignments undo depth and persistence`` () =
    withTempDir (fun _ ->
        let baseSub = triangleSubmesh ()
        let blendSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
        let asset = residentAsset "glassprop" [| blendSub |] [||]
        let assets = managerWith [] [ "glassprop", asset ] []
        let shared = headlessSharedWith assets
        let zone = TestSupport.newZone ()
        let mutable state = stateWithZone zone
        let ref = Zone.spawnProp zone state.Physics assets (entity "glass prop") "glassprop"
        let assignments : Surface.Assignments =
            { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
        Selection.setPropAssignments shared &state ref assignments
        state.Editor <- { state.Editor with Selection = Some ref; SelectedShader = Some "SchoolGlass" }
        // Settle persistence, then delete the manifest: any rewrite by an idle frame recreates it.
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        do File.Delete Project.projectPath
        let shaders = state.Shaders
        let depth = state.Editor.Undo.Applied.Length
        let authored = (zone.Props.Get(handleOf ref)).State.Surfaces
        let context = ImGui.createContext(nativeint 0)
        try
            do ImGui.enableDocking()
            let io = ImGui.getIO()
            // ImGuiIO layout (native/cimgui/cimgui.h): BackendFlags @4, DisplaySize @8,
            // DisplayFramebufferScale @16, DeltaTime @24.
            Marshal.WriteInt32(io + nativeint 4, 1 <<< 4)
            Marshal.WriteInt32(io + nativeint 8, System.BitConverter.SingleToInt32Bits 800.0f)
            Marshal.WriteInt32(io + nativeint 12, System.BitConverter.SingleToInt32Bits 600.0f)
            Marshal.WriteInt32(io + nativeint 24, System.BitConverter.SingleToInt32Bits (1.0f / 60.0f))
            for _ in 1 .. 4 do
                ImGui.newFrame()
                Inspector.draw shared &state
                ShaderPanel.draw shared &state
                ImGui.render()
                do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
            Assert.Equal(depth, state.Editor.Undo.Applied.Length)
            Assert.True((obj.ReferenceEquals(shaders, state.Shaders)), "expected idle frames to leave the library untouched")
            Assert.Equal<Surface.Assignments>(authored, (zone.Props.Get(handleOf ref)).State.Surfaces)
            Assert.False((File.Exists Project.projectPath), "expected idle frames not to rewrite the manifest")
        finally
            do ImGui.destroyContext context)

[<Fact>]
let ``the grass contrast rows draw in idle shader frames without recording history`` () =
    withTempDir (fun _ ->
        let shared = headlessShared ()
        let zone = TestSupport.newZone ()
        let mutable state = stateWithZone zone
        let layered = TestSupport.grassSurface Surface.ImportedBase [||] { Grass.defaultEffect with Enabled = false }
        Assert.True(Selection.createShaderDefinition shared &state "Grass" (TestSupport.layeredComposition Surface.Pbr layered))
        state.Editor <- { state.Editor with SelectedShader = Some "Grass" }
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        do File.Delete Project.projectPath
        let shaders = state.Shaders
        let depth = state.Editor.Undo.Applied.Length
        let context = ImGui.createContext(nativeint 0)
        try
            do ImGui.enableDocking()
            let io = ImGui.getIO()
            Marshal.WriteInt32(io + nativeint 4, 1 <<< 4)
            Marshal.WriteInt32(io + nativeint 8, System.BitConverter.SingleToInt32Bits 800.0f)
            Marshal.WriteInt32(io + nativeint 12, System.BitConverter.SingleToInt32Bits 600.0f)
            Marshal.WriteInt32(io + nativeint 24, System.BitConverter.SingleToInt32Bits (1.0f / 60.0f))
            for _ in 1 .. 4 do
                ImGui.newFrame()
                ShaderPanel.draw shared &state
                ImGui.render()
                do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
            Assert.Equal(depth, state.Editor.Undo.Applied.Length)
            Assert.True((obj.ReferenceEquals(shaders, state.Shaders)), "expected drawing the contrast rows to leave the library untouched")
            Assert.False((File.Exists Project.projectPath), "expected drawing the contrast rows not to rewrite the manifest")
        finally
            do ImGui.destroyContext context)

[<Fact>]
let ``a grass colour picker accumulates a drag and commits once on release`` () =
    withNativeImGui (fun io ->
        // The panel re-seeds a picker's buffer from the committed colour while it is idle; a drag or an
        // open popup must therefore stay live across frames or every frame would discard its progress.
        let buffer = Array.zeroCreate<float32> 3
        let authored = Vector3(0.5f, 0.5f, 0.5f)
        let mutable editing = false
        let mutable committedFrames = 0
        let mutable liveFrames = 0
        let mutable rect = struct (ImGui.ImVec2(0.0f, 0.0f), ImGui.ImVec2(0.0f, 0.0f))
        let frame () =
            do ImGui.newFrame()
            if ImGui.beginWindow("Grass colour probe##grass_colour_probe", nativeint 0, 0) then
                do ImGui.textUnformatted (System.String('.', 120))
                let committed, live = SurfaceEditor.grassColourPicker "##probe" buffer editing authored
                rect <- struct (ImGui.getItemRectMin(), ImGui.getItemRectMax())
                if committed then committedFrames <- committedFrames + 1
                if live then liveFrames <- liveFrames + 1
                editing <- live
            do ImGui.endWindow()
            ImGui.render()
        frame ()
        frame ()
        let struct (minRect, maxRect) = rect
        Assert.Equal(authored.X, buffer.[0], 4)
        Assert.True(maxRect.x - minRect.x > 120.0f, sprintf "expected a usable picker width, got %.1f" (maxRect.x - minRect.x))
        let y = (minRect.y + maxRect.y) * 0.5f
        let x = minRect.x + 6.0f
        do NativeCimgui.addMousePos(io, x, y)
        frame ()
        do NativeCimgui.addMouseButton(io, 0, true)
        frame ()
        for step in 1 .. 4 do
            do NativeCimgui.addMousePos(io, x + float32 (step * 12), y)
            frame ()
        let dragged = [| buffer.[0]; buffer.[1]; buffer.[2] |]
        Assert.True(liveFrames > 0, "expected the colour drag to stay live while held")
        Assert.True(abs (dragged.[0] - authored.X) > 0.01f, sprintf "expected the drag to change the component, got %.4f" dragged.[0])
        Assert.Equal(0, committedFrames)
        do NativeCimgui.addMouseButton(io, 0, false)
        frame ()
        Assert.Equal(1, committedFrames)
        Assert.False editing
        Assert.Equal<float32 array>(dragged, buffer)
        // Once idle again the buffer follows the authored colour.
        frame ()
        Assert.Equal(1, committedFrames)
        Assert.Equal(authored.X, buffer.[0], 4))

[<Fact>]
let ``duplicating during a native shader drag does not commit the cancelled gesture`` () =
    let shared, initial, zone, ref, assignments = glassPropRig Vector3.UnitZ
    let mutable state = initial
    Selection.setPropAssignments shared &state ref assignments
    state.Editor <- { state.Editor with Selection = Some ref }
    withNativeImGui (fun io ->
        let dragX, dragY = surfaceDragPoint shared &state
        do beginDrag io shared &state dragX dragY
        Assert.True state.Editor.SurfaceEdit.IsSome
        let depth = state.Editor.Undo.Applied.Length
        // Ctrl+D while the mouse is still down.
        do NativeCimgui.addMousePos(io, dragX + 50.0f, dragY)
        do runFrame shared &state (ctrlInput Input.Key.D)
        Assert.True state.Editor.SurfaceEdit.IsNone
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        let original = zone.Props.Get(handleOf ref)
        Assert.Equal<Surface.Assignments>(assignments, original.State.Surfaces)
        Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), original.Renderer.Slice.[0].InstanceData.Data2)
        match state.Editor.Selection with
        | Some copy when copy <> ref ->
            let duplicate = zone.Props.Get(handleOf copy)
            Assert.Equal<Surface.Assignments>(assignments, duplicate.State.Surfaces)
            // Keep moving and release: the cancelled gesture must not drive or commit on the copy.
            do NativeCimgui.addMousePos(io, dragX + 80.0f, dragY)
            do runFrame shared &state zeroInput
            do NativeCimgui.addMouseButton(io, 0, false)
            do runFrame shared &state zeroInput
            Assert.Equal<Surface.Assignments>(assignments, duplicate.State.Surfaces)
            Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), duplicate.Renderer.Slice.[0].InstanceData.Data2)
            Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        | _ -> Assert.Fail "expected the duplicate selected")

[<Fact>]
let ``undoing during a native shader drag does not commit on release or clear redo`` () =
    let shared, initial, zone, ref, _ = glassPropRig Vector3.UnitZ
    let mutable state = initial
    let first : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitZ (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    let second : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitY (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.setPropAssignments shared &state ref first
    Selection.setPropAssignments shared &state ref second
    state.Editor <- { state.Editor with Selection = Some ref }
    withNativeImGui (fun io ->
        let dragX, dragY = surfaceDragPoint shared &state
        do beginDrag io shared &state dragX dragY
        Assert.True state.Editor.SurfaceEdit.IsSome
        // Ctrl+Z while the mouse is still down.
        do NativeCimgui.addMousePos(io, dragX + 50.0f, dragY)
        do runFrame shared &state (ctrlInput Input.Key.Z)
        Assert.True state.Editor.SurfaceEdit.IsNone
        Assert.Equal(1, state.Editor.Undo.Applied.Length)
        Assert.Equal(1, state.Editor.Undo.Redo.Length)
        Assert.Equal<Surface.Assignments>(first, (zone.Props.Get(handleOf ref)).State.Surfaces)
        // Keep moving and release: the cancelled gesture must not commit or clear redo.
        do NativeCimgui.addMousePos(io, dragX + 80.0f, dragY)
        do runFrame shared &state zeroInput
        do NativeCimgui.addMouseButton(io, 0, false)
        do runFrame shared &state zeroInput
        Assert.Equal<Surface.Assignments>(first, (zone.Props.Get(handleOf ref)).State.Surfaces)
        Assert.Equal(Vector4(Vector3.UnitZ, 0.0f), (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data2)
        Assert.Equal(1, state.Editor.Undo.Applied.Length)
        Assert.Equal(1, state.Editor.Undo.Redo.Length))

[<Fact>]
let ``Escape cancels local and shared shader previews before returning to the main menu`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let fade = TestSupport.testAssignment "SchoolGlass"
    Selection.setLayerSettings shared &state layerId { (Zone.tryLayer zone layerId).Value.Settings with Shader = fade }
    let insideOf () =
        ((Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2
    let escape : Input.Input = { zeroInput with Pressed = Input.Key.mask Input.Key.Escape }
    // Local layer preview with an active draft.
    let previewSettings =
        { (Zone.tryLayer zone layerId).Value.Settings with Shader = TestSupport.withInside Vector3.UnitX fade }
    Selection.previewLayerSettings &state layerId previewSettings
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), insideOf ())
    let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
    state.Editor <-
        { state.Editor with
            LayerShaderEdit =
                Some { LayerId = layerId
                       Committed = Surface.canonicalInside
                       History = history
                       Inside = Vector3.UnitX } }
    let localTransition = Editor.handleShortcuts shared escape &state
    Assert.True((match localTransition with Screen.ScreenTransition.Next Screen.ScreenKind.MainMenu -> true | _ -> false), sprintf "expected main-menu transition, got %A" localTransition)
    Assert.True state.Editor.LayerShaderEdit.IsNone
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), insideOf ())
    // Shared definition preview with an active draft.
    let authored = state.Shaders
    let draft =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Pbr; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitX) } authored with
        | Ok library -> library
        | Error reason -> failwith reason
    GameplayState.previewShaderLibrary draft &state
    Assert.True((obj.ReferenceEquals(zone.Library, draft)))
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), insideOf ())
    state.Editor <-
        { state.Editor with
            ShaderEdit =
                Some { Name = "SchoolGlass"
                       Committed = Surface.canonicalInside
                       History = history
                       Inside = Vector3.UnitX } }
    let sharedTransition = Editor.handleShortcuts shared escape &state
    Assert.True((match sharedTransition with Screen.ScreenTransition.Next Screen.ScreenKind.MainMenu -> true | _ -> false), sprintf "expected main-menu transition, got %A" sharedTransition)
    Assert.True state.Editor.ShaderEdit.IsNone
    Assert.True((obj.ReferenceEquals(zone.Library, authored)))
    Assert.True((obj.ReferenceEquals(zone.Library, state.Shaders)))
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), insideOf ())

[<Fact>]
let ``leaving editing mode cancels local shader previews and clears shader drafts`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    state.Editing <- true
    let fade = TestSupport.testAssignment "SchoolGlass"
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = fade }
    let insideOf () =
        ((Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2
    let preview : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitX fade); Slots = [||] }
    Selection.previewPartAssignments &state layerId "pane" 0 1 preview
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), insideOf ())
    let depth = state.Editor.Undo.Applied.Length
    let history = (depth, 0)
    let epoch = (Zone.tryLayer zone layerId).Value.PartEpoch
    state.Editor <-
        { state.Editor with
            SurfaceEdit =
                Some { Owner = partRef epoch 0u 0u
                       LayerId = layerId
                       PartEpoch = epoch
                       Scope = None
                       NodePath = []
                       Committed = Surface.canonicalInside
                       History = history
                       Inside = Vector3.UnitX }
            ShaderEdit =
                Some { Name = "SchoolGlass"
                       Committed = Surface.canonicalInside
                       History = history
                       Inside = Vector3.UnitX }
            LayerShaderEdit =
                Some { LayerId = layerId
                       Committed = Surface.canonicalInside
                       History = history
                       Inside = Vector3.UnitX } }
    state.Editing <- false
    do GameplayScreen.applyModeTransition true &state
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), insideOf ())
    Assert.True state.Editor.SurfaceEdit.IsNone
    Assert.True state.Editor.ShaderEdit.IsNone
    Assert.True state.Editor.LayerShaderEdit.IsNone
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)

[<Fact>]
let ``leaving editing mode restores the committed shader library after a shared preview`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    state.Editing <- true
    let fade = TestSupport.testAssignment "SchoolGlass"
    let layer = (Zone.tryLayer zone layerId).Value
    Selection.setLayerSettings shared &state layerId { layer.Settings with Shader = fade }
    let authored = state.Shaders
    let draft =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Pbr; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitX) } authored with
        | Ok library -> library
        | Error reason -> failwith reason
    GameplayState.previewShaderLibrary draft &state
    Assert.True((obj.ReferenceEquals(zone.Library, draft)), "expected the preview library on the live zone")
    let insideOf () =
        ((Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), insideOf ())
    state.Editor <-
        { state.Editor with
            ShaderEdit =
                Some { Name = "SchoolGlass"
                       Committed = Surface.canonicalInside
                       History = (0, 0)
                       Inside = Vector3.UnitX } }
    state.Editing <- false
    do GameplayScreen.applyModeTransition true &state
    Assert.True((obj.ReferenceEquals(zone.Library, authored)), "expected the committed library restored")
    Assert.True((obj.ReferenceEquals(zone.Library, state.Shaders)))
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), insideOf ())
    Assert.True state.Editor.ShaderEdit.IsNone

[<Fact>]
let ``shared definition preview updates live uses without history and accepted reload clears the draft`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    let fadeSettings =
        { (Zone.tryLayer zone layerId).Value.Settings with
            Shader = TestSupport.testAssignment "SchoolGlass" }
    Selection.setLayerSettings shared &state layerId fadeSettings
    let depth = state.Editor.Undo.Applied.Length
    let authored = state.Shaders
    let next =
        match ShaderLibrary.tryEdit "SchoolGlass" { Lighting = Surface.Pbr; Surface = Surface.WindowFade (Surface.Imported, Vector3.UnitX) } state.Shaders with
        | Ok library -> library
        | Error reason -> failwith reason
    GameplayState.previewShaderLibrary next &state
    let previewed = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), (previewed.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)
    Assert.True((authored = state.Shaders), "expected the authored library to stay unchanged")
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    GameplayState.restoreShaderLibrary &state
    let restored = (Zone.tryLayer zone layerId).Value
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), (restored.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice.[0].InstanceData.Data2)
    Assert.Equal(depth, state.Editor.Undo.Applied.Length)
    state.Editor <-
        { state.Editor with
            Undo = Command.UndoStack.push state.Editor.Undo (Command.SetShaderLibrary (state.Shaders, state.Shaders))
            ShaderEdit = Some { Name = "SchoolGlass"; Committed = Vector3.UnitZ; History = 0, 0; Inside = Vector3.UnitX } }
    GameplayState.acceptExternalReload state.Shaders state.DefaultActorShader state.Scenarios &state
    Assert.True state.Editor.ShaderEdit.IsNone
    Assert.Empty state.Editor.Undo.Applied

// ── Actor references, settings edits and reload policy (spec 125) ──

let private addActorTo (zone: Zone.Zone) (name: string) (shader: string option) : EntityRef =
    let handle =
        zone.Actors.Add
            { State = actorStateWithShader name shader
              Physics = None
              Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    actorRef handle.Index handle.Generation

let private partSlice (zone: Zone.Zone) (layerId: uint32) : Surface.ResolvedEntry array =
    ((Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u }).Renderer.Slice

[<Fact>]
let ``settings-only external reload skips static resolution unless a static preview must be cancelled`` () =
    let shared, initial, zone, layerId = glassRig ()
    let mutable state = initial
    Selection.setLayerSettings shared &state layerId { (Zone.tryLayer zone layerId).Value.Settings with Shader = TestSupport.testAssignment "SchoolGlass" }
    let actorRef = addActorTo zone "Hero" (Some "StandardCel")
    let beforeSlice = partSlice zone layerId
    Assert.False((zone.Actors.Get(handleOf actorRef)).Renderer.Appearance.Diagnostic)
    let settings : Surface.ActorSettings = { FaceLighting = false; Outlines = true }
    let next =
        ShaderLibrary.trySetActorSettings "StandardCel" settings state.Shaders
        |> function Ok library -> library | Error reason -> failwith reason
    GameplayState.acceptExternalReload next None state.Scenarios &state
    Assert.True(obj.ReferenceEquals(beforeSlice, partSlice zone layerId), "settings-only reload must not re-resolve static surfaces")
    let refreshed = (zone.Actors.Get(handleOf actorRef)).Renderer.Appearance
    Assert.False refreshed.Diagnostic
    Assert.False refreshed.FaceLighting
    Assert.True refreshed.Outlines
    Assert.True(obj.ReferenceEquals(next, zone.Library))

    // With a live static preview/draft, the accepted reload cancels it and restores the authored slice.
    let preview : Surface.Assignments =
        { Whole = Some (TestSupport.withInside Vector3.UnitX (TestSupport.testAssignment "SchoolGlass")); Slots = [||] }
    Selection.previewPartAssignments &state layerId "pane" 0 1 preview
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), (partSlice zone layerId).[0].InstanceData.Data2)
    state.Editor <-
        { state.Editor with
            LayerShaderEdit =
                Some { LayerId = layerId
                       Committed = Surface.canonicalInside
                       History = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
                       Inside = Vector3.UnitX } }
    let next2 =
        ShaderLibrary.trySetActorSettings "StandardCel" { FaceLighting = true; Outlines = false } state.Shaders
        |> function Ok library -> library | Error reason -> failwith reason
    GameplayState.acceptExternalReload next2 None state.Scenarios &state
    Assert.True state.Editor.LayerShaderEdit.IsNone
    Assert.Equal(Vector4(Surface.canonicalInside, 0.0f), (partSlice zone layerId).[0].InstanceData.Data2)
    Assert.True(obj.ReferenceEquals(next2, zone.Library))

[<Fact>]
let ``default changes persist one step and leave existing actors untouched`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, _ = glassRig ()
        let mutable state = initial
        Assert.True(Selection.createShaderDefinition shared &state "AltCel" Surface.actorDefault)
        let actor = addActorTo zone "Hero" (Some "StandardCel")
        let depth = state.Editor.Undo.Applied.Length
        Assert.True(Selection.setDefaultActorShader shared &state (Some "StandardCel"))
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        Assert.Equal(Some "StandardCel", state.DefaultActorShader)
        Assert.Equal(Some "StandardCel", (Zone.captureActor zone actor).Shader)
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Contains("DefaultActorShader", File.ReadAllText Project.projectPath)
        let depth = state.Editor.Undo.Applied.Length
        Assert.True(Selection.setDefaultActorShader shared &state (Some "AltCel"))
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        Assert.Equal(Some "AltCel", state.DefaultActorShader)
        Assert.Equal(Some "StandardCel", (Zone.captureActor zone actor).Shader)
        Assert.True(Selection.setDefaultActorShader shared &state (Some "AltCel"))
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Contains("DefaultActorShader", File.ReadAllText Project.projectPath)
        Assert.Equal(Some "AltCel", (Project.loadFrom Project.projectPath).DefaultActorShader)
        do Undo.undoHistory shared &state
        Assert.Equal(Some "StandardCel", state.DefaultActorShader)
        do Undo.redoHistory shared &state
        Assert.Equal(Some "AltCel", state.DefaultActorShader)
        Assert.False(Selection.setDefaultActorShader shared &state (Some "Standard"))
        Assert.Equal(Some "AltCel", state.DefaultActorShader)
        Assert.Contains("default actor shader", Diagnostics.lastMessage ()))

[<Fact>]
let ``actor settings toggle is one shared undoable persisted edit and conversion removes settings in one step`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, _ = glassRig ()
        let mutable state = initial
        let depth = state.Editor.Undo.Applied.Length
        let offOutlines : Surface.ActorSettings = { FaceLighting = false; Outlines = true }
        Assert.True(Selection.setActorSettings shared &state "StandardCel" offOutlines)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        let settings = ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value
        Assert.Equal(offOutlines, settings)
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Contains("FaceLighting", File.ReadAllText Project.projectPath)
        Assert.True(Selection.setActorSettings shared &state "StandardCel" offOutlines)
        Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
        Assert.False(Selection.setActorSettings shared &state "Standard" offOutlines)
        Assert.Contains("not compatible with actors", Diagnostics.lastMessage ())
        // Conversion without actor uses removes both settings; undo restores them with the composition.
        Assert.True(Selection.editShaderDefinition shared &state "StandardCel" Surface.importedPbr)
        let converted = (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value
        Assert.Equal(None, converted.ActorSettings)
        Assert.Equal(Surface.importedPbr, converted.Composition)
        do Undo.undoHistory shared &state
        let restored = (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value
        Assert.Equal(Some offOutlines, restored.ActorSettings)
        Assert.Equal(Surface.actorDefault, restored.Composition)
        do Undo.redoHistory shared &state
        Assert.Equal(None, (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value.ActorSettings))

[<Fact>]
let ``usage display lists live saved actor and project default references with conversion context`` () =
    let shared, initial, zone, _ = glassRig ()
    let mutable state = initial
    let live = addActorTo zone "Hero" (Some "StandardCel")
    let savedZone : ScenarioZone.ScenarioZone =
        { Staging = ZoneTemplate.empty
          Actors = actorStatesWithRepeatedName "Hero" [ Some "StandardCel" ]
          Waypoints = [||]
          Triggers = [||] }
    let savedContents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", savedZone ]; Cue = Cue.Fin }
    state.Scenarios <- ScenarioRegistry.setContents "Saved" (Some savedContents) (ScenarioRegistry.create ())
    state.DefaultActorShader <- Some "StandardCel"
    let lines = ShaderPanel.usageLinesCached &state "StandardCel"
    Assert.Contains(lines, fun line -> line.Contains "live zone 'start' actor 'Hero' (placement 0)")
    Assert.Contains(lines, fun line -> line.Contains "scenario 'Saved' zone 'start' actor 'Hero' (placement 0)")
    Assert.Contains(lines, fun line -> line.Contains "project default actor shader (Default)")
    match Selection.compositionConversionNotice state "StandardCel" Surface.importedPbr with
    | Some notice ->
        Assert.Contains("live zone 'start' actor 'Hero' (placement 0)", notice)
        Assert.Contains("scenario 'Saved' zone 'start' actor 'Hero' (placement 0)", notice)
        Assert.Contains("default actor shader", notice)
    | None -> Assert.Fail "expected the conversion refusal context"
    let warningLines = ShaderUsage.conversionWarningLinesCached &state "StandardCel"
    Assert.Equal(4, warningLines.Length)
    Assert.Contains("referenced by 3 actor use(s)", warningLines.[0])
    Assert.Contains(warningLines, fun line -> line.StartsWith("  ") && line.Contains "live zone 'start' actor 'Hero' (placement 0)")
    Assert.Contains(warningLines, fun line -> line.StartsWith("  ") && line.Contains "scenario 'Saved' zone 'start' actor 'Hero' (placement 0)")
    Assert.Contains(warningLines, fun line -> line.StartsWith("  ") && line.Contains "default actor shader")
    Assert.True(Selection.renameShaderDefinition shared &state "StandardCel" "CelRenamed")
    Assert.Equal(Some "CelRenamed", state.DefaultActorShader)
    Assert.Equal(Some "CelRenamed", (Zone.captureActor zone live).Shader)
    let renamedLines = ShaderPanel.usageLinesCached &state "CelRenamed"
    Assert.Contains(renamedLines, fun line -> line.Contains "default actor shader (Default)")
    Assert.False(Selection.deleteShaderDefinition shared &state "CelRenamed")
    Assert.Contains("project default actor shader", Diagnostics.lastMessage ())
    Assert.True((ShaderLibrary.tryFind "CelRenamed" state.Shaders).IsSome)

let private drawShaderFrame (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    do ImGui.newFrame()
    ShaderPanel.draw shared &state
    ImGui.render()

let private clickControl (io: nativeint) (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (minRect: ImGui.ImVec2) (maxRect: ImGui.ImVec2) : unit =
    let x = (minRect.x + maxRect.x) * 0.5f
    let y = (minRect.y + maxRect.y) * 0.5f
    do NativeCimgui.addMousePos(io, x, y)
    do drawShaderFrame shared &state
    do NativeCimgui.addMouseButton(io, 0, true)
    do drawShaderFrame shared &state
    do NativeCimgui.addMouseButton(io, 0, false)
    do drawShaderFrame shared &state

[<Fact>]
let ``native face and outline toggles update sharing actors undo redo and persist without idle writes`` () =
    withTempDir (fun _ ->
        let shared, initial, zone, layerId = glassRig ()
        let mutable state = initial
        let alt =
            ShaderLibrary.tryCreate "AltCel" Surface.actorDefault state.Shaders
            |> function Ok library -> library | Error reason -> failwith reason
        GameplayState.setShaderLibrary alt &state
        let first = addActorTo zone "A" (Some "StandardCel")
        let second = addActorTo zone "B" (Some "StandardCel")
        let other = addActorTo zone "C" (Some "AltCel")
        Zone.refreshActors zone
        state.Editor <- { state.Editor with SelectedShader = Some "StandardCel" }
        let sliceBefore = partSlice zone layerId
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let fileBefore = File.ReadAllText Project.projectPath
        let timeBefore = File.GetLastWriteTimeUtc Project.projectPath
        let depth = state.Editor.Undo.Applied.Length
        withNativeImGui (fun io ->
            for _ in 1 .. 4 do
                do drawShaderFrame shared &state
                do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
            Assert.Equal(depth, state.Editor.Undo.Applied.Length)
            Assert.Equal(fileBefore, File.ReadAllText Project.projectPath)
            Assert.Equal(timeBefore, File.GetLastWriteTimeUtc Project.projectPath)
            do ImGui.newFrame()
            let mutable captured = ShaderPanel.drawCapturingActorSettings shared &state
            ImGui.render()
            match captured with
            | None -> Assert.Fail "expected the actor setting controls to be drawn"
            | Some (faceRect, outlineRect) ->
                clickControl io shared &state (fst faceRect) (snd faceRect)
                let afterFace = ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value
                Assert.False afterFace.FaceLighting
                Assert.True afterFace.Outlines
                Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
                Assert.False((zone.Actors.Get(handleOf first)).Renderer.Appearance.FaceLighting)
                Assert.False((zone.Actors.Get(handleOf second)).Renderer.Appearance.FaceLighting)
                Assert.True((zone.Actors.Get(handleOf other)).Renderer.Appearance.FaceLighting)
                Assert.True(obj.ReferenceEquals(sliceBefore, partSlice zone layerId))
                // One persistence write for the edit, then four idle frames add nothing.
                do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
                let savedFile = File.ReadAllText Project.projectPath
                let savedTime = File.GetLastWriteTimeUtc Project.projectPath
                for _ in 1 .. 4 do
                    do drawShaderFrame shared &state
                    do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
                Assert.Equal(savedFile, File.ReadAllText Project.projectPath)
                Assert.Equal(savedTime, File.GetLastWriteTimeUtc Project.projectPath)
                Assert.Equal(depth + 1, state.Editor.Undo.Applied.Length)
                // Toggle outlines off through the second native control.
                do ImGui.newFrame()
                captured <- ShaderPanel.drawCapturingActorSettings shared &state
                ImGui.render()
                match captured with
                | None -> Assert.Fail "expected the actor setting controls to be redrawn"
                | Some (_, outlineRect2) ->
                    clickControl io shared &state (fst outlineRect2) (snd outlineRect2)
                    let afterOutline = ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value
                    Assert.False afterOutline.FaceLighting
                    Assert.False afterOutline.Outlines
                    Assert.Equal(depth + 2, state.Editor.Undo.Applied.Length)
                    Assert.False((zone.Actors.Get(handleOf first)).Renderer.Appearance.Outlines)
                    Assert.False((zone.Actors.Get(handleOf second)).Renderer.Appearance.Outlines)
                    Assert.True((zone.Actors.Get(handleOf other)).Renderer.Appearance.Outlines)
                    Assert.True(obj.ReferenceEquals(sliceBefore, partSlice zone layerId))
                // Undo and redo restore both settings and the sharing actors together.
                do Undo.undoHistory shared &state
                Assert.True((ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value).Outlines)
                Assert.True((zone.Actors.Get(handleOf first)).Renderer.Appearance.Outlines)
                do Undo.undoHistory shared &state
                Assert.True((ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value).FaceLighting)
                Assert.True((zone.Actors.Get(handleOf first)).Renderer.Appearance.FaceLighting)
                do Undo.redoHistory shared &state
                Assert.False((ShaderLibrary.actorSettingsOf (ShaderLibrary.tryFind "StandardCel" state.Shaders).Value).FaceLighting)
                Assert.False((zone.Actors.Get(handleOf first)).Renderer.Appearance.FaceLighting)))

[<Fact>]
let ``cached conversion warning lines allocate nothing and refresh from cached uses`` () =
    let shared, initial, _zone, _ = glassRig ()
    let mutable state = initial
    let unused = ShaderUsage.conversionWarningLinesCached &state "StandardCel"
    Assert.Equal(1, unused.Length)
    Assert.Contains("removes actor settings", unused.[0])
    Assert.True(Selection.setDefaultActorShader shared &state (Some "StandardCel"))
    let used = ShaderUsage.conversionWarningLinesCached &state "StandardCel"
    Assert.Equal(2, used.Length)
    Assert.Contains("Cannot switch 'StandardCel'", used.[0])
    Assert.Contains("referenced by 1 actor use", used.[0])
    Assert.Contains("default actor shader", used.[1])
    Assert.StartsWith("  ", used.[1])
    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        let lines = ShaderUsage.conversionWarningLinesCached &state "StandardCel"
        if lines.IsEmpty then failwith "expected a cached conversion warning")
