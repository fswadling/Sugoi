module ShaderLibraryTests

open System
open System.Numerics
open Xunit
open SplatMap
open Surface
open ShaderLibrary

let private inside = Vector3(0.0f, -1.0f, 0.0f)

let private windowDefinition (name: string) (direction: Vector3) : ShaderDefinition =
    { Name = name; Program = Surface.Static (Surface.Window direction) }

let private standardDefinition (name: string) : ShaderDefinition =
    { Name = name; Program = Surface.defaultStandard }

let private actorDefinition (name: string) : ShaderDefinition =
    { Name = name; Program = Surface.defaultActor }

let private library () =
    [ standardDefinition "Standard"
      actorDefinition "Anime"
      windowDefinition "SchoolGlass" inside
      windowDefinition "SchoolGlass2" inside ]
    |> ShaderLibrary.ofList
    |> function
        | Ok library -> library
        | Error reason -> failwith reason

let private assign (name: string) = Surface.staticShaderOnly name
let private withInside (value: Vector3) (assignment: StaticAssignment) =
    { assignment with Overrides = { Inside = Some value } }

let private fromOk = function
    | Ok value -> value
    | Error reason -> failwith reason

[<Fact>]
let ``library validates names, duplicates, programs and emptiness`` () =
    Assert.Equal(0, Map.count ShaderLibrary.empty)
    Assert.True(Result.isError (ShaderLibrary.ofList [ standardDefinition " " ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ standardDefinition "A " ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ standardDefinition "A"; actorDefinition "A" ]))
    // A Window program validates its inside direction.
    Assert.True(Result.isError (ShaderLibrary.ofList [ windowDefinition "Bad" Vector3.Zero ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ windowDefinition "Bad" (Vector3(Single.NaN, 0.0f, 0.0f)) ]))
    Assert.Equal(Ok ShaderLibrary.empty, ShaderLibrary.ofList [])

[<Fact>]
let ``shader definition names reject characters that cannot round-trip through manifest S-syntax`` () =
    let lib = library ()
    for bad in [ "Cloud \"Bright\""; "Two\nLines"; "Tab\tName"; "Bell\a"; "#1"; ";Glass"; "#ff"; "Glass##Day"; "Red###Glass"; "##"; ""; "   " ] do
        Assert.True(Result.isError (ShaderLibrary.tryCreate bad Surface.defaultStandard lib), sprintf "create accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryDuplicate "Standard" bad lib), sprintf "duplicate accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryRename "Standard" bad lib), sprintf "rename accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.ofList [ standardDefinition bad ]), sprintf "ofList accepted %A" bad)
    // Untrimmed authored names cannot decode identically, so the definition list refuses them.
    Assert.True(Result.isError (ShaderLibrary.ofList [ standardDefinition "  padded" ]))
    for good in [ "A B"; "A[B]"; "A;B"; "A\\B"; "#Glass"; "Glass #1"; "Glass;Edge"; "1.5" ] do
        match ShaderLibrary.tryRename "Standard" good lib with
        | Error reason -> Assert.Fail(sprintf "rename to %A failed: %s" good reason)
        | Ok renamed -> Assert.True((ShaderLibrary.tryFind good renamed).IsSome, sprintf "renamed to %A" good)

[<Fact>]
let ``add edit duplicate rename and remove preserve independent definitions`` () =
    let lib = library ()
    let fadePbr = Surface.Static (Surface.Window inside)
    match ShaderLibrary.tryCreate "Copy" fadePbr lib with
    | Error _ -> Assert.Fail "expected create"
    | Ok added -> Assert.True((tryFind "Copy" added).IsSome)
    Assert.True(Result.isError (ShaderLibrary.tryCreate "Standard" fadePbr lib))
    Assert.True(Result.isError (ShaderLibrary.tryCreate "  " fadePbr lib))
    Assert.True(Result.isError (ShaderLibrary.tryEdit "Missing" fadePbr lib))
    let projectGround =
        TestSupport.layeredSurface
            (Surface.ProjectBase { Resource = "meadow"; TileMetres = 2.0f })
            Map.empty
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
            None None
    match ShaderLibrary.tryEdit "Standard" (TestSupport.standardProgram projectGround) lib with
    | Error _ -> Assert.Fail "expected a program-preserving edit"
    | Ok edited ->
        Assert.Equal(Some (TestSupport.standardProgram projectGround), tryFind "Standard" edited |> Option.map (fun d -> d.Program))
        Assert.Equal(Some fadePbr, tryFind "SchoolGlass" edited |> Option.map (fun d -> d.Program))
    match ShaderLibrary.tryDuplicate "SchoolGlass" "ClassroomGlass" lib with
    | Error _ -> Assert.Fail "expected duplicate"
    | Ok duplicated ->
        Assert.Equal(Some fadePbr, tryFind "ClassroomGlass" duplicated |> Option.map (fun d -> d.Program))
    Assert.True(Result.isError (ShaderLibrary.tryDuplicate "SchoolGlass" "Standard" lib))
    match ShaderLibrary.tryRename "SchoolGlass" "SchoolGlass3" lib with
    | Error _ -> Assert.Fail "expected rename"
    | Ok renamed ->
        Assert.True((tryFind "SchoolGlass" renamed).IsNone)
        Assert.True((tryFind "SchoolGlass3" renamed).IsSome)
    match ShaderLibrary.tryRemove "SchoolGlass" lib with
    | Error _ -> Assert.Fail "expected remove"
    | Ok removed -> Assert.True((tryFind "SchoolGlass" removed).IsNone)

