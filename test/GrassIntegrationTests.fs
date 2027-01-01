module GrassIntegrationTests

open System
open System.Numerics
open Xunit
open Cue
open Entity
open ScenarioZone
open ScenarioRegistry
open ZoneTemplate
open TestSupport
open SplatMap
open Grass

let private declaredRed = TestSupport.declaration SplatMap.Red "Density" SplatMap.Independent

let private decodeFailure (text: string) : string =
    let mutable message = None
    try Project.decode text |> ignore with ex -> message <- Some ex.Message
    match message with
    | Some value -> value
    | None -> failwith "expected project decode to fail"

let private grassEffectOf (snapshot: Project.Snapshot) (name: string) : Grass.GrassEffect =
    let definition = (ShaderLibrary.tryFind name snapshot.Shaders).Value
    match definition.Program with
    | Surface.Static (Surface.Grass (_, effect)) -> effect
    | _ -> failwith "grass program expected"



let private fromOk = function
    | Ok value -> value
    | Error reason -> failwith reason

let private grassGroundWith (declarations: TestSupport.Declaration array) =
    TestSupport.grassGround Surface.ImportedBase declarations

let private grassSurfaceWith (effect: Grass.GrassEffect) (declarations: TestSupport.Declaration array) =
    TestSupport.grassSurface Surface.ImportedBase declarations effect

