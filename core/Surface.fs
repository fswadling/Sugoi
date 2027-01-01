module Surface

// Composable surfaces (spec 123; shader library spec 124): the authored expression, its lighting
// choice, reference-based assignments (shader name plus optional parameter overrides), part-scoped
// assignments and the compact technique tags the renderer resolves them to. Pure values only — no
// GPU handles, no editor state, and no implicit imported-PBR fallback.

open System
open System.Numerics
open Prime
open SplatMap

type Lighting =
    | Pbr
    | Cel

[<Struct>]
type LayeredTexture =
    { Resource : string
      TileMetres : float32 }

type LayeredBase =
    | ImportedBase
    | ProjectBase of LayeredTexture

[<Struct>]
type ChannelDeclaration =
    { Channel : PaintChannel
      Name : string
      Role : ChannelRole }

type ScalarEndpoint =
    | Explicit of float32
    | OriginalMaterial

type ScalarBinding =
    | Constant of float32
    | Painted of PaintChannel * ScalarEndpoint * float32

type LayeredSurface =
    { Base : LayeredBase
      Red : LayeredTexture option
      Green : LayeredTexture option
      Blue : LayeredTexture option
      Alpha : LayeredTexture option
      Channels : ChannelDeclaration array
      Roughness : ScalarBinding option
      Metallic : ScalarBinding option
      Grass : Grass.GrassEffect option }

type Expression =
    | Imported
    | WindowFade of Input : Expression * Inside : Vector3
    | Texture of Resource : string * TileMetres : float32
    | Layered of LayeredSurface

type Composition =
    { Lighting : Lighting
      Surface : Expression }

/// Optional actor presentation choices carried only by compatible imported-cel definitions.
[<Struct>]
type ActorSettings =
    { FaceLighting : bool
      Outlines : bool }

let defaultActorSettings : ActorSettings =
    { FaceLighting = true; Outlines = true }

let isActorEligible (composition: Composition) : bool =
    composition.Lighting = Cel && composition.Surface = Imported

let isTextureEligible (composition: Composition) : bool =
    match composition.Surface with
    | Texture _ | Layered _ -> true
    | Imported | WindowFade _ -> false

let layeredChannels (layered: LayeredSurface) : (PaintChannel * LayeredTexture) list =
    [ for channel, value in [ Red, layered.Red; Green, layered.Green; Blue, layered.Blue; Alpha, layered.Alpha ] do
        match value with
        | Some texture -> yield channel, texture
        | None -> () ]

type EffectiveDeclaration =
    { Channel : PaintChannel
      Name : string
      Role : ChannelRole
      Explicit : bool }

let effectiveDeclarations (layered: LayeredSurface) : EffectiveDeclaration array =
    let explicit = layered.Channels |> Array.map (fun declaration -> { Channel = declaration.Channel; Name = declaration.Name; Role = declaration.Role; Explicit = true })
    let implicitDeclarations =
        [ for channel, _ in layeredChannels layered do
            if explicit |> Array.exists (fun declaration -> declaration.Channel = channel) |> not then
                yield { Channel = channel; Name = SplatMap.channelName channel; Role = ChannelRole.Blend; Explicit = false } ]
    Array.append explicit (List.toArray implicitDeclarations)

let declarationFor (layered: LayeredSurface) (channel: PaintChannel) : EffectiveDeclaration option =
    effectiveDeclarations layered |> Array.tryFind (fun declaration -> declaration.Channel = channel)

let roleFor (layered: LayeredSurface) (channel: PaintChannel) : ChannelRole option =
    declarationFor layered channel |> Option.map (fun declaration -> declaration.Role)

let layeredBaseTexture (layered: LayeredSurface) : LayeredTexture option =
    match layered.Base with
    | ImportedBase -> None
    | ProjectBase texture -> Some texture

/// Local parameter overrides for a shader assignment. `None` means inherit; `Some v` is a local
/// explicit override even when it equals the inherited value. Only inside direction exists here.
[<Struct>]
type ParameterOverrides =
    { Inside : Vector3 option }

/// One authored shader assignment: an optional definition name plus parameter overrides.
/// A layer or standalone prop must supply a name; a part or slot may leave it absent and inherit.
[<Struct>]
type ShaderAssignment =
    { Shader : string option
      Overrides : ParameterOverrides }

[<Struct>]
type SlotAssignment =
    { MaterialIndex : int
      Assignment : ShaderAssignment }

