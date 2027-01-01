module ShaderLibrary

// Project shader library (spec 124): named definitions shared by every scenario and zone, plus
// assignment reference resolution and the pure required-program query. Pure values only.

open System
open System.Numerics
open Prime
open Surface

type ShaderDefinition =
    { Name : string
      Composition : Surface.Composition
      ActorSettings : ActorSettings option }

/// Ordered by exact trimmed case-sensitive name.
type ShaderLibrary = Map<string, ShaderDefinition>

/// One fully resolved assignment: the chosen definition and the composition with its effective
/// inside direction already substituted.
type ResolvedShader =
    { Definition : ShaderDefinition
      Effective : Surface.Composition }

let empty : ShaderLibrary = Map.empty

let trimName (name: string) : string = name.Trim()

/// Names must be nonblank, trimmed, and survive the project manifest's S-syntax codec unchanged.
let validateName (name: string) : Result<unit, string> =
    Surface.validateSymbolicName "shader definition name" name

let validateDefinition (definition: ShaderDefinition) : Result<unit, string> =
    match validateName definition.Name with
    | Error reason -> Error reason
    | Ok () ->
        match Surface.validateComposition definition.Composition with
        | Error reason -> Error (sprintf "shader definition '%s': %s" (trimName definition.Name) reason)
        | Ok () ->
        match Surface.isActorEligible definition.Composition, definition.ActorSettings with
        | true, Some _ -> Ok ()
        | true, None -> Error (sprintf "shader definition '%s': actor-compatible definitions require actor settings" (trimName definition.Name))
        | false, None -> Ok ()
        | false, Some _ -> Error (sprintf "shader definition '%s': actor settings are only valid on imported cel definitions" (trimName definition.Name))

let validateDefinitionWith (textures: TextureLibrary.TextureLibrary) (definition: ShaderDefinition) : Result<unit, string> =
    match validateDefinition definition with
    | Error reason -> Error reason
    | Ok () ->
    let rec validateExpression (expression: Surface.Expression) : Result<unit, string> =
        match expression with
        | Surface.Imported -> Ok ()
        | Surface.WindowFade (inner, _) -> validateExpression inner
        | Surface.Texture (resource, _) ->
            let trimmed = TextureLibrary.trimName resource
            if (TextureLibrary.tryFind trimmed textures).IsSome then Ok ()
            else Error (sprintf "unknown texture resource '%s'" trimmed)
        | Surface.Layered layered ->
            let checkTexture (texture: Surface.LayeredTexture) =
                let trimmed = TextureLibrary.trimName texture.Resource
                if (TextureLibrary.tryFind trimmed textures).IsSome then Ok ()
                else Error (sprintf "unknown texture resource '%s'" trimmed)
            let baseResult =
                match layered.Base with
                | Surface.ImportedBase -> Ok ()
                | Surface.ProjectBase texture -> checkTexture texture
            match baseResult with
            | Error reason -> Error reason
            | Ok () ->
            let mutable failure = None
            let mutable i = 0
            let channels = Surface.layeredChannels layered
            while failure.IsNone && i < channels.Length do
                let _, texture = channels.[i]
                match checkTexture texture with
                | Error reason -> failure <- Some (sprintf "%s layer: %s" (SplatMap.channelName (fst channels.[i])) reason)
                | Ok () -> ()
                i <- i + 1
            match failure with
            | Some reason -> Error reason
            | None -> Ok ()
    match validateExpression definition.Composition.Surface with
    | Error reason -> Error (sprintf "shader definition '%s': %s" (trimName definition.Name) reason)
    | Ok () -> Ok ()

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

let actorSettingsFor (composition: Surface.Composition) : ActorSettings option =
    if Surface.isActorEligible composition then Some Surface.defaultActorSettings else None

let isActorCompatible (definition: ShaderDefinition) : bool =
    Surface.isActorEligible definition.Composition && definition.ActorSettings.IsSome

let actorSettingsOf (definition: ShaderDefinition) : ActorSettings =
    match definition.ActorSettings with
    | Some settings -> settings
    | None -> invalidOp (sprintf "shader definition '%s' has no actor settings" definition.Name)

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
    | Ok () -> tryAddDefinition { Name = trimmed; Composition = composition; ActorSettings = actorSettingsFor composition } library

