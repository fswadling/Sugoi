module SplatMap

open System
open System.Numerics
open System.Security.Cryptography

type PaintChannel =
    | Red
    | Green
    | Blue
    | Alpha

let channelIndex (channel: PaintChannel) : int =
    match channel with
    | Red -> 0
    | Green -> 1
    | Blue -> 2
    | Alpha -> 3

let channelName (channel: PaintChannel) : string =
    match channel with
    | Red -> "Red"
    | Green -> "Green"
    | Blue -> "Blue"
    | Alpha -> "Alpha"

let tryChannel (name: string) : PaintChannel option =
    match name.Trim().ToLowerInvariant() with
    | "red" -> Some Red
    | "green" -> Some Green
    | "blue" -> Some Blue
    | "alpha" -> Some Alpha
    | _ -> None

/// Identity of one authored paint map on a definition (spec 132). Primary has a fixed identity;
/// extra maps carry a persistent GUID so rename, reorder and reassignment never redirect paint.
type PaintMapId =
    | Primary
    | Extra of Guid

let mapIdKey (id: PaintMapId) : string =
    match id with
    | Primary -> ""
    | Extra guid -> guid.ToString("D")

/// Deterministic order for GPU array layers, batch keys and cache keys: Primary first, then
/// extras by ascending canonical lowercase GUID string compared ordinally.
let compareMapIds (a: PaintMapId) (b: PaintMapId) : int =
    String.CompareOrdinal(mapIdKey a, mapIdKey b)

let mapIdName (id: PaintMapId) : string =
    match id with
    | Primary -> "Primary"
    | Extra guid -> "Extra " + guid.ToString("D")

/// A painted source: a map identity and a channel on that map.
[<Struct>]
type PaintSource =
    { Map : PaintMapId
      Channel : PaintChannel }

/// Shared Constant/Painted scalar binding. The zero endpoint type belongs to the owner: ground
/// properties allow explicit values or the original material, grass uses numbers.
type ScalarBinding<'Zero> =
    | ConstantValue of float32
    | PaintedValue of PaintSource * Zero : 'Zero * Full : float32

/// One additional map's four channel names: None is unused, Some names an Independent channel.
/// Textures and Blend cannot be expressed here.
[<Struct>]
type ExtraChannels =
    { Red : string option
      Green : string option
      Blue : string option
      Alpha : string option }

type ExtraMap =
    { Id : Guid
      Name : string
      Channels : ExtraChannels }

type ChannelRole =
    | Blend
    | Independent

[<Struct>]
type ChannelRoles =
    { Red : ChannelRole
      Green : ChannelRole
      Blue : ChannelRole
      Alpha : ChannelRole }

let allBlendRoles : ChannelRoles =
    { Red = Blend; Green = Blend; Blue = Blend; Alpha = Blend }

let roleOf (channel: PaintChannel) (roles: ChannelRoles) : ChannelRole =
    match channel with
    | Red -> roles.Red
    | Green -> roles.Green
    | Blue -> roles.Blue
    | Alpha -> roles.Alpha

let withRole (channel: PaintChannel) (role: ChannelRole) (roles: ChannelRoles) : ChannelRoles =
    match channel with
    | Red -> { roles with Red = role }
    | Green -> { roles with Green = role }
    | Blue -> { roles with Blue = role }
    | Alpha -> { roles with Alpha = role }

let rolesOfArray (values: ChannelRole array) : ChannelRoles =
    if values.Length <> 4 then invalidArg "values" "channel roles require four entries"
    { Red = values.[0]; Green = values.[1]; Blue = values.[2]; Alpha = values.[3] }

let roleArray (roles: ChannelRoles) : ChannelRole array =
    [| roles.Red; roles.Green; roles.Blue; roles.Alpha |]

[<Struct>]
type MapLayout =
    { OriginX : float32
      OriginZ : float32
      ExtentX : float32
      ExtentZ : float32
      Width : int
      Height : int }

