module TextureLibraryTests

open System
open System.IO
open System.Numerics
open Xunit
open Prime
open Cue
open ScenarioRegistry
open TestSupport

let private albedo = "textures/ground/grass.png"
let private normal = "textures/ground/grass-n.png"
let private library : TextureLibrary.TextureLibrary =
    match TextureLibrary.tryCreate "Meadow" albedo (Some normal) None None None TextureLibrary.empty with
    | Ok value -> value
    | Error reason -> failwith reason

[<Fact>]
let ``texture resources validate names, directory paths and duplicates`` () =
    Assert.True(Result.isOk (TextureLibrary.validatePath "textures/ground/grass.png"))
    Assert.True(Result.isError (TextureLibrary.validatePath "actors/aiko/a.png"))
    Assert.True(Result.isError (TextureLibrary.validatePath "/textures/a.png"))
    Assert.True(Result.isError (TextureLibrary.validatePath "textures/../a.png"))
    Assert.True(Result.isError (TextureLibrary.ofList [ { Name = "Meadow"; Albedo = albedo; Normal = None; Roughness = None; Metallic = None; Emissive = None }
                                                        { Name = "Meadow"; Albedo = albedo; Normal = None; Roughness = None; Metallic = None; Emissive = None } ]))
    Assert.True(Result.isError (TextureLibrary.tryRename "Missing" "Other" library))

let private textureDefinition (name: string) (tileMetres: float32) : ShaderLibrary.ShaderDefinition =
    let ground = TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = tileMetres }) Map.empty [||] None None
    { ShaderLibrary.Name = name; Program = TestSupport.standardProgram ground }

[<Fact>]
let ``texture expression validates tile size and rejects window wrapping`` () =
    Assert.Equal(Ok (), Surface.validateTileMetres 1.5f)
    Assert.True(Result.isError (Surface.validateTileMetres 0.0f))
    Assert.True(Result.isError (Surface.validateTileMetres Single.NaN))
    // A project base validates through its ground program.
    let ground tileMetres =
        TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = tileMetres }) Map.empty [||] None None
    Assert.Equal(Ok (), Surface.validateProgram (TestSupport.standardProgram (ground 1.5f)))
    Assert.True(Result.isError (Surface.validateProgram (TestSupport.standardProgram (ground 0.0f))))
    Assert.True(Result.isError (Surface.validateProgram (TestSupport.standardProgram (ground Single.NaN))))

[<Fact>]
let ``texture compositions map to texture techniques`` () =
    let ground =
        TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = 2.0f }) Map.empty [||] None None
    let program = TestSupport.standardProgram ground
    Assert.Equal(Surface.StaticTexturePbr, Surface.staticTechnique (Surface.Standard ground))
    Assert.Equal(Surface.StaticTexturePbr, Surface.programTechnique program)
    Assert.True(Surface.requiresOpaqueGeometry program)
    // A layered ground over the same base stays on the layered technique.
    let layered = { ground with Roughness = Some (SplatMap.ConstantValue 0.4f) }
    Assert.Equal(Surface.StaticLayeredPbr, Surface.staticTechnique (Surface.Standard layered))

[<Fact>]
let ``shader library validates texture references and rewrites renames`` () =
    let definition = textureDefinition "Ground" 1.0f
    let shaders = match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with Ok value -> value | Error reason -> failwith reason
    Assert.True(Result.isOk (ShaderLibrary.validateTextureReferences library shaders))
    Assert.True(Result.isError (ShaderLibrary.validateTextureReferences TextureLibrary.empty shaders))
    Assert.Equal<string list>([ "Ground" ], ShaderLibrary.definitionsUsingTexture "Meadow" shaders)
    let renamed = ShaderLibrary.rewriteTextureName "Meadow" "Pasture" shaders
    let updated = match TextureLibrary.tryRename "Meadow" "Pasture" library with Ok value -> value | Error reason -> failwith reason
    Assert.True(Result.isOk (ShaderLibrary.validateTextureReferences updated renamed))
    Assert.Equal<string list>([ "Ground" ], ShaderLibrary.definitionsUsingTexture "Pasture" renamed)

[<Fact>]
let ``project format fourteen round-trips the texture library and texture surface`` () =
    let definition = textureDefinition "Ground" 1.5f
    let shaders = match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with Ok value -> value | Error reason -> failwith reason
    let text = Project.encodeWith library shaders None (ScenarioRegistry.create ())
    Assert.Contains("[Version 14]", text)
    Assert.Contains("Textures", text)
    let snapshot = Project.decode text
    Assert.Equal<TextureLibrary.TextureResource list>(TextureLibrary.definitions library, TextureLibrary.definitions snapshot.Textures)
    let decoded = (ShaderLibrary.tryFind "Ground" snapshot.Shaders).Value
    match decoded.Program with
    | Surface.Static (Surface.Standard ground) ->
        Assert.Equal(Surface.ProjectBase { Resource = "Meadow"; TileMetres = 1.5f }, ground.Base)
    | _ -> Assert.Fail "expected a Standard program with a project base"

[<Fact>]
let ``empty texture library round-trips without requiring the Textures field`` () =
    let text = Project.encode ShaderLibrary.empty None (ScenarioRegistry.create ())
    let snapshot = Project.decode text
    Assert.True(Map.isEmpty snapshot.Textures)
