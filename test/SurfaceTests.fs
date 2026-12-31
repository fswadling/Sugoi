module SurfaceTests

// Authored surface expressions, reference-based assignments, validation and editing (spec 123/124).
// Pure and device-free: these cover the model the resolver, projector and Inspector share.

open System
open System.IO
open System.Numerics
open Xunit
open SplatMap
open Surface

let private inside = Vector3(0.0f, -1.0f, 0.0f)
let private pbrImported : Composition = { Lighting = Pbr; Surface = Imported }
let private celImported : Composition = { Lighting = Cel; Surface = Imported }
let private pbrFade : Composition = { Lighting = Pbr; Surface = WindowFade (Imported, inside) }
let private celFade : Composition = { Lighting = Cel; Surface = WindowFade (Imported, inside) }
let private assign (name: string) = Surface.shaderOnly name
let private withInside (value: Vector3) (assignment: ShaderAssignment) =
    { assignment with Overrides = { Inside = Some value } }

let private part (name: string) (start: int) (count: int) (assignments: Assignments) : PartSurface =
    { Name = name; SubmeshIndex = start; SubmeshCount = count; Assignments = assignments }

[<Fact>]
let ``the four static combinations map to their techniques`` () =
    Assert.Equal(StaticPbr, staticTechnique pbrImported)
    Assert.Equal(StaticCel, staticTechnique celImported)
    Assert.Equal(StaticWindowPbr, staticTechnique pbrFade)
    Assert.Equal(StaticWindowCel, staticTechnique celFade)
    Assert.False(isWindow StaticPbr)
    Assert.False(isWindow StaticCel)
    Assert.False(isWindow StaticDiagnostic)
    Assert.True(isWindow StaticWindowPbr)
    Assert.True(isWindow StaticWindowCel)
    Assert.Equal(ValueSome inside, windowInside pbrFade)
    Assert.Equal(ValueNone, windowInside pbrImported)
    Assert.Equal(actorDefault, { Lighting = Cel; Surface = Imported })
    Assert.Equal(ActorCel, technique Skinned actorDefault)
    Assert.Equal(StaticDiagnostic, emptyResolved.Technique)

[<Fact>]
let ``validation accepts the supported expression and rejects invalid nesting and directions`` () =
    Assert.Equal(Ok (), validateComposition pbrImported)
    Assert.Equal(Ok (), validateComposition pbrFade)
    Assert.Equal(Ok (), validateInside Vector3.UnitZ)

    let badInside =
        [ Vector3.Zero
          Vector3(Single.NaN, 0.0f, 0.0f)
          Vector3(Single.PositiveInfinity, 0.0f, 0.0f)
          Vector3(1e-7f, 0.0f, 0.0f) ]
    for direction in badInside do
        Assert.True(Result.isError (validateInside direction), sprintf "expected invalid inside %A" direction)
        Assert.True(Result.isError (validateComposition { Lighting = Pbr; Surface = WindowFade (Imported, direction) }))

    let nested = { Lighting = Pbr; Surface = WindowFade (WindowFade (Imported, inside), inside) }
    Assert.True(Result.isError (validateComposition nested))

[<Fact>]
let ``assignment validation rejects duplicate indices, bad overrides and indices below -1`` () =
    Assert.Equal(Ok (), validateAssignments emptyAssignments)
    Assert.Equal(Ok (), validateAssignments (setSlot -1 (assign "cel") emptyAssignments))

    let duplicate =
        { Whole = None
          Slots = [| { MaterialIndex = 2; Assignment = assign "pbr" }; { MaterialIndex = 2; Assignment = assign "cel" } |] }
    Assert.True(Result.isError (validateAssignments duplicate))

    let belowMinusOne = { Whole = None; Slots = [| { MaterialIndex = -2; Assignment = assign "pbr" } |] }
    Assert.True(Result.isError (validateAssignments belowMinusOne))

    let invalidOverride =
        { Whole = Some (withInside Vector3.Zero (assign "glass")); Slots = [||] }
    Assert.True(Result.isError (validateAssignments invalidOverride))

[<Fact>]
let ``assignments preserve omitted versus explicit values and sorting`` () =
    let assignments =
        emptyAssignments
        |> setSlot 5 (assign "pbr")
        |> setSlot 1 (assign "cel")
        |> setSlot 3 (assign "glass")
    Assert.Equal<int array>([| 1; 3; 5 |], assignments.Slots |> Array.map (fun s -> s.MaterialIndex))
    Assert.Equal(Ok (), validateAssignments assignments)

    let explicitParent =
        { emptyAssignments with Whole = Some (assign "cel") }
        |> setSlot 2 (assign "cel")
    Assert.Equal(1, explicitParent.Slots.Length)
    Assert.True(hasAssignments explicitParent)
    Assert.False(hasAssignments emptyAssignments)

    let withOverride = { emptyAssignments with Whole = Some (withInside inside (assign "glass")) }
    Assert.True(hasAssignments withOverride)
    Assert.Equal(Some inside, withOverride.Whole.Value.Overrides.Inside)

    let cleared = clearSlot 2 explicitParent
    Assert.Equal(0, cleared.Slots.Length)
    Assert.Equal(Some (assign "cel"), cleared.Whole)
    Assert.True((clearWhole explicitParent).Whole.IsNone)