[<ReferenceEquality>]
type Map =
    { OriginX : float32
      OriginZ : float32
      ExtentX : float32
      ExtentZ : float32
      Width : int
      Height : int
      Weights : byte[]
      Roles : ChannelRoles }

type Reference =
    { Hash : string
      OriginX : float32
      OriginZ : float32
      ExtentX : float32
      ExtentZ : float32
      Width : int
      Height : int
      Roles : ChannelRoles }

type Paint =
    | Painted of Map
    | Damaged of Reference * Reason : string

/// Sparse per-target paint keyed by map identity. A missing entry reads zero.
type PaintSet = Map<PaintMapId, Paint>

type PartPaint =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Paints : PaintSet }

[<Struct>]
type SampleChange =
    { Index : int
      Before : uint32
      After : uint32 }

type PaintChange =
    | PaintSet of Before : Paint option * After : Paint option
    | PaintPatch of Layout : MapLayout * Changes : SampleChange array

[<Struct>]
type MapPlan =
    { OriginX : float32
      OriginZ : float32
      ExtentX : float32
      ExtentZ : float32
      Width : int
      Height : int
      Density : float32
      Reduced : bool }

let layoutOf (map: Map) : MapLayout =
    { OriginX = map.OriginX
      OriginZ = map.OriginZ
      ExtentX = map.ExtentX
      ExtentZ = map.ExtentZ
      Width = map.Width
      Height = map.Height }

let referenceOf (map: Map) (hash: string) : Reference =
    { Hash = hash
      OriginX = map.OriginX
      OriginZ = map.OriginZ
      ExtentX = map.ExtentX
      ExtentZ = map.ExtentZ
      Width = map.Width
      Height = map.Height
      Roles = map.Roles }

let isLowerHex64 (text: string) : bool =
    not (String.IsNullOrEmpty text) &&
    text.Length = 64 &&
    text |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

let validateLayout (originX: float32) (originZ: float32) (extentX: float32) (extentZ: float32) (width: int) (height: int) : Result<unit, string> =
    if not (Single.IsFinite originX && Single.IsFinite originZ && Single.IsFinite extentX && Single.IsFinite extentZ) then
        Error "paint mapping must be finite"
    elif extentX <= 0.0f || extentZ <= 0.0f then
        Error "paint extent must be positive"
    elif width <= 0 || height <= 0 then
        Error "paint dimensions must be positive"
    elif width > 4096 || height > 4096 then
        Error "paint dimensions exceed the 4096 longest-axis limit"
    else Ok ()

let validateReference (reference: Reference) : Result<unit, string> =
    match validateLayout reference.OriginX reference.OriginZ reference.ExtentX reference.ExtentZ reference.Width reference.Height with
    | Error reason -> Error reason
    | Ok () ->
    if not (isLowerHex64 reference.Hash) then Error "paint reference hash must be 64 lowercase hex characters"
    else Ok ()

/// The first sample whose Blend-role bytes exceed the shared 255 budget. Allocation-free: this
/// runs over every sample on validation and storage paths.
let blendBudgetViolation (roles: ChannelRoles) (map: Map) : int option =
    if isNull map.Weights then Some 0 else
    let weights = map.Weights
    let count = min (map.Width * map.Height) (weights.Length / 4)
    let mutable failure = None
    let mutable sample = 0
    while failure.IsNone && sample < count do
        let offset = sample * 4
        let mutable blendSum = 0
        if roles.Red = Blend then blendSum <- blendSum + int weights.[offset]
        if roles.Green = Blend then blendSum <- blendSum + int weights.[offset + 1]
        if roles.Blue = Blend then blendSum <- blendSum + int weights.[offset + 2]
        if roles.Alpha = Blend then blendSum <- blendSum + int weights.[offset + 3]
        if blendSum > 255 then failure <- Some sample
        sample <- sample + 1
    failure

