module Surface

// Surface programs (spec 132): four closed authored programs replace composable
// composition/lighting/expression trees. A definition carries exactly one program and only that
// program's settings, so nested programs, cel variants and cross-program settings cannot be
// constructed. Pure values only — no GPU handles, no editor state, no implicit fallback.

open System
open System.Numerics
open Prime
open SplatMap

[<Struct>]
type LayeredTexture =
    { Resource : string
      TileMetres : float32 }

type GroundBase =
    | ImportedBase
    | ProjectBase of LayeredTexture

/// One authored definition per RGBA channel on the primary map. The texture belongs to the Blend
/// definition; `Unused` and `Independent` carry none.
type ChannelDefinition =
    | Unused
    | Blend of Name : string * Texture : LayeredTexture option
    | Independent of Name : string

/// Fixed four-field channel record, following `SplatMap.ChannelRoles`: a missing, duplicated or
/// reordered channel cannot be constructed.
[<Struct>]
type GroundChannels =
    { Red : ChannelDefinition
      Green : ChannelDefinition
      Blue : ChannelDefinition
      Alpha : ChannelDefinition }

type ScalarEndpoint =
    | Explicit of float32
    | OriginalMaterial

/// Ground scalar binding: Constant or Painted, with an explicit or original-material zero endpoint.
type ScalarBinding = SplatMap.ScalarBinding<ScalarEndpoint>

/// Ground material shared by Standard and Grass: base, primary channel definitions, additional
/// independent maps and optional roughness/metallic mappings.
type Ground =
    { Base : GroundBase
      PrimaryName : string
      ExtraMaps : ExtraMap array
      Channels : GroundChannels
      Roughness : ScalarBinding option
      Metallic : ScalarBinding option }

type StaticProgram =
    | Standard of Ground
    | Window of Inside : Vector3
    | Grass of Ground * Grass.GrassEffect

type ActorProgram =
    | AnimeActor

type Program =
    | Static of StaticProgram
    | Actor of ActorProgram

/// Static and actor references are distinct types so neither family can be used in place of the
/// other (FR-003).
[<Struct>]
type StaticShaderReference =
    | StaticShaderReference of string

[<Struct>]
type ActorShaderReference =
    | ActorShaderReference of string

/// Local parameter overrides for a static assignment. `None` means inherit; `Some v` is a local
/// explicit override even when it equals the inherited value. Only inside direction exists here.
[<Struct>]
type ParameterOverrides =
    { Inside : Vector3 option }

/// One authored static assignment: an optional static definition name plus overrides.
/// A layer or standalone prop must supply a name; a part or slot may leave it absent and inherit.
[<Struct>]
type StaticAssignment =
    { Shader : StaticShaderReference option
      Overrides : ParameterOverrides }

/// One authored actor assignment: an optional actor definition name.
[<Struct>]
type ActorAssignment =
    { Shader : ActorShaderReference option }

[<Struct>]
type SlotAssignment =
    { MaterialIndex : int
      Assignment : StaticAssignment }

type Assignments =
    { Whole : StaticAssignment option
      Slots : SlotAssignment array }

type PartSurface =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Assignments : Assignments }

/// Retained techniques. `StaticDiagnostic` is the engine-owned missing/damaged presentation and
/// never selectable as a definition; actor body/face and outline stay explicit for separate submission.
type Technique =
    | StaticPbr
    | StaticWindowPbr
    | StaticTexturePbr
    | StaticLayeredPbr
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

// ── defaults ──

/// Canonical inside direction for a newly created window definition (spec 124).
let canonicalInside : Vector3 = Vector3(0.0f, 0.0f, -1.0f)

/// Fixed conspicuous diagnostic material values used by the engine-owned missing-shader presentation.
let diagnosticBaseColor : Vector4 = Vector4(1.0f, 0.0f, 1.0f, 1.0f)

let allUnusedChannels : GroundChannels =
    { Red = Unused
      Green = Unused
      Blue = Unused
      Alpha = Unused }

let defaultGround : Ground =
    { Base = ImportedBase
      PrimaryName = "Ground"
      ExtraMaps = [||]
      Channels = allUnusedChannels
      Roughness = None
      Metallic = None }

