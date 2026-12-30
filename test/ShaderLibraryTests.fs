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
    [ { Name = "Standard"; Composition = importedPbr }
      { Name = "StandardCel"; Composition = importedCel }
      { Name = "SchoolGlass"; Composition = fadePbr }
      { Name = "SchoolGlassCel"; Composition = fadeCel } ]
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
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = " "; Composition = importedPbr } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "A "; Composition = importedPbr } ]))
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "A"; Composition = importedPbr }; { Name = "A"; Composition = importedCel } ]))
    let nested = { Lighting = Pbr; Surface = WindowFade (WindowFade (Imported, inside), inside) }
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "Bad"; Composition = nested } ]))
    Assert.Equal(Ok ShaderLibrary.empty, ShaderLibrary.ofList [])

[<Fact>]
let ``shader definition names reject characters that cannot round-trip through manifest S-syntax`` () =
    let lib = library ()
    for bad in [ "Cloud \"Bright\""; "Two\nLines"; "Tab\tName"; "Bell\a"; "#1"; ";Glass"; "#ff"; "Glass##Day"; "Red###Glass"; "##"; ""; "   " ] do
        Assert.True(Result.isError (ShaderLibrary.tryCreate bad importedPbr lib), sprintf "create accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryDuplicate "Standard" bad lib), sprintf "duplicate accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.tryRename "Standard" bad lib), sprintf "rename accepted %A" bad)
        Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = bad; Composition = importedPbr } ]), sprintf "ofList accepted %A" bad)
    // Untrimmed authored names cannot decode identically, so the definition list refuses them.
    Assert.True(Result.isError (ShaderLibrary.ofList [ { Name = "  padded"; Composition = importedPbr } ]))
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
    Assert.Equal<Set<Technique>>(Set.ofList [ StaticPbr; StaticCel; StaticWindowPbr; StaticWindowCel ], programs)
    Assert.False(programs.Contains StaticDiagnostic)
    let fadingOnly =
        ShaderLibrary.ofList [ { Name = "Only"; Composition = fadePbr } ]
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
