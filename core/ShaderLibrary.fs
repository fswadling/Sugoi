module ShaderLibrary

// Project shader library (spec 124, simplified by spec 132): named definitions shared by every
// scenario and zone. Each definition carries exactly one program; static and actor references are
// distinct types resolved per family. Pure values only.

open System
open System.Numerics
open Prime
open Surface

type ShaderDefinition =
    { Name : string
      Program : Surface.Program }

/// Ordered by exact trimmed case-sensitive name.
type ShaderLibrary = Map<string, ShaderDefinition>

/// One fully resolved assignment: the chosen definition and the program with its effective inside
/// direction already substituted.
type ResolvedShader =
    { Definition : ShaderDefinition
      Effective : Surface.Program }

let empty : ShaderLibrary = Map.empty

let trimName (name: string) : string = name.Trim()

/// Names must be nonblank, trimmed, and survive the project manifest's S-syntax codec unchanged.
let validateName (name: string) : Result<unit, string> =
    Surface.validateSymbolicName "shader definition name" name

let validateDefinition (definition: ShaderDefinition) : Result<unit, string> =
    match validateName definition.Name with
    | Error reason -> Error reason
    | Ok () ->
    match Surface.validateProgram definition.Program with
    | Error reason -> Error (sprintf "shader definition '%s': %s" (trimName definition.Name) reason)
    | Ok () -> Ok ()

let validateDefinitionWith (textures: TextureLibrary.TextureLibrary) (definition: ShaderDefinition) : Result<unit, string> =
    match validateDefinition definition with
    | Error reason -> Error reason
    | Ok () ->
    let checkTexture (texture: Surface.LayeredTexture) =
        let trimmed = TextureLibrary.trimName texture.Resource
        if (TextureLibrary.tryFind trimmed textures).IsSome then Ok ()
        else Error (sprintf "unknown texture resource '%s'" trimmed)
    let failure =
        Surface.programTextures definition.Program
        |> List.tryPick (fun texture ->
            match checkTexture texture with
            | Error reason -> Some reason
            | Ok () -> None)
    match failure with
    | Some reason -> Error (sprintf "shader definition '%s': %s" (trimName definition.Name) reason)
    | None -> Ok ()

let validateTextureReferences (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary) : Result<unit, string> =
    let definitions = Map.toList library
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < definitions.Length do
        let _, definition = definitions.[i]
        match validateDefinitionWith textures definition with
        | Error reason -> failure <- Some reason
        | Ok () -> ()
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let ofList (definitions: ShaderDefinition list) : Result<ShaderLibrary, string> =
    let mutable failure = None
    let mutable seen = Set.empty<string>
    let mutable library = Map.empty<string, ShaderDefinition>
    for definition in definitions do
        if failure.IsNone then
            match validateDefinition definition with
            | Error reason -> failure <- Some reason
            | Ok () ->
                let name = trimName definition.Name
                if seen.Contains name then
                    failure <- Some (sprintf "shader definition '%s' is duplicated" name)
                else
                    seen <- seen.Add name
                    library <- Map.add name definition library
    match failure with
    | Some reason -> Error reason
    | None -> Ok library

let definitions (library: ShaderLibrary) : ShaderDefinition list =
    library |> Map.toList |> List.map snd

let names (library: ShaderLibrary) : string list =
    library |> Map.toList |> List.map fst

let tryFind (name: string) (library: ShaderLibrary) : ShaderDefinition option =
    Map.tryFind (trimName name) library

