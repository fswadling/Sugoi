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

let private grassSurfaceWith (effect: Grass.GrassEffect) (declarations: Surface.ChannelDeclaration array) =
    TestSupport.grassSurface Surface.ImportedBase declarations effect

[<Fact>]
let ``grass effect alone and constant scalar bindings count as valid layered content`` () =
    let grassOnly = grassSurfaceWith Grass.defaultEffect [||]
    Assert.True(Result.isOk (Surface.validateLayeredSurface grassOnly))
    let scalarOnly = { grassOnly with Grass = None; Roughness = Some (Surface.Constant 0.4f); Metallic = Some (Surface.Constant 0.2f) }
    Assert.True(Result.isOk (Surface.validateLayeredSurface scalarOnly))
    let empty = { grassOnly with Grass = None }
    Assert.True(Result.isError (Surface.validateLayeredSurface empty))
    let paintedUndeclared = grassSurfaceWith { Grass.defaultEffect with Density = Grass.Painted (Red, 0.0f, 400.0f) } [||]
    Assert.True(Result.isError (Surface.validateLayeredSurface paintedUndeclared))
    let paintedDeclared = grassSurfaceWith { Grass.defaultEffect with Density = Grass.Painted (Red, 0.0f, 400.0f) } [| declaredRed |]
    Assert.True(Result.isOk (Surface.validateLayeredSurface paintedDeclared))

[<Fact>]
let ``remove grass converts a grass-only layered surface and keeps scalar-bound layered surfaces`` () =
    let grassOnly = grassSurfaceWith Grass.defaultEffect [||]
    Assert.Equal(Surface.Imported, Surface.removeGrass (Surface.Layered grassOnly))
    let project = grassSurfaceWith Grass.defaultEffect [||]
    let withProjectBase = { project with Base = Surface.ProjectBase { Resource = "meadow"; TileMetres = 2.0f } }
    Assert.Equal(Surface.Texture ("meadow", 2.0f), Surface.removeGrass (Surface.Layered withProjectBase))
    let withScalar = { grassOnly with Roughness = Some (Surface.Constant 0.4f) }
    match Surface.removeGrass (Surface.Layered withScalar) with
    | Surface.Layered layered ->
        Assert.True(layered.Grass.IsNone)
        Assert.Equal(Some (Surface.Constant 0.4f), layered.Roughness)
    | _ -> Assert.Fail "scalar-bound layered surface must stay layered after grass removal"

[<Fact>]
let ``shader library refuses switching away from layered while grass is configured`` () =
    let layered = grassSurfaceWith Grass.defaultEffect [||]
    let library = TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr layered) ShaderLibrary.empty
    match ShaderLibrary.tryEdit "G" { Lighting = Surface.Pbr; Surface = Surface.Imported } library with
    | Error reason -> Assert.Contains("remove grass", reason)
    | Ok _ -> Assert.Fail "switching away from layered with grass must be rejected"
    // Disabling preserves the effect and still keeps the layered surface valid.
    let disabled = { Grass.defaultEffect with Enabled = false }
    match ShaderLibrary.tryEdit "G" (TestSupport.layeredComposition Surface.Pbr { layered with Grass = Some disabled }) library with
    | Ok edited ->
        match ShaderLibrary.tryFind "G" edited with
        | Some definition ->
            match definition.Composition.Surface with
            | Surface.Layered value -> Assert.Equal(Some disabled, value.Grass)
            | _ -> Assert.Fail "layered surface expected"
        | None -> Assert.Fail "definition missing"
    | Error reason -> Assert.Fail reason
    // Explicit Remove is the only path allowed to convert a grass-only layered definition back.
    match ShaderLibrary.tryEditRemovingGrass "G" { Lighting = Surface.Pbr; Surface = Surface.Imported } library with
    | Ok removed ->
        match ShaderLibrary.tryFind "G" removed with
        | Some definition -> Assert.Equal(Surface.Imported, definition.Composition.Surface)
        | None -> Assert.Fail "definition missing"
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``grass painted settings are consumers for both PBR and cel enabled or disabled`` () =
    let effect =
        { Grass.defaultEffect with
            Enabled = false
            Density = Grass.Painted (Red, 0.0f, 400.0f)
            Height = Grass.Painted (Red, 0.1f, 0.7f) }
    let layered = grassSurfaceWith effect [| declaredRed |]
    for lighting in [ Surface.Pbr; Surface.Cel ] do
        let consumers = PaintRoles.consumersOfWithLighting lighting 0 layered
        Assert.Contains((Red, PaintRoles.GrassSetting (0, "Density", 0.0f, 400.0f)), consumers)
        Assert.Contains((Red, PaintRoles.GrassSetting (0, "Height", 0.1f, 0.7f)), consumers)
        match PaintRoles.targetChannelsWith [ 0, layered, lighting ] with
        | Ok channels ->
            let red = channels |> Array.find (fun channel -> channel.Channel = Red)
            Assert.True(red.Used)
            Assert.Contains(PaintRoles.GrassSetting (0, "Density", 0.0f, 400.0f), red.Consumers)
        | Error reason -> Assert.Fail reason

