module Grass

// Procedural grass authored model, validation, deterministic bounded patch planning and
// runtime math (spec 129). Pure values and pure math only: no GPU handles and no zone state.

open System
open System.Numerics
open SplatMap

// ── authored model ──

type GrassBinding =
    | Constant of float32
    | Painted of PaintChannel * Zero : float32 * Full : float32

type GrassColourMode =
    | Surface
    | Tinted
    | Custom

// Lighting contrast and shaping parameters (spec 130 lighting, spec 131 authored on the contrast).
[<Struct>]
type GrassShading =
    { RootShadeSparse : float32
      RootShadeDense : float32
      TipLighten : float32
      Transmission : float32
      LeafGain : float32
      PerBladeLean : float32
      CurvatureLean : float32
      ClumpLean : float32
      BandLow : float32
      BandHigh : float32
      BandSoftness : float32
      DiffuseFloor : float32
      SlopeBias : float32 }

let defaultShading : GrassShading =
    { RootShadeSparse = 0.78f
      RootShadeDense = 0.40f
      TipLighten = 1.18f
      Transmission = 0.55f
      LeafGain = 1.60f
      PerBladeLean = 0.10f
      CurvatureLean = 0.45f
      ClumpLean = 0.45f
      BandLow = 0.58f
      BandHigh = 0.78f
      BandSoftness = 0.06f
      DiffuseFloor = 0.15f
      SlopeBias = 3.00f }

// Colour contrast (spec 131): clump brightness/contrast, colour patch scale and grouping, warm tint.
// Brightness is the average multiplier; contrast is the peak-to-peak spread around it, so the two
// are independent of each other and of blade variation.
[<Struct>]
type GrassContrast =
    { ClumpBrightness : float32
      ClumpContrast : float32
      ColourGrouping : float32
      ColourPatchScale : float32
      WarmTint : Vector3
      Shading : GrassShading }

let defaultContrast : GrassContrast =
    { ClumpBrightness = 1.0f
      ClumpContrast = 0.24f
      ColourGrouping = 0.6f
      ColourPatchScale = 0.18f
      WarmTint = Vector3(1.0f, 0.85f, 0.6f)
      Shading = defaultShading }

type GrassEffect =
    { Enabled : bool
      Density : GrassBinding
      Height : GrassBinding
      Width : GrassBinding
      Curvature : GrassBinding
      Variation : GrassBinding
      WindResponse : GrassBinding
      MaxSlopeDegrees : float32
      ColourMode : GrassColourMode
      Tint : Vector3
      Custom : Vector3
      Contrast : GrassContrast }

type WindSettings =
    { DirectionDegrees : float32
      SpeedMetresPerSecond : float32
      Strength : float32 }

type Quality =
    | Low
    | Medium
    | High
    | Ultra

[<Struct>]
type QualityParams =
    { DensityScale : float32
      NearRadius : float32
      MaxRange : float32 }

let densityRange = 0.0f, 400.0f
let heightRange = 0.02f, 2.0f
let widthRange = 0.005f, 0.25f
let percentRange = 0.0f, 1.0f
let maxSlopeRange = 0.0f, 90.0f
let windDirectionRange = 0.0f, 360.0f
let windSpeedRange = 0.0f, 20.0f
let windStrengthRange = 0.0f, 1.0f
let clumpBrightnessRange = 0.5f, 1.25f
let clumpContrastRange = 0.0f, 0.75f
let colourGroupingRange = 0.0f, 1.0f
let colourPatchScaleRange = 0.02f, 1.0f
let warmTintRange = 0.0f, 1.0f
let rootShadeRange = 0.01f, 1.0f
let tipLightenRange = 1.01f, 3.0f
let transmissionRange = 0.0f, 2.0f
let leafGainRange = 0.01f, 8.0f
let perBladeLeanRange = 0.0f, 0.5f
let leanRange = 0.0f, 2.0f
let bandThresholdRange = 0.01f, 0.99f
let bandSoftnessMinimum = 0.001f
let diffuseFloorRange = 0.0f, 0.95f
let slopeBiasRange = 0.0f, 8.0f

/// Editor drag maximum for band softness: validation requires softness strictly below half the band
/// spacing, so the maximum keeps a margin and never drops below the minimum on a tight band.
let bandSoftnessMaximum (shading: GrassShading) : float32 =
    max bandSoftnessMinimum ((shading.BandHigh - shading.BandLow) * 0.5f * 0.999f)

[<Literal>]
let MaxSupportedDensity = 400.0f

// Candidate-lattice capacities: each request rounds up to the next fixed rung so small density
// edits reuse the current lattice; growth moves to the next rung rather than rebuilding per edit.
let private latticeCapacities = [| 1.0f; 2.0f; 4.0f; 5.0f; 6.25f; 8.0f; 10.0f; 12.5f; 16.0f; 20.0f; 25.0f; 32.0f; 40.0f; 50.0f; 64.0f; 80.0f; 100.0f; 125.0f; 160.0f; 200.0f; 250.0f; 320.0f |]

/// Candidate lattice density for an effect's maximum density: the next capacity rung, so density
/// changes within the rung (and downward changes) retain the existing directory lattice.
let candidateLatticeDensity (maxDensity: float32) : float32 =
    let target = max 0.0f (min MaxSupportedDensity maxDensity)
    if target <= 0.0f then 0.0f
    elif target >= MaxSupportedDensity then MaxSupportedDensity
    else
    let mutable i = 0
    let mutable found = MaxSupportedDensity
    let mutable searching = true
    while searching && i < latticeCapacities.Length do
        if latticeCapacities.[i] > target then
            found <- latticeCapacities.[i]
            searching <- false
        i <- i + 1
    found

[<Literal>]
let SpatialCellMetres = 8.0f

[<Literal>]
let MaxTrianglesPerPatch = 2048

[<Literal>]
let MaxRootsPerPatch = 32768

