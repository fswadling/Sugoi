module ShaderUsage

// Cached shader usage discovery and formatted conversion notices (specs 124/125).
// Lives before Selection/SurfaceEditor so per-frame composition controls reuse the
// ShaderUsageCache instead of rebuilding project uses every frame.

open System

let private zoneRegions (state: GameplayState.GameplayState) : (string * Zone.Zone) list =
    [ for KeyValue (name, zone) in state.Zones -> name, zone ]

/// All shader uses across live zones and registered scenarios, cached until a relevant authored
/// input changes (library, default, scenarios, undo stack or zone count).
let allUsesCached (state: byref<GameplayState.GameplayState>) : ShaderUses.ShaderUse list =
    match state.Editor.ShaderUsageCache with
    | Some current when
        obj.ReferenceEquals(current.Library, state.Shaders)
        && current.DefaultActorShader = state.DefaultActorShader
        && obj.ReferenceEquals(current.Scenarios, state.Scenarios)
        && obj.ReferenceEquals(current.Undo, state.Editor.Undo)
        && current.ZoneCount = state.Zones.Count -> current.Uses
    | _ ->
        let uses = ShaderUses.allUses (zoneRegions state) state.Scenarios state.DefaultActorShader
        state.Editor <-
            { state.Editor with
                ShaderUsageCache =
                    Some { Library = state.Shaders
                           DefaultActorShader = state.DefaultActorShader
                           Scenarios = state.Scenarios
                           Undo = state.Editor.Undo
                           ZoneCount = state.Zones.Count
                           Uses = uses
                           FormattedDefinition = None
                           FormattedLines = []
                           FormattedHeader = ""
                           ConversionDefinition = None
                           ConversionWarningLines = [] } }
        uses

let private formatUsage (u: ShaderUses.ShaderUse) : string =
    let where =
        match u.Origin, u.Scenario, u.Zone with
        | ShaderUses.Live, _, Some zone -> sprintf "live zone '%s'" zone
        | ShaderUses.Live, _, None -> "live"
        | ShaderUses.Scenario, Some scenario, Some zone -> sprintf "scenario '%s' zone '%s'" scenario zone
        | ShaderUses.Scenario, Some scenario, None -> sprintf "scenario '%s'" scenario
        | ShaderUses.Scenario, None, _ -> "scenario"
        | ShaderUses.Project, _, _ -> "project"
    sprintf "  %s %s (%s)" where u.Owner u.TargetStatus

let private cachedDefinitionMatches (cached: string option) (name: string) : bool =
    match cached with
    | Some value -> String.Equals(value, name, StringComparison.Ordinal)
    | None -> false

/// Formatted header and usage display strings for one definition, cached alongside the usage
/// discovery until the definition selection or a relevant authored input changes.
let usageDisplayCached (state: byref<GameplayState.GameplayState>) (name: string) : struct (string * string list) =
    let uses = allUsesCached &state
    let trimmed = name.Trim()
    match state.Editor.ShaderUsageCache with
    | Some current when cachedDefinitionMatches current.FormattedDefinition trimmed -> struct (current.FormattedHeader, current.FormattedLines)
    | Some current ->
        let lines =
            uses
            |> List.filter (fun item -> String.Equals(item.Definition, trimmed, StringComparison.Ordinal))
            |> List.map formatUsage
        let header = sprintf "Used by %d reference(s)" lines.Length
        state.Editor <-
            { state.Editor with
                ShaderUsageCache =
                    Some { current with
                            FormattedDefinition = Some trimmed
                            FormattedLines = lines
                            FormattedHeader = header } }
        struct (header, lines)
    | None -> struct ("Used by 0 reference(s)", [])

let usageLinesCached (state: byref<GameplayState.GameplayState>) (name: string) : string list =
    let struct (_, lines) = usageDisplayCached &state name
    lines