[<Fact>]
let ``format 12 round-trips grass settings disabled state and zone wind`` () =
    let effect =
        { Grass.defaultEffect with
            Enabled = false
            Density = Grass.Painted (Red, 0.0f, 400.0f)
            Height = Grass.Constant 0.5f
            Curvature = Grass.Painted (Red, 1.0f, 0.2f)
            ColourMode = Grass.Tinted
            Tint = Vector3(0.9f, 0.8f, 0.7f)
            MaxSlopeDegrees = 65.0f }
    let layered = grassSurfaceWith effect [| declaredRed |]
    let library = TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr layered) ShaderLibrary.empty
    let wind = { Grass.defaultWind with DirectionDegrees = 90.0f; SpeedMetresPerSecond = 4.0f; Strength = 0.6f }
    let zone = { ScenarioZone.Staging = { ZoneTemplate.empty with Wind = wind }; Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encode library None registry
    Assert.Contains("[Grass", text)
    Assert.Contains("[Wind", text)
    let snapshot = Project.decode text
    match ShaderLibrary.tryFind "G" snapshot.Shaders with
    | Some definition ->
        match definition.Composition.Surface with
        | Surface.Layered value ->
            Assert.Equal(Some effect, value.Grass)
        | _ -> Assert.Fail "layered surface expected"
    | None -> Assert.Fail "shader missing after round-trip"
    match ScenarioRegistry.tryContents "Intro" snapshot.Scenarios with
    | Some reloaded ->
        let reloadedZone = Map.find "start" reloaded.Zones
        Assert.Equal(wind, reloadedZone.Staging.Wind)
    | None -> Assert.Fail "scenario missing after round-trip"

[<Fact>]
let ``unknown grass fields and out-of-range wind are rejected on decode`` () =
    let effect = Grass.defaultEffect
    let layered = grassSurfaceWith effect [||]
    let library = TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr layered) ShaderLibrary.empty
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

// ── format 13 grass contrast persistence (spec 131) ──

let private contrastProject (effect: Grass.GrassEffect) : string =
    let layered = grassSurfaceWith effect [||]
    let library = TestSupport.addLayeredDefinition "Grass" (TestSupport.layeredComposition Surface.Pbr layered) ShaderLibrary.empty
    Project.encode library None (ScenarioRegistry.create ())

let private decodeFailure (text: string) : string =
    let mutable message = None
    try Project.decode text |> ignore with ex -> message <- Some ex.Message
    match message with
    | Some value -> value
    | None -> failwith "expected project decode to fail"

let private grassEffectOf (snapshot: Project.Snapshot) (name: string) : Grass.GrassEffect =
    let definition = (ShaderLibrary.tryFind name snapshot.Shaders).Value
    match definition.Composition.Surface with
    | Surface.Layered layered ->
        match layered.Grass with
        | Some effect -> effect
        | None -> failwith "grass effect expected"
    | _ -> failwith "layered surface expected"