type Assignments =
    { Whole : ShaderAssignment option
      Slots : SlotAssignment array }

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
/// the four authored ones; `StaticDiagnostic` is the engine-owned missing-shader presentation and
/// never selectable as a definition. Actor body/face and outline stay explicit for separate submission.
type Technique =
    | StaticPbr
    | StaticCel
    | StaticWindowPbr
    | StaticWindowCel
    | StaticTexturePbr
    | StaticTextureCel
    | StaticLayeredPbr
    | StaticLayeredCel
    | StaticDiagnostic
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
      Resource : string
      LayeredKey : string
      PaintKey : string
      InstanceData : SurfaceInstanceData }

/// The starting composition offered when creating an ordinary definition (an explicit author choice,
/// not an implicit rendering fallback).
let importedPbr : Composition =
    { Lighting = Pbr; Surface = Imported }

let actorDefault : Composition =
    { Lighting = Cel; Surface = Imported }

let emptyOverrides : ParameterOverrides =
    { Inside = None }

let emptyShaderAssignment : ShaderAssignment =
    { Shader = None; Overrides = emptyOverrides }

let shaderOnly (name: string) : ShaderAssignment =
    { Shader = Some name; Overrides = emptyOverrides }

let emptyAssignments : Assignments =
    { Whole = None; Slots = [||] }

let emptyInstanceData : SurfaceInstanceData =
    { Data0 = Vector4.Zero
      Data1 = Vector4.Zero
      Data2 = Vector4.Zero }

let emptyResolved : ResolvedEntry =
    { Technique = StaticDiagnostic
      Resource = ""
      LayeredKey = ""
      PaintKey = ""
      InstanceData = emptyInstanceData }

/// Prime's pretty printer emits atoms it considers safe without quoting, but its reader treats some
/// of those differently and it does not escape embedded quotes. Check the actual manifest codec's
/// print/parse round trip rather than enumerate syntax hazards.
let roundTripsSyntax (text: string) : bool =
    try
        let printed = scstring text
        let parsed = scvalue<Symbol> printed
        symbolToValue<string> parsed = text
    with _ -> false

/// Names must be nonblank, trimmed, control-free, ImGui-label-safe and survive the project
/// manifest's S-syntax codec unchanged. Shared by the texture and shader libraries.
let validateSymbolicName (label: string) (name: string) : Result<unit, string> =
    if String.IsNullOrWhiteSpace name then Error (sprintf "%s must be nonblank" label) else
    if not (String.Equals(name, name.Trim(), StringComparison.Ordinal)) then
        Error (sprintf "%s '%s' must be trimmed" label name)
    elif name |> Seq.exists Char.IsControl then
        Error (sprintf "%s '%s' must not contain control characters" label name)
    elif name.Contains "##" then
        Error (sprintf "%s '%s' must not contain '##' because editor labels reserve it" label name)
    elif not (roundTripsSyntax name) then
        Error (sprintf "%s '%s' cannot round-trip through project S-syntax" label name)
    else Ok ()

/// Canonical inside direction for a newly created window fade definition (spec 124).
let canonicalInside : Vector3 = Vector3(0.0f, 0.0f, -1.0f)

/// Fixed conspicuous diagnostic material values used by the engine-owned missing-shader presentation.
let diagnosticBaseColor : Vector4 = Vector4(1.0f, 0.0f, 1.0f, 1.0f)

// ── validation ──

/// Human-readable path through a composed expression, for diagnostics.
let rec expressionPath (expression: Expression) : string =
    match expression with
    | Imported -> "Imported"
    | WindowFade (input, _) -> "WindowFade > " + expressionPath input
    | Texture (resource, _) -> sprintf "Texture %s" resource
    | Layered layered -> sprintf "Layered %s" (match layered.Base with ImportedBase -> "Imported" | ProjectBase texture -> texture.Resource)

/// Human-readable assignment scope: Whole or one material slot.
let scopeLabel (materialIndex: int voption) : string =
    match materialIndex with
    | ValueNone -> "Whole"
    | ValueSome material -> sprintf "Slot %d" material

/// Format an assignment-level diagnostic: scope, expression path and reason.
let issueLabel (materialIndex: int voption) (expression: Expression) (reason: string) : string =
    sprintf "%s > %s: %s" (scopeLabel materialIndex) (expressionPath expression) reason

let assignmentIssueLabel (materialIndex: int voption) (assignment: ShaderAssignment) (reason: string) : string =
    let target =
        match assignment.Shader with
        | Some name -> sprintf "Shader '%s'" name
        | None -> "Shader"
    sprintf "%s > %s: %s" (scopeLabel materialIndex) target reason