[<Fact>]
let ``a program-preserving edit refuses a program change and names the definition`` () =
    let lib = library ()
    match ShaderLibrary.tryEdit "Standard" (Surface.Static (Surface.Window inside)) lib with
    | Ok _ -> Assert.Fail "a Standard definition must not change into a Window"
    | Error reason ->
        Assert.Contains("Standard", reason)
        Assert.Contains("cannot change program", reason)
    match ShaderLibrary.tryEdit "SchoolGlass" (TestSupport.grassProgram Surface.defaultGround Grass.defaultEffect) lib with
    | Ok _ -> Assert.Fail "a Window definition must not change into a Grass program"
    | Error reason -> Assert.Contains("cannot change program", reason)
    match ShaderLibrary.tryEdit "Anime" Surface.defaultStandard lib with
    | Ok _ -> Assert.Fail "an actor definition must not change into a static program"
    | Error reason -> Assert.Contains("Anime", reason)
    // Editing a definition to an equal program is a value no-op.
    match ShaderLibrary.tryEdit "Standard" Surface.defaultStandard lib with
    | Ok same -> Assert.Equal<ShaderLibrary>(lib, same)
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``four programs validate their own settings`` () =
    Assert.Equal(Ok (), Surface.validateProgram Surface.defaultStandard)
    Assert.Equal(Ok (), Surface.validateProgram Surface.defaultWindow)
    Assert.Equal(Ok (), Surface.validateProgram Surface.defaultGrass)
    Assert.Equal(Ok (), Surface.validateProgram Surface.defaultActor)
    Assert.True(Result.isError (Surface.validateProgram (Surface.Static (Surface.Window Vector3.Zero))))
    Assert.True(Result.isError (Surface.validateProgram (Surface.Static (Surface.Window (Vector3(Single.PositiveInfinity, 0.0f, 0.0f))))))
    let badGrassEffect = { Grass.defaultEffect with Density = ConstantValue -5.0f }
    match Surface.validateProgram (TestSupport.grassProgram Surface.defaultGround badGrassEffect) with
    | Error reason ->
        Assert.Contains("grass", reason)
        Assert.Contains("density", reason)
    | Ok () -> Assert.Fail "an out-of-range grass binding must fail program validation"
    let badGround = { Surface.defaultGround with Roughness = Some (ConstantValue 0.01f) }
    match Surface.validateProgram (TestSupport.standardProgram badGround) with
    | Error reason -> Assert.Contains("roughness", reason)
    | Ok () -> Assert.Fail "an out-of-range roughness must fail ground validation"
    // AnimeActor carries no settings: its only shape is the nullary case.
    let definition = { Name = "Actor"; Program = Surface.defaultActor }
    Assert.Equal(Ok (), ShaderLibrary.validateDefinition definition)

[<Fact>]
let ``ground channel definitions accept active names and reject blank duplicate and invalid layouts`` () =
    let valid =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            None None
    Assert.Equal(Ok (), Surface.validateGround valid)
    let withDeclaration declarations =
        { valid with Channels = TestSupport.channelsOf declarations Map.empty }
    let bad =
        [ "blank", withDeclaration [| TestSupport.declaration SplatMap.Blue "  " SplatMap.Independent |]
          "untrimmed", withDeclaration [| TestSupport.declaration SplatMap.Blue " Polish " SplatMap.Independent |]
          "duplicate", withDeclaration [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
                                          TestSupport.declaration SplatMap.Green "dirt" SplatMap.Blend |] ]
    for (label, ground) in bad do
        Assert.True(Result.isError (Surface.validateGround ground), sprintf "%s channel definition must be rejected" label)
    let duplicate =
        match Surface.validateGround (withDeclaration [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
                                                          TestSupport.declaration SplatMap.Green "dirt" SplatMap.Blend |]) with
        | Error reason -> reason
        | Ok () -> failwith "expected a duplicate channel name error"
    Assert.Contains("duplicated", duplicate)
    // A project base texture validates its resource name and tile size.
    let badTile = TestSupport.layeredSurface (Surface.ProjectBase { Resource = "grass"; TileMetres = 0.0f }) Map.empty [||] None None
    Assert.True(Result.isError (Surface.validateGround badTile))
    let badResource = TestSupport.layeredSurface (Surface.ProjectBase { Resource = " "; TileMetres = 1.0f }) Map.empty [||] None None
    Assert.True(Result.isError (Surface.validateGround badResource))