[<Literal>]
let GrassDirectoryBudgetBytes = 16L * 1024L * 1024L

[<Literal>]
let GrassZonePatchBudgetBytes = 128L * 1024L * 1024L

[<Literal>]
let GrassGlobalPatchBudgetBytes = 256L * 1024L * 1024L

[<Literal>]
let MaxPatchesBuiltPerFrame = 2

[<Literal>]
let MaxRootsBuiltPerFrame = 32768

[<Literal>]
let MaxInteractivePatchesBuiltPerFrame = 32

[<Literal>]
let MaxInteractiveRootsBuiltPerFrame = 1048576

let defaultWind : WindSettings =
    { DirectionDegrees = 0.0f
      SpeedMetresPerSecond = 1.0f
      Strength = 0.0f }

let defaultEffect : GrassEffect =
    { Enabled = true
      Density = Constant 100.0f
      Height = Constant 0.4f
      Width = Constant 0.04f
      Curvature = Constant 0.25f
      Variation = Constant 0.5f
      WindResponse = Constant 1.0f
      MaxSlopeDegrees = 60.0f
      ColourMode = Surface
      Tint = Vector3(1.0f, 1.0f, 1.0f)
      Custom = Vector3(0.25f, 0.55f, 0.15f)
      Contrast = defaultContrast }

let qualityParams (quality: Quality) : QualityParams =
    match quality with
    | Low -> { DensityScale = 0.25f; NearRadius = 8.0f; MaxRange = 30.0f }
    | Medium -> { DensityScale = 0.5f; NearRadius = 12.0f; MaxRange = 50.0f }
    | High -> { DensityScale = 1.0f; NearRadius = 16.0f; MaxRange = 75.0f }
    | Ultra -> { DensityScale = 1.0f; NearRadius = 24.0f; MaxRange = 110.0f }

// ── validation ──

let private finite (value: float32) : bool =
    Single.IsFinite value

let private inRange (minimum: float32, maximum: float32) (value: float32) : bool =
    finite value && value >= minimum && value <= maximum

let validateWind (wind: WindSettings) : Result<unit, string> =
    if not (finite wind.DirectionDegrees) || wind.DirectionDegrees < fst windDirectionRange || wind.DirectionDegrees > snd windDirectionRange then
        Error "wind direction must be finite and within 0..360 degrees"
    elif not (inRange windSpeedRange wind.SpeedMetresPerSecond) then
        Error "wind speed must be finite and within 0..20 metres per second"
    elif not (inRange windStrengthRange wind.Strength) then
        Error "wind strength must be finite and within 0..1 (0-100%)"
    else
        Ok ()

let private validateBinding
    (label: string)
    (range: float32 * float32)
    (declared: PaintChannel -> bool)
    (binding: GrassBinding) : Result<unit, string> =
    let minimum, maximum = range
    let checkValue label value =
        if inRange range value then Ok ()
        else Error (sprintf "%s %s %.4f must be finite and within %.3f..%.3f" label (if Single.IsFinite value then "value" else "non-finite value") value minimum maximum)
    match binding with
    | Constant value -> checkValue label value
    | Painted (channel, zero, full) ->
    if not (declared channel) then
        Error (sprintf "%s references undeclared channel %s" label (channelName channel))
    else
    match checkValue (label + " zero endpoint") zero with
    | Error reason -> Error reason
    | Ok () -> checkValue (label + " full endpoint") full

let private validateColour (label: string) (value: Vector3) : Result<unit, string> =
    let isUnit (v: float32) = finite v && v >= 0.0f && v <= 1.0f
    if isUnit value.X && isUnit value.Y && isUnit value.Z then Ok ()
    else Error (sprintf "%s colour must be finite RGB within 0..1" label)

let validateShading (shading: GrassShading) : Result<unit, string> =
    let failures =
        [ not (inRange rootShadeRange shading.RootShadeSparse), "grass shading RootShadeSparse must be finite and within 0.01..1"
          not (inRange rootShadeRange shading.RootShadeDense), "grass shading RootShadeDense must be finite and within 0.01..1"
          not (inRange tipLightenRange shading.TipLighten), "grass shading TipLighten must be finite and within 1.01..3"
          not (inRange transmissionRange shading.Transmission), "grass shading Transmission must be finite and within 0..2"
          not (inRange leafGainRange shading.LeafGain), "grass shading LeafGain must be finite and within 0.01..8"
          not (inRange perBladeLeanRange shading.PerBladeLean), "grass shading PerBladeLean must be finite and within 0..0.5"
          not (inRange leanRange shading.CurvatureLean), "grass shading CurvatureLean must be finite and within 0..2"
          not (inRange leanRange shading.ClumpLean), "grass shading ClumpLean must be finite and within 0..2"
          not (inRange bandThresholdRange shading.BandLow), "grass shading BandLow must be finite and within 0.01..0.99"
          not (inRange bandThresholdRange shading.BandHigh), "grass shading BandHigh must be finite and within 0.01..0.99"
          not (finite shading.BandSoftness) || shading.BandSoftness < bandSoftnessMinimum, "grass shading BandSoftness must be finite and at least 0.001"
          not (inRange diffuseFloorRange shading.DiffuseFloor), "grass shading DiffuseFloor must be finite and within 0..0.95"
          not (inRange slopeBiasRange shading.SlopeBias), "grass shading SlopeBias must be finite and within 0..8"
          shading.RootShadeSparse <= shading.RootShadeDense, "grass shading RootShadeSparse must be greater than RootShadeDense"
          shading.TipLighten <= shading.RootShadeSparse, "grass shading TipLighten must be greater than RootShadeSparse"
          shading.BandLow >= shading.BandHigh, "grass shading BandLow must be less than BandHigh"
          shading.BandSoftness >= (shading.BandHigh - shading.BandLow) * 0.5f, "grass shading BandSoftness must be less than half the band spacing" ]
    match failures |> List.tryFind fst with
    | Some (_, message) -> Error message
    | None -> Ok ()

