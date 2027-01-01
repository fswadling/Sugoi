module PaintPersistenceTests

open System
open Xunit
open Entity
open SplatMap
open Surface
open TestSupport

let private layeredLibrary () : ShaderLibrary.ShaderLibrary =
    let texture : LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let ground : Ground =
        TestSupport.layeredSurface
            (Surface.ProjectBase texture)
            (Map.ofList [ SplatMap.Red, texture ])
            [||]
            None
            None
    match ShaderLibrary.tryCreate "LayeredGrass" (TestSupport.standardProgram ground) ShaderLibrary.empty with
    | Ok library -> library
    | Error reason -> failwith reason

let private grassTextures () : TextureLibrary.TextureLibrary =
    match TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty with
    | Ok textures -> textures
    | Error reason -> failwith reason

let private layeredText (library: ShaderLibrary.ShaderLibrary) : string =
    Project.encodeWith (grassTextures ()) library None (ScenarioRegistry.create ())

[<Fact>]
let ``format 14 round-trips a layered ground and writes the version`` () =
    let library = layeredLibrary ()
    let text = layeredText library
    Assert.Contains("[Version 14]", text)
    Assert.Contains("LayeredGrass", text)
    let snapshot = Project.decode text
    match ShaderLibrary.tryFind "LayeredGrass" snapshot.Shaders with
    | None -> Assert.Fail "layered definition missing after decode"
    | Some definition ->
        match definition.Program with
        | Static (Standard ground) ->
            Assert.Equal(Surface.ProjectBase { Resource = "grass"; TileMetres = 1.0f }, ground.Base)
            Assert.Equal(Surface.Blend ("Red", Some { Resource = "grass"; TileMetres = 1.0f }), ground.Channels.Red)
            Assert.Equal(Surface.Unused, ground.Channels.Green)
        | _ -> Assert.Fail "expected a Standard program"

[<Fact>]
let ``raw validation rejects duplicate unknown and extra channels`` () =
    let text = layeredText (layeredLibrary ())
    let duplicate = text.Replace("[Green Unused]", "[Green Unused] [Green Unused]")
    let unknown = text.Replace("[Green Unused]", "[Purple Unused]")
    let extra = text.Replace("[Alpha Unused]", "[Alpha Unused] [Purple Unused]")
    for (label, candidate) in [ "duplicate", duplicate; "unknown", unknown; "extra", extra ] do
        let failed =
            try
                let _ = Project.decode candidate
                false
            with ex -> ex.Message.IndexOf("Standard", StringComparison.OrdinalIgnoreCase) >= 0
        Assert.True(failed, sprintf "%s channel must be rejected" label)

[<Fact>]
let ``semantic paint equality keeps identical staging from restaging`` () =
    let mapA : Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1; Weights = [| 10uy; 20uy; 30uy; 40uy |]; Roles = allBlendRoles }
    let mapB = { mapA with Weights = Array.copy mapA.Weights }
    let propState (paints: PaintSet) : PropState =
        { Base = entity "prop"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = Surface.emptyAssignments
          Paints = paints }
    let stagingA : ZoneTemplate.ZoneStaging = { ZoneTemplate.empty with Props = [| propState (paintSetOf (Some (SplatMap.Painted mapA))) |] }
    let stagingB : ZoneTemplate.ZoneStaging = { ZoneTemplate.empty with Props = [| propState (paintSetOf (Some (SplatMap.Painted mapB))) |] }
    Assert.True(ScenarioZone.sameStaging stagingA stagingB)
    let stagingChanged : ZoneTemplate.ZoneStaging =
        { ZoneTemplate.empty with Props = [| propState (paintSetOf (Some (SplatMap.Painted { mapB with Weights = [| 11uy; 20uy; 30uy; 40uy |] }))) |] }
    Assert.False(ScenarioZone.sameStaging stagingA stagingChanged)
    // Part paint entries compare semantically by stored identity too.
    let layerTemplate (paints: PaintSet) : ZoneTemplate.LayerTemplate =
        let settings =
            { Entity.defaultLayerSettings with
                PartPaints = [| { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1; Paints = paints } |] }
        { Name = "L"; AssetId = "env"; Placement = Entity.transformIdentity; Settings = settings
          Link = Entity.Linked; Parts = [||]; PartMotions = Map.empty }
    let layerA : ZoneTemplate.ZoneStaging = { ZoneTemplate.empty with Layers = [| layerTemplate (paintSetOf (Some (SplatMap.Painted mapA))) |] }
    let layerB : ZoneTemplate.ZoneStaging = { ZoneTemplate.empty with Layers = [| layerTemplate (paintSetOf (Some (SplatMap.Painted mapB))) |] }
    Assert.True(ScenarioZone.sameStaging layerA layerB)