let private tryEditCore (allowGrassRemoval: bool) (name: string) (composition: Surface.Composition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing ->
    let configuredGrass =
        match existing.Composition.Surface with
        | Surface.Layered layered -> layered.Grass.IsSome
        | _ -> false
    let stillLayered =
        match composition.Surface with
        | Surface.Layered _ -> true
        | _ -> false
    if configuredGrass && not stillLayered && not allowGrassRemoval then
        Error (sprintf "shader definition '%s': grass is configured; remove grass before switching away from a layered surface" trimmed)
    else
    let settings =
        if Surface.isActorEligible composition then
            if Surface.isActorEligible existing.Composition then existing.ActorSettings else actorSettingsFor composition
        else None
    let updated = { existing with Composition = composition; ActorSettings = settings }
    match validateDefinition updated with
    | Error reason -> Error reason
    | Ok () ->
    if updated = existing then Ok library
    else Ok (Map.add trimmed updated library)

let tryEdit (name: string) (composition: Surface.Composition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    tryEditCore false name composition library

/// Explicit Remove-grass edit: allows the grass-only layered surface to convert back to its
/// equivalent imported/texture expression. Every other validation still applies.
let tryEditRemovingGrass (name: string) (composition: Surface.Composition) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    tryEditCore true name composition library

/// Change the actor face-lighting/outline choices on a compatible definition.
let trySetActorSettings (name: string) (settings: ActorSettings) (library: ShaderLibrary) : Result<ShaderLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown shader definition '%s'" trimmed)
    | Some existing when not (Surface.isActorEligible existing.Composition) ->
        Error (sprintf "shader definition '%s' is not compatible with actors; actor settings require imported cel" trimmed)
    | Some existing ->
        let updated = { existing with ActorSettings = Some settings }
        if updated = existing then Ok library else Ok (Map.add trimmed updated library)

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

let rewriteAssignment (oldName: string) (newName: string) (assignment: Surface.ShaderAssignment) : Surface.ShaderAssignment =
    match rewriteShaderName oldName newName assignment.Shader with
    | Some next when next <> Option.defaultValue "" assignment.Shader -> { assignment with Shader = Some next }
    | _ -> assignment

let rewriteAssignments (oldName: string) (newName: string) (assignments: Surface.Assignments) : Surface.Assignments =
    { Whole = Option.map (rewriteAssignment oldName newName) assignments.Whole
      Slots = assignments.Slots |> Array.map (fun slot -> { slot with Assignment = rewriteAssignment oldName newName slot.Assignment }) }

let rewritePartSurfaces (oldName: string) (newName: string) (parts: Surface.PartSurface array) : Surface.PartSurface array =
    parts |> Array.map (fun part -> { part with Assignments = rewriteAssignments oldName newName part.Assignments })

// ── texture references and usage ──

let rec private rewriteTextureExpression (oldName: string) (newName: string) (expression: Surface.Expression) : Surface.Expression =
    match expression with
    | Surface.Imported -> Surface.Imported
    | Surface.WindowFade (inner, inside) -> Surface.WindowFade (rewriteTextureExpression oldName newName inner, inside)
    | Surface.Texture (resource, tileMetres) ->
        if String.Equals(TextureLibrary.trimName resource, TextureLibrary.trimName oldName, StringComparison.Ordinal) then
            Surface.Texture (newName, tileMetres)
        else expression
    | Surface.Layered layered ->
        let rewriteTexture (texture: Surface.LayeredTexture) =
            if String.Equals(TextureLibrary.trimName texture.Resource, TextureLibrary.trimName oldName, StringComparison.Ordinal) then
                { texture with Resource = newName }
            else texture
        let baseTexture =
            match layered.Base with
            | Surface.ImportedBase -> Surface.ImportedBase
            | Surface.ProjectBase texture -> Surface.ProjectBase (rewriteTexture texture)
        Surface.Layered
            { layered with
                Base = baseTexture
                Red = Option.map rewriteTexture layered.Red
                Green = Option.map rewriteTexture layered.Green
                Blue = Option.map rewriteTexture layered.Blue
                Alpha = Option.map rewriteTexture layered.Alpha }

let rewriteTextureName (oldName: string) (newName: string) (library: ShaderLibrary) : ShaderLibrary =
    library
    |> Map.map (fun _ definition ->
        { definition with Composition = { definition.Composition with Surface = rewriteTextureExpression oldName newName definition.Composition.Surface } })

let definitionsUsingTexture (textureName: string) (library: ShaderLibrary) : string list =
    let trimmed = TextureLibrary.trimName textureName
    let textureMatches (texture: Surface.LayeredTexture) =
        String.Equals(TextureLibrary.trimName texture.Resource, trimmed, StringComparison.Ordinal)
    let rec uses (expression: Surface.Expression) : bool =
        match expression with
        | Surface.Imported -> false
        | Surface.WindowFade (inner, _) -> uses inner
        | Surface.Texture (resource, _) -> String.Equals(TextureLibrary.trimName resource, trimmed, StringComparison.Ordinal)
        | Surface.Layered layered ->
            (match layered.Base with Surface.ProjectBase texture -> textureMatches texture | Surface.ImportedBase -> false) ||
            (Surface.layeredChannels layered |> List.exists (fun (_, texture) -> textureMatches texture))
    library
    |> Map.toList
    |> List.filter (fun (_, definition) -> uses definition.Composition.Surface)
    |> List.map fst

let textureUses (library: ShaderLibrary) : (string * string) list =
    let rec collect (definitionName: string) (expression: Surface.Expression) : (string * string) list =
        match expression with
        | Surface.Imported -> []
        | Surface.WindowFade (inner, _) -> collect definitionName inner
        | Surface.Texture (resource, _) -> [ TextureLibrary.trimName resource, definitionName ]
        | Surface.Layered layered ->
            let baseUses =
                match layered.Base with
                | Surface.ImportedBase -> []
                | Surface.ProjectBase texture -> [ TextureLibrary.trimName texture.Resource, definitionName ]
            baseUses @ (Surface.layeredChannels layered |> List.map (fun (_, texture) -> TextureLibrary.trimName texture.Resource, definitionName))
    library
    |> Map.toList
    |> List.collect (fun (definitionName, definition) -> collect definitionName definition.Composition.Surface)

// ── resolution ──

/// Every static technique a composition can resolve to. A fade definition contributes both its
/// window technique and its base-lighting technique because opaque or ineligible submeshes omit the fade.
let techniquesForComposition (composition: Surface.Composition) : Set<Surface.Technique> =
    match composition.Surface, composition.Lighting with
    | Surface.Imported, Surface.Pbr -> Set.ofList [ Surface.StaticPbr ]
    | Surface.Imported, Surface.Cel -> Set.ofList [ Surface.StaticCel ]
    | Surface.WindowFade _, Surface.Pbr -> Set.ofList [ Surface.StaticWindowPbr; Surface.StaticPbr ]
    | Surface.WindowFade _, Surface.Cel -> Set.ofList [ Surface.StaticWindowCel; Surface.StaticCel ]
    | Surface.Texture _, Surface.Pbr -> Set.ofList [ Surface.StaticTexturePbr ]
    | Surface.Texture _, Surface.Cel -> Set.ofList [ Surface.StaticTextureCel ]
    | Surface.Layered _, Surface.Pbr -> Set.ofList [ Surface.StaticLayeredPbr ]
    | Surface.Layered _, Surface.Cel -> Set.ofList [ Surface.StaticLayeredCel ]

let requiredTechniquesForDefinition (definition: ShaderDefinition) : Set<Surface.Technique> =
    let staticTechniques = techniquesForComposition definition.Composition
    if Surface.isActorEligible definition.Composition then
        let settings = actorSettingsOf definition
        let actorTechniques =
            if settings.Outlines then Set.ofList [ Surface.ActorCel; Surface.ActorOutline ]
            else Set.ofList [ Surface.ActorCel ]
        Set.union staticTechniques actorTechniques
    else staticTechniques

/// Pure deterministic program-set projection: every distinct technique the library can resolve to.
let requiredPrograms (library: ShaderLibrary) : Set<Surface.Technique> =
    library
    |> Map.toSeq
    |> Seq.collect (fun (_, definition) -> requiredTechniquesForDefinition definition)
    |> Set.ofSeq

/// Definition names whose presence or any authored field differs between two library values.
let changedDefinitions (previous: ShaderLibrary) (next: ShaderLibrary) : Set<string> =
    let names =
        Seq.append (Map.keys previous) (Map.keys next)
        |> Set.ofSeq
    names |> Set.filter (fun name -> Map.tryFind name previous <> Map.tryFind name next)

/// Definition names whose composition differs; settings-only edits do not trigger static refresh.
let changedCompositions (previous: ShaderLibrary) (next: ShaderLibrary) : Set<string> =
    let names =
        Seq.append (Map.keys previous) (Map.keys next)
        |> Set.ofSeq
    names
    |> Set.filter (fun name ->
        match Map.tryFind name previous, Map.tryFind name next with
        | Some before, Some after -> before.Composition <> after.Composition
        | None, None -> false
        | _ -> true)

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
        | Surface.Imported | Surface.Texture _ | Surface.Layered _ -> definition.Composition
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
            | None -> ()
            | Some assignment ->
            match assignment.Shader with
            | Some name when not (String.IsNullOrWhiteSpace name) -> selection <- Some (i, trimName name)
            | Some _ -> selection <- Some (i, "")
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

/// Resolve one actor's optional definition name, enforcing actor compatibility.
let resolveActor (library: ShaderLibrary) (name: string option) : Result<ShaderDefinition, string> =
    match name with
    | None -> Error "actor has no shader definition selected"
    | Some raw when String.IsNullOrWhiteSpace raw -> Error "actor has no shader definition selected"
    | Some raw ->
    match Map.tryFind (trimName raw) library with
    | None -> Error (sprintf "unknown shader definition '%s'" (trimName raw))
    | Some definition when Surface.isActorEligible definition.Composition && definition.ActorSettings.IsSome -> Ok definition
    | Some definition -> Error (sprintf "shader definition '%s' is not compatible with actors; actors require imported cel without a window fade" definition.Name)

/// Validate the optional project default actor shader.
let validateDefaultActorShader (library: ShaderLibrary) (name: string option) : Result<unit, string> =
    match name with
    | None -> Ok ()
    | Some raw ->
    match resolveActor library (Some raw) with
    | Ok _ -> Ok ()
    | Error reason -> Error (sprintf "default actor shader '%s': %s" (trimName raw) reason)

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