[<Fact>]
let ``extra maps require canonical ids unique names and independent-only lanes`` () =
    let id = System.Guid.NewGuid()
    let extra =
        { SplatMap.Id = id
          Name = "Height"
          Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let valid = { Surface.defaultGround with ExtraMaps = [| extra |] }
    Assert.Equal(Ok (), Surface.validateGround valid)
    let bad =
        [ "empty id", { extra with Id = System.Guid.Empty }
          "blank name", { extra with Name = " " }
          "duplicate name", { extra with Name = "Ground" }
          "duplicate channel name", { extra with Channels = { Red = Some "Density"; Green = Some "density"; Blue = None; Alpha = None } }
          "blank channel", { extra with Channels = { Red = Some " "; Green = None; Blue = None; Alpha = None } } ]
    for (label, map) in bad do
        Assert.True(Result.isError (Surface.validateGround { Surface.defaultGround with ExtraMaps = [| map |] }), sprintf "%s must be rejected" label)
    let duplicateId = [| extra; { extra with Name = "Other" } |]
    Assert.True(Result.isError (Surface.validateGround { Surface.defaultGround with ExtraMaps = duplicateId }))
    let duplicateName = [| extra; { extra with Id = System.Guid.NewGuid() } |]
    Assert.True(Result.isError (Surface.validateGround { Surface.defaultGround with ExtraMaps = duplicateName }))

[<Fact>]
let ``qualified scalar bindings validate ranges sources and endpoints`` () =
    let id = System.Guid.NewGuid()
    let extra =
        { SplatMap.Id = id
          Name = "Height"
          Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let baseGround =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
               TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
            None None
    let ground = { baseGround with ExtraMaps = [| extra |] }
    let primary channel = { Map = Primary; Channel = channel }
    let valid =
        { ground with
            Roughness = Some (PaintedValue (primary Blue, Explicit 0.8f, 0.2f))
            Metallic = Some (PaintedValue (primary Red, Explicit 0.0f, 1.0f)) }
    Assert.Equal(Ok (), Surface.validateGround valid)
    let constantAndOriginal =
        { ground with
            Roughness = Some (ConstantValue 0.7f)
            Metallic = Some (PaintedValue (primary Blue, OriginalMaterial, 0.2f)) }
    Assert.Equal(Ok (), Surface.validateGround constantAndOriginal)
    let extraBinding =
        { ground with Roughness = Some (PaintedValue ({ Map = Extra id; Channel = Red }, Explicit 0.2f, 0.9f)) }
    Assert.Equal(Ok (), Surface.validateGround extraBinding)
    // Multiple settings may read one channel with different endpoints.
    let twoSettings =
        { ground with
            Roughness = Some (PaintedValue (primary Blue, OriginalMaterial, 0.2f))
            Metallic = Some (PaintedValue (primary Blue, Explicit 0.0f, 1.0f)) }
    Assert.Equal(Ok (), Surface.validateGround twoSettings)
    let badRoughness =
        [ ConstantValue 0.04f
          ConstantValue 1.1f
          ConstantValue System.Single.NaN
          ConstantValue System.Single.PositiveInfinity
          PaintedValue (primary Blue, Explicit 0.04f, 0.5f)
          PaintedValue (primary Blue, Explicit 0.5f, 1.2f)
          PaintedValue (primary Green, Explicit 0.5f, 0.5f)
          PaintedValue (primary Alpha, Explicit 0.5f, 0.5f)
          PaintedValue ({ Map = Extra (System.Guid.NewGuid()); Channel = Red }, Explicit 0.5f, 0.5f)
          PaintedValue ({ Map = Extra id; Channel = Green }, Explicit 0.5f, 0.5f) ]
    for binding in badRoughness do
        match Surface.validateGround { ground with Roughness = Some binding } with
        | Error reason ->
            Assert.Contains("roughness", reason)
            if binding = PaintedValue (primary Green, Explicit 0.5f, 0.5f)
               || binding = PaintedValue (primary Alpha, Explicit 0.5f, 0.5f) then Assert.Contains("undeclared", reason)
        | Ok () -> Assert.Fail(sprintf "expected roughness binding %A to be rejected" binding)
    let badMetallic =
        [ ConstantValue -0.1f
          ConstantValue 1.1f
          PaintedValue (primary Blue, Explicit -0.1f, 0.5f)
          PaintedValue (primary Blue, OriginalMaterial, 1.5f)
          PaintedValue (primary Green, OriginalMaterial, 0.5f) ]
    for binding in badMetallic do
        match Surface.validateGround { ground with Metallic = Some binding } with
        | Error reason -> Assert.Contains("metallic", reason)
        | Ok () -> Assert.Fail(sprintf "expected metallic binding %A to be rejected" binding)

[<Fact>]
let ``technique mapping covers programs grounds and alpha eligibility`` () =
    let layeredGround = TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] (Some (ConstantValue 0.4f)) None
    let texturedGround =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, { Resource = "grass"; TileMetres = 1.0f } ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
            None None
    let projectGround =
        TestSupport.layeredSurface
            (Surface.ProjectBase { Resource = "meadow"; TileMetres = 1.5f })
            Map.empty
            [||] None None
    Assert.Equal(StaticPbr, staticTechnique (Surface.Standard Surface.defaultGround))
    Assert.Equal(StaticPbr, staticTechnique (Surface.Standard Surface.defaultGround))
    Assert.Equal(StaticLayeredPbr, staticTechnique (Surface.Standard layeredGround))
    Assert.Equal(StaticLayeredPbr, staticTechnique (Surface.Standard texturedGround))
    Assert.Equal(StaticTexturePbr, staticTechnique (Surface.Standard projectGround))
    Assert.Equal(StaticWindowPbr, staticTechnique (Surface.Window inside))
    Assert.Equal(StaticLayeredPbr, staticTechnique (Surface.Grass (Surface.defaultGround, Grass.defaultEffect)))
    Assert.Equal(ActorCel, programTechnique Surface.defaultActor)
    Assert.False(isWindow StaticPbr)
    Assert.False(isWindow StaticDiagnostic)
    Assert.True(isWindow StaticWindowPbr)
    Assert.Equal(ValueSome inside, windowInside (Surface.Static (Surface.Window inside)))
    Assert.Equal(ValueNone, windowInside Surface.defaultStandard)
    Assert.Equal(StaticDiagnostic, emptyResolved.Technique)
    // Opaque-only programs.
    Assert.False(requiresOpaqueGeometry Surface.defaultStandard)
    Assert.False(requiresOpaqueGeometry (Surface.Static (Surface.Window inside)))
    Assert.True(requiresOpaqueGeometry (TestSupport.standardProgram projectGround))
    Assert.True(requiresOpaqueGeometry (TestSupport.standardProgram layeredGround))
    Assert.True(requiresOpaqueGeometry (TestSupport.grassProgram Surface.defaultGround Grass.defaultEffect))
    Assert.False(requiresOpaqueGeometry Surface.defaultActor)
    // A constant binding selects the layered path on an unused-channel ground.
    let constantLayered = { Surface.defaultGround with Roughness = Some (ConstantValue 0.2f) }
    Assert.True(SurfaceResolver.hasActiveParameterBinding constantLayered)
    Assert.Equal(StaticLayeredPbr, staticTechnique (Surface.Standard constantLayered))
    Assert.False(SurfaceResolver.hasActiveParameterBinding Surface.defaultGround)
    // Target paint never selects the technique and a plain ground consumes no map.
    Assert.Equal<Set<PaintMapId>>(Set.empty, Surface.consumedMaps (TestSupport.standardProgram Surface.defaultGround) |> Set.ofList)
    Assert.Equal<PaintMapId list>([ Primary ], Surface.consumedMaps (TestSupport.standardProgram layeredGround))
    let extraId = System.Guid.NewGuid()
    let extra = { SplatMap.Id = extraId; Name = "Height"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let extraPainted =
        { Surface.defaultGround with
            ExtraMaps = [| extra |]
            Roughness = Some (PaintedValue ({ Map = Extra extraId; Channel = Red }, Explicit 0.2f, 0.9f)) }
    Assert.Equal<PaintMapId list>([ Primary; Extra extraId ], Surface.consumedMaps (TestSupport.standardProgram extraPainted))
    // An unconsumed extra map on a plain ground is not consumed.
    let plainExtra = { Surface.defaultGround with ExtraMaps = [| extra |] }
    Assert.Equal<Set<PaintMapId>>(Set.empty, Surface.consumedMaps (TestSupport.standardProgram plainExtra) |> Set.ofList)
    // Disabled grass does not consume its grass binding maps.
    let grassExtra =
        { Surface.defaultGround with
            ExtraMaps = [| extra |]
            Channels = { Surface.allUnusedChannels with Red = Surface.Independent "Density" } }
    let disabledEffect = { Grass.defaultEffect with Enabled = false; Density = PaintedValue ({ Map = Extra extraId; Channel = Red }, 0.0f, 400.0f) }
    let enabledEffect = { Grass.defaultEffect with Density = PaintedValue ({ Map = Extra extraId; Channel = Red }, 0.0f, 400.0f) }
    Assert.Equal<PaintMapId list>([ Primary ], Surface.consumedMaps (Surface.Static (Surface.Grass (grassExtra, disabledEffect))))
    Assert.Equal<PaintMapId list>([ Primary; Extra extraId ], Surface.consumedMaps (Surface.Static (Surface.Grass (grassExtra, enabledEffect))))
    // A disabled grass-only extra map is not consumed, and the effect still validates against the declared channel.
    Assert.Equal(Ok (), Grass.validateEffect (Surface.sourceRole grassExtra) disabledEffect)

[<Fact>]
let ``standard to grass conversion keeps identity ground channels bindings and paint`` () =
    let id = System.Guid.NewGuid()
    let extra = { SplatMap.Id = id; Name = "Height"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let ground =
        { Base = Surface.ProjectBase { Resource = "meadow"; TileMetres = 2.0f }
          PrimaryName = "Lawn"
          ExtraMaps = [| extra |]
          Channels = TestSupport.channelsOf
                        [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
                           TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
                        (Map.ofList [ SplatMap.Red, { Resource = "grass"; TileMetres = 1.0f } ])
          Roughness = Some (PaintedValue ({ Map = Primary; Channel = Blue }, OriginalMaterial, 0.2f))
          Metallic = Some (ConstantValue 0.5f) }
    let lib = ShaderLibrary.tryCreate "Lawn" (TestSupport.standardProgram ground) ShaderLibrary.empty |> fromOk
    let converted = ShaderLibrary.convertToGrass "Lawn" lib |> fromOk
    let definition = (tryFind "Lawn" converted).Value
    Assert.Equal("Lawn", definition.Name)
    Assert.Equal(Surface.Static (Surface.Grass (ground, Grass.defaultEffect)), definition.Program)
    let removed = ShaderLibrary.convertToStandard "Lawn" converted |> fromOk
    Assert.Equal(Surface.Static (Surface.Standard ground), (tryFind "Lawn" removed).Value.Program)
    // Enabled = false is not a conversion, and conversion is refused in the wrong direction.
    Assert.True(Result.isError (ShaderLibrary.convertToStandard "Lawn" lib))
    Assert.True(Result.isError (ShaderLibrary.convertToGrass "Lawn" converted))
    let grassLibrary = converted
    Assert.True(Result.isError (ShaderLibrary.convertToGrass "Standard" lib))
    Assert.True(Result.isError (ShaderLibrary.convertToStandard "Standard" lib))
    // Disabling keeps the grass settings; removing discards only the grass effect.
    let disabled =
        converted
        |> ShaderLibrary.tryEditGrass "Lawn" ground { Grass.defaultEffect with Enabled = false; Density = ConstantValue 50.0f }
        |> fromOk
    match (tryFind "Lawn" disabled).Value.Program with
    | Surface.Static (Surface.Grass (keptGround, effect)) ->
        Assert.Equal(ground, keptGround)
        Assert.False effect.Enabled
        Assert.Equal(50.0f, effect.Density |> Grass.zeroBindingValue)
    | _ -> Assert.Fail "expected a disabled grass program"
    Assert.Equal(Surface.Static (Surface.Standard ground), (tryFind "Lawn" (ShaderLibrary.convertToStandard "Lawn" disabled |> fromOk)).Value.Program)
    // A missing definition is refused by both conversions.
    Assert.True(Result.isError (ShaderLibrary.convertToGrass "Missing" lib))
    Assert.True(Result.isError (ShaderLibrary.convertToStandard "Missing" lib))
    ignore grassLibrary

[<Fact>]
let ``actor references resolve only anime actor definitions with family diagnostics`` () =
    let lib = library ()
    let ref name = Some (Surface.ActorShaderReference name)
    Assert.Equal(Ok "Anime", ShaderLibrary.resolveActor lib (ref "Anime") |> Result.map (fun d -> d.Name))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib None))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (ref "  ")))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (ref "Missing")))
    match ShaderLibrary.resolveActor lib (ref "Standard") with
    | Error reason ->
        Assert.Contains("Standard", reason)
        Assert.Contains("AnimeActor", reason)
    | Ok _ -> Assert.Fail "a static definition must not resolve for an actor"
    match ShaderLibrary.resolveActor lib (ref "SchoolGlass") with
    | Error reason -> Assert.Contains("SchoolGlass", reason)
    | Ok _ -> Assert.Fail "a window definition must not resolve for an actor"
    Assert.Equal(Ok (), ShaderLibrary.validateDefaultActorShader lib None)
    Assert.Equal(Ok (), ShaderLibrary.validateDefaultActorShader lib (ref " Anime "))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (ref "Missing")))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (ref "Standard")))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (ref "SchoolGlass")))

