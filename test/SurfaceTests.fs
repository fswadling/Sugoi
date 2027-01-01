module SurfaceTests

// Authored surface programs, reference-based assignments, validation and editing (spec 123/124,
// programs spec 132). Pure and device-free: these cover the model the resolver, projector and
// Inspector share.

open System
open System.IO
open System.Numerics
open Xunit
open SplatMap
open Surface

let private inside = Vector3(0.0f, -1.0f, 0.0f)
let private assign (name: string) = Surface.staticShaderOnly name
let private withInside (value: Vector3) (assignment: StaticAssignment) =
    { assignment with Overrides = { Inside = Some value } }
let private primary channel : PaintSource = { Map = Primary; Channel = channel }
let private layeredTexture (resource: string) : LayeredTexture = { Resource = resource; TileMetres = 1.0f }

let private part (name: string) (start: int) (count: int) (assignments: Assignments) : PartSurface =
    { Name = name; SubmeshIndex = start; SubmeshCount = count; Assignments = assignments }

[<Fact>]
let ``the four programs map to their techniques and window directives`` () =
    let textured =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ Red, layeredTexture "grass" ])
            [| TestSupport.declaration Red "Dirt" SplatMap.Blend |]
            None None
    Assert.Equal(StaticPbr, staticTechnique (Standard defaultGround))
    Assert.Equal(StaticLayeredPbr, staticTechnique (Standard textured))
    Assert.Equal(StaticWindowPbr, staticTechnique (Window inside))
    Assert.Equal(StaticLayeredPbr, staticTechnique (Grass (defaultGround, Grass.defaultEffect)))
    Assert.Equal(StaticPbr, programTechnique defaultStandard)
    Assert.Equal(StaticWindowPbr, programTechnique defaultWindow)
    Assert.Equal(StaticLayeredPbr, programTechnique defaultGrass)
    Assert.Equal(ActorCel, programTechnique defaultActor)
    Assert.False(isWindow StaticPbr)
    Assert.False(isWindow StaticDiagnostic)
    Assert.False(isWindow ActorCel)
    Assert.True(isWindow StaticWindowPbr)
    Assert.Equal(ValueSome inside, windowInside (Static (Window inside)))
    Assert.Equal(ValueNone, windowInside defaultStandard)
    Assert.Equal(ValueNone, windowInside defaultGrass)
    Assert.Equal(ValueNone, windowInside defaultActor)
    Assert.Equal(canonicalInside, Vector3(0.0f, 0.0f, -1.0f))
    Assert.Equal(StaticDiagnostic, emptyResolved.Technique)

[<Fact>]
let ``validation accepts the four programs and rejects invalid directions`` () =
    Assert.Equal(Ok (), validateProgram defaultStandard)
    Assert.Equal(Ok (), validateProgram defaultWindow)
    Assert.Equal(Ok (), validateProgram defaultGrass)
    Assert.Equal(Ok (), validateProgram defaultActor)
    Assert.Equal(Ok (), validateInside Vector3.UnitZ)
    let badInside =
        [ Vector3.Zero
          Vector3(Single.NaN, 0.0f, 0.0f)
          Vector3(Single.PositiveInfinity, 0.0f, 0.0f)
          Vector3(1e-7f, 0.0f, 0.0f) ]
    for direction in badInside do
        Assert.True(Result.isError (validateInside direction), sprintf "expected invalid inside %A" direction)
        Assert.True(Result.isError (validateProgram (Static (Window direction))))

[<Fact>]
let ``assignment validation rejects duplicate indices, bad overrides and indices below -1`` () =
    Assert.Equal(Ok (), validateAssignments emptyAssignments)
    Assert.Equal(Ok (), validateAssignments (setSlot -1 (assign "Standard") emptyAssignments))
    let duplicate =
        { Whole = None
          Slots = [| { MaterialIndex = 2; Assignment = assign "Standard" }; { MaterialIndex = 2; Assignment = assign "Grass" } |] }
    Assert.True(Result.isError (validateAssignments duplicate))
    let belowMinusOne = { Whole = None; Slots = [| { MaterialIndex = -2; Assignment = assign "Standard" } |] }
    Assert.True(Result.isError (validateAssignments belowMinusOne))
    let invalidOverride =
        { Whole = Some (withInside Vector3.Zero (assign "SchoolGlass")); Slots = [||] }
    Assert.True(Result.isError (validateAssignments invalidOverride))