[<Fact>]
let ``format 13 round-trips edited contrast and shading values`` () =
    let contrast =
        { Grass.defaultContrast with
            ClumpBrightness = 1.1f
            ClumpContrast = 0.5f
            ColourGrouping = 0.3f
            ColourPatchScale = 0.4f
            WarmTint = Vector3(0.9f, 0.7f, 0.4f)
            Shading =
                { Grass.defaultShading with
                    RootShadeSparse = 0.9f
                    RootShadeDense = 0.3f
                    TipLighten = 1.5f
                    Transmission = 1.2f
                    LeafGain = 3.0f
                    PerBladeLean = 0.3f
                    CurvatureLean = 1.0f
                    ClumpLean = 1.1f
                    BandLow = 0.4f
                    BandHigh = 0.85f
                    BandSoftness = 0.1f
                    DiffuseFloor = 0.2f
                    SlopeBias = 5.0f } }
    let effect = { Grass.defaultEffect with Contrast = contrast }
    let text = contrastProject effect
    Assert.Contains("[Version 13]", text)
    Assert.Contains("[Contrast", text)
    let snapshot = Project.decode text
    Assert.Equal(effect, grassEffectOf snapshot "Grass")
    Assert.Equal(contrast, (grassEffectOf snapshot "Grass").Contrast)

[<Fact>]
let ``a format 12 project loads grass contrast defaults and format 13 writes them`` () =
    let legacy = (contrastProject Grass.defaultEffect).Replace("[Version 13]", "[Version 12]")
    Assert.Contains("[Version 12]", legacy)
    let snapshot = Project.decode legacy
    Assert.Equal(Grass.defaultContrast, (grassEffectOf snapshot "Grass").Contrast)
    Assert.Contains("[Version 13]", Project.encode snapshot.Shaders snapshot.DefaultActorShader snapshot.Scenarios)

[<Fact>]
let ``a format 13 project missing the contrast block is refused naming the definition`` () =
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
        [ "contrast field", text.Replace("[ClumpContrast 0.24]", ""), "ClumpContrast"
          "shading field", text.Replace("[BandLow 0.58]", ""), "BandLow"
          "unknown contrast field", text.Replace("[ClumpContrast 0.24]", "[ClumpContrast 0.24] [Bogus 1]"), "Bogus" ]
    for label, candidate, setting in cases do
        Assert.NotEqual(text, candidate)
        let message = decodeFailure candidate
        Assert.Contains("Grass", message)
        Assert.Contains(setting, message)

