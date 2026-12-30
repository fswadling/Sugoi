module ShaderLibrary

// Project shader library (spec 124): named definitions shared by every scenario and zone, plus
// assignment reference resolution and the pure required-program query. Pure values only.

open System
open System.Numerics
open Prime
open Surface

type ShaderDefinition =
    { Name : string
      Composition : Surface.Composition }

/// Ordered by exact trimmed case-sensitive name.
type ShaderLibrary = Map<string, ShaderDefinition>

/// One fully resolved assignment: the chosen definition and the composition with its effective
/// inside direction already substituted.
type ResolvedShader =
    { Definition : ShaderDefinition
      Effective : Surface.Composition }

let empty : ShaderLibrary = Map.empty

let trimName (name: string) : string = name.Trim()

/// Prime's pretty printer emits atoms it considers safe without quoting, but its reader treats some
/// of those differently (`#1` parses as a number, `;Glass` as a comment) and it does not escape
/// embedded quotes. Check the actual manifest codec's print/parse round trip rather than enumerate
/// syntax hazards.
let private roundTripsSyntax (name: string) : bool =
    try
        let text = scstring name
        let parsed = scvalue<Symbol> text
        symbolToValue<string> parsed = name
    with _ -> false

/// Names must be nonblank, trimmed, and survive the project manifest's S-syntax codec unchanged.
let validateName (name: string) : Result<unit, string> =
    if String.IsNullOrWhiteSpace name then Error "shader definition name must be nonblank" else
    if not (String.Equals(name, trimName name, StringComparison.Ordinal)) then
        Error (sprintf "shader definition name '%s' must be trimmed" name)
    elif name |> Seq.exists Char.IsControl then
        Error (sprintf "shader definition name '%s' must not contain control characters" name)
    elif name.Contains "##" then
        Error (sprintf "shader definition name '%s' must not contain '##' because editor labels reserve it" name)
    elif not (roundTripsSyntax name) then
        Error (sprintf "shader definition name '%s' cannot round-trip through project S-syntax" name)
    else Ok ()

let validateDefinition (definition: ShaderDefinition) : Result<unit, string> =
    match validateName definition.Name with
    | Error reason -> Error reason
    | Ok () ->
        match Surface.validateComposition definition.Composition with
        | Ok () -> Ok ()
        | Error reason -> Error (sprintf "shader definition '%s': %s" (trimName definition.Name) reason)

let ofList (definitions: ShaderDefinition list) : Result<ShaderLibrary, string> =
    let mutable failure = None
    let mutable seen = Set.empty<string>
    let mutable library = Map.empty<string, ShaderDefinition>
    let mutable i = 0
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
        i <- i + 1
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