[<Fact>]
let ``assignments preserve omitted versus explicit values and sorting`` () =
    let assignments =
        emptyAssignments
        |> setSlot 5 (assign "Standard")
        |> setSlot 1 (assign "Grass")
        |> setSlot 3 (assign "SchoolGlass")
    Assert.Equal<int array>([| 1; 3; 5 |], assignments.Slots |> Array.map (fun s -> s.MaterialIndex))
    Assert.Equal(Ok (), validateAssignments assignments)
    let explicitParent =
        { emptyAssignments with Whole = Some (assign "Grass") }
        |> setSlot 2 (assign "Grass")
    Assert.Equal(1, explicitParent.Slots.Length)
    Assert.True(hasAssignments explicitParent)
    Assert.False(hasAssignments emptyAssignments)
    // A parameter-only assignment still makes the scope authored and keeps the explicit override.
    let withOverride = { emptyAssignments with Whole = Some (withInside inside (assign "SchoolGlass")) }
    Assert.True(hasAssignments withOverride)
    Assert.Equal(Some inside, withOverride.Whole.Value.Overrides.Inside)
    Assert.True(hasStaticAssignment (withInside inside emptyStaticAssignment))
    Assert.False(hasStaticAssignment emptyStaticAssignment)
    let cleared = clearSlot 2 explicitParent
    Assert.Equal(0, cleared.Slots.Length)
    Assert.Equal(Some (assign "Grass"), cleared.Whole)
    Assert.True((clearWhole explicitParent).Whole.IsNone)

[<Fact>]
let ``a slot keyed -1 matches only the unmaterialed primitive`` () =
    let assignments = setSlot -1 (assign "Standard") emptyAssignments
    let slot = findSlot assignments -1
    match slot with
    | ValueSome slot -> Assert.Equal(Some (StaticShaderReference "Standard"), slot.Assignment.Shader)
    | ValueNone -> Assert.Fail "expected the unmaterialed slot"
    Assert.True((findSlot assignments 0).IsNone)

[<Fact>]
let ``flipping a window inside negates only window programs`` () =
    Assert.Equal(Static (Window -inside), flipWindowInside (Static (Window inside)))
    Assert.Equal(defaultStandard, flipWindowInside defaultStandard)
    Assert.Equal(defaultGrass, flipWindowInside defaultGrass)
    Assert.Equal(defaultActor, flipWindowInside defaultActor)
    let flipped = flipOverride (withInside inside (assign "SchoolGlass"))
    Assert.Equal(Some -inside, flipped.Overrides.Inside)
    Assert.Equal(assign "SchoolGlass", flipOverride (assign "SchoolGlass"))

[<Fact>]
let ``part validation rejects bad keys and duplicate keys and accepts distinct ranges`` () =
    let assignments = { emptyAssignments with Whole = Some (assign "SchoolGlass") }
    Assert.Equal(Ok (), validatePartSurfaces [| part "door" 0 2 assignments; part "door" 2 2 assignments |])
    Assert.True(Result.isError (validatePartSurfaces [| part "" 0 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" -1 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 0 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" Int32.MaxValue 1 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 2 assignments; part "door" 0 2 assignments |]))

[<Fact>]
let ``part lookup upsert removal and rename move the exact key`` () =
    let a = part "a" 0 1 { emptyAssignments with Whole = Some (assign "Grass") }
    let b = part "b" 0 1 { emptyAssignments with Whole = Some (assign "Standard") }
    let parts = [| a; b |]
    Assert.True((findPart parts "a" 0 1).IsSome)
    Assert.True((findPart parts "a" 1 1).IsNone)
    let replaced = upsertPart parts (part "a" 0 1 { emptyAssignments with Whole = Some (assign "SchoolGlass") })
    Assert.Equal(2, replaced.Length)
    let replacedEntry = findPart replaced "a" 0 1
    match replacedEntry with
    | ValueSome entry -> Assert.Equal(Some (StaticShaderReference "SchoolGlass"), entry.Assignments.Whole.Value.Shader)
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
        | ValueSome entry -> Assert.Equal(Some (StaticShaderReference "Grass"), entry.Assignments.Whole.Value.Shader)
        | ValueNone -> Assert.Fail "expected the renamed part"
    let collision = renamePart parts "a" 0 1 "b"
    match collision with
    | Error reason -> Assert.Contains("already exists", reason)
    | Ok _ -> Assert.Fail "expected a rename collision to be rejected"