let validateMap (map: Map) : Result<unit, string> =
    match validateLayout map.OriginX map.OriginZ map.ExtentX map.ExtentZ map.Width map.Height with
    | Error reason -> Error reason
    | Ok () ->
    if isNull map.Weights then Error "paint weights are missing"
    elif map.Weights.Length <> map.Width * map.Height * 4 then Error "paint weights length does not match dimensions"
    else
    match blendBudgetViolation map.Roles map with
    | Some sample -> Error (sprintf "paint sample %d exceeds the Blend channel budget" sample)
    | None -> Ok ()

let encode (map: Map) : byte[] =
    map.Weights

let hashBytes (bytes: byte[]) : string =
    let hash = SHA256.HashData bytes
    Convert.ToHexString(hash).ToLowerInvariant()

let hashMap (map: Map) : string =
    hashBytes map.Weights

let decode (reference: Reference) (bytes: byte[]) : Result<Map, string> =
    match validateReference reference with
    | Error reason -> Error reason
    | Ok () ->
    if bytes.Length <> reference.Width * reference.Height * 4 then
        Error (sprintf "paint payload length %d does not match %dx%d" bytes.Length reference.Width reference.Height)
    elif not (String.Equals(hashBytes bytes, reference.Hash, StringComparison.Ordinal)) then
        Error "paint payload hash does not match the reference"
    else
        Ok
            { OriginX = reference.OriginX
              OriginZ = reference.OriginZ
              ExtentX = reference.ExtentX
              ExtentZ = reference.ExtentZ
              Width = reference.Width
              Height = reference.Height
              Weights = bytes
              Roles = reference.Roles }

let sameMap (a: Map) (b: Map) : bool =
    if obj.ReferenceEquals(a, b) then true
    else
        a.OriginX = b.OriginX &&
        a.OriginZ = b.OriginZ &&
        a.ExtentX = b.ExtentX &&
        a.ExtentZ = b.ExtentZ &&
        a.Width = b.Width &&
        a.Height = b.Height &&
        a.Roles = b.Roles &&
        not (isNull a.Weights) &&
        not (isNull b.Weights) &&
        a.Weights.AsSpan().SequenceEqual(b.Weights.AsSpan())

let samePaint (a: Paint option) (b: Paint option) : bool =
    match a, b with
    | None, None -> true
    | Some (Painted ma), Some (Painted mb) -> sameMap ma mb
    | Some (Damaged (ra, reasona)), Some (Damaged (rb, reasonb)) -> ra = rb && reasona = reasonb
    | _ -> false

let planMap
    (minX: float32)
    (minZ: float32)
    (maxX: float32)
    (maxZ: float32)
    (scaleX: float32)
    (scaleZ: float32)
    (density: float32) : Result<MapPlan, string> =
    let extentX = maxX - minX
    let extentZ = maxZ - minZ
    if not (Single.IsFinite extentX && Single.IsFinite extentZ && Single.IsFinite scaleX && Single.IsFinite scaleZ && Single.IsFinite density) then
        Error "paint footprint inputs must be finite"
    elif extentX <= 0.0f || extentZ <= 0.0f then
        Error "target has zero width or depth and cannot be painted"
    elif scaleX <= 0.0f || scaleZ <= 0.0f then
        Error "target physical scale must be positive"
    elif density <= 0.0f then
        Error "paint density must be positive"
    else
    let physicalX = extentX * abs scaleX
    let physicalZ = extentZ * abs scaleZ
    let mutable usedDensity = density
    let mutable width = max 1 (int (MathF.Ceiling(physicalX * usedDensity)))
    let mutable height = max 1 (int (MathF.Ceiling(physicalZ * usedDensity)))
    let mutable reduced = false
    let longest = max width height
    if longest > 4096 then
        let factor = 4096.0f / float32 longest
        usedDensity <- density * factor
        width <- max 1 (int (MathF.Ceiling(physicalX * usedDensity)))
        height <- max 1 (int (MathF.Ceiling(physicalZ * usedDensity)))
        width <- min width 4096
        height <- min height 4096
        reduced <- true
    Ok
        { OriginX = minX
          OriginZ = minZ
          ExtentX = extentX
          ExtentZ = extentZ
          Width = width
          Height = height
          Density = usedDensity
          Reduced = reduced }