[<Fact>]
let ``a slot keyed -1 matches only the unmaterialed primitive`` () =
    let assignments = setSlot -1 (assign "cel") emptyAssignments
    let slot = findSlot assignments -1
    match slot with
    | ValueSome slot -> Assert.Equal(Some "cel", slot.Assignment.Shader)
    | ValueNone -> Assert.Fail "expected the unmaterialed slot"
    Assert.True((findSlot assignments 0).IsNone)

[<Fact>]
let ``wrapping and removing a fade preserves the input and rejects a second fade`` () =
    let wrapped = tryWrapFade inside Imported
    match wrapped with
    | Error _ -> Assert.Fail "expected wrapping an imported leaf to succeed"
    | Ok wrapped ->
        Assert.Equal(WindowFade (Imported, inside), wrapped)
        Assert.Equal(Ok (), validateExpression wrapped)
        Assert.Equal(Imported, removeWrapper wrapped)
    let nested = tryWrapFade inside (WindowFade (Imported, inside))
    match nested with
    | Error reason -> Assert.Contains("at most one", reason)
    | Ok _ -> Assert.Fail "expected a second fade to be rejected"
    let invalid = tryWrapFade Vector3.Zero Imported
    match invalid with
    | Error _ -> ()
    | Ok _ -> Assert.Fail "expected an invalid inside direction to be rejected"
    Assert.Equal(WindowFade (Imported, -inside), flipExpression (WindowFade (Imported, inside)))
    Assert.Equal(canonicalInside, Vector3(0.0f, 0.0f, -1.0f))

[<Fact>]
let ``part validation rejects bad keys and duplicate keys and accepts distinct ranges`` () =
    let assignments = { emptyAssignments with Whole = Some (assign "glass") }
    Assert.Equal(Ok (), validatePartSurfaces [| part "door" 0 2 assignments; part "door" 2 2 assignments |])

    Assert.True(Result.isError (validatePartSurfaces [| part "" 0 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" -1 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 0 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" Int32.MaxValue 1 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 2 assignments; part "door" 0 2 assignments |]))

[<Fact>]
let ``part lookup upsert removal and rename move the exact key`` () =
    let a = part "a" 0 1 { emptyAssignments with Whole = Some (assign "cel") }
    let b = part "b" 0 1 { emptyAssignments with Whole = Some (assign "pbr") }
    let parts = [| a; b |]
    Assert.True((findPart parts "a" 0 1).IsSome)
    Assert.True((findPart parts "a" 1 1).IsNone)

    let replaced = upsertPart parts (part "a" 0 1 { emptyAssignments with Whole = Some (assign "glass") })
    Assert.Equal(2, replaced.Length)
    let replacedEntry = findPart replaced "a" 0 1
    match replacedEntry with
    | ValueSome entry -> Assert.Equal(Some "glass", entry.Assignments.Whole.Value.Shader)
    | ValueNone -> Assert.Fail "expected the replaced part"

    Assert.Equal(1, (removePart parts "a" 0 1).Length)
    Assert.Equal(2, (removePart parts "z" 0 1).Length)

    let renamed = renamePart parts "a" 0 1 "renamed"
    match renamed with
    | Error _ -> Assert.Fail "expected a non-colliding rename"
    | Ok renamed ->
        Assert.True((findPart renamed "a" 0 1).IsNone)
        let renamedEntry = findPart renamed "renamed" 0 1
        match renamedEntry with
        | ValueSome entry -> Assert.Equal(Some "cel", entry.Assignments.Whole.Value.Shader)
        | ValueNone -> Assert.Fail "expected the renamed part"
    let collision = renamePart parts "a" 0 1 "b"
    match collision with
    | Error reason -> Assert.Contains("already exists", reason)
    | Ok _ -> Assert.Fail "expected a rename collision to be rejected"