[<Fact>]
let ``an out-of-range contrast or shading value is refused naming the definition and setting`` () =
    let text = contrastProject Grass.defaultEffect
    let cases =
        [ "contrast value", text.Replace("[ClumpContrast 0.24]", "[ClumpContrast 0.9]"), "ClumpContrast"
          "contrast brightness", text.Replace("[ClumpBrightness 1]", "[ClumpBrightness 2]"), "ClumpBrightness"
          "shading value", text.Replace("[TipLighten 1.18]", "[TipLighten 4]"), "TipLighten"
          "shading ordering", text.Replace("[BandLow 0.58]", "[BandLow 0.9]"), "BandLow" ]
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
    let zero = makeSource "s" { Grass.defaultEffect with Density = Grass.Constant 0.0f }
    GrassBatch.sync IntPtr.Zero batch [| zero |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    let active = makeSource "s" { Grass.defaultEffect with Density = Grass.Constant 400.0f }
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
    let zero = makeSource { Grass.defaultEffect with Density = Grass.Constant 0.0f }
    GrassBatch.sync IntPtr.Zero batch [| zero |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone High defaultWind None None
    let active = makeSource { Grass.defaultEffect with Density = Grass.Constant 400.0f }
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
          Effect = { Grass.defaultEffect with Density = Grass.Constant 100.0f }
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
        { State = { Base = TestSupport.entity "grassAddProp"; AssetId = Some "grassAddZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = { Whole = Some (TestSupport.testAssignment "G"); Slots = [||] }; Paint = None }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let plain = TestSupport.noTextureLayered [| declaredRed |] None None
    let initialLibrary = TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr plain) ShaderLibrary.empty
    zone.Library <- initialLibrary
    let mutable state = TestSupport.stateWithZone zone
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    for _ in 1 .. 3 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(0, zone.Grass.ResidentPatches)
    Assert.Equal(0, zone.GrassSources.Count)
    // Editor Enable grass adds the grass configuration to the shared definition.
    let withGrass = { plain with Grass = Some { Grass.defaultEffect with Density = Grass.Constant 400.0f; Enabled = true } }
    match ShaderLibrary.tryEdit "G" (TestSupport.layeredComposition Surface.Pbr withGrass) zone.Library with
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
        { State = { Base = TestSupport.entity "grassEnableProp"; AssetId = Some "grassEnableZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paint = None }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let disabled = grassSurfaceWith { Grass.defaultEffect with Enabled = false; Density = Grass.Constant 400.0f } [||]
    zone.Library <- TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr disabled) ShaderLibrary.empty
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    for _ in 1 .. 3 do
        Zone.gatherGrass IntPtr.Zero zone ValueNone camera Grass.Ultra Grass.defaultWind None None None
    Assert.Equal(0, zone.Grass.ResidentPatches)
    Assert.Equal(1, zone.GrassSources.Count)
    Assert.False(zone.GrassSources.[0].Effect.Enabled)
    let enabled = grassSurfaceWith { Grass.defaultEffect with Enabled = true; Density = Grass.Constant 400.0f } [||]
    match ShaderLibrary.tryEdit "G" (TestSupport.layeredComposition Surface.Pbr enabled) zone.Library with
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
        { State = { Base = TestSupport.entity "grassProp"; AssetId = Some "grassZone"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paint = None }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let zone = Zone.create ()
    zone.Props.Add prop |> ignore
    let layered = grassSurfaceWith { Grass.defaultEffect with Density = Grass.Constant 400.0f } [||]
    zone.Library <- TestSupport.addLayeredDefinition "G" (TestSupport.layeredComposition Surface.Pbr layered) ShaderLibrary.empty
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
            Density = Grass.Constant 400.0f
            Height = Grass.Constant 0.45f
            Width = Grass.Constant 0.05f
            Curvature = Grass.Constant 0.2f
            Variation = Grass.Constant 0.5f
            WindResponse = Grass.Constant 0.5f
            ColourMode = Grass.Surface }
    let binding (lighting: Surface.Lighting) (enabled: SplatMap.PaintChannel list) : GrassRender.GrassLayered =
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
          RoughBinding = if lighting = Surface.Pbr then Vector4(1.0f, 0.0f, 0.0f, 0.4f) else Vector4.Zero
          MetalBinding = if lighting = Surface.Pbr then Vector4(1.0f, 0.0f, 0.0f, 0.0f) else Vector4.Zero }
    for lighting in [ Surface.Pbr; Surface.Cel ] do
        // Dirt painted on Blue with every grass setting constant still needs coverage: the
        // fragment stage blends the ground texture layer (and the far fade) from it.
        let withDirt = GrassRender.featureFlags constant (binding lighting [ SplatMap.Blue ])
        Assert.Equal(1.0f, withDirt.X)
        Assert.Equal(1.0f, withDirt.Z)
        // Without enabled texture layers a constant-binding draw still skips the paint sample.
        let baseOnly = binding lighting []
        let skipped = GrassRender.featureFlags constant baseOnly
        Assert.Equal(0.0f, skipped.X)
        Assert.Equal(0.0f, skipped.Z)
        // A painted grass binding requests coverage even with no texture layers.
        let painted = { constant with Density = Grass.Painted (SplatMap.Red, 0.0f, 400.0f) }
        Assert.Equal(1.0f, (GrassRender.featureFlags painted baseOnly).X)