[<Fact>]
let ``techniques map to sampler counts and diagnostic material`` () =
    Assert.Equal(4u, SurfaceBinding.samplerCount StaticPbr)
    Assert.Equal(4u, SurfaceBinding.samplerCount StaticWindowPbr)
    Assert.Equal(4u, SurfaceBinding.samplerCount StaticDiagnostic)
    Assert.Equal(5u, SurfaceBinding.samplerCount StaticTexturePbr)
    Assert.Equal(11u, SurfaceBinding.samplerCount StaticLayeredPbr)
    Assert.Equal(1u, SurfaceBinding.samplerCount ActorCel)
    Assert.Equal(1u, SurfaceBinding.samplerCount ActorOutline)
    Assert.Equal(Vector4(2.0f, 1.0f, 1.0f, 0.0f), SurfaceBinding.textureMode 2.0f true true false)
    Assert.Equal(Vector4(0.0f, 0.0f, 0.0f, 0.0f), SurfaceBinding.textureMode 0.0f false false false)
    let diagnostic = SurfaceBinding.diagnosticMaterial (TestSupport.opaqueMaterial ())
    Assert.Equal(diagnosticBaseColor, diagnostic.BaseColor)
    Assert.Equal(Gltf.Opaque, diagnostic.AlphaMode)
    Assert.False diagnostic.HasAlbedo
    Assert.False diagnostic.HasNormal
    Assert.False diagnostic.HasMetallicRoughness
    Assert.False diagnostic.HasEmissive

[<Fact>]
let ``retained shader sources preserve rendering conventions and removed cel sources are gone`` () =
    let read (relative: string) : string = File.ReadAllText(TestSupport.repoFixturePath relative)
    let material = read "shaders/common/texture-material.glsl"
    Assert.Contains("clamp(texture(uRoughnessMap, uv).r, 0.05, 1.0)", material)
    Assert.Contains("texture(uAlbedoMap, uv).rgb", material)
    Assert.Contains("sqrt(max(0.0, 1.0 - dot(xy, xy)))", material)
    let pbr = read "shaders/texture-pbr.frag"
    Assert.Contains("outColor = vec4(color, 1.0)", pbr)
    Assert.Contains("pow(color, vec3(1.0 / 2.2))", pbr)
    let vert = read "shaders/texture.vert"
    Assert.Contains("aPosition.x * X + aPosition.z * Z", vert)
    Assert.Contains("aData0.x > 1e-6", vert)
    // Static cel sources are removed; actor cel and outline remain.
    for removed in [ "shaders/static-cel.frag"; "shaders/texture-cel.frag"; "shaders/layered-cel.frag"; "shaders/window-cel.frag"; "shaders/grass-cel.frag" ] do
        Assert.False(TestSupport.repoFixtureExists removed, sprintf "%s must be removed" removed)
    Assert.True(TestSupport.repoFixtureExists "shaders/cel.frag")
    Assert.True(TestSupport.repoFixtureExists "shaders/outline.frag")
    // The paint sampler is a 2D array in both grass and the layered material helpers.
    Assert.Contains("sampler2DArray", read "shaders/grass.vert")
    Assert.Contains("sampler2DArray", read "shaders/common/layered-material.glsl")
    Assert.DoesNotContain("grassCelBand", read "shaders/common/grass.glsl")

// ── spec 132 ground channels, bindings and layered selection ──