let defaultStandard : Program = Static (Standard defaultGround)
let defaultWindow : Program = Static (Window canonicalInside)
let defaultGrass : Program = Static (Grass (defaultGround, Grass.defaultEffect))
let defaultActor : Program = Actor AnimeActor
let defaultProgram : Program = defaultStandard

let emptyOverrides : ParameterOverrides =
    { Inside = None }

let emptyStaticAssignment : StaticAssignment =
    { Shader = None; Overrides = emptyOverrides }

let emptyActorAssignment : ActorAssignment =
    { Shader = None }

let staticShaderOnly (name: string) : StaticAssignment =
    { Shader = Some (StaticShaderReference name); Overrides = emptyOverrides }

let actorShaderOnly (name: string) : ActorAssignment =
    { Shader = Some (ActorShaderReference name) }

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

// ── channel definitions ──

let channelDefinition (channels: GroundChannels) (channel: PaintChannel) : ChannelDefinition =
    match channel with
    | Red -> channels.Red
    | Green -> channels.Green
    | Blue -> channels.Blue
    | Alpha -> channels.Alpha

let withChannelDefinition (channels: GroundChannels) (channel: PaintChannel) (definition: ChannelDefinition) : GroundChannels =
    match channel with
    | Red -> { channels with Red = definition }
    | Green -> { channels with Green = definition }
    | Blue -> { channels with Blue = definition }
    | Alpha -> { channels with Alpha = definition }

let channelDefinitions (channels: GroundChannels) : (PaintChannel * ChannelDefinition) list =
    [ Red, channels.Red
      Green, channels.Green
      Blue, channels.Blue
      Alpha, channels.Alpha ]

/// Active authored name of a channel definition; None for `Unused`.
let activeChannelName (definition: ChannelDefinition) : string option =
    match definition with
    | Unused -> None
    | Blend (name, _) -> Some name
    | Independent name -> Some name

let blendTexture (definition: ChannelDefinition) : LayeredTexture option =
    match definition with
    | Blend (_, texture) -> texture
    | Unused | Independent _ -> None

/// Paint role a channel definition contributes to a target's map (`Unused` declares nothing, so
/// the map's retained/dormant role is untouched).
let definitionRole (definition: ChannelDefinition) : ChannelRole option =
    match definition with
    | Unused -> None
    | Blend _ -> Some ChannelRole.Blend
    | Independent _ -> Some ChannelRole.Independent

/// Channel definition a source names on this ground: None when the map or active channel is not
/// declared (an absent extra lane reads `Unused`).
let sourceDefinition (ground: Ground) (source: PaintSource) : ChannelDefinition option =
    match source.Map with
    | Primary -> Some (channelDefinition ground.Channels source.Channel)
    | Extra id ->
        ground.ExtraMaps
        |> Array.tryFind (fun map -> map.Id = id)
        |> Option.map (fun map ->
            let lane =
                match source.Channel with
                | Red -> map.Channels.Red
                | Green -> map.Channels.Green
                | Blue -> map.Channels.Blue
                | Alpha -> map.Channels.Alpha
            match lane with
            | Some name -> Independent name
            | None -> Unused)

/// Paint role a source resolves to, or None when its map or channel is undeclared or `Unused`.
let sourceRole (ground: Ground) (source: PaintSource) : ChannelRole option =
    match sourceDefinition ground source with
    | Some definition -> definitionRole definition
    | None -> None

/// Every texture a ground references: project base, then primary Blend channel textures.
let groundTextures (ground: Ground) : LayeredTexture list =
    let baseTextures =
        match ground.Base with
        | ImportedBase -> []
        | ProjectBase texture -> [ texture ]
    let channelTextures =
        channelDefinitions ground.Channels |> List.choose (fun (_, definition) -> blendTexture definition)
    baseTextures @ channelTextures

let programTextures (program: Program) : LayeredTexture list =
    match program with
    | Static (Standard ground)
    | Static (Grass (ground, _)) -> groundTextures ground
    | Static (Window _)
    | Actor AnimeActor -> []

// ── names ──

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
/// manifest's S-syntax codec unchanged. Shared by texture, map, channel and shader names.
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