let createMap (plan: MapPlan) : Map =
    { OriginX = plan.OriginX
      OriginZ = plan.OriginZ
      ExtentX = plan.ExtentX
      ExtentZ = plan.ExtentZ
      Width = plan.Width
      Height = plan.Height
      Weights = Array.zeroCreate (plan.Width * plan.Height * 4)
      Roles = allBlendRoles }

let createMapWithRoles (plan: MapPlan) (roles: ChannelRoles) : Map =
    { createMap plan with Roles = roles }

let emptyMap (width: int) (height: int) : Map =
    { OriginX = 0.0f
      OriginZ = 0.0f
      ExtentX = 1.0f
      ExtentZ = 1.0f
      Width = width
      Height = height
      Weights = Array.zeroCreate (width * height * 4)
      Roles = allBlendRoles }

/// Smoothstep brush falloff from normalized distance. `t <= hardness` is full strength and
/// `t >= 1` is zero; hardness 1 is a hard edge.
let falloff (distanceWorld: float32) (radius: float32) (hardness: float32) : float32 =
    if radius <= 0.0f || distanceWorld >= radius then 0.0f
    elif distanceWorld <= 0.0f then 1.0f
    else
    let t = distanceWorld / radius
    let h = max 0.0f (min 1.0f hardness)
    if t <= h then 1.0f
    elif h >= 1.0f then 0.0f
    else
        let q = (t - h) / (1.0f - h)
        1.0f - q * q * (3.0f - 2.0f * q)

let distanceToSegment (px: float32) (py: float32) (ax: float32) (ay: float32) (bx: float32) (by: float32) : float32 =
    let vx = bx - ax
    let vy = by - ay
    let len2 = vx * vx + vy * vy
    let t =
        if len2 <= 1e-12f then 0.0f
        else max 0.0f (min 1.0f (((px - ax) * vx + (py - ay) * vy) / len2))
    let cx = ax + vx * t
    let cy = ay + vy * t
    MathF.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy))

let sampleUInt32 (weights: byte[]) (sampleIndex: int) : uint32 =
    let offset = sampleIndex * 4
    uint32 weights.[offset] |||
        (uint32 weights.[offset + 1] <<< 8) |||
        (uint32 weights.[offset + 2] <<< 16) |||
        (uint32 weights.[offset + 3] <<< 24)