[<Fact>]
let ``texture lighting maps to distinct techniques and sampler counts`` () =
    let pbr : Composition = { Lighting = Pbr; Surface = Texture ("Meadow", 1.5f) }
    let cel : Composition = { Lighting = Cel; Surface = Texture ("Meadow", 1.5f) }
    Assert.Equal(StaticTexturePbr, staticTechnique pbr)
    Assert.Equal(StaticTextureCel, staticTechnique cel)
    Assert.False(isWindow StaticTexturePbr)
    Assert.False(isWindow StaticTextureCel)
    Assert.Equal(5u, SurfaceBinding.samplerCount StaticTexturePbr)
    Assert.Equal(3u, SurfaceBinding.samplerCount StaticTextureCel)
    Assert.Equal(Vector4(2.0f, 1.0f, 1.0f, 0.0f), SurfaceBinding.textureMode 2.0f true true false)
    Assert.Equal(Vector4(0.0f, 0.0f, 0.0f, 0.0f), SurfaceBinding.textureMode 0.0f false false false)

[<Fact>]
let ``texture shader sources preserve rendering conventions`` () =
    let read (relative: string) : string = File.ReadAllText(TestSupport.repoFixturePath relative)
    let material = read "shaders/common/texture-material.glsl"
    Assert.Contains("clamp(texture(uRoughnessMap, uv).r, 0.05, 1.0)", material)
    Assert.Contains("texture(uAlbedoMap, uv).rgb", material)
    Assert.Contains("sqrt(max(0.0, 1.0 - dot(xy, xy)))", material)
    let pbr = read "shaders/texture-pbr.frag"
    Assert.Contains("outColor = vec4(color, 1.0)", pbr)
    Assert.Contains("pow(color, vec3(1.0 / 2.2))", pbr)
    let cel = read "shaders/texture-cel.frag"
    Assert.DoesNotContain("textureRoughness", cel)
    Assert.DoesNotContain("textureMetallic", cel)
    let vert = read "shaders/texture.vert"
    Assert.Contains("aPosition.x * X + aPosition.z * Z", vert)
    Assert.Contains("aData0.x > 1e-6", vert)

// ── spec 128 declarations, implicit textures and scalar bindings ──

let private layeredTexture (resource: string) : LayeredTexture = { Resource = resource; TileMetres = 1.0f }

[<Fact>]
let ``effective declarations include implicit Blend names for textured channels`` () =
    let redTexture = layeredTexture "grass"
    let greenTexture = layeredTexture "moss"
    let layered =
        TestSupport.layeredSurface
            (ProjectBase redTexture)
            (Map.ofList [ Red, redTexture; Green, greenTexture ])
            [||] None None
    let declarations = effectiveDeclarations layered
    Assert.Equal(2, declarations.Length)
    let red = declarationFor layered Red |> Option.get
    Assert.Equal("Red", red.Name)
    Assert.Equal(Blend, red.Role)
    Assert.False(red.Explicit)
    let green = declarationFor layered Green |> Option.get
    Assert.Equal("Green", green.Name)
    Assert.Equal(Blend, green.Role)
    Assert.False(green.Explicit)
    Assert.True((declarationFor layered Blue).IsNone)
    Assert.True((roleFor layered Blue).IsNone)
    // An explicit declaration replaces the implicit texture declaration for its channel.
    let declared = { layered with Channels = [| { Channel = Red; Name = "Dirt"; Role = Blend } |] }
    let dirt = declarationFor declared Red |> Option.get
    Assert.Equal("Dirt", dirt.Name)
    Assert.True(dirt.Explicit)
    Assert.Equal(1, (effectiveDeclarations declared |> Array.filter (fun declaration -> declaration.Channel = Red)).Length)
    Assert.Equal(Ok (), validateLayeredSurface declared)

