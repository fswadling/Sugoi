module Surface

// Composable surfaces (spec 123): the authored expression, its lighting choice, the assignments
// that attach a composition to a prop or part (whole or per material slot), and the compact
// technique tags the renderer resolves them to. Pure values only — no GPU handles, no editor state.

open System
open System.Numerics

type Lighting =
    | Pbr
    | Cel

type Expression =
    | Imported
    | WindowFade of Input : Expression * Inside : Vector3

type Composition =
    { Lighting : Lighting
      Surface : Expression }

type SlotOverride =
    { MaterialIndex : int
      Value : Composition }

type Assignments =
    { Whole : Composition option
      Slots : SlotOverride array }

type PartSurface =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Assignments : Assignments }

/// Geometry kind a composition is evaluated for. Static and skinned paths keep separate submission
/// but share the same authored composition and technique vocabulary.
type Geometry =
    | Static
    | Skinned

/// Supported geometry, modifier, lighting and auxiliary-pass selections. Static combinations are
/// the four authored ones; actor body/face and outline stay explicit for separate submission.
type Technique =
    | StaticPbr
    | StaticCel
    | StaticWindowPbr
    | StaticWindowCel
    | ActorCel
    | ActorOutline

/// Generic per-instance surface vectors. Consumers pass them through without interpreting them;
/// the resolver that selects a technique defines their meaning.
[<Struct>]
type SurfaceInstanceData =
    { Data0 : Vector4
      Data1 : Vector4
      Data2 : Vector4 }

/// One resolved submesh: its technique plus the generic instance vectors (zero for ordinary
/// techniques; window techniques use them for local bounds and inside direction).
[<Struct>]
type ResolvedEntry =
    { Technique : Technique
      InstanceData : SurfaceInstanceData }

let defaultComposition : Composition =
    { Lighting = Pbr; Surface = Imported }

let actorDefault : Composition =
    { Lighting = Cel; Surface = Imported }

let emptyAssignments : Assignments =
    { Whole = None; Slots = [||] }

let emptyInstanceData : SurfaceInstanceData =
    { Data0 = Vector4.Zero
      Data1 = Vector4.Zero
      Data2 = Vector4.Zero }

let emptyResolved : ResolvedEntry =
    { Technique = StaticPbr
      InstanceData = emptyInstanceData }

// ── validation ──

/// Human-readable path through a composed expression, for diagnostics.
let rec expressionPath (expression: Expression) : string =
    match expression with
    | Imported -> "Imported"
    | WindowFade (input, _) -> "WindowFade > " + expressionPath input

/// Human-readable assignment scope: Whole or one material slot.
let scopeLabel (materialIndex: int voption) : string =
    match materialIndex with
    | ValueNone -> "Whole"
    | ValueSome material -> sprintf "Slot %d" material

/// Format an assignment-level diagnostic: scope, expression path and reason.
let issueLabel (materialIndex: int voption) (expression: Expression) (reason: string) : string =
    sprintf "%s > %s: %s" (scopeLabel materialIndex) (expressionPath expression) reason

let private finite (v: Vector3) : bool =
    Single.IsFinite v.X && Single.IsFinite v.Y && Single.IsFinite v.Z

let validateInside (inside: Vector3) : Result<unit, string> =
    if not (finite inside) || inside.LengthSquared() <= 1e-12f then
        Error "inside direction must be finite and non-zero"
    else
        Ok ()

let validateExpression (expression: Expression) : Result<unit, string> =
    match expression with
    | Imported -> Ok ()
    | WindowFade (Imported, inside) -> validateInside inside
    | WindowFade (WindowFade _, _) -> Error "at most one window fade is supported"

let validateComposition (composition: Composition) : Result<unit, string> =
    validateExpression composition.Surface