/// Compute one sample replacement from a packed RGBA word. Returns the new packed word and
/// whether any byte changed; scalar math and struct results keep the paint loop allocation-free.
let applyPackedSample (packed: uint32) (channel: PaintChannel) (erase: bool) (strength: float32) : struct (uint32 * bool) =
    let s = max 0.0f (min 1.0f strength)
    if s <= 0.0f then struct (packed, false)
    else
    let c = channelIndex channel
    let p0 = float32 (int (packed &&& 0xFFu)) / 255.0f
    let p1 = float32 (int ((packed >>> 8) &&& 0xFFu)) / 255.0f
    let p2 = float32 (int ((packed >>> 16) &&& 0xFFu)) / 255.0f
    let p3 = float32 (int ((packed >>> 24) &&& 0xFFu)) / 255.0f
    let scale = 1.0f - s
    let mutable n0 = p0
    let mutable n1 = p1
    let mutable n2 = p2
    let mutable n3 = p3
    if erase then
        match c with
        | 0 -> n0 <- p0 * scale
        | 1 -> n1 <- p1 * scale
        | 2 -> n2 <- p2 * scale
        | _ -> n3 <- p3 * scale
    else
        n0 <- p0 * scale
        n1 <- p1 * scale
        n2 <- p2 * scale
        n3 <- p3 * scale
        match c with
        | 0 -> n0 <- MathF.Min(1.0f, n0 + s)
        | 1 -> n1 <- MathF.Min(1.0f, n1 + s)
        | 2 -> n2 <- MathF.Min(1.0f, n2 + s)
        | _ -> n3 <- MathF.Min(1.0f, n3 + s)
    let mutable q0 = int (MathF.Round(max 0.0f (min 1.0f n0) * 255.0f))
    let mutable q1 = int (MathF.Round(max 0.0f (min 1.0f n1) * 255.0f))
    let mutable q2 = int (MathF.Round(max 0.0f (min 1.0f n2) * 255.0f))
    let mutable q3 = int (MathF.Round(max 0.0f (min 1.0f n3) * 255.0f))
    let mutable excess = q0 + q1 + q2 + q3 - 255
    while excess > 0 do
        let mutable maxI = 0
        let mutable maxV = q0
        if q1 > maxV then maxV <- q1; maxI <- 1
        if q2 > maxV then maxV <- q2; maxI <- 2
        if q3 > maxV then maxV <- q3; maxI <- 3
        if maxV <= 0 then excess <- 0
        else
            match maxI with
            | 0 -> q0 <- q0 - 1
            | 1 -> q1 <- q1 - 1
            | 2 -> q2 <- q2 - 1
            | _ -> q3 <- q3 - 1
            excess <- excess - 1
    let next =
        uint32 q0 ||| (uint32 q1 <<< 8) ||| (uint32 q2 <<< 16) ||| (uint32 q3 <<< 24)
    struct (next, next <> packed)

/// Role-aware sample update. Blend paint scales only Blend bytes; Independent paint moves only the
/// selected byte toward the target. Quantisation keeps the Blend budget invariant.
let applyPackedSampleWithRoles (packed: uint32) (roles: ChannelRoles) (channel: PaintChannel) (erase: bool) (strength: float32) (targetCoverage: float32) : struct (uint32 * bool) =
    let s = max 0.0f (min 1.0f strength)
    if s <= 0.0f then struct (packed, false)
    else
    let c = channelIndex channel
    let p0 = float32 (int (packed &&& 0xFFu)) / 255.0f
    let p1 = float32 (int ((packed >>> 8) &&& 0xFFu)) / 255.0f
    let p2 = float32 (int ((packed >>> 16) &&& 0xFFu)) / 255.0f
    let p3 = float32 (int ((packed >>> 24) &&& 0xFFu)) / 255.0f
    let mutable n0 = p0
    let mutable n1 = p1
    let mutable n2 = p2
    let mutable n3 = p3
    let scale = 1.0f - s
    let role = roleOf channel roles
    if erase then
        match c with
        | 0 -> n0 <- p0 * scale
        | 1 -> n1 <- p1 * scale
        | 2 -> n2 <- p2 * scale
        | _ -> n3 <- p3 * scale
    elif role = Independent then
        let t = max 0.0f (min 1.0f targetCoverage)
        match c with
        | 0 -> n0 <- p0 + s * (t - p0)
        | 1 -> n1 <- p1 + s * (t - p1)
        | 2 -> n2 <- p2 + s * (t - p2)
        | _ -> n3 <- p3 + s * (t - p3)
    else
        if roles.Red = Blend then n0 <- p0 * scale
        if roles.Green = Blend then n1 <- p1 * scale
        if roles.Blue = Blend then n2 <- p2 * scale
        if roles.Alpha = Blend then n3 <- p3 * scale
        match c with
        | 0 -> n0 <- MathF.Min(1.0f, n0 + s)
        | 1 -> n1 <- MathF.Min(1.0f, n1 + s)
        | 2 -> n2 <- MathF.Min(1.0f, n2 + s)
        | _ -> n3 <- MathF.Min(1.0f, n3 + s)
    let mutable q0 = int (MathF.Round(max 0.0f (min 1.0f n0) * 255.0f))
    let mutable q1 = int (MathF.Round(max 0.0f (min 1.0f n1) * 255.0f))
    let mutable q2 = int (MathF.Round(max 0.0f (min 1.0f n2) * 255.0f))
    let mutable q3 = int (MathF.Round(max 0.0f (min 1.0f n3) * 255.0f))
    let mutable blendSum = 0
    if roles.Red = Blend then blendSum <- blendSum + q0
    if roles.Green = Blend then blendSum <- blendSum + q1
    if roles.Blue = Blend then blendSum <- blendSum + q2
    if roles.Alpha = Blend then blendSum <- blendSum + q3
    while blendSum > 255 do
        let mutable maxI = -1
        let mutable maxV = 0
        if roles.Red = Blend && q0 > maxV then maxV <- q0; maxI <- 0
        if roles.Green = Blend && q1 > maxV then maxV <- q1; maxI <- 1
        if roles.Blue = Blend && q2 > maxV then maxV <- q2; maxI <- 2
        if roles.Alpha = Blend && q3 > maxV then maxV <- q3; maxI <- 3
        if maxI < 0 then blendSum <- 0 else
        match maxI with
        | 0 -> q0 <- q0 - 1
        | 1 -> q1 <- q1 - 1
        | 2 -> q2 <- q2 - 1
        | _ -> q3 <- q3 - 1
        blendSum <- blendSum - 1
    let next =
        uint32 q0 ||| (uint32 q1 <<< 8) ||| (uint32 q2 <<< 16) ||| (uint32 q3 <<< 24)
    struct (next, next <> packed)

