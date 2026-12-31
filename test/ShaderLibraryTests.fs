module ShaderLibraryTests

open System.Numerics
open Xunit
open Surface
open ShaderLibrary

let private inside = Vector3(0.0f, -1.0f, 0.0f)
let private importedPbr = { Lighting = Pbr; Surface = Imported }
let private importedCel = { Lighting = Cel; Surface = Imported }
let private fadePbr = { Lighting = Pbr; Surface = WindowFade (Imported, inside) }
let private fadeCel = { Lighting = Cel; Surface = WindowFade (Imported, inside) }

let private library () =
    [ { Name = "Standard"; Composition = importedPbr; ActorSettings = None }
      { Name = "StandardCel"; Composition = importedCel; ActorSettings = Some Surface.defaultActorSettings }
      { Name = "SchoolGlass"; Composition = fadePbr; ActorSettings = None }
      { Name = "SchoolGlassCel"; Composition = fadeCel; ActorSettings = None } ]
    |> ShaderLibrary.ofList
    |> function
        | Ok library -> library
        | Error reason -> failwith reason

let private assign (name: string) = Surface.shaderOnly name
let private withInside (value: Vector3) (assignment: ShaderAssignment) =
    { assignment with Overrides = { Inside = Some value } }

[<Fact>]
let ``library validates names, duplicates, compositions and emptiness`` () =
    Assert.Equal(0, Map.count ShaderLibrary.empty)
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = " "; Composition = importedPbr; ActorSettings = None } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "A "; Composition = importedPbr; ActorSettings = None } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "A"; Composition = importedPbr; ActorSettings = None }; { Name = "A"; Composition = importedCel; ActorSettings = Some Surface.defaultActorSettings } ]))
    let nested = { Lighting = Pbr; Surface = WindowFade (WindowFade (Imported, inside), inside) }
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Bad"; Composition = nested; ActorSettings = None } ]))
    Assert.Equal(Ok ShaderLibrary.empty, ShaderLibrary.ofList [])

[<Fact>]
let ``shader definition names reject characters that cannot round-trip through manifest S-syntax`` () =
    let lib = library ()
    for bad in [ "Cloud \"Bright\""; "Two\nLines"; "Tab\tName"; "Bell\a"; "#1"; ";Glass"; "#ff"; "Glass##Day"; "Red###Glass"; "##"; ""; "   " ] do
        Assert.True(Result.isError (ShaderLibrary.tryCreate bad importedPbr lib), sprintf "create accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryDuplicate "Standard" bad lib), sprintf "duplicate accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryRename "Standard" bad lib), sprintf "rename accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = bad; Composition = importedPbr; ActorSettings = None } ]), sprintf "ofList accepted %A" bad)
    // Untrimmed authored names cannot decode identically, so the definition list refuses them.
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "  padded"; Composition = importedPbr; ActorSettings = None } ]))
    for good in [ "A B"; "A[B]"; "A;B"; "A\\B"; "#Glass"; "Glass #1"; "Glass;Edge"; "1.5" ] do
        match ShaderLibrary.tryRename "Standard" good lib with
        | Error reason -> Assert.Fail(sprintf "rename to %A failed: %s" good reason)
        | Ok renamed -> Assert.True((ShaderLibrary.tryFind good renamed).IsSome, sprintf "renamed to %A" good)

[<Fact>]
let ``add edit duplicate rename and remove preserve independent definitions`` () =
    let lib = library ()
    match ShaderLibrary.tryCreate "Copy" fadePbr lib with
    | Error _ -> Assert.Fail "expected create"
    | Ok added -> Assert.True((tryFind "Copy" added).IsSome)
    Assert.True(Result.isError (ShaderLibrary.tryCreate "Standard" fadePbr lib))
    Assert.True(Result.isError (ShaderLibrary.tryCreate "  " fadePbr lib))
    Assert.True(Result.isError (ShaderLibrary.tryEdit "Missing" fadeCel lib))
    match ShaderLibrary.tryEdit "Standard" importedCel lib with
    | Error _ -> Assert.Fail "expected edit"
    | Ok edited ->
        Assert.Equal(Some importedCel, tryFind "Standard" edited |> Option.map (fun d -> d.Composition))
        Assert.Equal(Some fadePbr, tryFind "SchoolGlass" edited |> Option.map (fun d -> d.Composition))
    match ShaderLibrary.tryDuplicate "SchoolGlass" "ClassroomGlass" lib with
    | Error _ -> Assert.Fail "expected duplicate"
    | Ok duplicated ->
        Assert.Equal(Some fadePbr, tryFind "ClassroomGlass" duplicated |> Option.map (fun d -> d.Composition))
    Assert.True(Result.isError (ShaderLibrary.tryDuplicate "SchoolGlass" "Standard" lib))
    match ShaderLibrary.tryRename "SchoolGlass" "SchoolGlass2" lib with
    | Error _ -> Assert.Fail "expected rename"
    | Ok renamed ->
        Assert.True((tryFind "SchoolGlass" renamed).IsNone)
        Assert.True((tryFind "SchoolGlass2" renamed).IsSome)
    match ShaderLibrary.tryRemove "SchoolGlass" lib with
    | Error _ -> Assert.Fail "expected remove"
    | Ok removed -> Assert.True((tryFind "SchoolGlass" removed).IsNone)