[<Fact>]
let ``static references never resolve an actor definition`` () =
    let lib = library ()
    // The library resolution itself is by name; the static family check rejects an actor definition
    // at the project/target boundary naming the offending definition.
    Assert.True(Result.isOk (ShaderLibrary.resolveChain lib [ Some (assign "Anime") ]))
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "a"; AssetId = "room"; Placement = Entity.transformIdentity
          Settings = { Entity.defaultLayerSettings with Shader = assign "Anime" }
          Link = Entity.Linked; Parts = [||]; PartMotions = Map.empty }
    let zone : ScenarioZone.ScenarioZone =
        { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Fin }
    let registry = ScenarioRegistry.setContents "Intro" (Some contents) (ScenarioRegistry.create ())
    match Project.validateProject lib None registry with
    | Error reason ->
        Assert.Contains("Anime", reason)
        Assert.Contains("cannot be assigned to static targets", reason)
    | Ok () -> Assert.Fail "expected an actor definition to be rejected as a static assignment"
    match ShaderLibrary.resolveActor lib (Some (Surface.ActorShaderReference "Standard")) with
    | Error reason -> Assert.Contains("not compatible", reason)
    | Ok _ -> Assert.Fail "expected a family mismatch error"

[<Fact>]
let ``reference rewriting updates whole slots and part surfaces atomically`` () =
    let assignments =
        { Whole = Some (assign "Old")
          Slots = [| { MaterialIndex = 1; Assignment = withInside inside (assign "Old") }
                     { MaterialIndex = 2; Assignment = assign "Other" } |] }
    let rewritten = ShaderLibrary.rewriteAssignments "Old" "New" assignments
    Assert.Equal(Some (StaticShaderReference "New"), rewritten.Whole.Value.Shader)
    Assert.Equal(Some (StaticShaderReference "New"), rewritten.Slots.[0].Assignment.Shader)
    Assert.Equal(Some (StaticShaderReference "Other"), rewritten.Slots.[1].Assignment.Shader)
    let parts = [| { Name = "p"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = assignments } |]
    let rewrittenParts = ShaderLibrary.rewritePartSurfaces "Old" "New" parts
    Assert.Equal(Some (StaticShaderReference "New"), rewrittenParts.[0].Assignments.Whole.Value.Shader)
    Assert.Equal(Some (ActorShaderReference "New"), ShaderLibrary.rewriteActorReference "Old" "New" (Some (ActorShaderReference "Old")))