let applySampleWithRoles (weights: byte[]) (sampleIndex: int) (roles: ChannelRoles) (channel: PaintChannel) (erase: bool) (strength: float32) (targetCoverage: float32) : bool =
    let existing = sampleUInt32 weights sampleIndex
    let struct (next, changed) = applyPackedSampleWithRoles existing roles channel erase strength targetCoverage
    if changed then
        let offset = sampleIndex * 4
        weights.[offset] <- byte (next &&& 0xFFu)
        weights.[offset + 1] <- byte ((next >>> 8) &&& 0xFFu)
        weights.[offset + 2] <- byte ((next >>> 16) &&& 0xFFu)
        weights.[offset + 3] <- byte ((next >>> 24) &&& 0xFFu)
    changed

/// Paint or erase one sample in place. Returns true when any stored byte changed.
let applySample (weights: byte[]) (sampleIndex: int) (channel: PaintChannel) (erase: bool) (strength: float32) : bool =
    applySampleWithRoles weights sampleIndex allBlendRoles channel erase strength 1.0f

let private writeSampleChanges (after: bool) (width: int) (height: int) (weights: byte[]) (changes: SampleChange array) : Result<unit, string> =
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < changes.Length do
        let change = changes.[i]
        if change.Index < 0 || change.Index >= width * height then
            failure <- Some "paint patch sample index is out of range"
        else
        let offset = change.Index * 4
        let value = if after then change.After else change.Before
        weights.[offset + 0] <- byte (value &&& 0xFFu)
        weights.[offset + 1] <- byte ((value >>> 8) &&& 0xFFu)
        weights.[offset + 2] <- byte ((value >>> 16) &&& 0xFFu)
        weights.[offset + 3] <- byte ((value >>> 24) &&& 0xFFu)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private sameLayout (map: Map) (layout: MapLayout) : bool =
    map.OriginX = layout.OriginX && map.OriginZ = layout.OriginZ &&
    map.ExtentX = layout.ExtentX && map.ExtentZ = layout.ExtentZ &&
    map.Width = layout.Width && map.Height = layout.Height