[<Fact>]
let ``reference rewriting updates whole slots and part surfaces atomically`` () =
    let assignments =
        { Whole = Some (assign "Old")
          Slots = [| { MaterialIndex = 1; Assignment = withInside inside (assign "Old") }
                     { MaterialIndex = 2; Assignment = assign "Other" } |] }
    let rewritten = ShaderLibrary.rewriteAssignments "Old" "New" assignments
    Assert.Equal(Some "New", rewritten.Whole.Value.Shader)
    Assert.Equal(Some "New", rewritten.Slots.[0].Assignment.Shader)
    Assert.Equal(Some "Other", rewritten.Slots.[1].Assignment.Shader)
    let parts = [| { Name = "p"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = assignments } |]
    let rewrittenParts = ShaderLibrary.rewritePartSurfaces "Old" "New" parts
    Assert.Equal(Some "New", rewrittenParts.[0].Assignments.Whole.Value.Shader)

[<Fact>]
let ``parameter precedence follows the nearest override up to an explicit selection`` () =
    let lib = library ()
    let layer = assign "SchoolGlass" |> withInside (Vector3(1.0f, 0.0f, 0.0f))
    let partInheriting = Some (withInside (Vector3(0.0f, 1.0f, 0.0f)) Surface.emptyShaderAssignment)
    let slotOverride = Some (withInside (Vector3(0.0f, 0.0f, 1.0f)) Surface.emptyShaderAssignment)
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
    let slotIndependent = Some (withInside (Vector3(0.0f, -1.0f, 0.0f)) (assign "SchoolGlassCel"))
    match ShaderLibrary.resolveSlot lib layer partInheriting slotIndependent with
    | Error reason -> Assert.Fail reason
    | Ok resolved ->
        Assert.Equal("SchoolGlassCel", resolved.Definition.Name)
        Assert.Equal(ValueSome (Vector3(0.0f, -1.0f, 0.0f)), windowInside resolved.Effective)
    // standalone prop precedence
    let propWhole = Some (assign "SchoolGlass" |> withInside (Vector3(0.0f, -1.0f, 0.0f)))
    let propSlot = Some (withInside (Vector3(1.0f, 0.0f, 0.0f)) Surface.emptyShaderAssignment)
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
    Assert.True(Result.isError overrideWithoutFade)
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
               { MaterialIndex = 3; Assignment = Surface.emptyShaderAssignment } |] }
    let pruned, warnings = ShaderLibrary.pruneAssignments lib None next
    Assert.Equal(Some (assign "Standard"), pruned.Whole)
    Assert.Equal(2, pruned.Slots.Length)
    Assert.Equal(Some (withInside inside (assign "SchoolGlass")), Some pruned.Slots.[0].Assignment)
    Assert.Equal(Some (assign "Standard"), Some pruned.Slots.[1].Assignment)
    Assert.Equal(2, warnings.Length)
    for warning in warnings do
        Assert.Contains("inside override", warning)