[<Fact>]
let ``damaged paint is retained across project decode and blocks registration`` () =
    let reference : Reference =
        { Hash = String.replicate 64 "a"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = allBlendRoles }
    let propState : PropState =
        { Base = entity "prop"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
          Paints = TestSupport.paintSetOf (Some (SplatMap.Damaged (reference, "payload is missing"))) }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents =
        { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    Assert.True(Project.hasDamagedPaintInContents contents)
    let text = Project.encodeWith TextureLibrary.empty testShaderLibrary None registry
    let decoded = Project.decode text
    let decodedContents = (ScenarioRegistry.tryContents "Intro" decoded.Scenarios).Value
    Assert.True(Project.hasDamagedPaintInContents decodedContents)

[<Fact>]
let ``invalid part paint metadata is retained on project load without wiping other definitions`` () =
    let reference : Reference =
        { Hash = String.replicate 64 "b"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 0; Height = 1; Roles = allBlendRoles }
    let entry : PartPaint =
        { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1; Paints = TestSupport.paintSetOf (Some (SplatMap.Damaged (reference, "invalid metadata"))) }
    let settings =
        { Entity.defaultLayerSettings with
            Shader = testAssignment "Standard"
            PartPaints = [| entry |] }
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "Room"; AssetId = "room"; Placement = Entity.transformIdentity; Settings = settings
          Link = Entity.Linked; Parts = [||]; PartMotions = Map.empty }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents =
        { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encodeWith TextureLibrary.empty testShaderLibrary None registry
    withTempDir (fun _ ->
        do System.IO.File.WriteAllText("project.manifest", text)
        let snapshot = Project.loadFromWith (fun _ -> Error "payload was not loaded") "project.manifest"
        Assert.True(Map.containsKey "Standard" snapshot.Shaders)
        Assert.True((ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).IsSome)
        Assert.True(Project.hasDamagedPaint snapshot.Scenarios)
        let loadedContents = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
        let loadedLayer = (Map.find "start" loadedContents.Zones).Staging.Layers.[0]
        match EnvironmentLayer.findPartPaint loadedLayer.Settings.PartPaints "wall" 0 1 with
        | ValueSome loadedEntry ->
            Assert.Equal("wall", loadedEntry.Name)
            match TestSupport.paintOf loadedEntry.Paints with
            | Some (SplatMap.Damaged (loadedReference, _)) -> Assert.Equal(0, loadedReference.Width)
            | _ -> Assert.Fail "expected the retained damaged reference"
        | ValueNone -> Assert.Fail "retained part paint entry missing")
    // Scenario fragments and registration paths still reject invalid damaged metadata.
    match Project.tryDecodeContents (Project.encodeContents contents) with
    | Error message -> Assert.Contains("PartPaints", message)
    | Ok _ -> Assert.Fail "invalid damaged part metadata must be rejected in scenario fragments"

[<Fact>]
let ``registration diagnostics identify the damaged target and reason`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let ref = Zone.spawnProp zone state.Physics assets (entity "DamagedCrate") "crate"
    do Zone.setPropSurfaces zone ref { Whole = Some (testAssignment "Standard"); Slots = [||] }
    let reference : Reference =
        { Hash = String.replicate 64 "c"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = allBlendRoles }
    match Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some (SplatMap.Damaged (reference, "payload is missing")))) with
    | Error reason -> Assert.Fail reason
    | Ok () -> ()
    match ScenarioPanel.tryRegisterContents state with
    | Error reason ->
        Assert.Contains("zone 'start'", reason)
        Assert.Contains("prop 'DamagedCrate'", reason)
        Assert.Contains("payload is missing", reason)
    | Ok _ -> Assert.Fail "registration must refuse damaged paint"

[<Fact>]
let ``a zone named Layered round-trips through project load`` () =
    let zone : ScenarioZone.ScenarioZone =
        { Staging = ZoneTemplate.empty; Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents =
        { Zones = Map.ofList [ "Layered", zone ]; Cue = Cue.Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encodeWith TextureLibrary.empty testShaderLibrary None registry
    withTempDir (fun _ ->
        do System.IO.File.WriteAllText("project.manifest", text)
        let snapshot = Project.loadFromWith (fun _ -> Error "payload was not loaded") "project.manifest"
        Assert.True(Map.containsKey "Standard" snapshot.Shaders)
        let loaded = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
        Assert.True(Map.containsKey "Layered" loaded.Zones))

[<Fact>]
let ``repeat saves reuse verified paint payloads without rereading blobs`` () =
    withTempDir (fun _ ->
        let map : Map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
              Width = 1; Height = 1; Weights = [| 40uy; 0uy; 0uy; 0uy |]; Roles = allBlendRoles }
        let reference =
            match PaintStore.writeMap "." map with
            | Ok reference -> reference
            | Error reason -> failwith reason
        let propState : PropState =
            { Base = entity "painted-prop"
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 1
              Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
              Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Props = [| propState |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        let contents : ScenarioRegistry.ScenarioContents =
            { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Cue.Fin }
        let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
        Project.saveToWith "project.manifest" TextureLibrary.empty testShaderLibrary None registry
        let blob = PaintStore.blobPath "." reference.Hash
        let corrupted = Array.zeroCreate map.Weights.Length
        do System.IO.File.WriteAllBytes(blob, corrupted)
        // A repeat save reuses the verified identity and does not reread or rewrite the blob.
        Project.saveToWith "project.manifest" TextureLibrary.empty testShaderLibrary None registry
        Assert.Equal<byte[]>(corrupted, System.IO.File.ReadAllBytes blob)
        // Explicit loading still validates the payload and retains the damage.
        let loader (reference: Reference) =
            match PaintStore.readMap "." reference with
            | Ok map -> Ok (SplatMap.encode map)
            | Error reason -> Error reason
        let snapshot = Project.loadFromWith loader "project.manifest"
        Assert.True(Project.hasDamagedPaint snapshot.Scenarios))

[<Fact>]
let ``registration verifies and repairs payloads corrupted after a verified save`` () =
    withTempDir (fun _ ->
        let map : Map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
              Width = 1; Height = 1; Weights = [| 40uy; 0uy; 0uy; 0uy |]; Roles = allBlendRoles }
        let reference =
            match PaintStore.writeMap "." map with
            | Ok reference -> reference
            | Error reason -> failwith reason
        let propState : PropState =
            { Base = entity "painted-prop"
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 1
              Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
              Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Props = [| propState |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        let contents : ScenarioRegistry.ScenarioContents =
            { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Cue.Fin }
        let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
        Project.saveToWith "project.manifest" TextureLibrary.empty testShaderLibrary None registry
        let blob = PaintStore.blobPath "." reference.Hash
        do System.IO.File.WriteAllBytes(blob, Array.zeroCreate map.Weights.Length)
        match Project.ensureRegisteredPaintsWritten registry with
        | Error reason -> Assert.Fail reason
        | Ok () -> ()
        match PaintStore.readMap "." reference with
        | Error reason -> Assert.Fail reason
        | Ok loaded -> Assert.Equal<byte[]>(map.Weights, loaded.Weights))

[<Fact>]
let ``format 14 round-trips dormant retained roles for prop and part paint`` () =
    let library = layeredLibrary ()
    let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Independent SplatMap.Blend
    let map = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] roles
    let propState : PropState =
        { Base = entity "painted"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (Surface.staticShaderOnly "LayeredGrass"); Slots = [||] }
          Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
    let settings =
        { Entity.defaultLayerSettings with
            Shader = Surface.staticShaderOnly "LayeredGrass"
            PartPaints = [| { Name = "wall"; SubmeshIndex = 0; SubmeshCount = 1; Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) } |] }
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "Room"; AssetId = "env"; Placement = Entity.transformIdentity; Settings = settings
          Link = Entity.Linked; Parts = [||]; PartMotions = Map.empty }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |]; Layers = [| layer |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents =
        { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    let text = Project.encodeWith (grassTextures ()) library None registry
    Assert.Contains("[Version 14]", text)
    let snapshot = Project.decodeWithLoader (fun (_: SplatMap.Reference) -> Ok map.Weights) text
    Assert.True(Map.containsKey "LayeredGrass" snapshot.Shaders)
    let decoded = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
    let decodedZone = Map.find "start" decoded.Zones
    match TestSupport.paintOf decodedZone.Staging.Props.[0].Paints with
    | Some (SplatMap.Painted propPaint) ->
        Assert.Equal(roles, propPaint.Roles)
        Assert.Equal<byte array>(map.Weights, propPaint.Weights)
    | _ -> Assert.Fail "expected the prop paint with dormant roles"
    match EnvironmentLayer.findPartPaint decodedZone.Staging.Layers.[0].Settings.PartPaints "wall" 0 1 with
    | ValueSome entry ->
        match TestSupport.paintOf entry.Paints with
        | Some (SplatMap.Painted partPaint) ->
            Assert.Equal(roles, partPaint.Roles)
            Assert.Equal<byte array>(map.Weights, partPaint.Weights)
        | _ -> Assert.Fail "expected the part paint with dormant roles"
    | ValueNone -> Assert.Fail "part paint missing after decode"
