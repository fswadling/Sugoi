module Benchmark

// Benchmark protocol for SC-005 / the early performance checkpoint (spec 129): CLI preset
// parsing, the fixed warm-up and camera traversal, frame-time sampling and the repeatable
// report. Pure math so argv/timing/path/report are testable headlessly.

open System
open System.Numerics

type Preset =
    | Early
    | Final

[<Literal>]
let WarmUpSeconds = 10.0

[<Literal>]
let TraversalSeconds = 60.0

[<Literal>]
let ReferenceWidth = 1920u

[<Literal>]
let ReferenceHeight = 1080u

[<Literal>]
let TargetFrameMs = 1000.0 / 60.0

[<Literal>]
let PassThresholdPercent = 95.0

let parseArgs (args: string array) : Preset option =
    let has flag = args |> Array.exists (fun arg -> String.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
    if has "--benchmark-early" then Some Early
    elif has "--benchmark-final" then Some Final
    else None

let presetName (preset: Preset) : string =
    match preset with
    | Early -> "early"
    | Final -> "final"

let qualityLabel (quality: Grass.Quality) : string =
    match quality with
    | Grass.Low -> "Low"
    | Grass.Medium -> "Medium"
    | Grass.High -> "High"
    | Grass.Ultra -> "Ultra"

let private parseQualityValue (text: string) : Grass.Quality option =
    match text.Trim().ToLowerInvariant() with
    | "low" -> Some Grass.Low
    | "medium" -> Some Grass.Medium
    | "high" -> Some Grass.High
    | "ultra" -> Some Grass.Ultra
    | _ -> None

/// Optional final-preset grass-quality override for the reference route
/// (`--benchmark-quality low|medium|high|ultra` or `--benchmark-quality=<q>`).
let parseQuality (args: string array) : Result<Grass.Quality option, string> =
    let mutable found : Grass.Quality option = Option.None
    let mutable error : string option = Option.None
    let mutable i = 0
    while i < args.Length do
        let arg = args.[i]
        if String.Equals(arg, "--benchmark-quality", StringComparison.OrdinalIgnoreCase) then
            if i + 1 >= args.Length then error <- Some "--benchmark-quality requires low, medium, high or ultra"
            else
                match parseQualityValue args.[i + 1] with
                | Some quality -> found <- Some quality
                | None -> error <- Some (sprintf "--benchmark-quality '%s' is not low, medium, high or ultra" args.[i + 1])
                i <- i + 1
        elif arg.StartsWith("--benchmark-quality=", StringComparison.OrdinalIgnoreCase) then
            let value = arg.Substring(arg.IndexOf('=') + 1)
            match parseQualityValue value with
            | Some quality -> found <- Some quality
            | None -> error <- Some (sprintf "--benchmark-quality '%s' is not low, medium, high or ultra" value)
        i <- i + 1
    match error with
    | Some reason -> Error reason
    | None -> Ok found

/// Benchmark preset feature switches. Early measures the basic US1 renderer with fixed
/// High-equivalent parameters and representative culling, without wind animation, distance
/// thinning, priority-prefix drawing or quality-UI dependencies; final exercises everything.
[<Struct>]
type PresetConfig =
    { GrassQuality : Grass.Quality
      UsesWind : bool
      UsesDistanceLod : bool
      UsesPriorityPrefix : bool
      UsesQualityUi : bool
      QualityParams : Grass.QualityParams }

let configOf (preset: Preset) (quality: Grass.Quality) : PresetConfig =
    match preset with
    | Early ->
        { GrassQuality = Grass.High
          UsesWind = false
          UsesDistanceLod = false
          UsesPriorityPrefix = false
          UsesQualityUi = false
          QualityParams = { DensityScale = 1.0f; NearRadius = 0.0f; MaxRange = 1.0e6f } }
    | Final ->
        { GrassQuality = quality
          UsesWind = true
          UsesDistanceLod = true
          UsesPriorityPrefix = true
          UsesQualityUi = true
          QualityParams = Grass.qualityParams quality }

/// Cold first-enable completion: the initial visible, eligible patch set is the frame's desired
/// resident set; complete when a non-empty desired set is fully resident.
let coldComplete (desiredCount: int) (residentDesiredCount: int) : bool =
    desiredCount > 0 && residentDesiredCount >= desiredCount

[<Literal>]
let ColdIncompleteError = "cold first-enable generation did not complete before the measured traversal began"

/// Cold first-enable latency is only accepted while the warm-up holds the opening camera pose;
/// once the traversal moves the camera, its desired set no longer represents the opening view.
let coldInWarmUp (elapsedSeconds: float32) (desiredCount: int) (residentDesiredCount: int) : bool =
    elapsedSeconds < float32 WarmUpSeconds && coldComplete desiredCount residentDesiredCount

/// Reference benchmark fixture: a synthetic 100 × 100 m flat meadow at 400 blades/m², independent
/// of whatever scenario/paint the project happens to contain.
[<Literal>]
let ReferenceMeadowMetres = 100.0f

[<Literal>]
let ReferenceDensity = 400.0f

/// Number of 8 m grass patches the reference meadow partitions into (13 × 13).
let referencePatchCount : int =
    let cells = int (Math.Ceiling(float ReferenceMeadowMetres / float Grass.SpatialCellMetres))
    cells * cells

let fixtureShaderName = "BenchmarkGrass"

/// Deterministic 100 × 100 m ground plane geometry (positions, normals, uvs, indices) with an
/// upward-facing +Y normal, used by the benchmark fixture.
let fixturePlane () : float32 array * float32 array * float32 array * int array =
    let size = ReferenceMeadowMetres
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let normals = [| 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 2; 1; 0; 3; 2 |]
    positions, normals, uvs, indices

let fixtureEffect : Grass.GrassEffect =
    { Grass.defaultEffect with Enabled = true; Density = SplatMap.ConstantValue ReferenceDensity }

/// Deterministic nonzero wind for the final benchmark preset; the early preset stays windless.
let fixtureWind : Grass.WindSettings =
    { Grass.defaultWind with DirectionDegrees = 35.0f; SpeedMetresPerSecond = 4.0f; Strength = 0.5f }

let fixtureWindFor (preset: Preset) : Grass.WindSettings =
    if preset = Final then fixtureWind else Grass.defaultWind

let fixtureProgram : Surface.Program =
    Surface.Static (Surface.Grass (Surface.defaultGround, fixtureEffect))

/// Add (or replace) the deterministic benchmark fixture shader in the run's transient library.
let fixtureLibrary (library: ShaderLibrary.ShaderLibrary) : Result<ShaderLibrary.ShaderLibrary, string> =
    let without =
        match ShaderLibrary.tryRemove fixtureShaderName library with
        | Ok stripped -> stripped
        | Error _ -> library
    ShaderLibrary.tryCreate fixtureShaderName fixtureProgram without

/// Multi-map fixture for SC-008/SC-009 measurements: one primary map plus two extra maps, one
/// carrying a painted grass binding (density) and one carrying a painted scalar (roughness).
let fixtureMultiMapShaderName = "BenchmarkMultiMap"

let fixtureExtraGrassMapId = Guid("7f3c4311-f705-4e2e-b07d-f9b5e11ad21b")

let fixtureExtraScalarMapId = Guid("b2c5e8a4-1d3f-4c6a-9e07-2a4d6f8b0c11")

let fixtureMultiMapGrassSource : SplatMap.PaintSource =
    { Map = SplatMap.Extra fixtureExtraGrassMapId; Channel = SplatMap.Red }

let fixtureMultiMapScalarSource : SplatMap.PaintSource =
    { Map = SplatMap.Extra fixtureExtraScalarMapId; Channel = SplatMap.Red }

let fixtureMultiMapGround : Surface.Ground =
    { Surface.defaultGround with
        ExtraMaps =
            [| { Id = fixtureExtraGrassMapId
                 Name = "Grass"
                 Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
               { Id = fixtureExtraScalarMapId
                 Name = "Surface"
                 Channels = { Red = Some "Roughness"; Green = None; Blue = None; Alpha = None } } |]
        Roughness = Some (SplatMap.PaintedValue (fixtureMultiMapScalarSource, Surface.Explicit 0.25f, 1.0f)) }

let fixtureMultiMapEffect : Grass.GrassEffect =
    { fixtureEffect with Density = SplatMap.PaintedValue (fixtureMultiMapGrassSource, 0.0f, ReferenceDensity) }

let fixtureMultiMapProgram : Surface.Program =
    Surface.Static (Surface.Grass (fixtureMultiMapGround, fixtureMultiMapEffect))

/// Add (or replace) the multi-map benchmark fixture shader in the transient library.
let fixtureMultiMapLibrary (library: ShaderLibrary.ShaderLibrary) : Result<ShaderLibrary.ShaderLibrary, string> =
    let without =
        match ShaderLibrary.tryRemove fixtureMultiMapShaderName library with
        | Ok stripped -> stripped
        | Error _ -> library
    ShaderLibrary.tryCreate fixtureMultiMapShaderName fixtureMultiMapProgram without

/// Painted-lighting fixture for SC-009: brightness, transmission and root shades share one extra
/// map's four independent channels.
let fixtureLightingShaderName = "BenchmarkPaintedLighting"

let fixtureLightingMapId = Guid("d58c5f6e-6a1e-4c8f-9d2b-3e7a9c4f1b62")

let fixtureLightingMap : SplatMap.ExtraMap =
    { Id = fixtureLightingMapId
      Name = "Lighting"
      Channels =
        { Red = Some "Transmission"
          Green = Some "Brightness"
          Blue = Some "RootShadeDense"
          Alpha = Some "RootShadeSparse" } }

let private fixtureLightingSource (channel: SplatMap.PaintChannel) : SplatMap.PaintSource =
    { Map = SplatMap.Extra fixtureLightingMapId; Channel = channel }

let fixtureLightingGround : Surface.Ground =
    { Surface.defaultGround with ExtraMaps = [| fixtureLightingMap |] }

let fixtureLightingEffect : Grass.GrassEffect =
    let contrast = Grass.defaultContrast
    let shading = contrast.Shading
    { Grass.defaultEffect with
        Enabled = true
        Density = SplatMap.ConstantValue ReferenceDensity
        Contrast =
            { contrast with
                ClumpBrightness = SplatMap.PaintedValue (fixtureLightingSource SplatMap.Green, 0.7f, 1.1f)
                Shading =
                    { shading with
                        RootShadeSparse = SplatMap.PaintedValue (fixtureLightingSource SplatMap.Alpha, 0.7f, 0.9f)
                        RootShadeDense = SplatMap.PaintedValue (fixtureLightingSource SplatMap.Blue, 0.25f, 0.55f)
                        Transmission = SplatMap.PaintedValue (fixtureLightingSource SplatMap.Red, 0.2f, 1.4f) } } }

let fixtureLightingProgram : Surface.Program =
    Surface.Static (Surface.Grass (fixtureLightingGround, fixtureLightingEffect))

/// Add (or replace) the SC-009 painted-lighting fixture shader in the transient library.
let fixtureLightingLibrary (library: ShaderLibrary.ShaderLibrary) : Result<ShaderLibrary.ShaderLibrary, string> =
    let without =
        match ShaderLibrary.tryRemove fixtureLightingShaderName library with
        | Ok stripped -> stripped
        | Error _ -> library
    ShaderLibrary.tryCreate fixtureLightingShaderName fixtureLightingProgram without

/// Benchmark fixture selection: the original unpainted reference meadow, the SC-008 multi-map
/// fixture and the SC-009 painted-lighting fixture.
type Fixture =
    | Standard
    | MultiMap
    | PaintedLighting

let fixtureName (fixture: Fixture) : string =
    match fixture with
    | Standard -> "standard"
    | MultiMap -> "multi-map"
    | PaintedLighting -> "painted-lighting"

/// Optional `--benchmark-fixture standard|multi-map|painted-lighting` selection (default standard).
let parseFixture (args: string array) : Result<Fixture, string> =
    let parseValue (text: string) =
        match text.Trim().ToLowerInvariant() with
        | "standard" -> Some Standard
        | "multi-map" | "multimap" -> Some MultiMap
        | "painted-lighting" | "lighting" -> Some PaintedLighting
        | _ -> None
    let mutable found : Fixture option = Option.None
    let mutable error : string option = Option.None
    let mutable i = 0
    while i < args.Length do
        let arg = args.[i]
        if String.Equals(arg, "--benchmark-fixture", StringComparison.OrdinalIgnoreCase) then
            if i + 1 >= args.Length then error <- Some "--benchmark-fixture requires standard, multi-map or painted-lighting"
            else
                match parseValue args.[i + 1] with
                | Some fixture -> found <- Some fixture
                | None -> error <- Some (sprintf "--benchmark-fixture '%s' is not standard, multi-map or painted-lighting" args.[i + 1])
                i <- i + 1
        elif arg.StartsWith("--benchmark-fixture=", StringComparison.OrdinalIgnoreCase) then
            let value = arg.Substring(arg.IndexOf('=') + 1)
            match parseValue value with
            | Some fixture -> found <- Some fixture
            | None -> error <- Some (sprintf "--benchmark-fixture '%s' is not standard, multi-map or painted-lighting" value)
        i <- i + 1
    match error with
    | Some reason -> Error reason
    | None -> Ok (Option.defaultValue Standard found)

let fixtureShaderNameFor (fixture: Fixture) : string =
    match fixture with
    | Standard -> fixtureShaderName
    | MultiMap -> fixtureMultiMapShaderName
    | PaintedLighting -> fixtureLightingShaderName

/// Install the selected fixture's shader into the run's transient library.
let fixtureLibraryFor (library: ShaderLibrary.ShaderLibrary) (fixture: Fixture) : Result<ShaderLibrary.ShaderLibrary, string> =
    match fixture with
    | Standard -> fixtureLibrary library
    | MultiMap -> fixtureMultiMapLibrary library
    | PaintedLighting -> fixtureLightingLibrary library

/// Paint-map density (samples per metre) of the benchmark fixtures: 800 x 800 over the meadow.
[<Literal>]
let FixturePaintDensity = 8.0f

let private independentRoles : SplatMap.ChannelRoles =
    { Red = SplatMap.Independent
      Green = SplatMap.Independent
      Blue = SplatMap.Independent
      Alpha = SplatMap.Independent }

let private solidMap (roles: SplatMap.ChannelRoles) (r: byte) (g: byte) (b: byte) (a: byte) (minX: float32) (minZ: float32) (maxX: float32) (maxZ: float32) : SplatMap.Map =
    match SplatMap.planMap minX minZ maxX maxZ 1.0f 1.0f FixturePaintDensity with
    | Error reason -> failwithf "benchmark: fixture paint plan failed: %s" reason
    | Ok plan ->
    let map = SplatMap.createMapWithRoles plan roles
    for i in 0 .. map.Width * map.Height - 1 do
        let offset = i * 4
        map.Weights.[offset] <- r
        map.Weights.[offset + 1] <- g
        map.Weights.[offset + 2] <- b
        map.Weights.[offset + 3] <- a
    map

/// Paint maps populating a benchmark fixture over the meadow footprint. The standard fixture is
/// unpainted; the multi-map and painted-lighting fixtures fill their primary and extra maps with
/// uniform coverage so the painted bindings have real paint to sample.
let fixturePaints (minX: float32) (minZ: float32) (maxX: float32) (maxZ: float32) (fixture: Fixture) : SplatMap.PaintSet =
    match fixture with
    | Standard -> Map.empty
    | MultiMap ->
        let primary = solidMap SplatMap.allBlendRoles 200uy 0uy 0uy 0uy minX minZ maxX maxZ
        // Full density coverage: the multi-map fixture renders the same 400 blades/m² workload as
        // the standard fixture, so added splat-map cost is measured rather than hidden by lower
        // coverage.
        let grass = solidMap independentRoles 255uy 0uy 0uy 0uy minX minZ maxX maxZ
        let scalar = solidMap independentRoles 128uy 0uy 0uy 0uy minX minZ maxX maxZ
        Map.ofList
            [ SplatMap.Primary, SplatMap.Painted primary
              SplatMap.Extra fixtureExtraGrassMapId, SplatMap.Painted grass
              SplatMap.Extra fixtureExtraScalarMapId, SplatMap.Painted scalar ]
    | PaintedLighting ->
        let lighting = solidMap independentRoles 180uy 128uy 160uy 140uy minX minZ maxX maxZ
        Map.ofList [ SplatMap.Extra fixtureLightingMapId, SplatMap.Painted lighting ]

/// Enable every configured (including disabled) grass effect for a benchmark run's transient
/// library preview, so cold first-enable latency is measured from a cold patch cache.
let enableGrass (library: ShaderLibrary.ShaderLibrary) : ShaderLibrary.ShaderLibrary =
    library
    |> Map.map (fun _ definition ->
        match definition.Program with
        | Surface.Static (Surface.Grass (ground, grass)) when not grass.Enabled ->
            { definition with Program = Surface.Static (Surface.Grass (ground, { grass with Enabled = true })) }
        | _ -> definition)

/// Fixed camera traversal over the 100 x 100 m reference meadow (quickstart reference route):
/// warm-up holds the opening pose at (10, 1.7, 10) facing +X; the 60 s traversal walks straight
/// to (90, 1.7, 10) over 30 s, turns 180 degrees and walks back over 30 s at constant eye height.
[<Literal>]
let TraversalLegSeconds = 30.0

let cameraAt (elapsedSeconds: float32) : struct (Vector3 * Vector3) =
    let traversal = max 0.0f (min (float32 TraversalSeconds) (elapsedSeconds - float32 WarmUpSeconds))
    let x, direction =
        if traversal < float32 TraversalLegSeconds then 10.0f + 80.0f * (traversal / float32 TraversalLegSeconds), 1.0f
        else 90.0f - 80.0f * ((traversal - float32 TraversalLegSeconds) / float32 TraversalLegSeconds), -1.0f
    let position = Vector3(x, 1.7f, 10.0f)
    let target = position + Vector3(direction, 0.0f, 0.0f)
    struct (position, target)

/// The fixed camera route recorded in every report for SC-005 repeatability.
let cameraRouteSummary : string =
    let struct (startPos, startTarget) = cameraAt 0.0f
    let struct (turnPos, _) = cameraAt (float32 (WarmUpSeconds + TraversalLegSeconds))
    let struct (endPos, _) = cameraAt (float32 (WarmUpSeconds + TraversalSeconds))
    let direction = startTarget - startPos
    let facing =
        if direction.X > 0.0f then "+X"
        elif direction.X < 0.0f then "-X"
        elif direction.Z > 0.0f then "+Z"
        else "-Z"
    sprintf "warm-up %.0f s at (%.1f, %.1f, %.1f) facing %s; %.0f s walk to (%.1f, %.1f, %.1f), turn 180 deg, return to (%.1f, %.1f, %.1f) at %.1f m eye height"
        WarmUpSeconds startPos.X startPos.Y startPos.Z facing TraversalLegSeconds turnPos.X turnPos.Y turnPos.Z endPos.X endPos.Y endPos.Z startPos.Y

/// Apply the fixed route to a camera at `elapsedSeconds` from benchmark start.
let applyCamera (elapsedSeconds: float32) (camera: byref<Camera.Camera>) : unit =
    let struct (position, target) = cameraAt elapsedSeconds
    camera.Position <- position
    camera.Target <- target

let elapsedOf (preset: Preset) : float = float WarmUpSeconds + float TraversalSeconds

let inTraversal (elapsedSeconds: float32) : bool =
    elapsedSeconds >= float32 WarmUpSeconds && elapsedSeconds <= float32 WarmUpSeconds + float32 TraversalSeconds

/// Whether a frame completing at `frameCompletionSeconds` has reached the end of the benchmark
/// window (decided by the frame end so a stalled final frame is still recorded first).
let traversalFinished (preset: Preset) (frameCompletionSeconds: float32) : bool =
    frameCompletionSeconds >= float32 (elapsedOf preset)

/// One measured traversal frame must render the gameplay scene at the reference resolution.
/// Returns "" when the frame is acceptable, otherwise the reason the run is invalid.
let traversalIssue (renderedGameplay: bool) (width: uint32) (height: uint32) : string =
    if not renderedGameplay then "measured traversal included a frame that did not render the gameplay scene"
    elif width <> ReferenceWidth || height <> ReferenceHeight then
        sprintf "measured traversal rendered at %ux%u instead of the %ux%u reference resolution" width height ReferenceWidth ReferenceHeight
    else ""

type Sample =
    { FrameMs : float32 array
      ColdFirstEnableMs : float32
      DirectoryBuildMs : float32
      PatchBuildMs : float32
      Quality : Grass.Quality
      Fixture : Fixture
      PaintLayers : int
      PaintBytes : int64
      ResidentBytes : int64
      Evictions : int
      DrawCalls : int
      PeakResidentPatches : int
      FixtureValid : bool
      // Empty when every measured traversal frame rendered gameplay at the reference resolution.
      TraversalError : string
      Hardware : string }

let private sorted (frames: float32 array) : float32 array =
    let copy = Array.copy frames
    Array.sortInPlace copy
    copy

let percentile (frames: float32 array) (percent: float) : float32 =
    if frames.Length = 0 then 0.0f else
    let values = sorted frames
    let index = int (Math.Clamp(Math.Ceiling(percent / 100.0 * float values.Length) - 1.0, 0.0, float (values.Length - 1)))
    values.[index]

let percentWithin (limitMs: float32) (frames: float32 array) : float =
    if frames.Length = 0 then 0.0 else
    let within = frames |> Array.filter (fun value -> value <= limitMs) |> Array.length
    100.0 * float within / float frames.Length

let averageMs (frames: float32 array) : float32 =
    if frames.Length = 0 then 0.0f else Array.average frames

/// Reasons a benchmark sample cannot be accepted: missing frames, missing reference workload,
/// unpopulated grass or unrecorded cold latency.
let validate (sample: Sample) : string list =
    let errors = ResizeArray<string>()
    if sample.FrameMs.Length = 0 then errors.Add "no frame samples recorded"
    if not sample.FixtureValid then errors.Add "reference 100 x 100 m meadow at 400 blades/m² fixture was not active"
    if sample.PeakResidentPatches <= 0 then errors.Add "no grass patches became resident"
    if sample.ResidentBytes <= 0L then errors.Add "no grass resident memory reported"
    if sample.DrawCalls <= 0 then errors.Add "no grass draw calls issued"
    if sample.ColdFirstEnableMs <= 0.0f then errors.Add "cold first-enable latency was not recorded"
    if sample.TraversalError <> "" then errors.Add sample.TraversalError
    if sample.Fixture = MultiMap && sample.PaintLayers < 3 then
        errors.Add "the multi-map fixture requires resident primary plus two extra paint layers"
    elif sample.Fixture = PaintedLighting && sample.PaintLayers < 2 then
        errors.Add "the painted-lighting fixture requires resident primary plus lighting paint layers"
    if sample.Fixture <> Standard && sample.PaintBytes <= 0L then
        errors.Add "no resident paint texture memory reported for the fixture"
    List.ofSeq errors

let isValid (sample: Sample) : bool =
    List.isEmpty (validate sample)

/// SC-005 acceptance belongs to the final preset of the standard reference fixture at the High
/// reference quality only: the early checkpoint excludes wind, distance thinning and priority-prefix
/// drawing, the multi-map and painted-lighting fixtures are informational, and a quality override
/// records detail/range comparisons, so none of those accepts or rejects the performance target.
let passesSC005 (preset: Preset) (sample: Sample) : bool =
    preset = Final
    && sample.Fixture = Standard
    && sample.Quality = Grass.High
    && isValid sample
    && percentWithin (float32 TargetFrameMs) sample.FrameMs >= PassThresholdPercent

/// Process exit status: 1 is an invalid sample; the final preset at High exits 0 for a passing
/// SC-005 sample and 2 for a valid sample that misses the target; any other valid benchmark
/// (early checkpoint or a non-High quality sweep) exits 0 because it has no acceptance target.
let exitCode (preset: Preset) (sample: Sample) : int =
    if not (isValid sample) then 1
    elif preset <> Final || sample.Quality <> Grass.High || sample.Fixture <> Standard then 0
    elif passesSC005 preset sample then 0
    else 2

let report (preset: Preset) (sample: Sample) : string =
    let errors = validate sample
    let validity =
        if errors.IsEmpty then "benchmark valid: yes"
        else sprintf "benchmark valid: no (%s)" (String.concat "; " errors)
    let lines =
        [ sprintf "benchmark: %s" (presetName preset)
          sprintf "hardware: %s" sample.Hardware
          sprintf "quality: %s" (qualityLabel sample.Quality)
          sprintf "fixture: %s" (fixtureName sample.Fixture)
          sprintf "resident paint layers: %d" sample.PaintLayers
          sprintf "resident paint texture bytes: %d" sample.PaintBytes
          sprintf "camera route: %s" cameraRouteSummary
          sprintf "frames: %d" sample.FrameMs.Length
          sprintf "average ms: %.3f" (averageMs sample.FrameMs)
          sprintf "p50 ms: %.3f" (percentile sample.FrameMs 50.0)
          sprintf "p95 ms: %.3f" (percentile sample.FrameMs 95.0)
          sprintf "p99 ms: %.3f" (percentile sample.FrameMs 99.0)
          sprintf "within 16.67 ms: %.2f%%" (percentWithin (float32 TargetFrameMs) sample.FrameMs)
          sprintf "cold first-enable latency ms: %.2f" sample.ColdFirstEnableMs
          sprintf "directory build latency ms: %.2f" sample.DirectoryBuildMs
          sprintf "patch build latency ms: %.2f" sample.PatchBuildMs
          sprintf "resident bytes: %d" sample.ResidentBytes
          sprintf "evictions: %d" sample.Evictions
          sprintf "draw calls: %d" sample.DrawCalls
          sprintf "peak resident patches: %d" sample.PeakResidentPatches
          validity
          (if preset <> Final then
               "SC-005 acceptance: not applicable (early checkpoint reports measurements and workload validity only)"
           elif sample.Fixture <> Standard then
               sprintf "SC-005 acceptance: not applicable (fixture %s is informational)" (fixtureName sample.Fixture)
           elif sample.Quality <> Grass.High then
               sprintf "SC-005 acceptance: not applicable (quality %s is not the High reference)" (qualityLabel sample.Quality)
           else
               sprintf "SC-005 pass: %s" (if passesSC005 preset sample then "yes" else "no")) ]
    String.concat "\n" lines

let writeReport (path: string) (preset: Preset) (sample: Sample) : unit =
    IO.File.WriteAllText(path, report preset sample + "\n")