[<Fact>]
let ``requiredPrograms includes base lighting for fading definitions and is invariant`` () =
    let lib = library ()
    let programs = ShaderLibrary.requiredPrograms lib
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticPbr; StaticCel; StaticWindowPbr; StaticWindowCel; ActorCel; ActorOutline ], programs)
    Assert.False(programs.Contains StaticDiagnostic)
    let fadingOnly =
        ShaderLibrary.ofList [ { Name = "Only"; Composition = fadePbr; ActorSettings = None } ]
        |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticWindowPbr; StaticPbr ], ShaderLibrary.requiredPrograms fadingOnly)
    let duplicated =
        fadingOnly
        |> ShaderLibrary.tryDuplicate "Only" "Same"
        |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(ShaderLibrary.requiredPrograms fadingOnly, ShaderLibrary.requiredPrograms duplicated)
    let renamed =
        fadingOnly
        |> ShaderLibrary.tryRename "Only" "Renamed"
        |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(ShaderLibrary.requiredPrograms fadingOnly, ShaderLibrary.requiredPrograms renamed)

// ── actor compatibility, settings and required programs (spec 125) ──

let private definition (name: string) (composition: Surface.Composition) : ShaderLibrary.ShaderDefinition =
    { Name = name; Composition = composition; ActorSettings = ShaderLibrary.actorSettingsFor composition }

[<Fact>]
let ``actor compatibility accepts exactly imported cel without window fade`` () =
    Assert.True(Surface.isActorEligible importedCel)
    Assert.False(Surface.isActorEligible importedPbr)
    Assert.False(Surface.isActorEligible fadeCel)
    Assert.False(Surface.isActorEligible fadePbr)
    let nested = { Lighting = Cel; Surface = WindowFade (WindowFade (Imported, inside), inside) }
    Assert.False(Surface.isActorEligible nested)

[<Fact>]
let ``compatible definitions require settings and incompatible definitions reject any group`` () =
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Missing"; Composition = importedCel; ActorSettings = None } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Pbr"; Composition = importedPbr; ActorSettings = Some Surface.defaultActorSettings } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Fade"; Composition = fadeCel; ActorSettings = Some Surface.defaultActorSettings } ]))
    let allEnabled = { Surface.FaceLighting = true; Outlines = true }
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Pbr"; Composition = importedPbr; ActorSettings = Some allEnabled } ]))
    let createdCel = ShaderLibrary.tryCreate "Cel" importedCel ShaderLibrary.empty |> function Ok l -> l | Error r -> failwith r
    let createdPbr = ShaderLibrary.tryCreate "Pbr" importedPbr ShaderLibrary.empty |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some Surface.defaultActorSettings, (tryFind "Cel" createdCel).Value.ActorSettings)
    Assert.Equal(None, (tryFind "Pbr" createdPbr).Value.ActorSettings)
    let explicitOff = { Surface.FaceLighting = false; Outlines = false }
    let configured =
        createdCel
        |> ShaderLibrary.trySetActorSettings "Cel" explicitOff
        |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some explicitOff, (tryFind "Cel" configured).Value.ActorSettings)
    Assert.True(Result.isError (ShaderLibrary.trySetActorSettings "Pbr" explicitOff createdPbr))
    Assert.True(Result.isError (ShaderLibrary.trySetActorSettings "Missing" explicitOff createdCel))

[<Fact>]
let ``create edit duplicate and conversion follow actor compatibility`` () =
    let lib = library ()
    let convertedToPbr = ShaderLibrary.tryEdit "StandardCel" importedPbr lib |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(None, (tryFind "StandardCel" convertedToPbr).Value.ActorSettings)
    let convertedToFade = ShaderLibrary.tryEdit "StandardCel" fadeCel lib |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(None, (tryFind "StandardCel" convertedToFade).Value.ActorSettings)
    let enabledFromPbr = ShaderLibrary.tryEdit "Standard" importedCel lib |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some Surface.defaultActorSettings, (tryFind "Standard" enabledFromPbr).Value.ActorSettings)
    let offAgain = ShaderLibrary.tryEdit "Standard" importedPbr enabledFromPbr |> function Ok l -> l | Error r -> failwith r
    let backToCel = ShaderLibrary.tryEdit "Standard" importedCel offAgain |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some Surface.defaultActorSettings, (tryFind "Standard" backToCel).Value.ActorSettings)
    let custom = { Surface.FaceLighting = false; Outlines = true }
    let configured =
        lib
        |> ShaderLibrary.trySetActorSettings "StandardCel" custom
        |> function Ok l -> l | Error r -> failwith r
    let duplicate = ShaderLibrary.tryDuplicate "StandardCel" "Copy" configured |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some custom, (tryFind "Copy" duplicate).Value.ActorSettings)
    let preserved = ShaderLibrary.tryEdit "StandardCel" importedPbr configured |> function Ok l -> l | Error r -> failwith r
    let reversed = ShaderLibrary.tryEdit "StandardCel" importedCel preserved |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Some Surface.defaultActorSettings, (tryFind "StandardCel" reversed).Value.ActorSettings)