let validateContrast (contrast: GrassContrast) : Result<unit, string> =
    let tintInRange =
        inRange warmTintRange contrast.WarmTint.X
        && inRange warmTintRange contrast.WarmTint.Y
        && inRange warmTintRange contrast.WarmTint.Z
    let failures =
        [ not (inRange clumpBrightnessRange contrast.ClumpBrightness), "grass contrast ClumpBrightness must be finite and within 0.5..1.25"
          not (inRange clumpContrastRange contrast.ClumpContrast), "grass contrast ClumpContrast must be finite and within 0..0.75"
          not (inRange colourGroupingRange contrast.ColourGrouping), "grass contrast ColourGrouping must be finite and within 0..1"
          not (inRange colourPatchScaleRange contrast.ColourPatchScale), "grass contrast ColourPatchScale must be finite and within 0.02..1"
          not tintInRange, "grass contrast WarmTint must be finite RGB within 0..1" ]
    match failures |> List.tryFind fst with
    | Some (_, message) -> Error message
    | None -> validateShading contrast.Shading

do match validateShading defaultShading with
    | Ok () -> ()
    | Error message -> failwith message

do match validateContrast defaultContrast with
    | Ok () -> ()
    | Error message -> failwith message

let validateEffect
    (declaredChannels: PaintChannel list)
    (effect: GrassEffect) : Result<unit, string> =
    let declared channel = declaredChannels |> List.contains channel
    let check label range binding =
        match validateBinding ("grass " + label) range declared binding with
        | Error reason -> Error reason
        | Ok () -> Ok ()
    match check "density" densityRange effect.Density with
    | Error reason -> Error reason
    | Ok () ->
    match check "height" heightRange effect.Height with
    | Error reason -> Error reason
    | Ok () ->
    match check "width" widthRange effect.Width with
    | Error reason -> Error reason
    | Ok () ->
    match check "curvature" percentRange effect.Curvature with
    | Error reason -> Error reason
    | Ok () ->
    match check "variation" percentRange effect.Variation with
    | Error reason -> Error reason
    | Ok () ->
    match check "wind response" percentRange effect.WindResponse with
    | Error reason -> Error reason
    | Ok () ->
    if not (inRange maxSlopeRange effect.MaxSlopeDegrees) then
        Error "grass max slope must be finite and within 0..90 degrees"
    else
    match validateColour "grass tint" effect.Tint with
    | Error reason -> Error reason
    | Ok () ->
    match validateColour "grass custom" effect.Custom with
    | Error reason -> Error reason
    | Ok () -> validateContrast effect.Contrast

// ── evaluation / math ──

let coverageOf (coverage: Vector4) (channel: PaintChannel) : float32 =
    let value =
        match channel with
        | Red -> coverage.X
        | Green -> coverage.Y
        | Blue -> coverage.Z
        | Alpha -> coverage.W
    max 0.0f (min 1.0f value)

let evaluateBinding (coverage: Vector4) (binding: GrassBinding) : float32 =
    match binding with
    | Constant value -> value
    | Painted (channel, zero, full) ->
        let w = coverageOf coverage channel
        zero + w * (full - zero)

let maxBindingValue (binding: GrassBinding) : float32 =
    match binding with
    | Constant value -> value
    | Painted (_, zero, full) -> max zero full

let zeroBindingValue (binding: GrassBinding) : float32 =
    match binding with
    | Constant value -> value
    | Painted (_, zero, _) -> zero

let bindingChannel (binding: GrassBinding) : PaintChannel option =
    match binding with
    | Constant _ -> None
    | Painted (channel, _, _) -> Some channel

let distanceFactor (quality: Quality) (distance: float32) : float32 =
    let parameters = qualityParams quality
    if distance <= parameters.NearRadius then 1.0f
    elif distance >= parameters.MaxRange then 0.0f
    else
    let t = (distance - parameters.NearRadius) / (parameters.MaxRange - parameters.NearRadius)
    let s = t * t * (3.0f - 2.0f * t)
    1.0f - s

let selectionThreshold (quality: Quality) (density: float32) (distance: float32) : float32 =
    let parameters = qualityParams quality
    let densityFactor = max 0.0f (min 1.0f (density / MaxSupportedDensity))
    densityFactor * parameters.DensityScale * distanceFactor quality distance

let restDirection (worldNormal: Vector3) : Vector3 =
    let up = Vector3.UnitY
    let direction = up + 0.35f * (worldNormal - up)
    if direction.LengthSquared() <= 1e-12f then up else Vector3.Normalize direction

let windVector (wind: WindSettings) : Vector3 =
    let radians = wind.DirectionDegrees * MathF.PI / 180.0f
    Vector3(MathF.Cos radians, 0.0f, MathF.Sin radians)

let slopeDegrees (worldNormal: Vector3) : float32 =
    let y = max -1.0f (min 1.0f worldNormal.Y)
    MathF.Acos(y) * 180.0f / MathF.PI

let rootShading (shading: GrassShading) (density: float32) : float32 =
    let d = max 0.0f (min 1.0f (density / MaxSupportedDensity))
    shading.RootShadeSparse + (shading.RootShadeDense - shading.RootShadeSparse) * d

let bladeShading (shading: GrassShading) (density: float32) (bladeT: float32) : float32 =
    let root = rootShading shading density
    let t = max 0.0f (min 1.0f bladeT)
    root + (shading.TipLighten - root) * t

let transmission (shading: GrassShading) (bladeT: float32) (toward: float32) (ndl: float32) : float32 =
    let t = max 0.0f (min 1.0f bladeT)
    let view = max 0.0f (min 1.0f toward)
    let n = max 0.0f (min 1.0f ndl)
    shading.Transmission * view * view * t * t * (2.0f - n)