// ── validation ──

/// Human-readable assignment scope: Whole or one material slot.
let scopeLabel (materialIndex: int voption) : string =
    match materialIndex with
    | ValueNone -> "Whole"
    | ValueSome material -> sprintf "Slot %d" material

let staticAssignmentIssueLabel (materialIndex: int voption) (assignment: StaticAssignment) (reason: string) : string =
    let target =
        match assignment.Shader with
        | Some (StaticShaderReference name) -> sprintf "Shader '%s'" name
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

let validateScalarValue (minimum: float32) (maximum: float32) (value: float32) : Result<unit, string> =
    if Single.IsFinite value && value >= minimum && value <= maximum then Ok ()
    else Error (sprintf "value %.4f must be finite and within %.2f..%.2f" value minimum maximum)

/// Active channel names of one map, in channel order.
let private activeChannelNames (channels: GroundChannels) : (PaintChannel * string) array =
    channelDefinitions channels
    |> List.choose (fun (channel, definition) ->
        match activeChannelName definition with
        | Some name -> Some (channel, name)
        | None -> None)
    |> List.toArray

let private validateActiveNames (scope: string) (names: (PaintChannel * string) array) : Result<unit, string> =
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < names.Length do
        let channel, name = names.[i]
        match validateSymbolicName "channel name" name with
        | Error reason -> failure <- Some (sprintf "%s %s %s" scope (SplatMap.channelName channel) reason)
        | Ok () ->
            let duplicate =
                names
                |> Array.exists (fun (otherChannel, other) ->
                    otherChannel <> channel
                    && String.Equals(other.Trim().ToLowerInvariant(), name.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            if duplicate then failure <- Some (sprintf "%s %s channel name '%s' is duplicated" scope (SplatMap.channelName channel) name)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// One additional map: canonical nonempty GUID, valid unique name, four lanes that are each
/// unused or an Independent name unique within the map.
let validateExtraMap (map: ExtraMap) : Result<unit, string> =
    if map.Id = Guid.Empty then Error "map id must be a nonempty GUID" else
    match validateSymbolicName "map name" map.Name with
    | Error reason -> Error reason
    | Ok () ->
    let lanes =
        [ Red, map.Channels.Red
          Green, map.Channels.Green
          Blue, map.Channels.Blue
          Alpha, map.Channels.Alpha ]
    let active = lanes |> List.choose (fun (channel, value) -> value |> Option.map (fun name -> channel, name))
    let mutable failure = None
    let arr = List.toArray active
    let mutable i = 0
    while failure.IsNone && i < arr.Length do
        let channel, name = arr.[i]
        match validateSymbolicName "channel name" name with
        | Error reason -> failure <- Some (sprintf "%s %s" (SplatMap.channelName channel) reason)
        | Ok () ->
            let duplicate =
                arr
                |> Array.exists (fun (otherChannel, other) ->
                    otherChannel <> channel
                    && String.Equals(other.Trim().ToLowerInvariant(), name.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            if duplicate then failure <- Some (sprintf "%s channel name '%s' is duplicated" (SplatMap.channelName channel) name)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private mapLabel (id: PaintMapId) : string =
    match id with
    | Primary -> "primary map"
    | Extra guid -> sprintf "map '%s'" (guid.ToString("D"))

/// Scalar binding validation: endpoint values in range, and a painted source naming a declared
/// map and an active (Blend or Independent) channel on it.
let validateScalarBinding (range: float32 * float32) (ground: Ground) (binding: ScalarBinding) : Result<unit, string> =
    let minimum, maximum = range
    match binding with
    | ConstantValue value -> validateScalarValue minimum maximum value
    | PaintedValue (source, zero, full) ->
    match validateScalarValue minimum maximum full with
    | Error reason -> Error (sprintf "full endpoint: %s" reason)
    | Ok () ->
    match sourceRole ground source with
    | None ->
        Error (sprintf "binding references undeclared %s channel %s" (mapLabel source.Map) (SplatMap.channelName source.Channel))
    | Some _ ->
    match zero with
    | OriginalMaterial -> Ok ()
    | Explicit value ->
    match validateScalarValue minimum maximum value with
    | Error reason -> Error (sprintf "zero endpoint: %s" reason)
    | Ok () -> Ok ()

/// Ground material validation: base texture, primary map name and channel definitions, additional
/// maps (unique IDs and names), and roughness/metallic bindings.
let validateGround (ground: Ground) : Result<unit, string> =
    let baseResult =
        match ground.Base with
        | ImportedBase -> Ok ()
        | ProjectBase texture -> validateLayeredTexture texture
    match baseResult with
    | Error reason -> Error reason
    | Ok () ->
    match validateSymbolicName "primary map name" ground.PrimaryName with
    | Error reason -> Error reason
    | Ok () ->
    match validateActiveNames "primary map" (activeChannelNames ground.Channels) with
    | Error reason -> Error reason
    | Ok () ->
    let names = ResizeArray<string>()
    names.Add(ground.PrimaryName.Trim().ToLowerInvariant())
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < ground.ExtraMaps.Length do
        let map = ground.ExtraMaps.[i]
        match validateExtraMap map with
        | Error reason -> failure <- Some (sprintf "map '%s': %s" map.Name reason)
        | Ok () ->
            let key = map.Name.Trim().ToLowerInvariant()
            let duplicateName = names |> Seq.exists (fun existing -> existing = key)
            let duplicateId = ground.ExtraMaps.[0 .. i - 1] |> Array.exists (fun other -> other.Id = map.Id)
            if duplicateName then failure <- Some (sprintf "map name '%s' is duplicated" map.Name)
            elif duplicateId then failure <- Some (sprintf "map '%s' id is duplicated" map.Name)
            else names.Add key
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None ->
    let roughness =
        match ground.Roughness with
        | None -> Ok ()
        | Some binding -> validateScalarBinding (0.05f, 1.0f) ground binding
    match roughness with
    | Error reason -> Error (sprintf "roughness: %s" reason)
    | Ok () ->
    match ground.Metallic with
    | None -> Ok ()
    | Some binding ->
    match validateScalarBinding (0.0f, 1.0f) ground binding with
    | Error reason -> Error (sprintf "metallic: %s" reason)
    | Ok () -> Ok ()

let validateProgram (program: Program) : Result<unit, string> =
    match program with
    | Static (Standard ground) -> validateGround ground
    | Static (Window inside) -> validateInside inside
    | Actor AnimeActor -> Ok ()
    | Static (Grass (ground, effect)) ->
        match validateGround ground with
        | Error reason -> Error reason
        | Ok () ->
        match Grass.validateEffect (sourceRole ground) effect with
        | Error reason -> Error (sprintf "grass: %s" reason)
        | Ok () -> Ok ()

let validateOverrides (overrides: ParameterOverrides) : Result<unit, string> =
    match overrides.Inside with
    | None -> Ok ()
    | Some inside -> validateInside inside

let validateStaticAssignment (assignment: StaticAssignment) : Result<unit, string> =
    validateOverrides assignment.Overrides

let validateActorAssignment (assignment: ActorAssignment) : Result<unit, string> =
    ignore assignment
    Ok ()

let hasStaticAssignment (assignment: StaticAssignment) : bool =
    assignment.Shader.IsSome || assignment.Overrides.Inside.IsSome

let hasActorAssignment (assignment: ActorAssignment) : bool =
    assignment.Shader.IsSome

let validateAssignments (assignments: Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None -> Ok ()
        | Some assignment -> validateStaticAssignment assignment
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
            let overrides = validateStaticAssignment slot.Assignment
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

/// Whether a ground uses the layered rendering path: any Blend channel carries a texture, or a
/// roughness/metallic binding is present (constant or painted). Target paint never affects this.
let groundIsLayered (ground: Ground) : bool =
    ground.Roughness.IsSome
    || ground.Metallic.IsSome
    || channelDefinitions ground.Channels |> List.exists (fun (_, definition) -> (blendTexture definition).IsSome)

/// Base technique of a static program before submesh alpha eligibility. The resolver narrows it
/// for opaque-only paths, window fades and diagnostics.
let staticTechnique (program: StaticProgram) : Technique =
    match program with
    | Standard ground ->
        if groundIsLayered ground then StaticLayeredPbr else
        match ground.Base with
        | ImportedBase -> StaticPbr
        | ProjectBase _ -> StaticTexturePbr
    | Window _ -> StaticWindowPbr
    | Grass _ -> StaticLayeredPbr

let programTechnique (program: Program) : Technique =
    match program with
    | Static program -> staticTechnique program
    | Actor AnimeActor -> ActorCel

/// Static programs whose rendering path requires opaque submeshes: a project-texture or layered
/// ground, and Grass (which is always layered).
let requiresOpaqueGeometry (program: Program) : bool =
    match program with
    | Static (Standard ground) ->
        groundIsLayered ground
        || (match ground.Base with ProjectBase _ -> true | ImportedBase -> false)
    | Static (Grass _) -> true
    | Static (Window _) | Actor AnimeActor -> false

/// Painted source maps a static program consumes. A plain ground consumes nothing (it binds no
/// paint array); a layered ground consumes Primary plus its painted roughness/metallic sources;
/// Grass additionally consumes its painted effect bindings only while the effect is enabled.
let staticConsumedMaps (program: StaticProgram) : Set<PaintMapId> =
    let materialSources (ground: Ground) =
        [ match ground.Roughness with Some (PaintedValue (source, _, _)) -> Some source.Map | _ -> None
          match ground.Metallic with Some (PaintedValue (source, _, _)) -> Some source.Map | _ -> None ]
        |> List.choose id
    match program with
    | Standard ground ->
        if not (groundIsLayered ground) then Set.empty else
        let sources = materialSources ground
        Set.union (Set.singleton Primary) (Set.ofList sources)
    | Grass (ground, effect) ->
        let grassSources =
            if effect.Enabled then
                Grass.bindingFields effect
                |> List.choose (fun (_, _, binding) ->
                    match binding with
                    | PaintedValue (source, _, _) -> Some source.Map
                    | _ -> None)
            else []
        Set.union (Set.singleton Primary) (Set.ofList (materialSources ground @ grassSources))
    | Window _ -> Set.empty

/// Maps a resolved program consumes for rendering, in canonical array-layer order.
let consumedMaps (program: Program) : PaintMapId list =
    match program with
    | Static program -> staticConsumedMaps program |> Set.toList |> List.sortWith compareMapIds
    | Actor AnimeActor -> []

let isWindow (technique: Technique) : bool =
    match technique with
    | StaticWindowPbr -> true
    | StaticPbr | StaticTexturePbr | StaticLayeredPbr | StaticDiagnostic | ActorCel | ActorOutline -> false

let windowInside (program: Program) : Vector3 voption =
    match program with
    | Static (Window inside) -> ValueSome inside
    | Static (Standard _) | Static (Grass _) | Actor AnimeActor -> ValueNone

// ── immutable editing ──

let findSlot (assignments: Assignments) (materialIndex: int) : SlotAssignment voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < assignments.Slots.Length do
        if assignments.Slots.[i].MaterialIndex = materialIndex then found <- ValueSome assignments.Slots.[i]
        i <- i + 1
    found

let withWhole (whole: StaticAssignment option) (assignments: Assignments) : Assignments =
    { assignments with Whole = whole }

let clearWhole (assignments: Assignments) : Assignments =
    { assignments with Whole = None }

let rec setSlot (materialIndex: int) (assignment: StaticAssignment) (assignments: Assignments) : Assignments =
    if not (hasStaticAssignment assignment) then clearSlot materialIndex assignments else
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

let sortedAssignments (assignments: Assignments) : Assignments =
    if assignments.Slots.Length <= 1 then assignments else
    { assignments with Slots = Array.sortBy (fun s -> s.MaterialIndex) assignments.Slots }

let hasAssignments (assignments: Assignments) : bool =
    let whole = match assignments.Whole with Some a -> hasStaticAssignment a | None -> false
    whole || assignments.Slots |> Array.exists (fun s -> hasStaticAssignment s.Assignment)

let flipWindowInside (program: Program) : Program =
    match program with
    | Static (Window inside) -> Static (Window -inside)
    | other -> other

let flipOverride (assignment: StaticAssignment) : StaticAssignment =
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