let private finite (v: Vector3) : bool =
    Single.IsFinite v.X && Single.IsFinite v.Y && Single.IsFinite v.Z

let validateInside (inside: Vector3) : Result<unit, string> =
    if not (finite inside) || inside.LengthSquared() <= 1e-12f then
        Error "inside direction must be finite and non-zero"
    else
        Ok ()

let validateTileMetres (tileMetres: float32) : Result<unit, string> =
    if Single.IsFinite tileMetres && tileMetres > 0.0f then Ok ()
    else Error "tile size must be a finite positive number of metres"

let private validateLayeredTexture (texture: LayeredTexture) : Result<unit, string> =
    match validateSymbolicName "texture resource name" texture.Resource with
    | Error reason -> Error reason
    | Ok () -> validateTileMetres texture.TileMetres

let private bindingRange (binding: ScalarBinding) : float32 * float32 =
    match binding with
    | Constant _ -> 0.05f, 1.0f
    | Painted _ -> 0.05f, 1.0f

let validateScalarValue (minimum: float32) (maximum: float32) (value: float32) : Result<unit, string> =
    if Single.IsFinite value && value >= minimum && value <= maximum then Ok ()
    else Error (sprintf "value %.4f must be finite and within %.2f..%.2f" value minimum maximum)

let validateScalarBinding (range: float32 * float32) (declarations: EffectiveDeclaration array) (binding: ScalarBinding) : Result<unit, string> =
    let minimum, maximum = range
    match binding with
    | Constant value -> validateScalarValue minimum maximum value
    | Painted (channel, zero, full) ->
    match validateScalarValue minimum maximum full with
    | Error reason -> Error (sprintf "full endpoint: %s" reason)
    | Ok () ->
    match declarations |> Array.exists (fun declaration -> declaration.Channel = channel) with
    | false -> Error (sprintf "binding references undeclared channel %s" (SplatMap.channelName channel))
    | true ->
    match zero with
    | OriginalMaterial -> Ok ()
    | Explicit value ->
    match validateScalarValue minimum maximum value with
    | Error reason -> Error (sprintf "zero endpoint: %s" reason)
    | Ok () -> Ok ()

let validateLayeredSurface (layered: LayeredSurface) : Result<unit, string> =
    let baseResult =
        match layered.Base with
        | ImportedBase -> Ok ()
        | ProjectBase texture -> validateLayeredTexture texture
    match baseResult with
    | Error reason -> Error reason
    | Ok () ->
    let explicit = layered.Channels
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < explicit.Length do
        let declaration = explicit.[i]
        do
            let seen = explicit.[0 .. i - 1] |> Array.exists (fun other -> other.Channel = declaration.Channel)
            if seen then failure <- Some (sprintf "%s declaration is duplicated" (SplatMap.channelName declaration.Channel))
            elif String.IsNullOrWhiteSpace declaration.Name then
                failure <- Some (sprintf "%s declaration name must be nonblank" (SplatMap.channelName declaration.Channel))
            elif not (String.Equals(declaration.Name, declaration.Name.Trim(), StringComparison.Ordinal)) then
                failure <- Some (sprintf "%s declaration name '%s' must be trimmed" (SplatMap.channelName declaration.Channel) declaration.Name)
            elif declaration.Name |> Seq.exists Char.IsControl then
                failure <- Some (sprintf "%s declaration name contains control characters" (SplatMap.channelName declaration.Channel))
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None ->
    let channels = layeredChannels layered
    let declarations = effectiveDeclarations layered
    let mutable duplicateFailure = None
    let mutable j = 0
    while duplicateFailure.IsNone && j < declarations.Length do
        let declaration = declarations.[j]
        let duplicate =
            declarations
            |> Array.tryFind (fun other -> other.Name.Trim().ToLowerInvariant() = declaration.Name.Trim().ToLowerInvariant() && other.Channel <> declaration.Channel)
        match duplicate with
        | Some _ -> duplicateFailure <- Some (sprintf "channel declaration name '%s' is duplicated" declaration.Name)
        | None -> ()
        j <- j + 1
    match duplicateFailure with
    | Some reason -> Error reason
    | None ->
    let hasContent = not channels.IsEmpty || explicit.Length > 0 || layered.Roughness.IsSome || layered.Metallic.IsSome || layered.Grass.IsSome
    if not hasContent then Error "a layered surface requires at least one texture layer, declaration, scalar binding or grass effect" else
    let mutable textureFailure = None
    let mutable k = 0
    while textureFailure.IsNone && k < channels.Length do
        let channel, texture = channels.[k]
        match validateLayeredTexture texture with
        | Error reason -> textureFailure <- Some (sprintf "%s layer: %s" (SplatMap.channelName channel) reason)
        | Ok () ->
            match declarationFor layered channel with
            | Some declaration when declaration.Role = ChannelRole.Blend -> ()
            | _ -> textureFailure <- Some (sprintf "%s layer requires a Blend declaration (set %s to Blend or disable its texture layer)" (SplatMap.channelName channel) (SplatMap.channelName channel))
        k <- k + 1
    match textureFailure with
    | Some reason -> Error reason
    | None ->
    let roughnessResult =
        match layered.Roughness with
        | None -> Ok ()
        | Some binding -> validateScalarBinding (0.05f, 1.0f) declarations binding
    match roughnessResult with
    | Error reason -> Error (sprintf "roughness: %s" reason)
    | Ok () ->
    let metallicResult =
        match layered.Metallic with
        | None -> Ok ()
        | Some binding -> validateScalarBinding (0.0f, 1.0f) declarations binding
    match metallicResult with
    | Error reason -> Error (sprintf "metallic: %s" reason)
    | Ok () ->
    match layered.Grass with
    | None -> Ok ()
    | Some grass ->
        let declared = declarations |> Array.map (fun declaration -> declaration.Channel) |> Array.toList
        match Grass.validateEffect declared grass with
        | Error reason -> Error (sprintf "grass: %s" reason)
        | Ok () -> Ok ()