/// Per-clump colour multiplier (spec 131): `brightness + contrast * (field - 0.5)`, centred on the
/// noise midpoint so the average multiplier is the authored brightness, raising contrast widens the
/// spread symmetrically, and neither depends on blade variation.
let clumpColour (contrast: GrassContrast) (colourClump: float32) : float32 =
    let field = max 0.0f (min 1.0f colourClump)
    contrast.ClumpBrightness + contrast.ClumpContrast * (field - 0.5f)

let private smoothstep (edge0: float32) (edge1: float32) (x: float32) : float32 =
    if edge1 <= edge0 then
        if x < edge0 then 0.0f else 1.0f
    else
    let t = max 0.0f (min 1.0f ((x - edge0) / (edge1 - edge0)))
    t * t * (3.0f - 2.0f * t)

let celBand (shading: GrassShading) (ndl: float32) : float32 =
    let n = max 0.0f (min 1.0f ndl)
    let w = shading.BandSoftness
    0.45f
    + 0.25f * smoothstep (shading.BandLow - w) (shading.BandLow + w) n
    + 0.30f * smoothstep (shading.BandHigh - w) (shading.BandHigh + w) n

let pbrDiffuse (shading: GrassShading) (ndl: float32) : float32 =
    let n = max 0.0f (min 1.0f ndl)
    shading.DiffuseFloor + (1.0f - shading.DiffuseFloor) * n

/// Direct PBR sun response in the layered ground's units: the ground divides its direct diffuse by
/// pi (`shaders/common/pbr.glsl`), so the grass diffuse and warm transmission sum is scaled the same
/// way and blades at nominal shading are as bright as the ground they grow from.
let pbrLight (shading: GrassShading) (ndl: float32) (warm: float32) (bladeT: float32) (toward: float32) : float32 =
    (pbrDiffuse shading ndl + warm * transmission shading bladeT toward ndl) / MathF.PI

let lightingVector
    (shading: GrassShading)
    (worldNormal: Vector3)
    (variation: float32)
    (curvature: float32)
    (identity: float32)
    (identity2: float32)
    (clump: float32)
    (windDirection: Vector2)
    (windBendRatio: float32) : Vector3 =
    let restDir = restDirection worldNormal
    let clumpYaw = variation * (0.25f + 0.5f * clump) * 6.2831853f
    let clumpWidth = 0.5f + 0.65f * (clump - 0.5f)
    let clumpTilt = variation * (clumpWidth - 0.5f) * 0.7f
    let yawDir = Vector3(MathF.Cos clumpYaw, 1e-4f, MathF.Sin clumpYaw)
    let side = Vector3.Normalize(Vector3.Cross(restDir, yawDir))
    let forward = Vector3.Normalize(Vector3.Cross(side, restDir) + restDir * clumpTilt)
    let horizontal = Vector3(forward.X, 0.0f, forward.Z)
    let horizontalScale = horizontal.Length()
    let leanDir = if horizontalScale > 1e-4f then horizontal / horizontalScale else Vector3(0.0f, 0.0f, 1.0f)
    let leanMagnitude = curvature * shading.CurvatureLean + variation * (0.55f + 0.35f * clump) * shading.ClumpLean
    let horizontalLean = leanDir * (leanMagnitude * horizontalScale * shading.LeafGain)
    let perturbation = Vector3(identity2 - 0.5f, 0.0f, identity - 0.5f) * (shading.PerBladeLean * variation)
    let windLean = Vector3(windDirection.X, 0.0f, windDirection.Y) * windBendRatio
    let slope = MathF.Sqrt(worldNormal.X * worldNormal.X + worldNormal.Z * worldNormal.Z)
    let supportBias = 1.0f + shading.SlopeBias * slope
    worldNormal * supportBias + horizontalLean + perturbation + windLean

let lightingNormal
    (shading: GrassShading)
    (worldNormal: Vector3)
    (variation: float32)
    (curvature: float32)
    (identity: float32)
    (identity2: float32)
    (clump: float32)
    (windDirection: Vector2)
    (windBendRatio: float32) : Vector3 =
    Vector3.Normalize(lightingVector shading worldNormal variation curvature identity identity2 clump windDirection windBendRatio)

// ── bounded deterministic patch planner ──

[<Struct>]
type GrassBounds =
    { Min : Vector3
      Max : Vector3 }

[<Struct>]
type GrassTriangleDescriptor =
    { P0 : Vector3
      P1 : Vector3
      P2 : Vector3
      Normal : Vector3
      Uv0 : Vector2
      Uv1 : Vector2
      Uv2 : Vector2 }

[<Struct>]
type GrassRootRecord =
    { TriangleIndex : int
      BaryU : float32
      BaryV : float32
      Priority : float32 }

type DirectoryFailure =
    | LimitExceeded of reason : string
    | AllocationFailed of reason : string
    | BudgetBlocked of reason : string * requiredBytes : int64

[<Struct>]
type GrassPatchSegment =
    { ClippedTriangle : int
      CandidateStart : int
      CandidateCount : int
      TotalCandidates : int }

[<Struct>]
type GrassPatchDescriptor =
    { Index : int
      CellX : int
      CellY : int
      CellZ : int
      LocalBounds : GrassBounds
      WorldBounds : GrassBounds
      Segments : GrassPatchSegment array
      RootCount : int
      TriangleCount : int }

type GrassPatchDirectory =
    { PlacementKey : string
      Transform : Matrix4x4
      GeometryRevision : uint64
      MaxDensity : float32
      ClippedTriangles : GrassTriangleDescriptor array
      // Per-clipped-triangle hash in ClippedTriangles order, cached so residency planning and root
      // generation never re-hash descriptors per frame.
      TriangleHashes : uint64 array
      EstimatedBytes : int64
      Failure : DirectoryFailure option
      Patches : GrassPatchDescriptor array }

let private hash64 (value: int64) (seed: uint64) : uint64 =
    let mutable h = seed ^^^ uint64 value
    h <- (h ^^^ (h >>> 30)) * 0xbf58476d1ce4e5b9UL
    h <- (h ^^^ (h >>> 27)) * 0x94d049bb133111ebUL
    h ^^^ (h >>> 31)