[<Fact>]
let ``actor and default references reject missing blank and incompatible definitions`` () =
    let lib = library ()
    Assert.Equal(Ok "StandardCel", ShaderLibrary.resolveActor lib (Some "StandardCel") |> Result.map (fun d -> d.Name))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib None))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (Some "  ")))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (Some "Missing")))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (Some "Standard")))
    Assert.True(Result.isError (ShaderLibrary.resolveActor lib (Some "SchoolGlass")))
    Assert.Equal(Ok (), ShaderLibrary.validateDefaultActorShader lib None)
    Assert.Equal(Ok (), ShaderLibrary.validateDefaultActorShader lib (Some " StandardCel "))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (Some "Missing")))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (Some "Standard")))
    Assert.True(Result.isError (ShaderLibrary.validateDefaultActorShader lib (Some "SchoolGlassCel")))

[<Fact>]
let ``required programs cover static cel plus actor cel and conditional outline`` () =
    Assert.Equal<Set<Technique>>(Set.empty, ShaderLibrary.requiredPrograms ShaderLibrary.empty)
    let pbrOnly = ShaderLibrary.ofList [ definition "Pbr" importedPbr ] |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticPbr ], ShaderLibrary.requiredPrograms pbrOnly)
    let noOutline = ShaderLibrary.ofList [ definition "Cel" importedCel ] |> function Ok l -> l | Error r -> failwith r
    let noOutline = ShaderLibrary.trySetActorSettings "Cel" { Surface.FaceLighting = true; Outlines = false } noOutline |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticCel; ActorCel ], ShaderLibrary.requiredPrograms noOutline)
    let withOutline = ShaderLibrary.trySetActorSettings "Cel" { Surface.FaceLighting = false; Outlines = true } noOutline |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticCel; ActorCel; ActorOutline ], ShaderLibrary.requiredPrograms withOutline)
    let mixed = ShaderLibrary.ofList [ definition "Pbr" importedPbr; definition "Cel" importedCel; definition "Glass" fadePbr ] |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticPbr; StaticCel; StaticWindowPbr; ActorCel; ActorOutline ], ShaderLibrary.requiredPrograms mixed)
    let duplicated =
        mixed
        |> ShaderLibrary.tryDuplicate "Cel" "CelCopy"
        |> function Ok l -> l | Error r -> failwith r
    Assert.Equal<Set<Technique>>(ShaderLibrary.requiredPrograms mixed, ShaderLibrary.requiredPrograms duplicated)

// ── spec 128 layered declarations, bindings and texture references ──

let private layeredTexture (resource: string) : Surface.LayeredTexture = { Resource = resource; TileMetres = 1.0f }

