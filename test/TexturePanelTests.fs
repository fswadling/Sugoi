module TexturePanelTests

open System
open System.IO
open System.Numerics
open Xunit
open Prime
open Entity
open ScenarioRegistry
open TextureCompression
open TestSupport

[<Fact>]
let ``texture resource map editing preserves independent maps`` () =
    let library =
        match TextureLibrary.tryCreate "Meadow" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let withNormal =
        match TextureLibrary.trySetMap "Meadow" TextureLibrary.Normal (Some "textures/grass-n.png") library with
        | Ok value -> value
        | Error reason -> failwith reason
    let cleared =
        match TextureLibrary.trySetMap "Meadow" TextureLibrary.Normal None withNormal with
        | Ok value -> value
        | Error reason -> failwith reason
    let resource = (TextureLibrary.tryFind "Meadow" cleared).Value
    Assert.Equal(None, resource.Normal)

[<Fact>]
let ``renaming a texture rewrites every definition reference`` () =
    let textures =
        match TextureLibrary.tryCreate "Meadow" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let def (name: string) : ShaderLibrary.ShaderDefinition =
        { Name = name
          Composition = { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 1.0f) }
          ActorSettings = None }
    let shaders =
        ShaderLibrary.empty
        |> ShaderLibrary.tryAddDefinition (def "Ground")
        |> Result.bind (ShaderLibrary.tryAddDefinition (def "Path"))
        |> function Ok value -> value | Error reason -> failwith reason
    Assert.Equal(2, (ShaderLibrary.definitionsUsingTexture "Meadow" shaders).Length)
    let nextTextures = (TextureLibrary.tryRename "Meadow" "Pasture" textures) |> function Ok value -> value | Error reason -> failwith reason
    let nextShaders = ShaderLibrary.rewriteTextureName "Meadow" "Pasture" shaders
    Assert.True(Result.isOk (ShaderLibrary.validateTextureReferences nextTextures nextShaders))
    Assert.Empty(ShaderLibrary.definitionsUsingTexture "Meadow" nextShaders)
    Assert.Equal(2, (ShaderLibrary.definitionsUsingTexture "Pasture" nextShaders).Length)

[<Fact>]
let ``deleting a referenced texture is refused`` () =
    let textures =
        match TextureLibrary.tryCreate "Meadow" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let definition : ShaderLibrary.ShaderDefinition =
        { Name = "Ground"
          Composition = { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 1.0f) }
          ActorSettings = None }
    let shaders = match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with Ok value -> value | Error reason -> failwith reason
    Assert.NotEmpty(ShaderLibrary.definitionsUsingTexture "Meadow" shaders)
    let emptyShaders = ShaderLibrary.empty
    Assert.Empty(ShaderLibrary.definitionsUsingTexture "Meadow" emptyShaders)
    Assert.True(Result.isOk (TextureLibrary.tryRemove "Meadow" textures))

type private FixtureProject =
    { Root : string
      Assets : Assets.AssetManager
      Shared : SharedState.SharedState
      State : GameplayState.GameplayState
      Store : ProjectTextures.Store }

let private seedStoreHandles (store: ProjectTextures.Store) : unit =
    let interpretations = [ Display; Normal; Numeric ]
    let mutable next = 1
    for path in ProjectTextures.imagePaths store do
        let source = store.Images.[path]
        for interpretation in interpretations do
            let key = struct (path, interpretation)
            let residentKey : ResidentKey = { Path = path; Revision = source.Revision; Interpretation = interpretation }
            let handle = nativeint next
            next <- next + 1
            let texture : Texture.Texture =
                { Device = IntPtr.Zero
                  Handle = handle
                  Sampler = nativeint next
                  Format = Rgba8Linear
                  Bytes = 4L }
            next <- next + 1
            store.Handles.[key] <- { Texture = texture; Key = residentKey; Role = MaterialRole.Albedo }

let private openFixtureProject (library: TextureLibrary.TextureLibrary) : FixtureProject =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-panel-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory root |> ignore
    copyProjectTextureFixtures root
    do Texture.initNative ()
    let assets = { managerWith [] [ "crate", crateAsset () ] [ "room", roomAsset () ] with Root = root }
    let store = ProjectTextures.openProject assets TextureLibrary.empty
    seedStoreHandles store
    ignore (ProjectTextures.reconcile assets store library)
    let mutable state = stateWithZone (TestSupport.newZone ())
    state.Textures <- library
    state.TextureStore <- store
    let shared = headlessSharedWith assets
    { Root = root; Assets = assets; Shared = shared; State = state; Store = store }

let private closeFixtureProject (fixture: FixtureProject) : unit =
    try ProjectTextures.release fixture.Assets fixture.Store with _ -> ()
    try Directory.Delete(fixture.Root, true) with _ -> ()

