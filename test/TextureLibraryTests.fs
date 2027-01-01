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

[<Fact>]
let ``texture expression validates tile size and rejects window wrapping`` () =
    Assert.True(Result.isOk (Surface.validateExpression (Surface.Texture ("Meadow", 1.5f))))
    Assert.True(Result.isError (Surface.validateExpression (Surface.Texture ("Meadow", 0.0f))))
    Assert.True(Result.isError (Surface.validateExpression (Surface.Texture ("Meadow", Single.NaN))))
    Assert.True(Result.isError (Surface.validateExpression (Surface.WindowFade (Surface.Texture ("Meadow", 1.0f), Vector3.UnitZ))))

[<Fact>]
let ``texture compositions map to texture techniques`` () =
    let pbr : Surface.Composition = { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 2.0f) }
    let cel : Surface.Composition = { Lighting = Surface.Cel; Surface = Surface.Texture ("Meadow", 2.0f) }
    Assert.Equal(Surface.StaticTexturePbr, Surface.staticTechnique pbr)
    Assert.Equal(Surface.StaticTextureCel, Surface.staticTechnique cel)
    Assert.Contains(Surface.StaticTexturePbr, ShaderLibrary.techniquesForComposition pbr)
    Assert.Contains(Surface.StaticTextureCel, ShaderLibrary.techniquesForComposition cel)

[<Fact>]
let ``shader library validates texture references and rewrites renames`` () =
    let definition : ShaderLibrary.ShaderDefinition =
        { Name = "Ground"; Composition = { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 1.0f) }; ActorSettings = None }
    let shaders = match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with Ok value -> value | Error reason -> failwith reason
    Assert.True(Result.isOk (ShaderLibrary.validateTextureReferences library shaders))
    Assert.True(Result.isError (ShaderLibrary.validateTextureReferences TextureLibrary.empty shaders))
    Assert.Equal<string list>([ "Ground" ], ShaderLibrary.definitionsUsingTexture "Meadow" shaders)
    let renamed = ShaderLibrary.rewriteTextureName "Meadow" "Pasture" shaders
    let updated = match TextureLibrary.tryRename "Meadow" "Pasture" library with Ok value -> value | Error reason -> failwith reason
    Assert.True(Result.isOk (ShaderLibrary.validateTextureReferences updated renamed))
    Assert.Equal<string list>([ "Ground" ], ShaderLibrary.definitionsUsingTexture "Pasture" renamed)

[<Fact>]
let ``project format ten round-trips the texture library and texture surface`` () =
    let definition : ShaderLibrary.ShaderDefinition =
        { Name = "Ground"; Composition = { Lighting = Surface.Pbr; Surface = Surface.Texture ("Meadow", 1.5f) }; ActorSettings = None }
    let shaders = match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with Ok value -> value | Error reason -> failwith reason
    let text = Project.encodeWith library shaders None (ScenarioRegistry.create ())
    Assert.Contains("[Version 12]", text)
    Assert.Contains("Textures", text)
    let snapshot = Project.decode text
    Assert.Equal<TextureLibrary.TextureResource list>(TextureLibrary.definitions library, TextureLibrary.definitions snapshot.Textures)
    let decoded = (ShaderLibrary.tryFind "Ground" snapshot.Shaders).Value
    Assert.Equal(Surface.Texture ("Meadow", 1.5f), decoded.Composition.Surface)

[<Fact>]
let ``empty texture library round-trips without requiring the Textures field`` () =
    let text = Project.encode ShaderLibrary.empty None (ScenarioRegistry.create ())
    let snapshot = Project.decode text
    Assert.True(Map.isEmpty snapshot.Textures)
