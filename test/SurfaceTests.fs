module SurfaceTests

// Authored surface expressions, assignments, precedence and editing (spec 123). Pure and
// device-free: these cover the model the resolver, projector and Inspector all share.

open System
open System.Numerics
open Xunit
open Surface

let private inside = Vector3(0.0f, -1.0f, 0.0f)

let private pbrImported : Composition =
    { Lighting = Pbr; Surface = Imported }

let private celImported : Composition =
    { Lighting = Cel; Surface = Imported }

let private pbrFade : Composition =
    { Lighting = Pbr; Surface = WindowFade (Imported, inside) }

let private celFade : Composition =
    { Lighting = Cel; Surface = WindowFade (Imported, inside) }

let private part (name: string) (start: int) (count: int) (assignments: Assignments) : PartSurface =
    { Name = name; SubmeshIndex = start; SubmeshCount = count; Assignments = assignments }

// ── resolution and validation ──

[<Fact>]
let ``default resolution is imported PBR and slot beats whole beats default`` () =
    Assert.Equal(pbrImported, resolve emptyAssignments 0)
    Assert.Equal(pbrImported, resolve emptyAssignments -1)

    let whole = { emptyAssignments with Whole = Some celImported }
    Assert.Equal(celImported, resolve whole 3)

    let withSlot = setSlot 3 pbrFade whole
    Assert.Equal(pbrFade, resolve withSlot 3)
    Assert.Equal(celImported, resolve withSlot 4)

    let wholeOmittedBySlot = setSlot 4 pbrImported withSlot
    Assert.Equal(pbrImported, resolve wholeOmittedBySlot 4)

[<Fact>]
let ``a slot keyed -1 matches only the unmaterialed primitive`` () =
    let assignments = setSlot -1 celImported emptyAssignments
    Assert.Equal(celImported, resolve assignments -1)
    Assert.Equal(pbrImported, resolve assignments 0)

[<Fact>]
let ``the four static combinations map to their techniques`` () =
    Assert.Equal(StaticPbr, staticTechnique pbrImported)
    Assert.Equal(StaticCel, staticTechnique celImported)
    Assert.Equal(StaticWindowPbr, staticTechnique pbrFade)
    Assert.Equal(StaticWindowCel, staticTechnique celFade)
    Assert.False(isWindow StaticPbr)
    Assert.False(isWindow StaticCel)
    Assert.True(isWindow StaticWindowPbr)
    Assert.True(isWindow StaticWindowCel)
    Assert.Equal(ValueSome inside, windowInside pbrFade)
    Assert.Equal(ValueNone, windowInside pbrImported)
    Assert.Equal(actorDefault, { Lighting = Cel; Surface = Imported })
    Assert.Equal(ActorCel, technique Skinned actorDefault)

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
let ``assignment validation rejects duplicate indices and values below -1`` () =
    Assert.Equal(Ok (), validateAssignments emptyAssignments)
    Assert.Equal(Ok (), validateAssignments (setSlot -1 celImported emptyAssignments))

    let duplicate =
        { Whole = None
          Slots = [| { MaterialIndex = 2; Value = pbrImported }; { MaterialIndex = 2; Value = celImported } |] }
    Assert.True(Result.isError (validateAssignments duplicate))

    let belowMinusOne = { Whole = None; Slots = [| { MaterialIndex = -2; Value = pbrImported } |] }
    Assert.True(Result.isError (validateAssignments belowMinusOne))

    let invalidValue = { Whole = Some { Lighting = Pbr; Surface = WindowFade (Imported, Vector3.Zero) }; Slots = [||] }
    Assert.True(Result.isError (validateAssignments invalidValue))

[<Fact>]
let ``clearing either level reveals the next applicable choice`` () =
    let whole = { emptyAssignments with Whole = Some celImported }
    let withSlot = setSlot 1 pbrFade whole
    let cleared = clearSlot 1 withSlot
    Assert.Equal(celImported, resolve cleared 1)
    Assert.Equal(Some celImported, cleared.Whole)

    let clearedWhole = clearWhole withSlot
    Assert.True(clearedWhole.Whole.IsNone)
    Assert.Equal(pbrFade, resolve clearedWhole 1)
    Assert.Equal(pbrImported, resolve clearedWhole 2)

[<Fact>]
let ``slots stay sorted and keep explicit values equal to inherited ones`` () =
    let assignments =
        emptyAssignments
        |> setSlot 5 pbrImported
        |> setSlot 1 celImported
        |> setSlot 3 pbrFade
    Assert.Equal<int array>([| 1; 3; 5 |], assignments.Slots |> Array.map (fun s -> s.MaterialIndex))
    Assert.Equal(Ok (), validateAssignments assignments)

    let explicitParent = { emptyAssignments with Whole = Some celImported } |> setSlot 2 celImported
    Assert.Equal(1, explicitParent.Slots.Length)
    Assert.Equal(celImported, resolve explicitParent 2)
    Assert.True(hasAssignments explicitParent)
    Assert.False(hasAssignments emptyAssignments)

// ── immutable editing and part keys ──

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

[<Fact>]
let ``part validation rejects bad keys and duplicate keys and accepts distinct ranges`` () =
    let assignments = { emptyAssignments with Whole = Some pbrFade }
    Assert.Equal(Ok (), validatePartSurfaces [| part "door" 0 2 assignments; part "door" 2 2 assignments |])

    Assert.True(Result.isError (validatePartSurfaces [| part "" 0 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" -1 2 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 0 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" Int32.MaxValue 1 assignments |]))
    Assert.True(Result.isError (validatePartSurfaces [| part "door" 0 2 assignments; part "door" 0 2 assignments |]))

[<Fact>]
let ``part lookup upsert removal and rename move the exact key`` () =
    let a = part "a" 0 1 { emptyAssignments with Whole = Some celImported }
    let b = part "b" 0 1 { emptyAssignments with Whole = Some pbrImported }
    let parts = [| a; b |]
    Assert.True((findPart parts "a" 0 1).IsSome)
    Assert.True((findPart parts "a" 1 1).IsNone)

    let replaced = upsertPart parts (part "a" 0 1 { emptyAssignments with Whole = Some pbrFade })
    Assert.Equal(2, replaced.Length)
    let replacedEntry = findPart replaced "a" 0 1
    match replacedEntry with
    | ValueSome entry -> Assert.Equal(Some pbrFade, entry.Assignments.Whole)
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
        | ValueSome entry -> Assert.Equal(Some celImported, entry.Assignments.Whole)
        | ValueNone -> Assert.Fail "expected the renamed part"
    let collision = renamePart parts "a" 0 1 "b"
    match collision with
    | Error reason -> Assert.Contains("already exists", reason)
    | Ok _ -> Assert.Fail "expected a rename collision to be rejected"