/// Whether a layered surface has any content beyond an optional grass effect.
let layeredHasContentBeyondGrass (layered: LayeredSurface) : bool =
    not (layeredChannels layered).IsEmpty
    || layered.Channels.Length > 0
    || layered.Roughness.IsSome
    || layered.Metallic.IsSome

/// Remove the grass effect (spec 129): clear it and, when grass was the only layered content,
/// convert back to the equivalent imported or texture expression while keeping all other content.
let removeGrass (expression: Expression) : Expression =
    match expression with
    | Layered layered ->
        let remaining = { layered with Grass = None }
        if layeredHasContentBeyondGrass layered then Layered remaining
        else
            match layered.Base with
            | ImportedBase -> Imported
            | ProjectBase texture -> Texture (texture.Resource, texture.TileMetres)
    | other -> other

let validateExpression (expression: Expression) : Result<unit, string> =
    match expression with
    | Imported -> Ok ()
    | WindowFade (Imported, inside) -> validateInside inside
    | WindowFade (WindowFade _, _) -> Error "at most one window fade is supported"
    | WindowFade (Texture _, _) -> Error "a window fade cannot wrap a texture surface"
    | WindowFade (Layered _, _) -> Error "a window fade cannot wrap a layered surface"
    | Texture (resource, tileMetres) ->
        match validateSymbolicName "texture resource name" resource with
        | Error reason -> Error reason
        | Ok () -> validateTileMetres tileMetres
    | Layered layered -> validateLayeredSurface layered

let validateComposition (composition: Composition) : Result<unit, string> =
    validateExpression composition.Surface

let validateOverrides (overrides: ParameterOverrides) : Result<unit, string> =
    match overrides.Inside with
    | None -> Ok ()
    | Some inside -> validateInside inside

let validateAssignment (assignment: ShaderAssignment) : Result<unit, string> =
    validateOverrides assignment.Overrides

let hasAssignment (assignment: ShaderAssignment) : bool =
    assignment.Shader.IsSome || assignment.Overrides.Inside.IsSome