[<Fact>]
let ``texture-free layered creation succeeds with an empty texture library`` () =
    let polish = TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
    let surface =
        TestSupport.noTextureLayered
            [| polish |]
            (Some (Surface.Painted (SplatMap.Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (Surface.Constant 0.5f))
    let composition = TestSupport.layeredComposition Surface.Pbr surface
    let definition : ShaderLibrary.ShaderDefinition = { Name = "NoTex"; Composition = composition; ActorSettings = None }
    Assert.Equal(Ok (), ShaderLibrary.validateDefinitionWith TextureLibrary.empty definition)
    let created = ShaderLibrary.tryCreate "NoTex" composition ShaderLibrary.empty
    match created with
    | Error reason -> Assert.Fail reason
    | Ok lib ->
        Assert.True((ShaderLibrary.tryFind "NoTex" lib).IsSome)
        Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences TextureLibrary.empty lib)

[<Fact>]
let ``layered definition validation rejects invalid declarations bindings and textures with context`` () =
    let valid = TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] None None
    let badSurfaces =
        [ "duplicate labels", { valid with Channels = [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
                                                           TestSupport.declaration SplatMap.Green "dirt" SplatMap.Blend |] }
          "untrimmed label", { valid with Channels = [| TestSupport.declaration SplatMap.Blue " Polish " SplatMap.Independent |] }
          "independent texture",
            TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
                [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Independent |]
                None None
          "undeclared binding",
            { valid with Roughness = Some (Surface.Painted (SplatMap.Green, Surface.OriginalMaterial, 0.5f)) }
          "out of range roughness", { valid with Roughness = Some (Surface.Constant 0.02f) }
          "out of range metallic", { valid with Metallic = Some (Surface.Constant 1.2f) } ]
    for (label, surface) in badSurfaces do
        let composition = TestSupport.layeredComposition Surface.Pbr surface
        match ShaderLibrary.tryCreate "Bad" composition ShaderLibrary.empty with
        | Error reason -> Assert.Contains("Bad", reason)
        | Ok _ -> Assert.Fail(sprintf "%s must fail definition validation" label)
    let unknownLayer =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
            [||] None None
    let unknownDefinition : ShaderLibrary.ShaderDefinition =
        { Name = "Grass"; Composition = TestSupport.layeredComposition Surface.Pbr unknownLayer; ActorSettings = None }
    match ShaderLibrary.validateDefinitionWith TextureLibrary.empty unknownDefinition with
    | Error reason ->
        Assert.Contains("Grass", reason)
        Assert.Contains("unknown texture resource", reason)
        Assert.Contains("grass", reason)
    | Ok () -> Assert.Fail "an unknown layer texture must be rejected with definition context"
    let unknownBase =
        TestSupport.layeredSurface
            (Surface.ProjectBase (layeredTexture "stone"))
            Map.empty
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
            None None
    let baseDefinition : ShaderLibrary.ShaderDefinition =
        { Name = "Stone"; Composition = TestSupport.layeredComposition Surface.Pbr unknownBase; ActorSettings = None }
    match ShaderLibrary.validateDefinitionWith TextureLibrary.empty baseDefinition with
    | Error reason -> Assert.Contains("stone", reason)
    | Ok () -> Assert.Fail "an unknown base texture must be rejected"

[<Fact>]
let ``layered edit and texture rewrite preserve declarations and bindings`` () =
    let grass = TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty |> function Ok l -> l | Error r -> failwith r
    let moss = TextureLibrary.tryCreate "moss" "textures/moss.png" None None None None grass |> function Ok l -> l | Error r -> failwith r
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, layeredTexture "grass" ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
               TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (Surface.Painted (SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            (Some (Surface.Constant 0.5f))
    let lib = ShaderLibrary.tryCreate "L" (TestSupport.layeredComposition Surface.Pbr surface) ShaderLibrary.empty |> function Ok l -> l | Error r -> failwith r
    Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences moss lib)
    Assert.Equal<string list>([ "L" ], ShaderLibrary.definitionsUsingTexture "grass" lib)
    Assert.Contains(("grass", "L"), ShaderLibrary.textureUses lib)
    let rewritten = ShaderLibrary.rewriteTextureName "grass" "moss" lib
    let definition = (ShaderLibrary.tryFind "L" rewritten).Value
    match definition.Composition.Surface with
    | Surface.Layered layered ->
        Assert.Equal(Some "moss", layered.Red |> Option.map (fun texture -> texture.Resource))
        Assert.Equal(2, layered.Channels.Length)
        Assert.Equal(Some (Surface.Painted (SplatMap.Blue, Surface.OriginalMaterial, 0.2f)), layered.Roughness)
        Assert.Equal(Some (Surface.Constant 0.5f), layered.Metallic)
    | _ -> Assert.Fail "expected the rewritten definition to remain layered"
    let edited = ShaderLibrary.tryEdit "L" (TestSupport.layeredComposition Surface.Pbr { surface with Roughness = Some (Surface.Constant 0.9f) }) lib
    match edited with
    | Error reason -> Assert.Fail reason
    | Ok editedLib ->
        match (ShaderLibrary.tryFind "L" editedLib).Value.Composition.Surface with
        | Surface.Layered layered -> Assert.Equal(Some (Surface.Constant 0.9f), layered.Roughness)
        | _ -> Assert.Fail "expected layered"
    let invalid =
        ShaderLibrary.tryEdit "L" (TestSupport.layeredComposition Surface.Pbr { surface with Roughness = Some (Surface.Painted (SplatMap.Green, Surface.OriginalMaterial, 0.5f)) }) lib
    match invalid with
    | Error reason -> Assert.Contains("undeclared", reason)
    | Ok _ -> Assert.Fail "an edit with an undeclared binding channel must be rejected"