let validateAssignments (assignments: Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None -> Ok ()
        | Some composition ->
            match validateComposition composition with
            | Ok () -> Ok ()
            | Error reason -> Error (issueLabel ValueNone composition.Surface reason)
    match wholeResult with
    | Error reason -> Error reason
    | Ok () ->
    let slots = assignments.Slots
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < slots.Length do
        let slot = slots.[i]
        if slot.MaterialIndex < -1 then
            failure <- Some (sprintf "%s: material index %d is below -1" (scopeLabel (ValueSome slot.MaterialIndex)) slot.MaterialIndex)
        else
            let composition = validateComposition slot.Value
            match composition with
            | Error reason -> failure <- Some (issueLabel (ValueSome slot.MaterialIndex) slot.Value.Surface reason)
            | Ok () ->
                let mutable j = 0
                while failure.IsNone && j < i do
                    if slots.[j].MaterialIndex = slot.MaterialIndex then
                        failure <- Some (sprintf "%s: material index %d is duplicated" (scopeLabel (ValueSome slot.MaterialIndex)) slot.MaterialIndex)
                    j <- j + 1
        i <- i + 1
    match failure with
    | None -> Ok ()
    | Some reason -> Error reason

let samePartKey (name: string) (submeshIndex: int) (submeshCount: int) (part: PartSurface) : bool =
    part.SubmeshIndex = submeshIndex
    && part.SubmeshCount = submeshCount
    && String.Equals(part.Name, name, StringComparison.Ordinal)

let validatePartSurfaces (parts: PartSurface array) : Result<unit, string> =
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < parts.Length do
        let part = parts.[i]
        if String.IsNullOrWhiteSpace part.Name then
            failure <- Some (sprintf "part surface %d has an empty name" i)
        elif part.SubmeshIndex < 0 then
            failure <- Some (sprintf "part surface '%s' has a negative submesh index %d" part.Name part.SubmeshIndex)
        elif part.SubmeshCount <= 0 then
            failure <- Some (sprintf "part surface '%s' has a non-positive submesh count %d" part.Name part.SubmeshCount)
        elif part.SubmeshIndex > Int32.MaxValue - part.SubmeshCount then
            failure <- Some (sprintf "part surface '%s' has a submesh range that overflows" part.Name)
        else
            let assignments = validateAssignments part.Assignments
            match assignments with
            | Error reason ->
                failure <- Some (sprintf "part surface '%s' (submeshes %d..%d): %s" part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1) reason)
            | Ok () ->
                let mutable j = 0
                while failure.IsNone && j < i do
                    if samePartKey part.Name part.SubmeshIndex part.SubmeshCount parts.[j] then
                        failure <- Some (sprintf "part surface '%s' (submeshes %d..%d) is duplicated" part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1))
                    j <- j + 1
        i <- i + 1
    match failure with
    | None -> Ok ()
    | Some reason -> Error reason

// ── effective composition ──

let findSlot (assignments: Assignments) (materialIndex: int) : SlotOverride voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < assignments.Slots.Length do
        if assignments.Slots.[i].MaterialIndex = materialIndex then found <- ValueSome assignments.Slots.[i]
        i <- i + 1
    found

/// Slot override, otherwise Whole, otherwise the imported PBR default.
let resolve (assignments: Assignments) (materialIndex: int) : Composition =
    let slot = findSlot assignments materialIndex
    match slot with
    | ValueSome slot -> slot.Value
    | ValueNone ->
    match assignments.Whole with
    | Some whole -> whole
    | None -> defaultComposition

let technique (geometry: Geometry) (composition: Composition) : Technique =
    match geometry, composition.Surface, composition.Lighting with
    | Static, Imported, Pbr -> StaticPbr
    | Static, Imported, Cel -> StaticCel
    | Static, WindowFade _, Pbr -> StaticWindowPbr
    | Static, WindowFade _, Cel -> StaticWindowCel
    | Skinned, Imported, Cel -> ActorCel
    | Skinned, Imported, Pbr -> invalidOp "skinned surfaces use cel lighting"
    | Skinned, WindowFade _, _ -> invalidOp "window fade is not supported on skinned surfaces"

let staticTechnique (composition: Composition) : Technique =
    technique Static composition

let isWindow (technique: Technique) : bool =
    match technique with
    | StaticWindowPbr | StaticWindowCel -> true
    | _ -> false

let windowInside (composition: Composition) : Vector3 voption =
    match composition.Surface with
    | WindowFade (_, inside) -> ValueSome inside
    | Imported -> ValueNone

// ── immutable editing ──

let withWhole (whole: Composition option) (assignments: Assignments) : Assignments =
    { assignments with Whole = whole }

let clearWhole (assignments: Assignments) : Assignments =
    { assignments with Whole = None }