let validateAssignments (assignments: Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None -> Ok ()
        | Some assignment -> validateAssignment assignment
    match wholeResult with
    | Error reason -> Error (sprintf "%s: %s" (scopeLabel ValueNone) reason)
    | Ok () ->
    let slots = assignments.Slots
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < slots.Length do
        let slot = slots.[i]
        if slot.MaterialIndex < -1 then
            failure <- Some (sprintf "%s: material index %d is below -1" (scopeLabel (ValueSome slot.MaterialIndex)) slot.MaterialIndex)
        else
            let overrides = validateAssignment slot.Assignment
            match overrides with
            | Error reason -> failure <- Some (sprintf "%s: %s" (scopeLabel (ValueSome slot.MaterialIndex)) reason)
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

// ── techniques ──

let technique (geometry: Geometry) (composition: Composition) : Technique =
    match geometry, composition.Surface, composition.Lighting with
    | Static, Imported, Pbr -> StaticPbr
    | Static, Imported, Cel -> StaticCel
    | Static, WindowFade _, Pbr -> StaticWindowPbr
    | Static, WindowFade _, Cel -> StaticWindowCel
    | Static, Texture _, Pbr -> StaticTexturePbr
    | Static, Texture _, Cel -> StaticTextureCel
    | Static, Layered _, Pbr -> StaticLayeredPbr
    | Static, Layered _, Cel -> StaticLayeredCel
    | Skinned, Imported, Cel -> ActorCel
    | Skinned, Imported, Pbr -> invalidOp "skinned surfaces use cel lighting"
    | Skinned, WindowFade _, _ -> invalidOp "window fade is not supported on skinned surfaces"
    | Skinned, Texture _, _ -> invalidOp "texture surfaces require static geometry"
    | Skinned, Layered _, _ -> invalidOp "layered surfaces require opaque static geometry"

let staticTechnique (composition: Composition) : Technique =
    technique Static composition

let isWindow (technique: Technique) : bool =
    match technique with
    | StaticWindowPbr | StaticWindowCel -> true
    | StaticPbr | StaticCel | StaticTexturePbr | StaticTextureCel | StaticLayeredPbr | StaticLayeredCel | StaticDiagnostic | ActorCel | ActorOutline -> false

let windowInside (composition: Composition) : Vector3 voption =
    match composition.Surface with
    | WindowFade (_, inside) -> ValueSome inside
    | Imported | Texture _ | Layered _ -> ValueNone

// ── immutable editing ──

let findSlot (assignments: Assignments) (materialIndex: int) : SlotAssignment voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < assignments.Slots.Length do
        if assignments.Slots.[i].MaterialIndex = materialIndex then found <- ValueSome assignments.Slots.[i]
        i <- i + 1
    found

let withWhole (whole: ShaderAssignment option) (assignments: Assignments) : Assignments =
    { assignments with Whole = whole }

let clearWhole (assignments: Assignments) : Assignments =
    { assignments with Whole = None }

let rec setSlot (materialIndex: int) (assignment: ShaderAssignment) (assignments: Assignments) : Assignments =
    if not (hasAssignment assignment) then clearSlot materialIndex assignments else
    let slot = { MaterialIndex = materialIndex; Assignment = assignment }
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

and clearSlot (materialIndex: int) (assignments: Assignments) : Assignments =
    if assignments.Slots.Length = 0 then assignments else
    let kept = ResizeArray<SlotAssignment>(assignments.Slots.Length)
    let mutable removed = false
    for slot in assignments.Slots do
        if slot.MaterialIndex = materialIndex then removed <- true else do kept.Add slot
    if removed then { assignments with Slots = kept.ToArray() } else assignments

let defaultComposition : Composition = importedPbr

let sortedAssignments (assignments: Assignments) : Assignments =
    if assignments.Slots.Length <= 1 then assignments else
    { assignments with Slots = Array.sortBy (fun s -> s.MaterialIndex) assignments.Slots }

let hasAssignments (assignments: Assignments) : bool =
    let whole = match assignments.Whole with Some a -> hasAssignment a | None -> false
    whole || assignments.Slots |> Array.exists (fun s -> hasAssignment s.Assignment)

let withLighting (lighting: Lighting) (composition: Composition) : Composition =
    { composition with Lighting = lighting }

let tryWrapFade (inside: Vector3) (expression: Expression) : Result<Expression, string> =
    match expression with
    | WindowFade _ -> Error "a surface expression accepts at most one window fade"
    | Texture _ -> Error "a window fade cannot wrap a texture surface"
    | Layered _ -> Error "a window fade cannot wrap a layered surface"
    | Imported ->
        let direction = validateInside inside
        match direction with
        | Error reason -> Error reason
        | Ok () -> Ok (WindowFade (Imported, inside))

let removeWrapper (expression: Expression) : Expression =
    match expression with
    | WindowFade (inner, _) -> inner
    | Imported -> Imported
    | Texture _ | Layered _ -> expression

let rec flipExpression (expression: Expression) : Expression =
    match expression with
    | Imported -> Imported
    | Texture _ | Layered _ -> expression
    | WindowFade (inner, inside) -> WindowFade (flipExpression inner, -inside)

let flipComposition (composition: Composition) : Composition =
    { composition with Surface = flipExpression composition.Surface }

let flipOverride (assignment: ShaderAssignment) : ShaderAssignment =
    match assignment.Overrides.Inside with
    | None -> assignment
    | Some inside -> { assignment with Overrides = { Inside = Some -inside } }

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