let private hashFloat (value: float32) (seed: uint64) : uint64 =
    hash64 (int64 (BitConverter.SingleToInt32Bits value)) seed

let private mixFloat (value: float32) (seed: uint64) : uint64 =
    hashFloat value seed

let private floatFromHash (h: uint64) : float32 =
    float32 (h >>> 11) / float32 (1UL <<< 53)

let private triangleHash (triangle: GrassTriangleDescriptor) : uint64 =
    let mutable h = 14695981039346656037UL
    h <- mixFloat triangle.P0.X h
    h <- mixFloat triangle.P0.Y h
    h <- mixFloat triangle.P0.Z h
    h <- mixFloat triangle.P1.X h
    h <- mixFloat triangle.P1.Y h
    h <- mixFloat triangle.P1.Z h
    h <- mixFloat triangle.P2.X h
    h <- mixFloat triangle.P2.Y h
    h <- mixFloat triangle.P2.Z h
    h <- mixFloat triangle.Uv0.X h
    h <- mixFloat triangle.Uv0.Y h
    h <- mixFloat triangle.Uv1.X h
    h <- mixFloat triangle.Uv1.Y h
    h <- mixFloat triangle.Uv2.X h
    h <- mixFloat triangle.Uv2.Y h
    h

/// World-area scale for a local triangle plane given the placement's local axis scale lengths.
/// Derived from the scale-only linear part (independent of rigid rotation/translation), so local
/// root allocation is identical under translation and rotation while arbitrary scale preserves
/// world-space density.
let private areaFactor (scaleX: float32) (scaleY: float32) (scaleZ: float32) (localNormal: Vector3) : float32 =
    let nx = localNormal.X / max scaleX 1e-6f
    let ny = localNormal.Y / max scaleY 1e-6f
    let nz = localNormal.Z / max scaleZ 1e-6f
    scaleX * scaleY * scaleZ * MathF.Sqrt(nx * nx + ny * ny + nz * nz)

let transformBounds (transform: Matrix4x4) (bounds: GrassBounds) : GrassBounds =
    let mutable minV = Vector3(Single.MaxValue)
    let mutable maxV = Vector3(Single.MinValue)
    // Explicit index loops keep this per-frame path allocation-free (no list/closure boxes).
    let mutable xi = 0
    while xi < 2 do
        let x = if xi = 0 then bounds.Min.X else bounds.Max.X
        let mutable yi = 0
        while yi < 2 do
            let y = if yi = 0 then bounds.Min.Y else bounds.Max.Y
            let mutable zi = 0
            while zi < 2 do
                let z = if zi = 0 then bounds.Min.Z else bounds.Max.Z
                let p = Vector3.Transform(Vector3(x, y, z), transform)
                minV <- Vector3.Min(minV, p)
                maxV <- Vector3.Max(maxV, p)
                zi <- zi + 1
            yi <- yi + 1
        xi <- xi + 1
    { Min = minV; Max = maxV }

// Clip a polygon (position, uv) against an axis-aligned local box.
let private clipAxis
    (axis: int)
    (limit: float32)
    (keepGreater: bool)
    (polygon: (Vector3 * Vector2) list) : (Vector3 * Vector2) list =
    if List.isEmpty polygon then [] else
    let coord (p: Vector3) = if axis = 0 then p.X elif axis = 1 then p.Y else p.Z
    let inside (p: Vector3) = if keepGreater then coord p >= limit else coord p < limit
    let intersect (a: Vector3 * Vector2) (b: Vector3 * Vector2) =
        let (pa, uva) = a
        let (pb, uvb) = b
        let ca = coord pa
        let cb = coord pb
        let delta = cb - ca
        let t = if abs delta <= 1e-12f then 0.0f else (limit - ca) / delta
        let p = Vector3.Lerp(pa, pb, t)
        let uv = Vector2.Lerp(uva, uvb, t)
        (p, uv)
    let mutable result = []
    let mutable previous = List.last polygon
    let mutable previousInside = inside (fst previous)
    for current in polygon do
        let currentInside = inside (fst current)
        if currentInside then
            if not previousInside then result <- intersect previous current :: result
            result <- current :: result
        elif previousInside then
            result <- intersect previous current :: result
        previous <- current
        previousInside <- currentInside
    List.rev result

let private clipPolygonToBox
    (minV: Vector3)
    (maxV: Vector3)
    (polygon: (Vector3 * Vector2) list) : (Vector3 * Vector2) list =
    let plane axis limit keepGreater poly = clipAxis axis limit keepGreater poly
    if polygon.Length < 3 then [] else
    let p1 = clipAxis 0 minV.X true polygon
    let p2 = clipAxis 0 maxV.X false p1
    let p3 = clipAxis 1 minV.Y true p2
    let p4 = clipAxis 1 maxV.Y false p3
    let p5 = clipAxis 2 minV.Z true p4
    clipAxis 2 maxV.Z false p5

let private polygonArea3d (points: Vector3 list) : float32 =
    match points with
    | [] | [ _ ] -> 0.0f
    | origin :: rest ->
        let mutable area = 0.0f
        for i in 0 .. rest.Length - 2 do
            area <- area + Vector3.Cross(rest.[i] - origin, rest.[i + 1] - origin).Length()
        0.5f * area

let private polygonArea2d (axis: int) (points: Vector3 list) : float32 =
    let project (p: Vector3) =
        match axis with
        | 0 -> p.Y, p.Z
        | 1 -> p.X, p.Z
        | _ -> p.X, p.Y
    let mutable area = 0.0f
    let projected = points |> List.map project |> Array.ofList
    for i in 0 .. projected.Length - 1 do
        let j = (i + 1) % projected.Length
        let (ax, ay) = projected.[i]
        let (bx, by) = projected.[j]
        area <- area + (ax * by - bx * ay)
    0.5f * abs area