let private addValidated (definition: ShaderDefinition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    match validateDefinition definition with
    | Error reason -> Error reason
    | Ok () ->
    let name = trimName definition.Name
    if Map.containsKey name library then Error (sprintf "shader definition '%s' already exists" name) else
    Ok (Map.add name { definition with Name = name } library)

let tryAddDefinition (definition: ShaderDefinition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    addValidated definition library

let tryCreate (name: string) (program: Surface.Program) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match validateName trimmed with
    | Error reason -> Error reason
    | Ok () -> tryAddDefinition { Name = trimmed; Program = program } library

/// Program family name used in diagnostics.
let programKindName (program: Surface.Program) : string =
    match program with
    | Surface.Static (Surface.Standard _) -> "Standard"
    | Surface.Static (Surface.Window _) -> "Window"
    | Surface.Static (Surface.Grass _) -> "Grass"
    | Surface.Actor Surface.AnimeActor -> "AnimeActor"

let private sameProgramKind (a: Surface.Program) (b: Surface.Program) : bool =
    String.Equals(programKindName a, programKindName b, StringComparison.Ordinal)

let private replaceValidated (existing: ShaderDefinition) (program: Surface.Program) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let updated = { existing with Program = program }
    match validateDefinition updated with
    | Error reason -> Error reason
    | Ok () ->
    if updated = existing then Ok library
    else Ok (Map.add existing.Name updated library)

/// Program-preserving edit: a definition keeps its program, so an edit naming a different program
/// kind is refused and the caller must create a definition or use a Standard ↔ Grass conversion.
let tryEdit (name: string) (program: Surface.Program) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing ->
    if not (sameProgramKind existing.Program program) then
        Error (sprintf "shader definition '%s': cannot change program from %s to %s; create a new definition and reassign instead" trimmed (programKindName existing.Program) (programKindName program))
    else
    replaceValidated existing program library

let tryEditStandard (name: string) (ground: Surface.Ground) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    tryEdit name (Surface.Static (Surface.Standard ground)) library

let tryEditWindow (name: string) (inside: Vector3) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    tryEdit name (Surface.Static (Surface.Window inside)) library

let tryEditGrass (name: string) (ground: Surface.Ground) (effect: Grass.GrassEffect) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    tryEdit name (Surface.Static (Surface.Grass (ground, effect))) library

/// In-place Standard → Grass conversion: identity, ground, channels, bindings and paint are kept
/// and the grass effect starts at its defaults.
let convertToGrass (name: string) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing ->
    match existing.Program with
    | Surface.Static (Surface.Standard ground) ->
        replaceValidated existing (Surface.Static (Surface.Grass (ground, Grass.defaultEffect))) library
    | _ -> Error (sprintf "shader definition '%s': only a Standard definition can add grass" trimmed)

/// In-place Grass → Standard conversion: discards only the grass effect.
let convertToStandard (name: string) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing ->
    match existing.Program with
    | Surface.Static (Surface.Grass (ground, _)) ->
        replaceValidated existing (Surface.Static (Surface.Standard ground)) library
    | _ -> Error (sprintf "shader definition '%s': only a Grass definition can remove grass" trimmed)

let tryDuplicate (name: string) (newName: string) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let sourceName = trimName name
    let targetName = trimName newName
    match Map.tryFind sourceName library with
    | None -> Error (sprintf "unknown shader definition '%s'" sourceName)
    | Some source ->
    match validateName targetName with
    | Error reason -> Error reason
    | Ok () ->
    if Map.containsKey targetName library then Error (sprintf "shader definition '%s' already exists" targetName) else
    Ok (Map.add targetName { source with Name = targetName } library)

let tryRename (name: string) (newName: string) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let oldName = trimName name
    let targetName = trimName newName
    match Map.tryFind oldName library with
    | None -> Error (sprintf "unknown shader definition '%s'" oldName)
    | Some existing ->
    match validateName targetName with
    | Error reason -> Error reason
    | Ok () ->
    if Map.containsKey targetName library then Error (sprintf "shader definition '%s' already exists" targetName) else
    let renamed = { existing with Name = targetName }
    let without = Map.remove oldName library
    Ok (Map.add targetName renamed without)

let tryRemove (name: string) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    if Map.containsKey trimmed library then Ok (Map.remove trimmed library)
    else Error (sprintf "unknown shader definition '%s'" trimmed)

// ── reference rewriting ──

let rewriteShaderName (oldName: string) (newName: string) (name: string option) : string option =
    match name with
    | Some current when String.Equals(trimName current, trimName oldName, StringComparison.Ordinal) -> Some newName
    | _ -> name

let rewriteStaticReference (oldName: string) (newName: string) (reference: Surface.StaticShaderReference option) : Surface.StaticShaderReference option =
    match reference with
    | Some (Surface.StaticShaderReference current) when String.Equals(trimName current, trimName oldName, StringComparison.Ordinal) ->
        Some (Surface.StaticShaderReference newName)
    | _ -> reference

let rewriteActorReference (oldName: string) (newName: string) (reference: Surface.ActorShaderReference option) : Surface.ActorShaderReference option =
    match reference with
    | Some (Surface.ActorShaderReference current) when String.Equals(trimName current, trimName oldName, StringComparison.Ordinal) ->
        Some (Surface.ActorShaderReference newName)
    | _ -> reference

let rewriteAssignment (oldName: string) (newName: string) (assignment: Surface.StaticAssignment) : Surface.StaticAssignment =
    { assignment with Shader = rewriteStaticReference oldName newName assignment.Shader }

let rewriteAssignments (oldName: string) (newName: string) (assignments: Surface.Assignments) : Surface.Assignments =
    { Whole = Option.map (rewriteAssignment oldName newName) assignments.Whole
      Slots = assignments.Slots |> Array.map (fun slot -> { slot with Assignment = rewriteAssignment oldName newName slot.Assignment }) }

let rewritePartSurfaces (oldName: string) (newName: string) (parts: Surface.PartSurface array) : Surface.PartSurface array =
    parts |> Array.map (fun part -> { part with Assignments = rewriteAssignments oldName newName part.Assignments })

// ── texture references and usage ──

let private rewriteTextureValue (oldName: string) (newName: string) (texture: Surface.LayeredTexture) : Surface.LayeredTexture =
    if String.Equals(TextureLibrary.trimName texture.Resource, TextureLibrary.trimName oldName, StringComparison.Ordinal) then
        { texture with Resource = newName }
    else texture

let private rewriteChannelDefinition (oldName: string) (newName: string) (definition: Surface.ChannelDefinition) : Surface.ChannelDefinition =
    match definition with
    | Surface.Blend (name, Some texture) -> Surface.Blend (name, Some (rewriteTextureValue oldName newName texture))
    | other -> other

let rewriteGroundTexture (oldName: string) (newName: string) (ground: Surface.Ground) : Surface.Ground =
    { ground with
        Base =
            match ground.Base with
            | Surface.ImportedBase -> Surface.ImportedBase
            | Surface.ProjectBase texture -> Surface.ProjectBase (rewriteTextureValue oldName newName texture)
        Channels =
            { Red = rewriteChannelDefinition oldName newName ground.Channels.Red
              Green = rewriteChannelDefinition oldName newName ground.Channels.Green
              Blue = rewriteChannelDefinition oldName newName ground.Channels.Blue
              Alpha = rewriteChannelDefinition oldName newName ground.Channels.Alpha } }

let rewriteProgramTexture (oldName: string) (newName: string) (program: Surface.Program) : Surface.Program =
    match program with
    | Surface.Static (Surface.Standard ground) -> Surface.Static (Surface.Standard (rewriteGroundTexture oldName newName ground))
    | Surface.Static (Surface.Grass (ground, effect)) -> Surface.Static (Surface.Grass (rewriteGroundTexture oldName newName ground, effect))
    | Surface.Static (Surface.Window _)
    | Surface.Actor Surface.AnimeActor -> program

let rewriteTextureName (oldName: string) (newName: string) (library: ShaderLibrary) : ShaderLibrary =
    library
    |> Map.map (fun _ definition -> { definition with Program = rewriteProgramTexture oldName newName definition.Program })

let definitionsUsingTexture (textureName: string) (library: ShaderLibrary) : string list =
    let trimmed = TextureLibrary.trimName textureName
    library
    |> Map.toList
    |> List.filter (fun (_, definition) ->
        Surface.programTextures definition.Program
        |> List.exists (fun texture -> String.Equals(TextureLibrary.trimName texture.Resource, trimmed, StringComparison.Ordinal)))
    |> List.map fst

let textureUses (library: ShaderLibrary) : (string * string) list =
    library
    |> Map.toList
    |> List.collect (fun (definitionName, definition) ->
        Surface.programTextures definition.Program
        |> List.map (fun texture -> TextureLibrary.trimName texture.Resource, definitionName))

// ── resolution ──

/// Definition names whose presence or any authored field differs between two library values.
let changedDefinitions (previous: ShaderLibrary) (next: ShaderLibrary) : Set<string> =
    let names =
        Seq.append (Map.keys previous) (Map.keys next)
        |> Set.ofSeq
    names |> Set.filter (fun name -> Map.tryFind name previous <> Map.tryFind name next)

/// Definition names whose program differs; settings inside the same program still count as a
/// program change because the whole program value is compared.
let changedPrograms (previous: ShaderLibrary) (next: ShaderLibrary) : Set<string> =
    let names =
        Seq.append (Map.keys previous) (Map.keys next)
        |> Set.ofSeq
    names
    |> Set.filter (fun name ->
        match Map.tryFind name previous, Map.tryFind name next with
        | Some before, Some after -> before.Program <> after.Program
        | None, None -> false
        | _ -> true)

let private applyOverride (definition: ShaderDefinition) (overrideInside: Vector3 option) : Result<ResolvedShader, string> =
    match Surface.windowInside definition.Program with
    | ValueNone ->
        match overrideInside with
        | None -> Ok { Definition = definition; Effective = definition.Program }
        | Some _ -> Error (sprintf "inside override requires a Window definition; definition '%s' is not a Window" definition.Name)
    | ValueSome defaultInside ->
    let inside = defaultArg overrideInside defaultInside
    match Surface.validateInside inside with
    | Error reason -> Error (sprintf "definition '%s': %s" definition.Name reason)
    | Ok () -> Ok { Definition = definition; Effective = Surface.Static (Surface.Window inside) }

/// Resolve a chain of assignments from the nearest scope outward. The first scope naming a
/// definition fixes the definition; overrides are taken from the nearest scope up to and including
/// that scope, so an explicit shader selection is independent of its parent.
let resolveChain (library: ShaderLibrary) (scopes: Surface.StaticAssignment option list) : Result<ResolvedShader, string> =
    let mutable selection : (int * string) option = None
    let mutable i = 0
    for scope in scopes do
        if selection.IsNone then
            match scope with
            | None -> ()
            | Some assignment ->
            match assignment.Shader with
            | Some (Surface.StaticShaderReference name) when not (String.IsNullOrWhiteSpace name) -> selection <- Some (i, trimName name)
            | Some (Surface.StaticShaderReference _) -> selection <- Some (i, "")
            | None -> ()
        i <- i + 1
    match selection with
    | None -> Error "no shader definition selected"
    | Some (_, "") -> Error "shader definition name must be nonblank"
    | Some (selectionIndex, name) ->
    match Map.tryFind name library with
    | None -> Error (sprintf "unknown shader definition '%s'" name)
    | Some definition ->
    let mutable overrideInside = None
    let mutable j = 0
    for scope in scopes do
        if j <= selectionIndex && overrideInside.IsNone then
            match scope with
            | Some assignment -> overrideInside <- assignment.Overrides.Inside
            | None -> ()
        j <- j + 1
    applyOverride definition overrideInside

/// Resolve an environment layer's own selection.
let resolveLayer (library: ShaderLibrary) (layer: Surface.StaticAssignment) : Result<ResolvedShader, string> =
    resolveChain library [ Some layer ]

/// Resolve an environment part (no material slot) with layer inheritance.
let resolvePart (library: ShaderLibrary) (layer: Surface.StaticAssignment) (part: Surface.StaticAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ part; Some layer ]

/// Resolve an environment material slot with layer/part inheritance.
let resolveSlot (library: ShaderLibrary) (layer: Surface.StaticAssignment) (part: Surface.StaticAssignment option) (slot: Surface.StaticAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ slot; part; Some layer ]

/// Resolve a standalone prop's whole assignment.
let resolvePropWhole (library: ShaderLibrary) (whole: Surface.StaticAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ whole ]

/// Resolve a standalone prop's material slot with whole inheritance.
let resolvePropSlot (library: ShaderLibrary) (whole: Surface.StaticAssignment option) (slot: Surface.StaticAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ slot; whole ]

/// Whether an assignment chain names a definition currently in the library (used for registration/reload).
let resolveAssignedName (library: ShaderLibrary) (name: string) : ShaderDefinition option =
    tryFind name library

/// Resolve one actor's optional reference, enforcing the actor family.
let resolveActor (library: ShaderLibrary) (reference: Surface.ActorShaderReference option) : Result<ShaderDefinition, string> =
    match reference with
    | None -> Error "actor has no shader definition selected"
    | Some (Surface.ActorShaderReference raw) when String.IsNullOrWhiteSpace raw -> Error "actor has no shader definition selected"
    | Some (Surface.ActorShaderReference raw) ->
    match Map.tryFind (trimName raw) library with
    | None -> Error (sprintf "unknown shader definition '%s'" (trimName raw))
    | Some definition ->
    match definition.Program with
    | Surface.Actor Surface.AnimeActor -> Ok definition
    | _ -> Error (sprintf "shader definition '%s' is not compatible with actors; actors require an AnimeActor definition" definition.Name)

/// Validate the optional project default actor shader.
let validateDefaultActorShader (library: ShaderLibrary) (reference: Surface.ActorShaderReference option) : Result<unit, string> =
    match reference with
    | None -> Ok ()
    | Some (Surface.ActorShaderReference raw) ->
    match resolveActor library reference with
    | Ok _ -> Ok ()
    | Error reason -> Error (sprintf "default actor shader '%s': %s" (trimName raw) reason)

/// The definition a scope chain resolves to in a library, or None when it does not resolve.
let effectiveDefinitionName (library: ShaderLibrary) (scopes: Surface.StaticAssignment option list) : string option =
    match resolveChain library scopes with
    | Ok resolved -> Some resolved.Definition.Name
    | Error _ -> None

/// Drop only overrides made incompatible by a shader switch or selection clear. Returns the adjusted
/// assignments and human-readable warnings for the overrides removed; unrelated errors are retained.
let pruneAssignments (library: ShaderLibrary) (parent: Surface.StaticAssignment option) (assignments: Surface.Assignments) : Surface.Assignments * string list =
    let warnings = ResizeArray<string>()
    let prune (scope: int voption) (assignment: Surface.StaticAssignment) (whole: Surface.StaticAssignment option) : Surface.StaticAssignment option =
        match resolveChain library [ Some assignment; whole; parent ] with
        | Ok _ -> if Surface.hasStaticAssignment assignment then Some assignment else None
        | Error reason when assignment.Overrides.Inside.IsSome && reason.Contains("inside override") ->
            do warnings.Add (Surface.staticAssignmentIssueLabel scope assignment reason)
            let next = { assignment with Overrides = Surface.emptyOverrides }
            if Surface.hasStaticAssignment next then Some next else None
        | Error _ -> if Surface.hasStaticAssignment assignment then Some assignment else None
    let whole = assignments.Whole |> Option.bind (fun assignment -> prune ValueNone assignment None)
    let slots =
        assignments.Slots
        |> Array.choose (fun slot ->
            match prune (ValueSome slot.MaterialIndex) slot.Assignment assignments.Whole with
            | Some next when next <> slot.Assignment -> Some { slot with Assignment = next }
            | Some _ -> Some slot
            | None -> None)
    { Whole = whole; Slots = slots }, List.ofSeq warnings