let private actorDefaultUsesFor (name: string) (uses: ShaderUses.ShaderUse list) : ShaderUses.ShaderUse list =
    let trimmed = name.Trim()
    uses
    |> List.filter (fun item ->
        String.Equals(item.Definition, trimmed, StringComparison.Ordinal)
        && (item.TargetStatus = "Actor" || item.TargetStatus = "Default"))

let private useContext (item: ShaderUses.ShaderUse) : string =
    match item.Origin, item.Scenario, item.Zone with
    | ShaderUses.Live, _, Some zone -> sprintf "live zone '%s' %s" zone item.Owner
    | ShaderUses.Live, _, None -> sprintf "live %s" item.Owner
    | ShaderUses.Scenario, Some scenario, Some zone -> sprintf "scenario '%s' zone '%s' %s" scenario zone item.Owner
    | ShaderUses.Scenario, Some scenario, None -> sprintf "scenario '%s' %s" scenario item.Owner
    | ShaderUses.Scenario, None, _ -> sprintf "scenario %s" item.Owner
    | ShaderUses.Project, _, _ -> item.Owner

/// Compute the conversion notice from an already-collected use list.
let private conversionNoticeForUses (state: GameplayState.GameplayState) (name: string) (uses: ShaderUses.ShaderUse list) : string option =
    let trimmed = name.Trim()
    match ShaderLibrary.tryFind trimmed state.Shaders with
    | Some current when Surface.isActorEligible current.Composition ->
        let actorUses = actorDefaultUsesFor trimmed uses
        if actorUses.IsEmpty then
            Some (sprintf "Switching '%s' to this composition removes actor settings (face lighting and outlines)." trimmed)
        else
            let contexts = actorUses |> List.map useContext |> String.concat "; "
            Some (sprintf "Cannot switch '%s' to this composition while referenced by %s." trimmed contexts)
    | _ -> None

/// Short summary plus one separate usage line per affected actor/default use, so a narrow
/// panel does not clip the whole warning before the important context.
let private conversionWarningLinesForUses (state: GameplayState.GameplayState) (name: string) (uses: ShaderUses.ShaderUse list) : string list =
    let trimmed = name.Trim()
    match ShaderLibrary.tryFind trimmed state.Shaders with
    | Some current when Surface.isActorEligible current.Composition ->
        let actorUses = actorDefaultUsesFor trimmed uses
        if actorUses.IsEmpty then
            [ sprintf "Warning: Switching '%s' to this composition removes actor settings (face lighting and outlines)." trimmed ]
        else
            (sprintf "Warning: Cannot switch '%s' to this composition; referenced by %d actor use(s):" trimmed actorUses.Length)
            :: [ for item in actorUses -> sprintf "  %s" (useContext item) ]
    | _ -> []

/// Inline warning/refusal shown before a composition switch that would remove actor settings.
let compositionConversionNotice (state: GameplayState.GameplayState) (name: string) (candidate: Surface.Composition) : string option =
    match ShaderLibrary.tryFind name state.Shaders with
    | Some current when Surface.isActorEligible current.Composition && not (Surface.isActorEligible candidate) ->
        let uses = ShaderUses.usesOfDefinition name (zoneRegions state) state.Scenarios state.DefaultActorShader
        conversionNoticeForUses state name uses
    | _ -> None

/// Fully formatted warning lines for the Shaders panel's composition controls, cached so drawing
/// a compatible definition's controls allocates nothing per frame. The same warning covers PBR and
/// window-fade conversions because both remove actor settings from an eligible cel definition.
let conversionWarningLinesCached (state: byref<GameplayState.GameplayState>) (name: string) : string list =
    let uses = allUsesCached &state
    let trimmed = name.Trim()
    match state.Editor.ShaderUsageCache with
    | Some current when cachedDefinitionMatches current.ConversionDefinition trimmed -> current.ConversionWarningLines
    | Some current ->
        let lines = conversionWarningLinesForUses state trimmed uses
        state.Editor <-
            { state.Editor with
                ShaderUsageCache =
                    Some { current with
                            ConversionDefinition = Some trimmed
                            ConversionWarningLines = lines } }
        lines
    | None -> []