let private directionOf (p: Vector3) : Vector3 =
    let s = p.LengthSquared()
    if s <= 1e-12f then Vector3.UnitY else Vector3.Normalize p

let private descriptorBounds (descriptor: GrassTriangleDescriptor) : GrassBounds =
    let p0 = descriptor.P0
    let p1 = descriptor.P1
    let p2 = descriptor.P2
    { Min = Vector3.Min(p0, Vector3.Min(p1, p2))
      Max = Vector3.Max(p0, Vector3.Max(p1, p2)) }

let private mergeBounds (a: GrassBounds) (b: GrassBounds) : GrassBounds =
    { Min = Vector3.Min(a.Min, b.Min); Max = Vector3.Max(a.Max, b.Max) }

let private initialBounds : GrassBounds =
    { Min = Vector3(Single.MaxValue); Max = Vector3(Single.MinValue) }

// Build the deterministic local-XYZ-cell patch directory. `positions` and `uvs` are the submesh's
// local geometry; `indices` are triangle indices into it. The returned directory retains the
// complete clipped-triangle array for lazy generation and post-eviction regeneration.
/// Build a patch directory with candidates allocated at `maxDensity` (clamped to
/// MaxSupportedDensity); callers pass `candidateLatticeDensity` when they need edit-stable rungs.
let createDirectoryWithDensity
    (placementKey: string)
    (transform: Matrix4x4)
    (geometryRevision: uint64)
    (positions: float32 array)
    (uvs: float32 array)
    (indices: int array)
    (maxDensity: float32) : GrassPatchDirectory =
    let candidateDensity = max 0.0f (min MaxSupportedDensity maxDensity)
    let scaleX = Vector3.TransformNormal(Vector3.UnitX, transform).Length()
    let scaleY = Vector3.TransformNormal(Vector3.UnitY, transform).Length()
    let scaleZ = Vector3.TransformNormal(Vector3.UnitZ, transform).Length()
    let cellX = if scaleX > 1e-6f then SpatialCellMetres / scaleX else SpatialCellMetres
    let cellY = if scaleY > 1e-6f then SpatialCellMetres / scaleY else SpatialCellMetres
    let cellZ = if scaleZ > 1e-6f then SpatialCellMetres / scaleZ else SpatialCellMetres
    let positionAt index =
        let p = index * 3
        Vector3(positions.[p], positions.[p + 1], positions.[p + 2])
    let uvAt index =
        let p = index * 2
        Vector2(uvs.[p], uvs.[p + 1])
    // Retained metadata per directory: GPU descriptor (112 B) + retained CPU descriptor (72 B) +
    // cached hash (8 B) = 192 B per clipped triangle; patch descriptor (96 B); segment (16 B).
    let retainedMetric (clipped: int) (patchCount: int) (segmentCount: int) =
        int64 clipped * 192L + int64 patchCount * 96L + int64 segmentCount * 16L
    // Transient cell storage is budgeted too so an oversized directory aborts during collection
    // instead of accumulating all clipped geometry before rejection.
    let collectionMetric (clipped: int) (cellCount: int) =
        int64 clipped * 192L + int64 cellCount * 64L
    let limitExceeded (bytes: int64) =
        { PlacementKey = placementKey
          Transform = transform
          GeometryRevision = geometryRevision
          MaxDensity = candidateDensity
          ClippedTriangles = [||]
          TriangleHashes = [||]
          EstimatedBytes = bytes
          Failure = Some (LimitExceeded (sprintf "grass patch directory for '%s' needs %d bytes, exceeding the %d byte limit" placementKey bytes GrassDirectoryBudgetBytes))
          Patches = [||] }
    // Collect clipped triangles by cell, preserving deterministic source order.
    let cells = System.Collections.Generic.Dictionary<struct (int * int * int), ResizeArray<GrassTriangleDescriptor>>()
    let mutable clippedCount = 0
    let mutable exceeded = false
    let mutable triangleIndex = 0
    while triangleIndex + 2 < indices.Length && not exceeded do
        let i0 = indices.[triangleIndex]
        let i1 = indices.[triangleIndex + 1]
        let i2 = indices.[triangleIndex + 2]
        triangleIndex <- triangleIndex + 3
        if i0 >= 0 && i1 >= 0 && i2 >= 0 && i0 * 3 + 2 < positions.Length && i1 * 3 + 2 < positions.Length && i2 * 3 + 2 < positions.Length then
            let p0 = positionAt i0
            let p1 = positionAt i1
            let p2 = positionAt i2
            let localNormal = Vector3.Cross(p1 - p0, p2 - p0)
            if localNormal.LengthSquared() > 1e-14f then
                let normal = Vector3.Normalize localNormal
                let minLocal = Vector3.Min(p0, Vector3.Min(p1, p2))
                let maxLocal = Vector3.Max(p0, Vector3.Max(p1, p2))
                let minCellX = int (MathF.Floor(minLocal.X / cellX))
                let maxCellX = int (MathF.Floor(maxLocal.X / cellX))
                let minCellY = int (MathF.Floor(minLocal.Y / cellY))
                let maxCellY = int (MathF.Floor(maxLocal.Y / cellY))
                let minCellZ = int (MathF.Floor(minLocal.Z / cellZ))
                let maxCellZ = int (MathF.Floor(maxLocal.Z / cellZ))
                let polygon = [ p0, uvAt i0; p1, uvAt i1; p2, uvAt i2 ]
                let mutable cx = minCellX
                while cx <= maxCellX && not exceeded do
                    let mutable cy = minCellY
                    while cy <= maxCellY && not exceeded do
                        let mutable cz = minCellZ
                        while cz <= maxCellZ && not exceeded do
                            let boxMin = Vector3(float32 cx * cellX, float32 cy * cellY, float32 cz * cellZ)
                            let boxMax = Vector3(float32 (cx + 1) * cellX, float32 (cy + 1) * cellY, float32 (cz + 1) * cellZ)
                            let clipped = clipPolygonToBox boxMin boxMax polygon
                            if clipped.Length >= 3 then
                                let points = clipped |> List.map fst
                                let area = polygonArea3d points
                                if area > 1e-10f then
                                    for i in 1 .. clipped.Length - 2 do
                                        let a = clipped.[0]
                                        let b = clipped.[i]
                                        let c = clipped.[i + 1]
                                        let descriptor =
                                            { P0 = fst a; P1 = fst b; P2 = fst c
                                              Normal = normal
                                              Uv0 = snd a; Uv1 = snd b; Uv2 = snd c }
                                        let key = struct (cx, cy, cz)
                                        match cells.TryGetValue key with
                                        | true, list -> list.Add descriptor
                                        | false, _ ->
                                            let list = ResizeArray()
                                            list.Add descriptor
                                            cells.[key] <- list
                                        clippedCount <- clippedCount + 1
                                        if collectionMetric clippedCount cells.Count > GrassDirectoryBudgetBytes then exceeded <- true
                            cz <- cz + 1
                        cy <- cy + 1
                    cx <- cx + 1
    if exceeded then
        limitExceeded (collectionMetric clippedCount cells.Count)
    else
    let cellList =
        cells
        |> Seq.map (fun (KeyValue (key, values)) -> key, values.ToArray())
        |> Seq.sortBy (fun (struct (cx, cy, cz), _) -> cx, cy, cz)
        |> Seq.toArray
    let allClipped = ResizeArray<GrassTriangleDescriptor>()
    let patches = ResizeArray<GrassPatchDescriptor>()
    let mutable segmentCount = 0
    let mutable fractionalCarry = 0.0f
    let mutable patchExceeded = false
    let mutable cellIndex = 0
    while cellIndex < cellList.Length && not patchExceeded do
        let struct (cx, cy, cz), cellTriangles = cellList.[cellIndex]
        cellIndex <- cellIndex + 1
        let mutable segmentList = ResizeArray<GrassPatchSegment>()
        let mutable rootCount = 0
        let mutable triangleCount = 0
        let mutable localBounds = initialBounds
        let flushPatch () =
            if segmentList.Count > 0 then
                patches.Add
                    { Index = patches.Count
                      CellX = cx; CellY = cy; CellZ = cz
                      LocalBounds = localBounds
                      WorldBounds = transformBounds transform localBounds
                      Segments = segmentList.ToArray()
                      RootCount = rootCount
                      TriangleCount = triangleCount }
                segmentList <- ResizeArray()
                rootCount <- 0
                triangleCount <- 0
                localBounds <- initialBounds
        let mutable trianglePosition = 0
        while trianglePosition < cellTriangles.Length && not patchExceeded do
            let descriptor = cellTriangles.[trianglePosition]
            trianglePosition <- trianglePosition + 1
            let localArea = 0.5f * Vector3.Cross(descriptor.P1 - descriptor.P0, descriptor.P2 - descriptor.P0).Length()
            let area = localArea * areaFactor scaleX scaleY scaleZ descriptor.Normal
            let exact = area * candidateDensity + fractionalCarry
            let candidateCount = int (MathF.Floor exact)
            fractionalCarry <- exact - float32 candidateCount
            let clippedIndex = allClipped.Count
            allClipped.Add descriptor
            localBounds <- mergeBounds localBounds (descriptorBounds descriptor)
            let mutable remaining = candidateCount
            let mutable start = 0
            let addSegments () =
                if remaining > 0 then
                    let availableRoots = MaxRootsPerPatch - rootCount
                    let availableTriangles = MaxTrianglesPerPatch - triangleCount
                    if availableRoots <= 0 || availableTriangles <= 0 then flushPatch ()
                    localBounds <- mergeBounds localBounds (descriptorBounds descriptor)
                    let take = min remaining (min availableRoots (MaxRootsPerPatch))
                    if take > 0 then
                        segmentList.Add { ClippedTriangle = clippedIndex; CandidateStart = start; CandidateCount = take; TotalCandidates = candidateCount }
                        rootCount <- rootCount + take
                        triangleCount <- triangleCount + 1
                        segmentCount <- segmentCount + 1
                        start <- start + take
                        remaining <- remaining - take
            while remaining > 0 && not patchExceeded do
                let before = segmentList.Count
                addSegments ()
                if retainedMetric clippedCount patches.Count segmentCount > GrassDirectoryBudgetBytes then patchExceeded <- true
                if segmentList.Count = before && remaining > 0 then flushPatch ()
        if not patchExceeded then
            flushPatch ()
            if retainedMetric clippedCount patches.Count segmentCount > GrassDirectoryBudgetBytes then patchExceeded <- true
    if patchExceeded then
        limitExceeded (retainedMetric clippedCount patches.Count segmentCount)
    else
    let clippedArray = allClipped.ToArray()
    let patchArray = patches.ToArray()
    let bytes = retainedMetric clippedArray.Length patchArray.Length segmentCount
    if bytes > GrassDirectoryBudgetBytes then
        limitExceeded bytes
    else
    let hashes = Array.map triangleHash clippedArray
    { PlacementKey = placementKey
      Transform = transform
      GeometryRevision = geometryRevision
      MaxDensity = candidateDensity
      ClippedTriangles = clippedArray
      TriangleHashes = hashes
      EstimatedBytes = bytes
      Failure = None
      Patches = patchArray }