[<Fact>]
let ``channel definitions report active names textures roles and sources`` () =
    let channels =
        TestSupport.channelsOf
            [| TestSupport.declaration Red "Dirt" SplatMap.Blend
               TestSupport.declaration Blue "Polish" SplatMap.Independent |]
            (Map.ofList [ Red, layeredTexture "grass" ])
    Assert.Equal(Some "Dirt", activeChannelName channels.Red)
    Assert.Equal(Some "Polish", activeChannelName channels.Blue)
    Assert.Equal(None, activeChannelName channels.Green)
    Assert.Equal(Some (layeredTexture "grass"), blendTexture channels.Red)
    Assert.Equal(None, blendTexture channels.Blue)
    Assert.Equal(Some ChannelRole.Blend, definitionRole channels.Red)
    Assert.Equal(Some ChannelRole.Independent, definitionRole channels.Blue)
    // Unused declares no paint role and leaves the map's retained role alone.
    Assert.Equal(None, definitionRole channels.Green)
    Assert.Equal(4, channelDefinitions channels |> List.length)
    let updated = withChannelDefinition channels Alpha (Blend ("Wear", None))
    Assert.Equal(Some "Wear", activeChannelName updated.Alpha)
    Assert.Equal(None, blendTexture updated.Alpha)
    Assert.Equal(Some "Polish", activeChannelName channels.Blue)
    // A Blend declaration without a texture keeps its active name and declares no texture.
    let untextured = { defaultGround with Channels = { allUnusedChannels with Red = Blend ("Dirt", None) } }
    Assert.Equal(Some ChannelRole.Blend, sourceRole untextured { Map = Primary; Channel = Red })
    Assert.Equal(None, sourceRole untextured { Map = Primary; Channel = Green })
    // An undeclared extra map and an absent lane resolve to no role.
    let id = Guid.NewGuid()
    let extra = { SplatMap.Id = id; Name = "Height"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let withExtra = { defaultGround with ExtraMaps = [| extra |] }
    Assert.Equal(Some ChannelRole.Independent, sourceRole withExtra { Map = Extra id; Channel = Red })
    Assert.Equal(None, sourceRole withExtra { Map = Extra id; Channel = Green })
    Assert.Equal(None, sourceRole withExtra { Map = Extra (Guid.NewGuid()); Channel = Red })

[<Fact>]
let ``ground textures include the project base and blend channel textures only`` () =
    let grass = layeredTexture "grass"
    let moss = layeredTexture "moss"
    let ground =
        TestSupport.layeredSurface
            (ProjectBase (layeredTexture "meadow"))
            (Map.ofList [ Red, grass; Blue, moss ])
            [| TestSupport.declaration Red "Dirt" SplatMap.Blend
               TestSupport.declaration Blue "Polish" SplatMap.Independent |]
            None None
    Assert.Equal<LayeredTexture list>([ layeredTexture "meadow"; grass ], groundTextures ground)
    Assert.Equal<LayeredTexture list>([ layeredTexture "meadow"; grass ], programTextures (Static (Standard ground)))
    Assert.Equal<LayeredTexture list>([], programTextures defaultWindow)
    Assert.Equal<LayeredTexture list>([], programTextures defaultActor)
    // A texture on an Independent channel cannot exist in the model: only Blend carries one.
    Assert.Equal(None, blendTexture ground.Channels.Blue)

[<Fact>]
let ``groundIsLayered is driven only by Blend textures and material bindings`` () =
    Assert.False(groundIsLayered defaultGround)
    let independent = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" SplatMap.Independent |] None None
    Assert.False(groundIsLayered independent)
    let blendNoTexture = { defaultGround with Channels = { allUnusedChannels with Red = Blend ("Dirt", None) } }
    Assert.False(groundIsLayered blendNoTexture)
    let blendTextured =
        TestSupport.layeredSurface
            ImportedBase
            (Map.ofList [ Red, layeredTexture "grass" ])
            [| TestSupport.declaration Red "Dirt" SplatMap.Blend |]
            None None
    Assert.True(groundIsLayered blendTextured)
    let constantBinding = { defaultGround with Roughness = Some (ConstantValue 0.2f) }
    Assert.True(groundIsLayered constantBinding)
    let paintedBinding = { independent with Metallic = Some (PaintedValue (primary Blue, OriginalMaterial, 0.2f)) }
    Assert.True(groundIsLayered paintedBinding)
    Assert.False(groundIsLayered (TestSupport.layeredSurface (ProjectBase (layeredTexture "meadow")) Map.empty [||] None None))

[<Fact>]
let ``scalar bindings validate ranges channels endpoints and OriginalMaterial`` () =
    let baseGround =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" SplatMap.Independent
               TestSupport.declaration Red "Dirt" SplatMap.Blend |]
            None None
    let valid =
        { baseGround with
            Roughness = Some (PaintedValue (primary Blue, Explicit 0.8f, 0.2f))
            Metallic = Some (PaintedValue (primary Red, Explicit 0.0f, 1.0f)) }
    Assert.Equal(Ok (), validateGround valid)
    let constantAndOriginal =
        { baseGround with
            Roughness = Some (ConstantValue 0.7f)
            Metallic = Some (PaintedValue (primary Blue, OriginalMaterial, 0.2f)) }
    Assert.Equal(Ok (), validateGround constantAndOriginal)
    let badRoughness =
        [ ConstantValue 0.04f
          ConstantValue 1.1f
          ConstantValue Single.NaN
          ConstantValue Single.PositiveInfinity
          PaintedValue (primary Blue, Explicit 0.04f, 0.5f)
          PaintedValue (primary Blue, Explicit 0.5f, 1.2f)
          PaintedValue (primary Green, Explicit 0.5f, 0.5f) ]
    for binding in badRoughness do
        match validateGround { baseGround with Roughness = Some binding } with
        | Error reason ->
            Assert.Contains("roughness", reason)
            if binding = PaintedValue (primary Green, Explicit 0.5f, 0.5f) then Assert.Contains("undeclared", reason)
        | Ok () -> Assert.Fail(sprintf "expected roughness binding %A to be rejected" binding)
    let badMetallic =
        [ ConstantValue -0.1f
          ConstantValue 1.1f
          PaintedValue (primary Blue, Explicit -0.1f, 0.5f)
          PaintedValue (primary Blue, OriginalMaterial, 1.5f)
          PaintedValue (primary Green, OriginalMaterial, 0.5f) ]
    for binding in badMetallic do
        match validateGround { baseGround with Metallic = Some binding } with
        | Error reason ->
            Assert.Contains("metallic", reason)
            if binding = PaintedValue (primary Green, OriginalMaterial, 0.5f) then Assert.Contains("undeclared", reason)
        | Ok () -> Assert.Fail(sprintf "expected metallic binding %A to be rejected" binding)