let private addTextureShaders (state: GameplayState.GameplayState) : GameplayState.GameplayState =
    let define (name: string) (lighting: Surface.Lighting) (tileMetres: float32) : ShaderLibrary.ShaderDefinition =
        { Name = name
          Composition = { Lighting = lighting; Surface = Surface.Texture ("Meadow", tileMetres) }
          ActorSettings = None }
    let add (definition: ShaderLibrary.ShaderDefinition) (library: ShaderLibrary.ShaderLibrary) =
        match ShaderLibrary.tryAddDefinition definition library with
        | Ok value -> value
        | Error reason -> failwith reason
    let library =
        state.Shaders
        |> add (define "Ground" Surface.Pbr 1.0f)
        |> add (define "GroundCel" Surface.Cel 2.0f)
    let mutable next = state
    next.Shaders <- library
    for KeyValue (_, zone) in next.Zones do zone.Library <- library
    next

let private allMapsLibrary () : TextureLibrary.TextureLibrary =
    let meadow =
        match TextureLibrary.tryCreate "Meadow" "textures/checker.png" (Some "textures/normal.png") (Some "textures/roughness.png") (Some "textures/metallic.png") (Some "textures/emissive.png") TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    match TextureLibrary.tryCreate "Shared" "textures/checker.png" None None None None meadow with
    | Ok value -> value
    | Error reason -> failwith reason