let tryCreate (name: string) (composition: Surface.Composition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match validateName trimmed with
    | Error reason -> Error reason
    | Ok () -> tryAddDefinition { Name = trimmed; Composition = composition } library

let tryEdit (name: string) (composition: Surface.Composition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing ->
        let updated = { existing with Composition = composition }
        match validateDefinition updated with
        | Error reason -> Error reason
        | Ok () ->
            if composition = existing.Composition then Ok library
            else Ok (Map.add trimmed updated library)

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

let rewriteAssignment (oldName: string) (newName: string) (assignment: Surface.ShaderAssignment) : Surface.ShaderAssignment =
    match assignment.Shader with
    | Some name when String.Equals(trimName name, trimName oldName, StringComparison.Ordinal) ->
        { assignment with Shader = Some newName }
    | _ -> assignment

let rewriteAssignments (oldName: string) (newName: string) (assignments: Surface.Assignments) : Surface.Assignments =
    { Whole = Option.map (rewriteAssignment oldName newName) assignments.Whole
      Slots = assignments.Slots |> Array.map (fun slot -> { slot with Assignment = rewriteAssignment oldName newName slot.Assignment }) }

let rewritePartSurfaces (oldName: string) (newName: string) (parts: Surface.PartSurface array) : Surface.PartSurface array =
    parts |> Array.map (fun part -> { part with Assignments = rewriteAssignments oldName newName part.Assignments })

// ── resolution ──

/// Every static technique a composition can resolve to. A fade definition contributes both its
/// window technique and its base-lighting technique because opaque or ineligible submeshes omit the fade.
let techniquesForComposition (composition: Surface.Composition) : Set<Surface.Technique> =
    match composition.Surface, composition.Lighting with
    | Surface.Imported, Surface.Pbr -> Set.ofList [ Surface.StaticPbr ]
    | Surface.Imported, Surface.Cel -> Set.ofList [ Surface.StaticCel ]
    | Surface.WindowFade _, Surface.Pbr -> Set.ofList [ Surface.StaticWindowPbr; Surface.StaticPbr ]
    | Surface.WindowFade _, Surface.Cel -> Set.ofList [ Surface.StaticWindowCel; Surface.StaticCel ]

/// Pure deterministic program-set projection: every distinct static technique the library can resolve to.
let requiredPrograms (library: ShaderLibrary) : Set<Surface.Technique> =
    library
    |> Map.toSeq
    |> Seq.collect (fun (_, definition) -> techniquesForComposition definition.Composition)
    |> Set.ofSeq

/// Definition names whose presence or composition differs between two library values.
let changedDefinitions (previous: ShaderLibrary) (next: ShaderLibrary) : Set<string> =
    let names =
        Seq.append (Map.keys previous) (Map.keys next)
        |> Set.ofSeq
    names |> Set.filter (fun name -> Map.tryFind name previous <> Map.tryFind name next)

let private applyOverride (definition: ShaderDefinition) (overrideInside: Vector3 option) : Result<ResolvedShader, string> =
    match Surface.windowInside definition.Composition with
    | ValueNone ->
        match overrideInside with
        | None -> Ok { Definition = definition; Effective = definition.Composition }
        | Some _ -> Error (sprintf "inside override requires a window fade; definition '%s' has no fade" definition.Name)
    | ValueSome defaultInside ->
        let inside = defaultArg overrideInside defaultInside
        match Surface.validateInside inside with
        | Error reason -> Error (sprintf "definition '%s': %s" definition.Name reason)
        | Ok () ->
            let effective =
                match definition.Composition.Surface with
                | Surface.WindowFade (input, _) ->
                    { definition.Composition with Surface = Surface.WindowFade (input, inside) }
                | Surface.Imported -> definition.Composition
            Ok { Definition = definition; Effective = effective }

/// Resolve a chain of assignments from the nearest scope outward. The first scope naming a
/// definition fixes the definition; overrides are taken from the nearest scope up to and including
/// that scope, so an explicit shader selection is independent of its parent.
let resolveChain (library: ShaderLibrary) (scopes: Surface.ShaderAssignment option list) : Result<ResolvedShader, string> =
    let mutable selection : (int * string) option = None
    let mutable i = 0
    for scope in scopes do
        if selection.IsNone then
            match scope with
            | Some assignment ->
                match assignment.Shader with
                | Some name when not (String.IsNullOrWhiteSpace name) -> selection <- Some (i, trimName name)
                | Some _ -> selection <- Some (i, "")
                | None -> ()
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
let resolveLayer (library: ShaderLibrary) (layer: Surface.ShaderAssignment) : Result<ResolvedShader, string> =
    resolveChain library [ Some layer ]

/// Resolve an environment part (no material slot) with layer inheritance.
let resolvePart (library: ShaderLibrary) (layer: Surface.ShaderAssignment) (part: Surface.ShaderAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ part; Some layer ]

/// Resolve an environment material slot with layer/part inheritance.
let resolveSlot (library: ShaderLibrary) (layer: Surface.ShaderAssignment) (part: Surface.ShaderAssignment option) (slot: Surface.ShaderAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ slot; part; Some layer ]

/// Resolve a standalone prop's whole assignment.
let resolvePropWhole (library: ShaderLibrary) (whole: Surface.ShaderAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ whole ]

/// Resolve a standalone prop's material slot with whole inheritance.
let resolvePropSlot (library: ShaderLibrary) (whole: Surface.ShaderAssignment option) (slot: Surface.ShaderAssignment option) : Result<ResolvedShader, string> =
    resolveChain library [ slot; whole ]

/// Whether an assignment chain names a definition currently in the library (used for registration/reload).
let resolveAssignedName (library: ShaderLibrary) (name: string) : ShaderDefinition option =
    tryFind name library

/// The definition a scope chain resolves to in a library, or None when it does not resolve.
let effectiveDefinitionName (library: ShaderLibrary) (scopes: Surface.ShaderAssignment option list) : string option =
    match resolveChain library scopes with
    | Ok resolved -> Some resolved.Definition.Name
    | Error _ -> None

/// Drop only overrides made incompatible by a shader switch or selection clear. Returns the adjusted
/// assignments and human-readable warnings for the overrides removed; unrelated errors are retained.
let pruneAssignments (library: ShaderLibrary) (parent: Surface.ShaderAssignment option) (assignments: Surface.Assignments) : Surface.Assignments * string list =
    let warnings = ResizeArray<string>()
    let prune (scope: int voption) (assignment: Surface.ShaderAssignment) (whole: Surface.ShaderAssignment option) : Surface.ShaderAssignment option =
        match resolveChain library [ Some assignment; whole; parent ] with
        | Ok _ -> if Surface.hasAssignment assignment then Some assignment else None
        | Error reason when assignment.Overrides.Inside.IsSome && reason.Contains("inside override") ->
            do warnings.Add (Surface.assignmentIssueLabel scope assignment reason)
            let next = { assignment with Overrides = Surface.emptyOverrides }
            if Surface.hasAssignment next then Some next else None
        | Error _ -> if Surface.hasAssignment assignment then Some assignment else None
    let whole = assignments.Whole |> Option.bind (fun assignment -> prune ValueNone assignment None)
    let slots =
        assignments.Slots
        |> Array.choose (fun slot ->
            match prune (ValueSome slot.MaterialIndex) slot.Assignment assignments.Whole with
            | Some next when next <> slot.Assignment -> Some { slot with Assignment = next }
            | Some _ -> Some slot
            | None -> None)
    { Whole = whole; Slots = slots }, List.ofSeq warnings