[<Fact>]
let ``a grass program validates its ground and effect bindings`` () =
    let ground = grassGroundWith [||]
    Assert.Equal(Ok (), Surface.validateProgram (TestSupport.grassProgram ground Grass.defaultEffect))
    let paintedUndeclared =
        { Grass.defaultEffect with Density = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    Assert.True(Result.isError (Surface.validateProgram (TestSupport.grassProgram ground paintedUndeclared)))
    let declared = grassGroundWith [| declaredRed |]
    Assert.Equal(Ok (), Surface.validateProgram (TestSupport.grassProgram declared paintedUndeclared))
    // A ground with constant material bindings validates as a Standard program.
    let scalarOnly =
        { Surface.defaultGround with
            Roughness = Some (ConstantValue 0.4f)
            Metallic = Some (ConstantValue 0.2f) }
    Assert.Equal(Ok (), Surface.validateProgram (TestSupport.standardProgram scalarOnly))

[<Fact>]
let ``standard grass conversion preserves the ground and discards only the grass effect`` () =
    let ground =
        { Surface.defaultGround with
            Base = Surface.ProjectBase { Resource = "meadow"; TileMetres = 2.0f }
            Channels = TestSupport.channelsOf [| declaredRed |] Map.empty
            Roughness = Some (ConstantValue 0.4f) }
    let library = ShaderLibrary.tryCreate "G" (TestSupport.standardProgram ground) ShaderLibrary.empty |> fromOk
    let grass = ShaderLibrary.convertToGrass "G" library |> fromOk
    Assert.Equal(Surface.Static (Surface.Grass (ground, Grass.defaultEffect)), (ShaderLibrary.tryFind "G" grass).Value.Program)
    let back = ShaderLibrary.convertToStandard "G" grass |> fromOk
    Assert.Equal(Surface.Static (Surface.Standard ground), (ShaderLibrary.tryFind "G" back).Value.Program)
    // Disabling is not a conversion: disabling keeps the effect, removal discards it.
    let disabledEffect = { Grass.defaultEffect with Enabled = false; Density = ConstantValue 400.0f }
    let disabled = ShaderLibrary.tryEditGrass "G" ground disabledEffect grass |> fromOk
    match (ShaderLibrary.tryFind "G" disabled).Value.Program with
    | Surface.Static (Surface.Grass (kept, effect)) ->
        Assert.False effect.Enabled
        Assert.Equal(400.0f, Grass.zeroBindingValue effect.Density)
        Assert.Equal(ground, kept)
    | _ -> Assert.Fail "expected a Grass program"
    Assert.Equal(Surface.Static (Surface.Standard ground), (ShaderLibrary.tryFind "G" (ShaderLibrary.convertToStandard "G" disabled |> fromOk)).Value.Program)
    // Converting in the wrong direction is refused and a missing definition is refused.
    Assert.True(Result.isError (ShaderLibrary.convertToGrass "G" grass))
    Assert.True(Result.isError (ShaderLibrary.convertToStandard "G" library))
    Assert.True(Result.isError (ShaderLibrary.convertToGrass "Missing" library))
    Assert.True(Result.isError (ShaderLibrary.convertToStandard "Missing" library))

[<Fact>]
let ``shader library keeps a grass definition a grass program and refuses a program switch`` () =
    let ground = grassGroundWith [||]
    let library = ShaderLibrary.tryCreate "G" (TestSupport.grassProgram ground Grass.defaultEffect) ShaderLibrary.empty |> fromOk
    match ShaderLibrary.tryEdit "G" (TestSupport.standardProgram ground) library with
    | Error reason -> Assert.Contains("cannot change program", reason)
    | Ok _ -> Assert.Fail "changing program through tryEdit must be refused"
    // Disabling preserves the effect and keeps the program.
    let disabled = { Grass.defaultEffect with Enabled = false }
    let edited = ShaderLibrary.tryEditGrass "G" ground disabled library |> fromOk
    match (ShaderLibrary.tryFind "G" edited).Value.Program with
    | Surface.Static (Surface.Grass (_, effect)) -> Assert.Equal(disabled, effect)
    | _ -> Assert.Fail "grass program expected"

[<Fact>]
let ``grass painted settings are consumers for enabled or disabled effects`` () =
    let ground = grassGroundWith [| declaredRed |]
    let effect =
        { Grass.defaultEffect with
            Enabled = false
            Density = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f)
            Height = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.1f, 0.7f) }
    let consumers = PaintRoles.consumersOf 0 ground (Some effect)
    Assert.Contains((TestSupport.primarySource SplatMap.Red, PaintRoles.GrassSetting (0, "density", 0.0f, 400.0f)), consumers)
    Assert.Contains((TestSupport.primarySource SplatMap.Red, PaintRoles.GrassSetting (0, "height", 0.1f, 0.7f)), consumers)
    match PaintRoles.targetChannelsFor SplatMap.Primary [ 0, ground, Some effect ] with
    | Ok channels ->
        let red = channels |> Array.find (fun channel -> channel.Channel = Red)
        Assert.True(red.Used)
        Assert.Contains(PaintRoles.GrassSetting (0, "density", 0.0f, 400.0f), red.Consumers)
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``format 14 round-trips grass settings disabled state and zone wind`` () =
    let effect =
        { Grass.defaultEffect with
            Enabled = false
            Density = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f)
            Height = ConstantValue 0.5f
            Curvature = PaintedValue (TestSupport.primarySource SplatMap.Red, 1.0f, 0.2f)
            ColourMode = Grass.Tinted
            Tint = Vector3(0.9f, 0.8f, 0.7f)
            MaxSlopeDegrees = ConstantValue 65.0f }
    let ground = grassGroundWith [| declaredRed |]
    let library = TestSupport.addLayeredDefinition "G" (TestSupport.grassProgram ground effect) ShaderLibrary.empty
    let wind = { Grass.defaultWind with DirectionDegrees = 90.0f; SpeedMetresPerSecond = 4.0f; Strength = 0.6f }
    let zone = { ScenarioZone.Staging = { ZoneTemplate.empty with Wind = wind }; Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encode library None registry
    Assert.Contains("[Version 14]", text)
    Assert.Contains("[Grass", text)
    Assert.Contains("[Wind", text)
    let snapshot = Project.decode text
    Assert.Equal(effect, grassEffectOf snapshot "G")
    match ScenarioRegistry.tryContents "Intro" snapshot.Scenarios with
    | Some reloaded ->
        let reloadedZone = Map.find "start" reloaded.Zones
        Assert.Equal(wind, reloadedZone.Staging.Wind)
    | None -> Assert.Fail "scenario missing after round-trip"

[<Fact>]
let ``unknown grass fields and out-of-range wind are rejected on decode`` () =
    let effect = Grass.defaultEffect
    let ground = grassGroundWith [||]
    let library = TestSupport.addLayeredDefinition "G" (TestSupport.grassProgram ground effect) ShaderLibrary.empty
    let wind = { Grass.defaultWind with DirectionDegrees = 90.0f; SpeedMetresPerSecond = 4.0f; Strength = 0.6f }
    let zone = { ScenarioZone.Staging = { ZoneTemplate.empty with Wind = wind }; Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encode library None registry
    let bogus = text.Replace("[ColourMode Surface]", "[ColourMode Surface] [Bogus 1]")
    Assert.NotEqual(text, bogus)
    Assert.ThrowsAny<Exception>(fun () -> Project.decode bogus |> ignore) |> ignore
    let badWind = text.Replace("DirectionDegrees 90", "DirectionDegrees 500")
    Assert.NotEqual(text, badWind)
    Assert.ThrowsAny<Exception>(fun () -> Project.decode badWind |> ignore) |> ignore

// ── format 14 grass contrast persistence (spec 131/132) ──

let private contrastProject (effect: Grass.GrassEffect) : string =
    let ground = grassGroundWith [||]
    let library = TestSupport.addLayeredDefinition "Grass" (TestSupport.grassProgram ground effect) ShaderLibrary.empty
    Project.encode library None (ScenarioRegistry.create ())

[<Fact>]
let ``format 14 round-trips edited contrast and shading values`` () =
    let contrast =
        { Grass.defaultContrast with
            ClumpBrightness = ConstantValue 1.1f
            ClumpContrast = ConstantValue 0.5f
            ColourGrouping = ConstantValue 0.3f
            ColourPatchScale = ConstantValue 0.4f
            WarmTint = Vector3(0.9f, 0.7f, 0.4f)
            Shading =
                { Grass.defaultShading with
                    RootShadeSparse = ConstantValue 0.9f
                    RootShadeDense = ConstantValue 0.3f
                    TipLighten = ConstantValue 1.5f
                    Transmission = ConstantValue 1.2f
                    LeafGain = ConstantValue 3.0f
                    PerBladeLean = ConstantValue 0.3f
                    CurvatureLean = ConstantValue 1.0f
                    ClumpLean = ConstantValue 1.1f
                    DiffuseFloor = ConstantValue 0.2f
                    SlopeBias = ConstantValue 5.0f } }
    let effect = { Grass.defaultEffect with Contrast = contrast }
    let text = contrastProject effect
    Assert.Contains("[Version 14]", text)
    Assert.Contains("[Contrast", text)
    let snapshot = Project.decode text
    Assert.Equal(effect, grassEffectOf snapshot "Grass")
    Assert.Equal(contrast, (grassEffectOf snapshot "Grass").Contrast)

[<Fact>]
let ``format 13 and older projects are refused with the unsupported version message`` () =
    let text = contrastProject Grass.defaultEffect
    for version in [ 13; 12 ] do
        let legacy = text.Replace("[Version 14]", sprintf "[Version %d]" version)
        Assert.NotEqual(text, legacy)
        let message = decodeFailure legacy
        Assert.Contains(sprintf "project: unsupported version %d (expected 14)" version, message)

[<Fact>]
let ``a contrast block missing from format 14 is refused naming the definition`` () =
    let text = contrastProject Grass.defaultEffect
    let start = text.IndexOf("[Contrast", StringComparison.Ordinal)
    Assert.True(start > 0, "the encoded project must contain the contrast block")
    let mutable depth = 0
    let mutable i = start
    let mutable finish = start
    while finish = start && i < text.Length do
        match text.[i] with
        | '[' -> depth <- depth + 1
        | ']' ->
            depth <- depth - 1
            if depth = 0 then finish <- i
        | _ -> ()
        i <- i + 1
    let missing = if finish > start then text.Remove(start, finish - start + 1) else text
    Assert.NotEqual(text, missing)
    let message = decodeFailure missing
    Assert.Contains("Grass", message)
    Assert.Contains("contrast", message, StringComparison.OrdinalIgnoreCase)

[<Fact>]
let ``a contrast or shading record missing a field is refused naming the definition and setting`` () =
    let text = contrastProject Grass.defaultEffect
    let cases =
        [ "contrast field", text.Replace("[ClumpContrast [Constant 0.24]]", ""), "ClumpContrast"
          "shading field", text.Replace("[SlopeBias [Constant 3]]", ""), "SlopeBias"
          "unknown contrast field", text.Replace("[ClumpContrast [Constant 0.24]]", "[ClumpContrast [Constant 0.24]] [Bogus 1]"), "Bogus" ]
    for label, candidate, setting in cases do
        Assert.NotEqual(text, candidate)
        let message = decodeFailure candidate
        Assert.Contains("Grass", message)
        Assert.Contains(setting, message)

[<Fact>]
let ``an out-of-range contrast or shading value is refused naming the definition and setting`` () =
    let text = contrastProject Grass.defaultEffect
    let cases =
        [ "contrast value", text.Replace("[ClumpContrast [Constant 0.24]]", "[ClumpContrast [Constant 0.9]]"), "ClumpContrast"
          "contrast brightness", text.Replace("[ClumpBrightness [Constant 1]]", "[ClumpBrightness [Constant 2]]"), "ClumpBrightness"
          "shading value", text.Replace("[TipLighten [Constant 1.18]]", "[TipLighten [Constant 4]]"), "TipLighten"
          "shading ordering", text.Replace("[TipLighten [Constant 1.18]]", "[TipLighten [Constant 0.5]]"), "TipLighten" ]
    for label, candidate, setting in cases do
        Assert.NotEqual(text, candidate)
        let message = decodeFailure candidate
        Assert.Contains("Grass", message)
        Assert.Contains(setting, message)

[<Fact>]
let ``SetWind applies and undoes on the zone and preserves other wind values`` () =
    let zone = Zone.create ()
    let physics = Physics.create ()
    let assets = TestSupport.emptyManager ()
    let before = zone.Wind
    let after = { before with DirectionDegrees = 180.0f; SpeedMetresPerSecond = 8.0f; Strength = 0.75f }
    let cmd = Command.SetWind ("start", before, after)
    do Command.apply zone physics assets cmd
    Assert.Equal(after, zone.Wind)
    do Command.undo zone physics assets cmd
    Assert.Equal(before, zone.Wind)
    Assert.True(Result.isError (Grass.validateWind { before with Strength = 1.5f }))

[<Fact>]
let ``shared edit activation prioritises newly non-zero patches in the interactive tier`` () =
    let batch = GrassBatch.create ()
    let plane size =
        let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
        let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
        let indices = [| 0; 1; 2; 0; 2; 3 |]
        positions, uvs, indices
    let makeSource key effect : GrassBatch.GrassSource =
        let positions, uvs, indices = plane 40.0f
        { Key = key
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(40.0f, 0.0f, 40.0f) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, 40.0f, 40.0f)
          PaintMap = None }
    let zero = makeSource "s" { Grass.defaultEffect with Density = ConstantValue 0.0f }
    GrassBatch.sync IntPtr.Zero batch [| zero |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    let active = makeSource "s" { Grass.defaultEffect with Density = ConstantValue 400.0f }
    GrassBatch.sync IntPtr.Zero batch [| active |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.PatchesBuilt > 0)
    Assert.True(batch.PatchesBuilt <= Grass.MaxInteractivePatchesBuiltPerFrame)

[<Fact>]
let ``shared edit activation retains interactive priority until pending patches complete`` () =
    let batch = GrassBatch.create ()
    let size = 48.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let makeSource (effect: Grass.GrassEffect) : GrassBatch.GrassSource =
        { Key = "big"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let zero = makeSource { Grass.defaultEffect with Density = ConstantValue 0.0f }
    GrassBatch.sync IntPtr.Zero batch [| zero |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone High defaultWind None None
    let active = makeSource { Grass.defaultEffect with Density = ConstantValue 400.0f }
    GrassBatch.sync IntPtr.Zero batch [| active |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone High defaultWind None None
    Assert.True(batch.PatchesBuilt > 0)
    Assert.True(batch.PatchesBuilt <= Grass.MaxInteractivePatchesBuiltPerFrame)
    let firstFrame = batch.PatchesBuilt
    GrassBatch.sync IntPtr.Zero batch [| active |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone High defaultWind None None
    Assert.True(batch.PatchesBuilt - firstFrame > Grass.MaxPatchesBuiltPerFrame)

[<Fact>]
let ``re-enabling grass after disabling regains interactive priority`` () =
    let batch = GrassBatch.create ()
    let size = 48.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let source : GrassBatch.GrassSource =
        { Key = "reenable"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { Grass.defaultEffect with Density = ConstantValue 100.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    for _ in 1 .. 20 do
        GrassBatch.sync IntPtr.Zero batch [| source |] camera ValueNone High defaultWind None None
    Assert.Equal(36, batch.ResidentPatches)
    GrassBatch.sync IntPtr.Zero batch [||] camera ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    let before = batch.PatchesBuilt
    GrassBatch.sync IntPtr.Zero batch [| source |] camera ValueNone High defaultWind None None
    Assert.True(batch.PatchesBuilt - before > Grass.MaxPatchesBuiltPerFrame)
    Assert.True(batch.PatchesBuilt - before <= Grass.MaxInteractivePatchesBuiltPerFrame)

[<Fact>]
let ``adding grass to a surface with no grass generates interactively`` () =
    let size = 32.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let sub = TestSupport.loadedSubmesh positions indices
    let asset = TestSupport.residentAsset "grassAddZone" [| sub |] [||]
    let entry =
        { Surface.emptyResolved with
            Technique = Surface.StaticLayeredPbr
            LayeredKey = "G"
            PaintKey = "" }
    let renderer : EnvironmentRender.EnvironmentRender =
        { Asset = asset
          OrientationMatrix = Matrix4x4.Identity
          SubmeshIndex = 0
          SubmeshCount = 1
          Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) }
          Slice = [| entry |] }
    let prop =
        { State = { Base = TestSupport.entity "grassAddProp"; AssetId = Some "grassAddZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = { Whole = Some (TestSupport.testAssignment "G"); Slots = [||] }; Paints = Map.empty }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let plain = TestSupport.noTextureLayered [| declaredRed |] None None
    let initialLibrary = TestSupport.addLayeredDefinition "G" (TestSupport.standardProgram plain) ShaderLibrary.empty
    zone.Library <- initialLibrary
    let mutable state = TestSupport.stateWithZone zone
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    for _ in 1 .. 3 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(0, zone.Grass.ResidentPatches)
    Assert.Equal(0, zone.GrassSources.Count)
    // Editor Enable grass adds the grass configuration to the shared definition.
    match ShaderLibrary.convertToGrass "G" zone.Library with
    | Error reason -> Assert.Fail reason
    | Ok grassLibrary ->
    match ShaderLibrary.tryEditGrass "G" plain { Grass.defaultEffect with Density = ConstantValue 400.0f; Enabled = true } grassLibrary with
    | Ok next -> GameplayState.setShaderLibrary next &state
    | Error reason -> Assert.Fail reason
    Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(16, zone.Grass.ResidentPatches)
    GrassBatch.release IntPtr.Zero zone.Grass

[<Fact>]
let ``enabling grass for the first time generates interactively`` () =
    let size = 32.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let sub = TestSupport.loadedSubmesh positions indices
    let asset = TestSupport.residentAsset "grassEnableZone" [| sub |] [||]
    let entry =
        { Surface.emptyResolved with
            Technique = Surface.StaticLayeredPbr
            LayeredKey = "G"
            PaintKey = ""
            InstanceData = { Surface.emptyInstanceData with Data0 = Vector4(0.0f, 0.0f, size, size) } }
    let renderer : EnvironmentRender.EnvironmentRender =
        { Asset = asset
          OrientationMatrix = Matrix4x4.Identity
          SubmeshIndex = 0
          SubmeshCount = 1
          Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) }
          Slice = [| entry |] }
    let prop =
        { State = { Base = TestSupport.entity "grassEnableProp"; AssetId = Some "grassEnableZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let disabled = grassSurfaceWith { Grass.defaultEffect with Enabled = false; Density = ConstantValue 400.0f } [||]
    zone.Library <- TestSupport.addLayeredDefinition "G" disabled ShaderLibrary.empty
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    for _ in 1 .. 3 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(0, zone.Grass.ResidentPatches)
    Assert.Equal(1, zone.GrassSources.Count)
    Assert.False(zone.GrassSources.[0].Effect.Enabled)
    let enabled = grassSurfaceWith { Grass.defaultEffect with Enabled = true; Density = ConstantValue 400.0f } [||]
    match ShaderLibrary.tryEdit "G" enabled zone.Library with
    | Ok library -> zone.Library <- library
    | Error reason -> Assert.Fail reason
    Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(16, zone.Grass.ResidentPatches)
    GrassBatch.release IntPtr.Zero zone.Grass

[<Fact>]
let ``uploading into a missing GPU buffer fails before touching the device`` () =
    let upload () = Gpu.uploadBufferOnce IntPtr.Zero IntPtr.Zero [| 1uy |] None
    Assert.ThrowsAny<Exception>(upload) |> ignore

[<Fact>]
let ``steady state zone gather and draw allocate nothing`` () =
    let size = 10.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let sub = TestSupport.loadedSubmesh positions indices
    let asset = TestSupport.residentAsset "grassZone" [| sub |] [||]
    let entry =
        { Surface.emptyResolved with
            Technique = Surface.StaticLayeredPbr
            LayeredKey = "G"
            PaintKey = ""
            InstanceData = { Surface.emptyInstanceData with Data0 = Vector4(0.0f, 0.0f, 10.0f, 10.0f) } }
    let renderer : EnvironmentRender.EnvironmentRender =
        { Asset = asset
          OrientationMatrix = Matrix4x4.Identity
          SubmeshIndex = 0
          SubmeshCount = 1
          Bounds = { Min = Vector3.Zero; Max = Vector3(10.0f, 0.0f, 10.0f) }
          Slice = [| entry |] }
    let prop =
        { State = { Base = TestSupport.entity "grassProp"; AssetId = Some "grassZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let layered = grassSurfaceWith { Grass.defaultEffect with Density = ConstantValue 400.0f } [||]
    zone.Library <- TestSupport.addLayeredDefinition "G" layered ShaderLibrary.empty
    for _ in 1 .. 6 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone (Vector3(0.0f, 5.0f, 0.0f)) Grass.High Grass.defaultWind None None None
    Assert.True(zone.Grass.Settled)
    Assert.True(zone.Grass.ResidentPatches > 0)
    let before = GC.GetAllocatedBytesForCurrentThread ()
    for _ in 1 .. 10 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone (Vector3(0.0f, 5.0f, 0.0f)) Grass.High Grass.defaultWind None None None
    let gathered = GC.GetAllocatedBytesForCurrentThread () - before
    Assert.Equal(0L, gathered)
    do Zone.drawGrass zone IntPtr.Zero IntPtr.Zero (Unchecked.defaultof<Gpu.GrassPipelineSet>) (Unchecked.defaultof<GrassRender.BladeTemplate>) PaintStore.emptyLayeredView Matrix4x4.Identity (Texture.toLight Texture.defaultLight) Vector3.Zero (Grass.qualityParams Grass.High) true Grass.defaultWind 0.0f
    let beforeDraw = GC.GetAllocatedBytesForCurrentThread ()
    for _ in 1 .. 10 do
        Zone.drawGrass zone IntPtr.Zero IntPtr.Zero (Unchecked.defaultof<Gpu.GrassPipelineSet>) (Unchecked.defaultof<GrassRender.BladeTemplate>) PaintStore.emptyLayeredView Matrix4x4.Identity (Texture.toLight Texture.defaultLight) Vector3.Zero (Grass.qualityParams Grass.High) true Grass.defaultWind 0.0f
    let drew = GC.GetAllocatedBytesForCurrentThread () - beforeDraw
    Assert.Equal(0L, drew)

[<Fact>]
let ``constant grass samples paint coverage when an enabled texture layer blends the ground`` () =
    let constant =
        { Grass.defaultEffect with
            Density = ConstantValue 400.0f
            Height = ConstantValue 0.45f
            Width = ConstantValue 0.05f
            Curvature = ConstantValue 0.2f
            Variation = ConstantValue 0.5f
            WindResponse = ConstantValue 0.5f
            ColourMode = Grass.Surface }
    let binding (enabled: SplatMap.PaintChannel list) : GrassRender.GrassLayered =
        let layerTile = Array.create 4 Vector4.Zero
        for channel in enabled do
            layerTile.[SplatMap.channelIndex channel] <- Vector4(2.0f, 1.0f, 0.0f, 0.0f)
        { ImportedBase = true
          Samplers = Array.empty
          BaseColor = Vector4.Zero
          Factors = Vector4.Zero
          Emissive = Vector4.Zero
          BaseMode = Vector4.Zero
          BaseInfo = Vector4.Zero
          LayerMode = Array.create 4 Vector4.Zero
          LayerTile = layerTile
          ChannelRole = Vector4.Zero
          RoughBinding = Vector4(1.0f, 0.0f, 0.0f, 0.4f)
          MetalBinding = Vector4(1.0f, 0.0f, 0.0f, 0.0f) }
    // Dirt painted on Blue with every grass setting constant still needs coverage: the
    // fragment stage blends the ground texture layer (and the far fade) from it.
    let withDirt = GrassRender.featureFlags constant (binding [ SplatMap.Blue ])
    Assert.Equal(1.0f, withDirt.X)
    Assert.Equal(1.0f, withDirt.Z)
    // Without enabled texture layers a constant-binding draw still skips the paint sample.
    let baseOnly = binding []
    let skipped = GrassRender.featureFlags constant baseOnly
    Assert.Equal(0.0f, skipped.X)
    Assert.Equal(0.0f, skipped.Z)
    // A painted grass binding requests coverage even with no texture layers, and a painted
    // slope limit clears the constant cosine so the shader interpolates the threshold.
    let painted = { constant with Density = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    Assert.Equal(1.0f, (GrassRender.featureFlags painted baseOnly).X)
    Assert.True((GrassRender.featureFlags painted baseOnly).Y > 0.0f)
    let paintedSlope = { constant with MaxSlopeDegrees = PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 90.0f) }
    Assert.Equal(0.0f, (GrassRender.featureFlags paintedSlope baseOnly).Y)
    Assert.True((GrassRender.featureFlags constant baseOnly).Y > 0.0f)

[<Fact>]
let ``draw data precomputes eligibility and appearance paint slice masks`` () =
    let primaryId = Guid.NewGuid()
    let sharedId = Guid.NewGuid()
    let appearanceId = Guid.NewGuid()
    let missingId = Guid.NewGuid()
    let sliceOf (source: SplatMap.PaintSource) : int =
        match source.Map with
        | SplatMap.Primary when source.Channel = SplatMap.Red -> 0
        | SplatMap.Extra id when id = sharedId -> 1
        | SplatMap.Extra id when id = appearanceId -> 2
        | SplatMap.Extra id when id = primaryId -> -1
        | _ -> -1
    let source map channel : SplatMap.PaintSource = { Map = map; Channel = channel }
    let effect =
        { Grass.defaultEffect with
            Density = SplatMap.PaintedValue (source SplatMap.Primary SplatMap.Red, 0.0f, 400.0f)
            Height = SplatMap.PaintedValue (source (SplatMap.Extra sharedId) SplatMap.Red, 0.055f, 0.39f)
            WindResponse = SplatMap.PaintedValue (source (SplatMap.Extra sharedId) SplatMap.Green, 0.0f, 1.0f)
            MaxSlopeDegrees = SplatMap.PaintedValue (source (SplatMap.Extra appearanceId) SplatMap.Red, 10.0f, 60.0f)
            Contrast =
                { Grass.defaultContrast with
                    Shading =
                        { Grass.defaultShading with
                            Transmission = SplatMap.PaintedValue (source (SplatMap.Extra appearanceId) SplatMap.Blue, 0.2f, 1.4f)
                            LeafGain = SplatMap.PaintedValue (source (SplatMap.Extra missingId) SplatMap.Red, 0.5f, 2.0f) } } }
    let baseOnly = Array.create 4 Vector4.Zero
    let plain = Grass.defaultEffect
    let data = GrassRender.prepareDrawData effect true baseOnly sliceOf
    // Eligibility samples primary coverage plus density (slice 0) and slope (slice 2).
    Assert.Equal(1.0f, data.MaxExtents.X)
    Assert.Equal(float32 (1 ||| 4), data.MaxExtents.W)
    // Appearance samples only slices not already sampled for eligibility: Height and WindResponse
    // share slice 1, while Transmission's slice 2 is shared with the slope lookup (sampled once) and the
    // missing slice sets no bit (its binding carries -1).
    Assert.Equal(float32 2, data.AppearanceMask)
    Assert.Equal(-1.0f, data.Bindings.[15].Y)
    let constantData = GrassRender.prepareDrawData plain true baseOnly sliceOf
    Assert.Equal(0.0f, constantData.MaxExtents.X)
    Assert.Equal(0.0f, constantData.MaxExtents.W)
    Assert.Equal(0.0f, constantData.AppearanceMask)
    // An enabled texture layer requests primary coverage even with constant bindings.
    let layerTile = Array.create 4 Vector4.Zero
    layerTile.[2] <- Vector4(2.0f, 1.0f, 0.0f, 0.0f)
    let layeredData = GrassRender.prepareDrawData plain true layerTile sliceOf
    Assert.Equal(1.0f, layeredData.MaxExtents.X)
    Assert.Equal(1.0f, layeredData.MaxExtents.W)
    Assert.Equal(0.0f, layeredData.AppearanceMask)