let createDirectory
    (placementKey: string)
    (transform: Matrix4x4)
    (geometryRevision: uint64)
    (positions: float32 array)
    (uvs: float32 array)
    (indices: int array) : GrassPatchDirectory =
    createDirectoryWithDensity placementKey transform geometryRevision positions uvs indices MaxSupportedDensity

// Priority selection against the fixed maximum-density lattice: a candidate `j` is selected for
// generation while `frac((j + u) / n) <= t` where `t = capacity / MaxSupportedDensity`. The
// selected index set is a monotonic superset as capacity grows; roots keep identical positions,
// priorities and relative order, so increasing density only appends roots (FR-005).
let private selectionCuts (n: int) (u: float32) (t: float32) : struct (int * int * int) =
    if n <= 0 || t <= 0.0f then struct (0, 0, 0)
    elif t >= 1.0f then struct (n, n, n)
    else
    let nf = float n
    let ud = float u
    let limit = double t * nf
    let bCeil = int (Math.Clamp(Math.Ceiling(nf - ud), 0.0, nf))
    let aEnd = max 0 (min bCeil (int (Math.Clamp(Math.Ceiling(limit - ud) + 2.0, 0.0, nf))))
    let bStart = max aEnd (max 0 (min n (int (Math.Clamp(Math.Ceiling(nf - ud) - 2.0, 0.0, nf)))))
    let bEnd = min n (max bStart (int (Math.Clamp(Math.Ceiling(nf - ud + limit) + 2.0, 0.0, nf))))
    struct (aEnd, bStart, bEnd)