let applyChange (after: bool) (current: Paint option) (change: PaintChange) : Result<Paint option, string> =
    match change with
    | PaintSet (before, next) -> Ok (if after then next else before)
    | PaintPatch (layout, changes) ->
    match current with
    | Some (Damaged _) -> Error "cannot patch damaged paint"
    | None -> Error "cannot patch an unpainted target"
    | Some (Painted map) ->
    if not (sameLayout map layout) then
        Error "paint patch does not match the current map layout"
    else
    let weights = Array.copy map.Weights
    match writeSampleChanges after map.Width map.Height weights changes with
    | Error reason -> Error reason
    | Ok () -> Ok (Some (Painted { map with Weights = weights }))

/// Apply a stroke patch over an optional previous paint. A patch applied forward to an
/// unpainted target creates the map from the layout; a reverse patch restores the previous
/// pixels. This is the compact history representation for ordinary painted strokes.
let applyStrokePatchWithRoles (after: bool) (current: Paint option) (layout: MapLayout) (roles: ChannelRoles) (changes: SampleChange array) : Result<Paint option, string> =
    match current with
    | None when after ->
        match validateLayout layout.OriginX layout.OriginZ layout.ExtentX layout.ExtentZ layout.Width layout.Height with
        | Error reason -> Error reason
        | Ok () ->
        let map =
            { OriginX = layout.OriginX
              OriginZ = layout.OriginZ
              ExtentX = layout.ExtentX
              ExtentZ = layout.ExtentZ
              Width = layout.Width
              Height = layout.Height
              Weights = Array.zeroCreate (layout.Width * layout.Height * 4)
              Roles = roles }
        match writeSampleChanges after layout.Width layout.Height map.Weights changes with
        | Error reason -> Error reason
        | Ok () -> Ok (Some (Painted map))
    | Some (Painted map) ->
        if not (sameLayout map layout) then Error "paint patch does not match the current map layout" else
        let weights = Array.copy map.Weights
        match writeSampleChanges after map.Width map.Height weights changes with
        | Error reason -> Error reason
        | Ok () -> Ok (Some (Painted { map with Weights = weights }))
    | Some (Damaged _) -> Error "cannot patch damaged paint"
    | None -> Error "cannot reverse a paint patch on an unpainted target"

let applyStrokePatch (after: bool) (current: Paint option) (layout: MapLayout) (changes: SampleChange array) : Result<Paint option, string> =
    applyStrokePatchWithRoles after current layout allBlendRoles changes

let validatePartPaintIdentity (partPaint: PartPaint) : Result<unit, string> =
    if String.IsNullOrWhiteSpace partPaint.Name then Error "part paint name must be nonblank"
    elif partPaint.SubmeshIndex < 0 then Error "part paint submesh index must be nonnegative"
    elif partPaint.SubmeshCount <= 0 then Error "part paint submesh count must be positive"
    else Ok ()

let validatePartPaint (partPaint: PartPaint) : Result<unit, string> =
    match validatePartPaintIdentity partPaint with
    | Error reason -> Error reason
    | Ok () ->
    partPaint.Paints
    |> Map.toList
    |> List.tryPick (fun (_, paint) ->
        match paint with
        | Painted map ->
            match validateMap map with
            | Error reason -> Some reason
            | Ok () -> None
        | Damaged (reference, _) ->
            match validateReference reference with
            | Error reason -> Some reason
            | Ok () -> None)
    |> function
        | Some reason -> Error reason
        | None -> Ok ()

/// Project-open validation: the part identity and any live map must be valid, while a retained
/// `Damaged` reference is kept for recovery even when its stored metadata is invalid.
let validateRetainedPartPaint (partPaint: PartPaint) : Result<unit, string> =
    match validatePartPaintIdentity partPaint with
    | Error reason -> Error reason
    | Ok () ->
    partPaint.Paints
    |> Map.toList
    |> List.tryPick (fun (_, paint) ->
        match paint with
        | Painted map ->
            match validateMap map with
            | Error reason -> Some reason
            | Ok () -> None
        | Damaged _ -> None)
    |> function
        | Some reason -> Error reason
        | None -> Ok ()