[<Fact>]
let ``parameter precedence follows the nearest override up to an explicit selection`` () =
    let lib = library ()
    let layer = assign "SchoolGlass" |> withInside (Vector3(1.0f, 0.0f, 0.0f))
    let partInheriting = Some (withInside (Vector3(0.0f, 1.0f, 0.0f)) Surface.emptyStaticAssignment)
    let slotOverride = Some (withInside (Vector3(0.0f, 0.0f, 1.0f)) Surface.emptyStaticAssignment)
    match ShaderLibrary.resolveSlot lib layer partInheriting slotOverride with
    | Error reason -> Assert.Fail reason
    | Ok resolved ->
        Assert.Equal("SchoolGlass", resolved.Definition.Name)
        Assert.Equal(ValueSome (Vector3(0.0f, 0.0f, 1.0f)), windowInside resolved.Effective)
    // part override is used when the slot only inherits
    match ShaderLibrary.resolveSlot lib layer partInheriting None with
    | Error reason -> Assert.Fail reason
    | Ok resolved -> Assert.Equal(ValueSome (Vector3(0.0f, 1.0f, 0.0f)), windowInside resolved.Effective)
    // layer override is used when neither slot nor part overrides
    match ShaderLibrary.resolveSlot lib layer None None with
    | Error reason -> Assert.Fail reason
    | Ok resolved -> Assert.Equal(ValueSome (Vector3(1.0f, 0.0f, 0.0f)), windowInside resolved.Effective)
    // an explicit slot selection stops below it: part/layer overrides are ignored
    let slotIndependent = Some (withInside (Vector3(0.0f, -1.0f, 0.0f)) (assign "SchoolGlass2"))
    match ShaderLibrary.resolveSlot lib layer partInheriting slotIndependent with
    | Error reason -> Assert.Fail reason
    | Ok resolved ->
        Assert.Equal("SchoolGlass2", resolved.Definition.Name)
        Assert.Equal(ValueSome (Vector3(0.0f, -1.0f, 0.0f)), windowInside resolved.Effective)
    // standalone prop precedence
    let propWhole = Some (assign "SchoolGlass" |> withInside (Vector3(0.0f, -1.0f, 0.0f)))
    let propSlot = Some (withInside (Vector3(1.0f, 0.0f, 0.0f)) Surface.emptyStaticAssignment)
    match ShaderLibrary.resolvePropSlot lib propWhole propSlot with
    | Error reason -> Assert.Fail reason
    | Ok resolved -> Assert.Equal(ValueSome (Vector3(1.0f, 0.0f, 0.0f)), windowInside resolved.Effective)