[<Fact>]
let ``declaration labels are trimmed unique case-insensitively and textures must be Blend`` () =
    let grass = layeredTexture "grass"
    let empty = TestSupport.noTextureLayered [||] None None
    match validateLayeredSurface empty with
    | Error reason -> Assert.Contains("at least one", reason)
    | Ok () -> Assert.Fail "a layered surface needs a texture or declaration"
    let valid = { empty with Channels = [| { Channel = Blue; Name = "Polish"; Role = Independent } |] }
    Assert.Equal(Ok (), validateLayeredSurface valid)
    let cases =
        [ "blank", { valid with Channels = [| { Channel = Blue; Name = "  "; Role = Independent } |] }
          "untrimmed", { valid with Channels = [| { Channel = Blue; Name = " Polish "; Role = Independent } |] }
          "duplicate-channel", { valid with Channels = [| { Channel = Blue; Name = "One"; Role = Independent }
                                                          { Channel = Blue; Name = "Two"; Role = Independent } |] } ]
    for (label, bad) in cases do
        Assert.True(validateLayeredSurface bad |> Result.isError, sprintf "%s declaration must be rejected" label)
    let duplicateNames =
        TestSupport.noTextureLayered
            [| { Channel = Red; Name = "Dirt"; Role = Blend }
               { Channel = Green; Name = "dirt"; Role = Blend } |]
            None None
    match validateLayeredSurface duplicateNames with
    | Error reason -> Assert.Contains("duplicated", reason)
    | Ok () -> Assert.Fail "case-insensitive duplicate labels must be rejected"
    let implicitCollision =
        TestSupport.layeredSurface
            ImportedBase
            (Map.ofList [ Red, grass ])
            [| { Channel = Green; Name = "red"; Role = Blend } |]
            None None
    match validateLayeredSurface implicitCollision with
    | Error reason -> Assert.Contains("duplicated", reason)
    | Ok () -> Assert.Fail "explicit labels must not collide with implicit texture names"
    let independentTexture =
        TestSupport.layeredSurface
            ImportedBase
            (Map.ofList [ Red, grass ])
            [| { Channel = Red; Name = "Dirt"; Role = Independent } |]
            None None
    match validateLayeredSurface independentTexture with
    | Error reason -> Assert.Contains("Blend", reason)
    | Ok () -> Assert.Fail "a textured channel must be Blend"
    let blankTexture =
        TestSupport.layeredSurface
            ImportedBase
            (Map.ofList [ Red, { Resource = " "; TileMetres = 1.0f } ])
            [||] None None
    match validateLayeredSurface blankTexture with
    | Error reason -> Assert.Contains("nonblank", reason)
    | Ok () -> Assert.Fail "an empty texture resource must be rejected"
    let badTile =
        TestSupport.layeredSurface
            ImportedBase
            (Map.ofList [ Red, { Resource = "grass"; TileMetres = 0.0f } ])
            [||] None None
    Assert.True(validateLayeredSurface badTile |> Result.isError)

[<Fact>]
let ``scalar bindings validate ranges channels endpoints and OriginalMaterial`` () =
    let polish = { Channel = Blue; Name = "Polish"; Role = Independent }
    let baseSurface = TestSupport.noTextureLayered [| polish |] None None
    let valid =
        { baseSurface with
            Roughness = Some (Painted (Blue, Explicit 0.8f, 0.2f))
            Metallic = Some (Painted (Blue, Explicit 0.0f, 1.0f)) }
    Assert.Equal(Ok (), validateLayeredSurface valid)
    let constantAndOriginal =
        { baseSurface with
            Roughness = Some (Constant 0.7f)
            Metallic = Some (Painted (Blue, OriginalMaterial, 0.2f)) }
    Assert.Equal(Ok (), validateLayeredSurface constantAndOriginal)
    // Multiple settings may read one channel with different endpoints.
    let twoSettings =
        { baseSurface with
            Roughness = Some (Painted (Blue, OriginalMaterial, 0.2f))
            Metallic = Some (Painted (Blue, Explicit 0.0f, 1.0f)) }
    Assert.Equal(Ok (), validateLayeredSurface twoSettings)
    let badRoughness =
        [ Constant 0.04f
          Constant 1.1f
          Constant System.Single.NaN
          Constant System.Single.PositiveInfinity
          Painted (Blue, Explicit 0.04f, 0.5f)
          Painted (Blue, Explicit 0.5f, 1.2f)
          Painted (Green, Explicit 0.5f, 0.5f) ]
    for binding in badRoughness do
        match validateLayeredSurface { baseSurface with Roughness = Some binding } with
        | Error reason ->
            Assert.Contains("roughness", reason)
            if binding = Painted (Green, Explicit 0.5f, 0.5f) then Assert.Contains("undeclared", reason)
        | Ok () -> Assert.Fail(sprintf "expected roughness binding %A to be rejected" binding)
    let badMetallic =
        [ Constant -0.1f
          Constant 1.1f
          Painted (Blue, Explicit -0.1f, 0.5f)
          Painted (Blue, OriginalMaterial, 1.5f)
          Painted (Red, OriginalMaterial, 0.5f) ]
    for binding in badMetallic do
        match validateLayeredSurface { baseSurface with Metallic = Some binding } with
        | Error reason -> Assert.Contains("metallic", reason)
        | Ok () -> Assert.Fail(sprintf "expected metallic binding %A to be rejected" binding)

[<Fact>]
let ``texture-only layered definitions keep implicit legacy Blend defaults`` () =
    let grass = layeredTexture "grass"
    let legacy = TestSupport.layeredSurface ImportedBase (Map.ofList [ Red, grass ]) [||] None None
    Assert.Equal(Ok (), validateLayeredSurface legacy)
    Assert.Equal(Some Blend, roleFor legacy Red)
    let declaration = (declarationFor legacy Red).Value
    Assert.Equal("Red", declaration.Name)
    Assert.False(declaration.Explicit)
    Assert.Equal(None, legacy.Roughness)
    Assert.Equal(None, legacy.Metallic)
    Assert.Equal(1, (effectiveDeclarations legacy).Length)