let setSlot (materialIndex: int) (value: Composition) (assignments: Assignments) : Assignments =
    let slot = { MaterialIndex = materialIndex; Value = value }
    let mutable replaced = false
    let slots =
        assignments.Slots
        |> Array.map (fun current ->
            if current.MaterialIndex = materialIndex then
                replaced <- true
                slot
            else current)
    if replaced then { assignments with Slots = slots } else
    let next = Array.zeroCreate (assignments.Slots.Length + 1)
    do Array.blit assignments.Slots 0 next 0 assignments.Slots.Length
    next.[assignments.Slots.Length] <- slot
    { assignments with Slots = Array.sortBy (fun s -> s.MaterialIndex) next }

let clearSlot (materialIndex: int) (assignments: Assignments) : Assignments =
    if assignments.Slots.Length = 0 then assignments else
    let kept = ResizeArray<SlotOverride>(assignments.Slots.Length)
    let mutable removed = false
    for slot in assignments.Slots do
        if slot.MaterialIndex = materialIndex then removed <- true else do kept.Add slot
    if removed then { assignments with Slots = kept.ToArray() } else assignments

let sortedAssignments (assignments: Assignments) : Assignments =
    if assignments.Slots.Length <= 1 then assignments else
    { assignments with Slots = Array.sortBy (fun s -> s.MaterialIndex) assignments.Slots }

let hasAssignments (assignments: Assignments) : bool =
    assignments.Whole.IsSome || assignments.Slots.Length > 0

let withLighting (lighting: Lighting) (composition: Composition) : Composition =
    { composition with Lighting = lighting }

let tryWrapFade (inside: Vector3) (expression: Expression) : Result<Expression, string> =
    match expression with
    | WindowFade _ -> Error "a surface expression accepts at most one window fade"
    | Imported ->
        let direction = validateInside inside
        match direction with
        | Error reason -> Error reason
        | Ok () -> Ok (WindowFade (Imported, inside))

let removeWrapper (expression: Expression) : Expression =
    match expression with
    | WindowFade (inner, _) -> inner
    | Imported -> Imported

let rec flipExpression (expression: Expression) : Expression =
    match expression with
    | Imported -> Imported
    | WindowFade (inner, inside) -> WindowFade (flipExpression inner, -inside)

let flipComposition (composition: Composition) : Composition =
    { composition with Surface = flipExpression composition.Surface }

let flipAssignments (assignments: Assignments) : Assignments =
    { Whole = Option.map flipComposition assignments.Whole
      Slots = Array.map (fun slot -> { slot with Value = flipComposition slot.Value }) assignments.Slots }

// ── part-scoped assignments ──

let findPart (parts: PartSurface array) (name: string) (submeshIndex: int) (submeshCount: int) : PartSurface voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < parts.Length do
        if samePartKey name submeshIndex submeshCount parts.[i] then found <- ValueSome parts.[i]
        i <- i + 1
    found

let upsertPart (parts: PartSurface array) (entry: PartSurface) : PartSurface array =
    let existing = findPart parts entry.Name entry.SubmeshIndex entry.SubmeshCount
    match existing with
    | ValueSome _ ->
        Array.map (fun part -> if samePartKey entry.Name entry.SubmeshIndex entry.SubmeshCount part then entry else part) parts
    | ValueNone -> Array.append parts [| entry |]

let removePart (parts: PartSurface array) (name: string) (submeshIndex: int) (submeshCount: int) : PartSurface array =
    let found = findPart parts name submeshIndex submeshCount
    if found.IsNone then parts else
    let kept = ResizeArray<PartSurface>(parts.Length)
    for part in parts do
        if not (samePartKey name submeshIndex submeshCount part) then do kept.Add part
    kept.ToArray()

/// Move a part's assignment key with an editable rename; a collision with another entry is an error.
let renamePart (parts: PartSurface array) (oldName: string) (submeshIndex: int) (submeshCount: int) (newName: string) : Result<PartSurface array, string> =
    let found = findPart parts oldName submeshIndex submeshCount
    match found with
    | ValueNone -> Ok parts
    | ValueSome entry ->
    if String.Equals(oldName, newName, StringComparison.Ordinal) then Ok parts else
    let collision = findPart parts newName submeshIndex submeshCount
    match collision with
    | ValueSome _ -> Error (sprintf "part surface '%s' (submeshes %d..%d) already exists" newName submeshIndex (submeshIndex + submeshCount - 1))
    | ValueNone ->
        let renamed = { entry with Name = newName }
        Ok (Array.map (fun part -> if samePartKey oldName submeshIndex submeshCount part then renamed else part) parts)