[<Fact>]
let ``unknown references, unselected roots and incompatible overrides are diagnosed`` () =
    let lib = library ()
    let missing = ShaderLibrary.resolveChain lib [ Some (assign "Missing") ]
    Assert.True(Result.isError missing)
    let unselected = ShaderLibrary.resolveChain lib [ None ]
    Assert.True(Result.isError unselected)
    let overrideWithoutFade = ShaderLibrary.resolveChain lib [ Some (withInside inside (assign "Standard")) ]
    match overrideWithoutFade with
    | Error reason -> Assert.Contains("inside override", reason)
    | Ok _ -> Assert.Fail "an inside override on a non-Window definition must be refused"
    let equalToDefault = ShaderLibrary.resolveChain lib [ Some (withInside inside (assign "SchoolGlass")) ]
    Assert.Equal(Ok (), equalToDefault |> Result.map ignore)

[<Fact>]
let ``pruning removes only overrides incompatible with a shader switch and reports them`` () =
    let lib = library ()
    let next =
        { Whole = Some (withInside inside (assign "Standard"))
          Slots =
            [| { MaterialIndex = 1; Assignment = withInside inside (assign "SchoolGlass") }
               { MaterialIndex = 2; Assignment = withInside inside (assign "Standard") }
               { MaterialIndex = 3; Assignment = Surface.emptyStaticAssignment } |] }
    let pruned, warnings = ShaderLibrary.pruneAssignments lib None next
    Assert.Equal(Some (assign "Standard"), pruned.Whole)
    Assert.Equal(2, pruned.Slots.Length)
    Assert.Equal(Some (withInside inside (assign "SchoolGlass")), Some pruned.Slots.[0].Assignment)
    Assert.Equal(Some (assign "Standard"), Some pruned.Slots.[1].Assignment)
    Assert.Equal(2, warnings.Length)
    for warning in warnings do
        Assert.Contains("inside override", warning)