/// Upper bound on the resident root count for a patch generated at `capacity` (used for budget
/// planning; actual generation applies the exact priority test).
let rootCountAt (directory: GrassPatchDirectory) (patch: GrassPatchDescriptor) (capacity: float32) : int =
    let t = max 0.0f (min 1.0f (capacity / MaxSupportedDensity))
    if t <= 0.0f then 0 else
    let mutable total = 0
    for segment in patch.Segments do
        let s = segment.CandidateStart
        let e = segment.CandidateStart + segment.CandidateCount
        let count =
            if t >= 1.0f then e - s
            else
                let u = floatFromHash directory.TriangleHashes.[segment.ClippedTriangle]
                let n = max 1 segment.TotalCandidates
                let struct (aEnd, bStart, bEnd) = selectionCuts n u t
                let aCount = max 0 (min e aEnd - s)
                let bCount = max 0 (min e bEnd - max s bStart)
                aCount + bCount
        total <- total + count
    total

// Generate the resident root records for one patch from the retained directory clipped triangles,
// limited to candidates selected at `capacity` (the directory lattice itself is always full
// maximum density so capacity changes never alter candidate identities).
let generatePatchRootsAt (directory: GrassPatchDirectory) (patch: GrassPatchDescriptor) (capacity: float32) : GrassRootRecord array =
    let t = max 0.0f (min 1.0f (capacity / MaxSupportedDensity))
    if t <= 0.0f then [||] else
    let roots = ResizeArray<GrassRootRecord>(rootCountAt directory patch capacity)
    for segment in patch.Segments do
        let seed = directory.TriangleHashes.[segment.ClippedTriangle]
        let spatialSeed = seed ^^^ 0x9e3779b97f4a7c15UL
        let u = floatFromHash seed
        let total = max 1 segment.TotalCandidates
        let struct (aEnd, bStart, bEnd) = selectionCuts total u t
        let addRange (first: int) (last: int) =
            let mutable j = max segment.CandidateStart first
            let stop = min (segment.CandidateStart + segment.CandidateCount) last
            while j < stop do
                let raw = (float32 j + u) / float32 total
                let priority = raw - MathF.Floor raw
                if t >= 1.0f || priority <= t then
                    let r1 = floatFromHash (hash64 (int64 j) spatialSeed)
                    let r2 = floatFromHash (hash64 (int64 (j + 7919)) spatialSeed)
                    let su = MathF.Sqrt r1
                    let b0 = 1.0f - su
                    let b1 = su * (1.0f - r2)
                    let b2 = su * r2
                    roots.Add
                        { TriangleIndex = segment.ClippedTriangle
                          BaryU = b0
                          BaryV = b1
                          Priority = priority }
                j <- j + 1
        addRange 0 aEnd
        if bEnd > bStart then addRange bStart bEnd
    let array = roots.ToArray()
    Array.sortInPlaceBy (fun root -> root.Priority) array
    array

let generatePatchRoots (directory: GrassPatchDirectory) (patch: GrassPatchDescriptor) : GrassRootRecord array =
    generatePatchRootsAt directory patch MaxSupportedDensity

/// Floor-rounded priority lookup for drawing prefixes. Roots from generatePatchRoots are already
/// priority-sorted, so the common path is a single linear pass; an unsorted caller still gets a
/// sorted lookup.
let priorityLookup (roots: GrassRootRecord array) : uint16 array =
    let lookup = Array.zeroCreate<uint16> roots.Length
    let mutable sorted = true
    let mutable previous = 0
    for i in 0 .. roots.Length - 1 do
        let value = int (uint16 (MathF.Floor(roots.[i].Priority * 65535.0f)))
        lookup.[i] <- uint16 value
        if i > 0 && value < previous then sorted <- false
        previous <- value
    if sorted then lookup else Array.sort lookup

/// Conservative prefix count for a threshold: entries <= floor(threshold * 65535) include the whole
/// threshold bucket; the vertex shader performs exact rejection on the returned roots.
let prefixCountForThreshold (lookup: uint16 array) (threshold: float32) : int =
    if lookup.Length = 0 || threshold <= 0.0f then 0
    elif threshold >= 1.0f then lookup.Length
    else
    let cutoff = uint16 (MathF.Floor(threshold * 65535.0f))
    let mutable lo = 0
    let mutable hi = lookup.Length
    while lo < hi do
        let mid = (lo + hi) / 2
        if lookup.[mid] <= cutoff then lo <- mid + 1 else hi <- mid
    lo

let descriptorWorldBounds (directory: GrassPatchDirectory) (patch: GrassPatchDescriptor) : GrassBounds =
    transformBounds directory.Transform patch.LocalBounds

let patchRootCount (patch: GrassPatchDescriptor) : int = patch.RootCount

let directoryByteSize (directory: GrassPatchDirectory) : int64 = directory.EstimatedBytes