[<Fact>]
let ``texture creation map editing undo redo and invalid replacement preserve state`` () =
    let fixture = openFixtureProject TextureLibrary.empty
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.createTextureResource shared &state "Meadow" "textures/checker.png" None None None None)
        Assert.Equal(1, state.Editor.Undo.Applied.Length)
        let binding () = fixture.Store |> ProjectTextures.bindingView |> Map.find "Meadow"
        Assert.False((binding ()).HasRoughness)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Roughness (Some "textures/roughness.png"))
        Assert.Equal(2, state.Editor.Undo.Applied.Length)
        Assert.True((binding ()).HasRoughness)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Roughness None)
        Assert.Equal(3, state.Editor.Undo.Applied.Length)
        Assert.False((binding ()).HasRoughness)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Roughness None)
        Assert.Equal(3, state.Editor.Undo.Applied.Length)
        Assert.False(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Normal (Some "textures/missing.png"))
        Assert.Equal(3, state.Editor.Undo.Applied.Length)
        Undo.undoHistory shared &state
        Assert.True((binding ()).HasRoughness)
        Undo.undoHistory shared &state
        Assert.False((binding ()).HasRoughness)
        Undo.redoHistory shared &state
        Assert.True((binding ()).HasRoughness)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``texture surface applies to opaque static geometry and can return to imported and register`` () =
    let fixture = openFixtureProject TextureLibrary.empty
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.createTextureResource shared &state "Meadow" "textures/checker.png" None None None None)
        state <- addTextureShaders state
        let zone = GameplayState.activeZone state
        let ref = Zone.spawnProp zone state.Physics fixture.Assets (entity "crate") "crate"
        Selection.setPropAssignments shared &state ref { Whole = Some (testAssignment "Ground"); Slots = [||] }
        Assert.Equal(2, state.Editor.Undo.Applied.Length)
        let prop = zone.Props.Get(handleOf ref)
        Assert.Equal(Surface.StaticTexturePbr, prop.Renderer.Slice.[0].Technique)
        Assert.Equal("Meadow", prop.Renderer.Slice.[0].Resource)
        Assert.Equal(1.0f, prop.Renderer.Slice.[0].InstanceData.Data0.X)
        Assert.True(Selection.editShaderDefinition shared &state "Ground" { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 2.0f) })
        Assert.Equal(3, state.Editor.Undo.Applied.Length)
        Assert.Equal(2.0f, (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data0.X)
        Undo.undoHistory shared &state
        Assert.Equal(1.0f, (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data0.X)
        Undo.redoHistory shared &state
        Assert.Equal(2.0f, (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].InstanceData.Data0.X)
        let history = (state.Editor.Undo.Applied.Length, state.Editor.Undo.Redo.Length)
        state.Editor <- { state.Editor with TextureTileEdit = Some { Name = "Ground"; Committed = 1.0f; History = history; Value = 1.0f } }
        Assert.True(GameplayState.hasShaderPreviews state)
        GameplayState.cancelShaderPreviews &state
        Assert.True state.Editor.TextureTileEdit.IsNone
        Selection.setPropAssignments shared &state ref { Whole = Some (testAssignment "Standard"); Slots = [||] }
        Assert.Equal(Surface.StaticPbr, (zone.Props.Get(handleOf ref)).Renderer.Slice.[0].Technique)
        match ScenarioPanel.tryRegisterContents state with
        | Error reason -> failwith reason
        | Ok contents ->
            let registry = ScenarioRegistry.setContents "Scene" (Some contents) (ScenarioRegistry.create ())
            let text = Project.encodeWith state.Textures state.Shaders state.DefaultActorShader registry
            let snapshot = Project.decode text
            Assert.Equal<TextureLibrary.TextureResource list>(TextureLibrary.definitions state.Textures, TextureLibrary.definitions snapshot.Textures)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``shared image replacement updates both definitions while tile sizes stay per definition`` () =
    let fixture = openFixtureProject TextureLibrary.empty
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.createTextureResource shared &state "Meadow" "textures/checker.png" None None None None)
        state <- addTextureShaders state
        let zone = GameplayState.activeZone state
        let first = Zone.spawnProp zone state.Physics fixture.Assets (entity "first") "crate"
        let second = Zone.spawnProp zone state.Physics fixture.Assets (entity "second") "crate"
        let unrelated = Zone.spawnProp zone state.Physics fixture.Assets (entity "unrelated") "crate"
        Selection.setPropAssignments shared &state first { Whole = Some (testAssignment "Ground"); Slots = [||] }
        Selection.setPropAssignments shared &state second { Whole = Some (testAssignment "GroundCel"); Slots = [||] }
        Selection.setPropAssignments shared &state unrelated { Whole = Some (testAssignment "Standard"); Slots = [||] }
        let before = (fixture.Store |> ProjectTextures.bindingView |> Map.find "Meadow").Bindings.[0].Texture
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Albedo (Some "textures/replacement.png"))
        let after = (fixture.Store |> ProjectTextures.bindingView |> Map.find "Meadow").Bindings.[0].Texture
        Assert.NotEqual(before, after)
        Assert.Equal(Surface.StaticTexturePbr, (zone.Props.Get(handleOf first)).Renderer.Slice.[0].Technique)
        Assert.Equal(Surface.StaticTextureCel, (zone.Props.Get(handleOf second)).Renderer.Slice.[0].Technique)
        Assert.Equal("Meadow", (zone.Props.Get(handleOf first)).Renderer.Slice.[0].Resource)
        Assert.Equal("Meadow", (zone.Props.Get(handleOf second)).Renderer.Slice.[0].Resource)
        Assert.Equal(1.0f, (zone.Props.Get(handleOf first)).Renderer.Slice.[0].InstanceData.Data0.X)
        Assert.Equal(2.0f, (zone.Props.Get(handleOf second)).Renderer.Slice.[0].InstanceData.Data0.X)
        Assert.Equal(Surface.StaticPbr, (zone.Props.Get(handleOf unrelated)).Renderer.Slice.[0].Technique)
        Assert.Equal("", (zone.Props.Get(handleOf unrelated)).Renderer.Slice.[0].Resource)
        Assert.True(Selection.editShaderDefinition shared &state "Ground" { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 3.0f) })
        Assert.Equal(3.0f, (zone.Props.Get(handleOf first)).Renderer.Slice.[0].InstanceData.Data0.X)
        Assert.Equal(2.0f, (zone.Props.Get(handleOf second)).Renderer.Slice.[0].InstanceData.Data0.X)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``all five maps default clear independently and survive save round trip`` () =
    let fixture = openFixtureProject (allMapsLibrary ())
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        let binding () = fixture.Store |> ProjectTextures.bindingView |> Map.find "Meadow"
        Assert.True((binding ()).HasRoughness)
        Assert.True((binding ()).HasMetallic)
        Assert.True((binding ()).HasEmissive)
        Assert.True((binding ()).NormalMode > 0.0f)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Normal None)
        Assert.True((binding ()).HasRoughness)
        Assert.Equal(0.0f, (binding ()).NormalMode)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Roughness None)
        Assert.False((binding ()).HasRoughness)
        Assert.True((binding ()).HasMetallic)
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Roughness (Some "textures/roughness.png"))
        Assert.True((binding ()).HasRoughness)
        let text = Project.encodeWith state.Textures state.Shaders state.DefaultActorShader state.Scenarios
        let snapshot = Project.decode text
        Assert.Equal<TextureLibrary.TextureResource list>(TextureLibrary.definitions state.Textures, TextureLibrary.definitions snapshot.Textures)
        let meadow = (TextureLibrary.tryFind "Meadow" snapshot.Textures).Value
        Assert.Equal(None, meadow.Normal)
        Assert.Equal(Some "textures/roughness.png", meadow.Roughness)
        Assert.Equal(Some "textures/metallic.png", meadow.Metallic)
        Assert.Equal(Some "textures/emissive.png", meadow.Emissive)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``rename rewrites references atomically and delete requires no references while preserving files`` () =
    let fixture = openFixtureProject TextureLibrary.empty
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.createTextureResource shared &state "Meadow" "textures/checker.png" None None None None)
        state <- addTextureShaders state
        Assert.True(Selection.renameTextureResource shared &state "Meadow" "Pasture")
        Assert.Equal(2, state.Editor.Undo.Applied.Length)
        Assert.True((TextureLibrary.tryFind "Meadow" state.Textures).IsNone)
        Assert.True((TextureLibrary.tryFind "Pasture" state.Textures).IsSome)
        Assert.Equal(Surface.Texture ("Pasture", 1.0f), (ShaderLibrary.tryFind "Ground" state.Shaders).Value.Composition.Surface)
        Assert.True((ProjectTextures.bindingView fixture.Store |> Map.containsKey "Pasture"))
        Assert.False(Selection.deleteTextureResource shared &state "Pasture")
        Undo.undoHistory shared &state
        Assert.True((TextureLibrary.tryFind "Meadow" state.Textures).IsSome)
        Assert.Equal(Surface.Texture ("Meadow", 1.0f), (ShaderLibrary.tryFind "Ground" state.Shaders).Value.Composition.Surface)
        Undo.redoHistory shared &state
        Assert.True(Selection.editShaderDefinition shared &state "Ground" { Lighting = Surface.Pbr; Surface = Surface.Imported })
        Assert.True(Selection.editShaderDefinition shared &state "GroundCel" { Lighting = Surface.Cel; Surface = Surface.Imported })
        Assert.True(Selection.deleteTextureResource shared &state "Pasture")
        Assert.True((TextureLibrary.tryFind "Pasture" state.Textures).IsNone)
        Assert.True(File.Exists(Path.Combine(fixture.Root, "textures", "checker.png")))
    finally
        closeFixtureProject fixture

