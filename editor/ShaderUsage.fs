module ShaderUsage

// Cached shader usage discovery (specs 124/125, programs spec 132).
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
                           FormattedHeader = "" } }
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