// ── spec 128/132 texture references over grounds ──

let private layeredTexture (resource: string) : Surface.LayeredTexture = { Resource = resource; TileMetres = 1.0f }

[<Fact>]
let ``texture-free ground creation succeeds with an empty texture library`` () =
    let polish = TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
    let surface =
        TestSupport.noTextureLayered
            [| polish |]
            (Some (PaintedValue ({ Map = Primary; Channel = SplatMap.Blue }, Surface.Explicit 0.8f, 0.2f)))
            (Some (ConstantValue 0.5f))
    let program = TestSupport.standardProgram surface
    let definition : ShaderLibrary.ShaderDefinition = { Name = "NoTex"; Program = program }
    Assert.Equal(Ok (), ShaderLibrary.validateDefinitionWith TextureLibrary.empty definition)
    let created = ShaderLibrary.tryCreate "NoTex" program ShaderLibrary.empty
    match created with
    | Error reason -> Assert.Fail reason
    | Ok lib ->
        Assert.True((ShaderLibrary.tryFind "NoTex" lib).IsSome)
        Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences TextureLibrary.empty lib)

[<Fact>]
let ``ground definition validation rejects invalid channels bindings and textures with context`` () =
    let valid = TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] None None
    let withChannels declarations = { valid with Channels = TestSupport.channelsOf declarations Map.empty }
    let badGrounds =
        [ "duplicate labels", withChannels [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
                                               TestSupport.declaration SplatMap.Green "dirt" SplatMap.Blend |]
          "untrimmed label", withChannels [| TestSupport.declaration SplatMap.Blue " Polish " SplatMap.Independent |]
          "undeclared binding", { valid with Roughness = Some (PaintedValue ({ Map = Primary; Channel = SplatMap.Green }, Surface.OriginalMaterial, 0.5f)) }
          "out of range roughness", { valid with Roughness = Some (ConstantValue 0.02f) }
          "out of range metallic", { valid with Metallic = Some (ConstantValue 1.2f) } ]
    for (label, ground) in badGrounds do
        match ShaderLibrary.tryCreate "Bad" (TestSupport.standardProgram ground) ShaderLibrary.empty with
        | Error reason -> Assert.Contains("Bad", reason)
        | Ok _ -> Assert.Fail(sprintf "%s must fail definition validation" label)
    let independentTexture =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Independent |]
            None None
    Assert.Equal(Surface.Unused, Surface.channelDefinition { independentTexture.Channels with Red = Surface.Unused } SplatMap.Red)
    // A Blend declaration with a texture is the only place a channel texture may exist; the model
    // cannot attach one to Independent or Unused.
    let blend = TestSupport.layeredSurface Surface.ImportedBase (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
                    [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |] None None
    Assert.Equal(Some (layeredTexture "grass"), Surface.blendTexture (Surface.channelDefinition blend.Channels SplatMap.Red))
    let unknownLayer =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
            [||] None None
    let unknownDefinition : ShaderLibrary.ShaderDefinition =
        { Name = "Grass"; Program = TestSupport.standardProgram unknownLayer }
    match ShaderLibrary.validateDefinitionWith TextureLibrary.empty unknownDefinition with
    | Error reason ->
        Assert.Contains("Grass", reason)
        Assert.Contains("unknown texture resource", reason)
        Assert.Contains("grass", reason)
    | Ok () -> Assert.Fail "an unknown channel texture must be rejected with definition context"
    let unknownBase =
        TestSupport.layeredSurface
            (Surface.ProjectBase (layeredTexture "stone"))
            Map.empty
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
            None None
    let baseDefinition : ShaderLibrary.ShaderDefinition =
        { Name = "Stone"; Program = TestSupport.standardProgram unknownBase }
    match ShaderLibrary.validateDefinitionWith TextureLibrary.empty baseDefinition with
    | Error reason -> Assert.Contains("stone", reason)
    | Ok () -> Assert.Fail "an unknown base texture must be rejected"

[<Fact>]
let ``ground edit and texture rewrite preserve channel definitions and bindings`` () =
    let grass = TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty |> function Ok l -> l | Error r -> failwith r
    let moss = TextureLibrary.tryCreate "moss" "textures/moss.png" None None None None grass |> function Ok l -> l | Error r -> failwith r
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
               TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (PaintedValue ({ Map = Primary; Channel = SplatMap.Blue }, Surface.OriginalMaterial, 0.2f)))
            (Some (ConstantValue 0.5f))
    let lib = ShaderLibrary.tryCreate "L" (TestSupport.standardProgram surface) ShaderLibrary.empty |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences moss lib)
    Assert.Equal<string list>([ "L" ], ShaderLibrary.definitionsUsingTexture "grass" lib)
    Assert.Contains(("grass", "L"), ShaderLibrary.textureUses lib)
    let rewritten = ShaderLibrary.rewriteTextureName "grass" "moss" lib
    let definition = (ShaderLibrary.tryFind "L" rewritten).Value
    match definition.Program with
    | Surface.Static (Surface.Standard ground) ->
        Assert.Equal(Some "moss", Surface.blendTexture (Surface.channelDefinition ground.Channels SplatMap.Red) |> Option.map (fun texture -> texture.Resource))
        Assert.Equal(Some (PaintedValue ({ Map = Primary; Channel = SplatMap.Blue }, Surface.OriginalMaterial, 0.2f)), ground.Roughness)
        Assert.Equal(Some (ConstantValue 0.5f), ground.Metallic)
    | _ -> Assert.Fail "expected the rewritten definition to remain a Standard program"
    let edited = ShaderLibrary.tryEdit "L" (TestSupport.standardProgram { surface with Roughness = Some (ConstantValue 0.9f) }) lib
    match edited with
    | Error reason -> Assert.Fail reason
    | Ok editedLib ->
        match (ShaderLibrary.tryFind "L" editedLib).Value.Program with
        | Surface.Static (Surface.Standard ground) -> Assert.Equal(Some (ConstantValue 0.9f), ground.Roughness)
        | _ -> Assert.Fail "expected Standard"
    let invalid =
        ShaderLibrary.tryEdit "L" (TestSupport.standardProgram { surface with Roughness = Some (PaintedValue ({ Map = Primary; Channel = SplatMap.Green }, Surface.OriginalMaterial, 0.5f)) }) lib
    match invalid with
    | Error reason -> Assert.Contains("undeclared", reason)
    | Ok _ -> Assert.Fail "an edit with an undeclared binding channel must be rejected"
    // Rewriting a texture updates a project base too.
    let baseDefinition =
        TestSupport.layeredSurface (Surface.ProjectBase (layeredTexture "grass")) Map.empty [||] None None
        |> TestSupport.standardProgram
        |> fun program -> { Name = "Base"; Program = program }
    let baseLibrary = ShaderLibrary.ofList [ baseDefinition ] |> fromOk
    let baseRewritten = ShaderLibrary.rewriteTextureName "grass" "moss" baseLibrary
    match (ShaderLibrary.tryFind "Base" baseRewritten).Value.Program with
    | Surface.Static (Surface.Standard ground) ->
        match ground.Base with
        | Surface.ProjectBase texture -> Assert.Equal("moss", texture.Resource)
        | Surface.ImportedBase -> Assert.Fail "expected a project base"
    | _ -> Assert.Fail "expected Standard"
    // Grass programs carry the same ground texture references.
    let grassProgram = TestSupport.grassProgram surface Grass.defaultEffect
    let grassLibrary = ShaderLibrary.tryCreate "G" grassProgram ShaderLibrary.empty |> fromOk
    Assert.Equal<string list>([ "G" ], ShaderLibrary.definitionsUsingTexture "grass" grassLibrary)
    Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences moss grassLibrary)
    // Window and actor programs reference no textures.
    Assert.Equal<Surface.LayeredTexture list>([], Surface.programTextures (TestSupport.windowProgram inside))
    Assert.Equal<Surface.LayeredTexture list>([], Surface.programTextures Surface.defaultActor)