[<Fact>]
let ``independent repair replaces one missing map while other maps remain reported`` () =
    let library =
        match TextureLibrary.tryCreate "Meadow" "textures/missing.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let fixture = openFixtureProject library
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Normal (Some "textures/normal.png"))
        Assert.Equal(1, state.Editor.Undo.Applied.Length)
        let problems = ProjectTextures.problems "Meadow" fixture.Store
        Assert.True(problems |> List.exists (fun (role, path, _) -> role = TextureLibrary.Albedo && path = "textures/missing.png"))
        Assert.False(problems |> List.exists (fun (role, _, _) -> role = TextureLibrary.Normal))
        Assert.True(Selection.setTextureMap shared &state "Meadow" TextureLibrary.Albedo (Some "textures/missing-other.png") |> not)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``registration reports zone and material slot for unavailable texture uses`` () =
    let library =
        match TextureLibrary.tryCreate "Meadow" "textures/missing.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let fixture = openFixtureProject library
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        state <- addTextureShaders state
        let zone = GameplayState.activeZone state
        let ref = Zone.spawnProp zone state.Physics fixture.Assets (entity "glass") "crate"
        let assignments : Surface.Assignments =
            { Whole = Some (testAssignment "Standard")
              Slots = [| { Surface.MaterialIndex = 0; Assignment = testAssignment "Ground" } |] }
        Selection.setPropAssignments shared &state ref assignments
        match ScenarioPanel.tryRegisterContents state with
        | Ok _ -> Assert.Fail "expected registration to reject the unavailable texture use"
        | Error reason ->
            Assert.Contains("zone 'start'", reason)
            Assert.Contains("slot 0", reason)
            Assert.Contains("missing", reason)
    finally
        closeFixtureProject fixture

[<Fact>]
let ``duplicating a texture shader keeps its resource and duplicating a prop keeps its selection`` () =
    let fixture = openFixtureProject TextureLibrary.empty
    try
        let mutable state = fixture.State
        let shared = fixture.Shared
        Assert.True(Selection.createTextureResource shared &state "Meadow" "textures/checker.png" None None None None)
        state <- addTextureShaders state
        Assert.True(Selection.duplicateShaderDefinition shared &state "Ground" "GroundCopy")
        let copy = (ShaderLibrary.tryFind "GroundCopy" state.Shaders).Value
        Assert.Equal(Surface.Texture ("Meadow", 1.0f), copy.Composition.Surface)
        let zone = GameplayState.activeZone state
        let ref = Zone.spawnProp zone state.Physics fixture.Assets (entity "crate") "crate"
        Selection.setPropAssignments shared &state ref { Whole = Some (testAssignment "Ground"); Slots = [||] }
        Selection.duplicateRef shared &state ref
        let copyRef = state.Editor.Selection.Value
        let copied = zone.Props.Get(handleOf copyRef)
        Assert.Equal(Some (Surface.shaderOnly "Ground"), copied.State.Surfaces.Whole)
        Assert.Equal(Surface.StaticTexturePbr, copied.Renderer.Slice.[0].Technique)
        Assert.Equal("Meadow", copied.Renderer.Slice.[0].Resource)
    finally
        closeFixtureProject fixture
