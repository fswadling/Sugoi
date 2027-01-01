module GrassBatch

// Per-zone bounded grass patch residency (spec 129). Placement-relative 8 m local XYZ cells are
// clipped into deterministic patch directories (core/Grass.fs); patches are generated lazily,
// ranked into a desired resident set, admitted within explicit zone/global memory budgets and
// evicted deterministically with retained directories for byte-identical regeneration.

open System
open System.Collections.Generic
open System.Numerics
open Entity
open Surface
open Grass
open SplatMap

[<Struct>]
type GrassSource =
    { Key : string
      Transform : Matrix4x4
      GeometryRevision : uint64
      Submesh : EnvironmentAsset.LoadedSubmesh
      Technique : Surface.Technique
      LayeredKey : string
      PaintKey : string
      Effect : Grass.GrassEffect
      Footprint : Vector4
      PaintMap : SplatMap.Map option }

/// Resolves a painted source's paint array slice against the current patch binding without
/// allocating a closure per draw.
type SliceLookup() =
    let binding = ref (Unchecked.defaultof<PaintStore.LayeredBinding>)
    let resolve : SplatMap.PaintSource -> int =
        fun source -> PaintStore.sliceOf binding.Value source
    member _.SetBinding(value: PaintStore.LayeredBinding) : unit = binding.Value <- value
    member _.SliceOf : SplatMap.PaintSource -> int = resolve

/// Per-directory cache of each patch's paint coverage range, keyed by the paint map instance,
/// channel and footprint it was computed for (a paint edit always installs a new map instance).
type PatchCoverageCache() =
    member val Map : SplatMap.Map = Unchecked.defaultof<SplatMap.Map> with get, set
    member val Channel : SplatMap.PaintChannel = SplatMap.Red with get, set
    member val Footprint : Vector4 = Vector4.Zero with get, set
    member val Ranges : struct (float32 * float32) array = [||] with get, set
    member val Valid : bool array = [||] with get, set

type DirectoryEntry =
    { SourceKey : string
      Scale : Vector3
      GeometryRevision : uint64
      Directory : GrassPatchDirectory
      DescriptorBuffer : Gpu.Buffer
      Failure : DirectoryFailure option
      FailedEffect : Grass.GrassEffect option
      // Cached per-patch root count upper bounds for the capacity last planned for this directory.
      mutable RootCapacity : float32
      mutable RootCounts : int array
      // Cached per-patch paint coverage ranges (invalidated by paint map/channel/footprint change).
      Coverage : PatchCoverageCache }

type ResidentPatch =
    { Key : string
      SourceKey : string
      PatchIndex : int
      RootCount : int
      Lookup : uint16 array
      RootBuffer : Gpu.Buffer
      Bytes : int64
      MaxDensity : float32
      LocalBounds : GrassBounds
      mutable Technique : Surface.Technique
      mutable LayeredKey : string
      mutable PaintKey : string
      mutable BindingKey : string * string
      mutable Effect : Grass.GrassEffect
      mutable Footprint : Vector4
      mutable Material : Texture.Material
      mutable Transform : Matrix4x4
      mutable WorldBounds : Gltf.Bounds
      // Precomputed grass uniform descriptors and flags; rebuilt only when the effect or the
      // paint-array slice mapping changes.
      mutable DrawData : GrassRender.GrassDrawData
      mutable DrawValid : bool
      mutable DrawEffect : Grass.GrassEffect
      mutable DrawArrayKey : string
      mutable DrawImportedBase : bool
      mutable DrawLayerTile : Vector4 array }

[<Struct>]
type SyncSnapshot =
    { SourceHash : uint64
      SourceCount : int
      Camera : Vector3
      QualityTag : int
      WindDirection : float32
      WindSpeed : float32
      WindStrength : float32
      InteractiveSource : string
      HasBounds : bool
      BoundsMin : Vector3
      BoundsMax : Vector3
      HasBrush : bool
      Brush : Vector3
      FrustumActive : bool
      Frustum : Camera.Frustum
      ZoneBytes : int64
      GlobalBytes : int64 }

let private qualityTag (quality: Grass.Quality) : int =
    match quality with
    | Grass.Low -> 0
    | Grass.Medium -> 1
    | Grass.High -> 2
    | Grass.Ultra -> 3

let private samePlane (a: Camera.Plane) (b: Camera.Plane) : bool =
    a.Normal.X = b.Normal.X && a.Normal.Y = b.Normal.Y && a.Normal.Z = b.Normal.Z && a.Offset = b.Offset

let private sameFrustum (a: Camera.Frustum) (b: Camera.Frustum) : bool =
    samePlane a.Left b.Left && samePlane a.Right b.Right && samePlane a.Top b.Top
    && samePlane a.Bottom b.Bottom && samePlane a.Near b.Near && samePlane a.Far b.Far

let private sameSnapshot (a: SyncSnapshot) (b: SyncSnapshot) : bool =
    a.SourceHash = b.SourceHash
    && a.SourceCount = b.SourceCount
    && a.Camera = b.Camera
    && a.QualityTag = b.QualityTag
    && a.WindDirection = b.WindDirection
    && a.WindSpeed = b.WindSpeed
    && a.WindStrength = b.WindStrength
    && (a.InteractiveSource = b.InteractiveSource || (not (isNull a.InteractiveSource) && not (isNull b.InteractiveSource) && String.Equals(a.InteractiveSource, b.InteractiveSource, StringComparison.Ordinal)))
    && a.HasBounds = b.HasBounds
    && a.BoundsMin = b.BoundsMin
    && a.BoundsMax = b.BoundsMax
    && a.HasBrush = b.HasBrush
    && (not a.HasBrush || a.Brush = b.Brush)
    && a.FrustumActive = b.FrustumActive
    && (not a.FrustumActive || sameFrustum a.Frustum b.Frustum)
    && a.ZoneBytes = b.ZoneBytes
    && a.GlobalBytes = b.GlobalBytes

[<Struct>]
type Candidate =
    { Source : GrassSource
      Entry : DirectoryEntry
      Patch : GrassPatchDescriptor
      Capacity : float32
      RootCount : int
      // Bytes the patch will occupy once built, and the bytes of any resident copy it would replace.
      PatchBytes : int64
      ResidentBytes : int64
      WorldBounds : Gltf.Bounds
      Interactive : bool
      ActiveBrush : bool
      Distance : float32 }

let private compareInt (a: int) (b: int) : int =
    if a < b then -1
    elif a > b then 1
    else 0

let private candidateCompare (a: Candidate) (b: Candidate) : int =
    // Current brush intersections outrank retained pending/background work for next-frame feedback.
    let activeBrush = if a.ActiveBrush = b.ActiveBrush then 0 elif a.ActiveBrush then -1 else 1
    if activeBrush <> 0 then activeBrush else
    // Memory-releasing replacements run next so shrinking capacity frees budget promptly.
    let aReleasing = a.ResidentBytes > a.PatchBytes
    let bReleasing = b.ResidentBytes > b.PatchBytes
    let releasing = if aReleasing = bReleasing then 0 elif aReleasing then -1 else 1
    if releasing <> 0 then releasing else
    let interactive = if a.Interactive = b.Interactive then 0 elif a.Interactive then -1 else 1
    if interactive <> 0 then interactive else
    let distance =
        if a.Distance < b.Distance then -1
        elif a.Distance > b.Distance then 1
        else 0
    if distance <> 0 then distance else
    let cellX = compareInt a.Patch.CellX b.Patch.CellX
    if cellX <> 0 then cellX else
    let cellY = compareInt a.Patch.CellY b.Patch.CellY
    if cellY <> 0 then cellY else
    let cellZ = compareInt a.Patch.CellZ b.Patch.CellZ
    if cellZ <> 0 then cellZ else
    let index = compareInt a.Patch.Index b.Patch.Index
    if index <> 0 then index else String.CompareOrdinal(a.Source.Key, b.Source.Key)

let private candidateComparison = Comparison<Candidate>(candidateCompare)

/// An in-place paint edit (a live stroke mutates its draft map) covering a local XZ region of one
/// paint target, so cached grass paint coverage there must be rescanned. `ChannelMask` has a bit
/// per channel (Blend painting changes every Blend-role channel's weights).
[<Struct>]
type PaintInvalidation =
    { ChannelMask : int
      TargetKey : string
      MinX : float32
      MinZ : float32
      MaxX : float32
      MaxZ : float32 }

type GrassBatch =
    { mutable Directories : Dictionary<string, DirectoryEntry>
      mutable Residents : Dictionary<struct (string * int), ResidentPatch>
      mutable DrawList : ResidentPatch array
      mutable ZoneBytes : int64
      mutable ResidentPatches : int
      mutable Evictions : int
      mutable PatchesBuilt : int
      mutable RootsBuilt : int
      mutable DrawCalls : int
      mutable CoverageScans : int
      // Cumulative CPU build latency: directory construction/upload and patch root generation/upload.
      mutable DirectoryBuildMs : float32
      mutable PatchBuildMs : float32
      mutable LastDiagnostics : string array
      mutable LastActivation : Dictionary<string, bool>
      LastDensityBinding : Dictionary<string, GrassBinding>
      mutable Settled : bool
      mutable Snapshot : SyncSnapshot
      mutable DesiredCount : int
      mutable ResidentDesiredCount : int
      Candidates : ResizeArray<Candidate>
      Ordered : ResizeArray<Candidate>
      Present : HashSet<string>
      Stale : ResizeArray<string>
      InteractiveSources : HashSet<string>
      MissingSources : HashSet<string>
      // Patch-level interactive priority retained after a brush stroke ends until the affected
      // patches are generated or no longer desired, with each patch's latest brush distance.
      PendingBrushPatches : Dictionary<struct (string * int), float32>
      PendingBrushPrune : ResizeArray<struct (string * int)>
      Desired : HashSet<struct (string * int)>
      Diagnostics : ResizeArray<string>
      ReportedDiagnostics : HashSet<string>
      EvictionKeys : ResizeArray<struct (string * int)>
      Touched : ResizeArray<string>
      PaintInvalidations : ResizeArray<PaintInvalidation>
      SliceLookup : SliceLookup }

// Global cross-zone resident accounting (directories + patches + priority lookups). One render
// thread owns all grass batches.
let mutable private globalBytes = 0L

let globalResidentBytes () : int64 = globalBytes

let private patchBytes (rootCount: int) : int64 =
    int64 rootCount * 16L + int64 rootCount * 2L + 256L

let create () : GrassBatch =
    { Directories = Dictionary()
      Residents = Dictionary()
      DrawList = Array.empty
      ZoneBytes = 0L
      ResidentPatches = 0
      Evictions = 0
      PatchesBuilt = 0
      RootsBuilt = 0
      DrawCalls = 0
      CoverageScans = 0
      DirectoryBuildMs = 0.0f
      PatchBuildMs = 0.0f
      LastDiagnostics = Array.empty
      LastActivation = Dictionary()
      LastDensityBinding = Dictionary()
      Settled = false
      Snapshot = { SourceHash = 0UL; SourceCount = -1; Camera = Vector3.Zero; QualityTag = -1; WindDirection = 0.0f; WindSpeed = 0.0f; WindStrength = 0.0f; InteractiveSource = null; HasBounds = false; BoundsMin = Vector3.Zero; BoundsMax = Vector3.Zero; HasBrush = false; Brush = Vector3.Zero; FrustumActive = false; Frustum = Unchecked.defaultof<Camera.Frustum>; ZoneBytes = 0L; GlobalBytes = 0L }
      DesiredCount = 0
      ResidentDesiredCount = 0
      Candidates = ResizeArray()
      Ordered = ResizeArray()
      Present = HashSet()
      Stale = ResizeArray()
      InteractiveSources = HashSet()
      MissingSources = HashSet()
      PendingBrushPatches = Dictionary()
      PendingBrushPrune = ResizeArray()
      Desired = HashSet()
      Diagnostics = ResizeArray()
      ReportedDiagnostics = HashSet()
      EvictionKeys = ResizeArray()
      Touched = ResizeArray()
      PaintInvalidations = ResizeArray()
      SliceLookup = SliceLookup () }

/// Record an in-place paint edit so cached coverage for patches of the matching paint target
/// inside the local XZ region is rescanned on the next sync; the rest of the field keeps its
/// cache. `channelMask` bits mark every channel whose weights the edit could change.
let notePaintChange (batch: GrassBatch) (channelMask: int) (targetKey: string) (minX: float32) (minZ: float32) (maxX: float32) (maxZ: float32) : unit =
    batch.PaintInvalidations.Add { ChannelMask = channelMask; TargetKey = targetKey; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ }

/// A new draft map copied from `previous` starts with identical weights, so cached coverage
/// computed for `previous` transfers to the copy; only later edits need invalidation.
let notePaintCopy (batch: GrassBatch) (previous: SplatMap.Map) (copy: SplatMap.Map) : unit =
    for KeyValue (_, entry) in batch.Directories do
        let coverage = entry.Coverage
        if obj.ReferenceEquals(coverage.Map, previous) then coverage.Map <- copy

let private elapsedMs (start: int64) : float32 =
    float32 (float (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / float System.Diagnostics.Stopwatch.Frequency)

let private releasePatch (device: Gpu.Device) (patch: ResidentPatch) : unit =
    if patch.RootBuffer <> IntPtr.Zero then GrassRender.releaseBuffer device patch.RootBuffer

let private evictKey (batch: GrassBatch) (device: Gpu.Device) (key: struct (string * int)) : unit =
    match batch.Residents.TryGetValue key with
    | true, patch ->
        batch.Residents.Remove key |> ignore
        releasePatch device patch
        batch.ZoneBytes <- batch.ZoneBytes - patch.Bytes
        globalBytes <- globalBytes - patch.Bytes
        batch.Evictions <- batch.Evictions + 1
    | false, _ -> ()

let private releaseSource (batch: GrassBatch) (device: Gpu.Device) (sourceKey: string) : unit =
    batch.EvictionKeys.Clear()
    for KeyValue (key, patch) in batch.Residents do
        if patch.SourceKey = sourceKey then batch.EvictionKeys.Add key
    for key in batch.EvictionKeys do evictKey batch device key
    match batch.Directories.TryGetValue sourceKey with
    | true, entry ->
        batch.Directories.Remove sourceKey |> ignore
        if entry.DescriptorBuffer <> IntPtr.Zero then GrassRender.releaseDescriptorBuffer device entry.DescriptorBuffer
        if entry.Failure.IsNone then
            let bytes = entry.Directory.EstimatedBytes
            batch.ZoneBytes <- batch.ZoneBytes - bytes
            globalBytes <- globalBytes - bytes
    | false, _ -> ()

/// Release every directory and resident patch (zone release / unload / shutdown).
let release (device: Gpu.Device) (batch: GrassBatch) : unit =
    let keys = ResizeArray<string>()
    for KeyValue (key, _) in batch.Directories do keys.Add key
    for key in keys do releaseSource batch device key
    batch.Residents.Clear()
    batch.DrawList <- Array.empty
    batch.ResidentPatches <- 0
    batch.Settled <- false
    batch.DesiredCount <- 0
    batch.ResidentDesiredCount <- 0
    batch.PendingBrushPatches.Clear()
    batch.ReportedDiagnostics.Clear()
    batch.LastDensityBinding.Clear()
    batch.PaintInvalidations.Clear()
    batch.Snapshot <- { batch.Snapshot with SourceCount = -1 }

let private scaleOf (transform: Matrix4x4) : Vector3 =
    Vector3(
        Vector3.TransformNormal(Vector3.UnitX, transform).Length(),
        Vector3.TransformNormal(Vector3.UnitY, transform).Length(),
        Vector3.TransformNormal(Vector3.UnitZ, transform).Length())

let private sameScale (a: Vector3) (b: Vector3) : bool =
    let close x y = abs (x - y) <= 1e-4f * max 1.0f (max (abs x) (abs y))
    close a.X b.X && close a.Y b.Y && close a.Z b.Z

/// Conservative expansion of a patch's world bounds covering every blade the vertex shader can
/// generate: variation height (up to 1 + 0.4 * variation) and width (up to 1 + 0.3 * variation),
/// distance-LOD width widening (up to 3x), curvature bend and wind/flutter displacement.
let private expandedWorldBounds (transform: Matrix4x4) (patch: GrassPatchDescriptor) (effect: GrassEffect) (wind: WindSettings) : Gltf.Bounds =
    let local = Grass.transformBounds transform patch.LocalBounds
    let variation = Grass.maxBindingValue effect.Variation
    let bladeHeight = Grass.maxBindingValue effect.Height * (1.0f + 0.4f * variation)
    let curvatureReach = Grass.maxBindingValue effect.Curvature * bladeHeight * 0.45f
    let windReach = 0.30f * bladeHeight * max 0.0f wind.Strength * Grass.maxBindingValue effect.WindResponse
    let widthReach = Grass.maxBindingValue effect.Width * (1.0f + 0.3f * variation) * 1.5f
    let expansion = bladeHeight + curvatureReach + windReach + widthReach
    let pad = Vector3(expansion, expansion, expansion)
    { Min = local.Min - pad; Max = local.Max + pad }

let private nearestDistance (p: Vector3) (bounds: Gltf.Bounds) : float32 =
    let dx = max 0.0f (max (bounds.Min.X - p.X) (p.X - bounds.Max.X))
    let dy = max 0.0f (max (bounds.Min.Y - p.Y) (p.Y - bounds.Max.Y))
    let dz = max 0.0f (max (bounds.Min.Z - p.Z) (p.Z - bounds.Max.Z))
    MathF.Sqrt(dx * dx + dy * dy + dz * dz)

/// Paint-map local XZ overlap: the stroke region and patch bounds share the placement's local
/// frame, so tilt and local height never affect the match.
let private overlapsLocal (a: GrassBounds) (b: GrassBounds) : bool =
    a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z

let private intersects (a: Gltf.Bounds) (b: Gltf.Bounds) : bool =
    a.Min.X <= b.Max.X && a.Max.X >= b.Min.X
    && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y
    && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z

let private maxPossibleDensity (source: GrassSource) : float32 =
    if not source.Effect.Enabled then 0.0f else
    let value =
        match source.Effect.Density with
        | ConstantValue constant -> constant
        | PaintedValue (_, zero, full) ->
            // A map with no paint asset reads zero coverage, so the binding sits at its zero endpoint.
            if source.PaintMap.IsSome then max zero full else zero
    if value <= 0.0f then 0.0f else value

/// Conservative paint-coverage range (minimum, maximum) for `channel` over the texels overlapping
/// the patch's local-XZ footprint. Every texel whose filtered footprint can touch the patch is
/// inspected (one-texel margin for bilinear filtering), and coverage outside the map is zero, so
/// small painted strokes cannot fall between samples and full coverage is distinguishable from none.
let private patchCoverageRange (map: SplatMap.Map) (footprint: Vector4) (channel: SplatMap.PaintChannel) (bounds: GrassBounds) : struct (float32 * float32) =
    if isNull map.Weights || map.Width <= 0 || map.Height <= 0 then struct (0.0f, 0.0f) else
    let extentX = max 1e-6f footprint.Z
    let extentZ = max 1e-6f footprint.W
    let u0 = (bounds.Min.X - footprint.X) / extentX
    let u1 = (bounds.Max.X - footprint.X) / extentX
    let v0 = (bounds.Min.Z - footprint.Y) / extentZ
    let v1 = (bounds.Max.Z - footprint.Y) / extentZ
    if u1 < 0.0f || u0 > 1.0f || v1 < 0.0f || v0 > 1.0f then struct (0.0f, 0.0f) else
    let x0 = max 0 (int (MathF.Floor(u0 * float32 map.Width)) - 1)
    let x1 = min (map.Width - 1) (int (MathF.Floor(u1 * float32 map.Width)) + 1)
    let y0 = max 0 (int (MathF.Floor(v0 * float32 map.Height)) - 1)
    let y1 = min (map.Height - 1) (int (MathF.Floor(v1 * float32 map.Height)) + 1)
    let offset = SplatMap.channelIndex channel
    let weights = map.Weights
    let mutable minimum = 255uy
    let mutable maximum = 0uy
    let mutable y = y0
    while y <= y1 do
        let row = y * map.Width
        let mutable x = x0
        while x <= x1 do
            let index = (row + x) * 4 + offset
            if index >= 0 && index < weights.Length then
                let value = weights.[index]
                if value > maximum then maximum <- value
                if value < minimum then minimum <- value
            x <- x + 1
        y <- y + 1
    let outside = u0 < 0.0f || u1 > 1.0f || v0 < 0.0f || v1 > 1.0f
    let minimum = if outside || minimum = 0uy then 0.0f else float32 minimum / 255.0f
    struct (minimum, float32 maximum / 255.0f)

/// Whether the painted density binding can evaluate above zero somewhere in the patch. The
/// binding is monotonic in coverage, so an ascending binding peaks at the patch's coverage
/// maximum and a descending binding (painting removes grass) at its coverage minimum. Both
/// endpoints positive always produce grass and need no paint inspection at all.
let private paintedHasDensity (zero: float32) (full: float32) (struct (minimum, maximum): struct (float32 * float32)) : bool =
    let coverage = if full >= zero then maximum else minimum
    zero + (full - zero) * coverage > 0.0f

let private discardDirectoryGeometry (directory: GrassPatchDirectory) : GrassPatchDirectory =
    let hasGeometry =
        directory.ClippedTriangles.Length > 0 || directory.TriangleHashes.Length > 0 || directory.Patches.Length > 0
    if hasGeometry then
        { directory with ClippedTriangles = [||]; TriangleHashes = [||]; Patches = [||] }
    else
        directory

let private entryOf
    (source: GrassSource)
    (scale: Vector3)
    (directory: GrassPatchDirectory)
    (descriptorBuffer: Gpu.Buffer)
    (failure: DirectoryFailure option)
    (failedEffect: Grass.GrassEffect option) : DirectoryEntry =
    { SourceKey = source.Key
      Scale = scale
      GeometryRevision = source.GeometryRevision
      Directory = directory
      DescriptorBuffer = descriptorBuffer
      Failure = failure
      FailedEffect = failedEffect
      RootCapacity = -1.0f
      RootCounts = [||]
      Coverage = PatchCoverageCache () }

/// Ensure the source's patch directory exists (bounded by 16 MiB per placement/submesh and by
/// the zone/global budgets). Permanent failures are retained; temporary budget blocks retry when
/// budget becomes available.
let private ensureDirectory
    (device: Gpu.Device)
    (batch: GrassBatch)
    (source: GrassSource)
    (diagnostics: ResizeArray<string>) : DirectoryEntry voption =
    let scale = scaleOf source.Transform
    let mutable existingEntry = Unchecked.defaultof<DirectoryEntry>
    let hasExisting = batch.Directories.TryGetValue(source.Key, &existingEntry)
    let geometryChanged =
        if hasExisting then not (sameScale existingEntry.Scale scale) || existingEntry.GeometryRevision <> source.GeometryRevision
        else true
    let failureRetry =
        if not hasExisting then false else
        match existingEntry.Failure with
        | Some (BudgetBlocked (_, required)) ->
            // Temporary budget exhaustion auto-retries only when budget becomes available.
            batch.ZoneBytes + required <= GrassZonePatchBudgetBytes && globalBytes + required <= GrassGlobalPatchBudgetBytes
        | Some _ -> existingEntry.FailedEffect <> Some source.Effect
        | None -> false
    if geometryChanged || failureRetry then
        if hasExisting then releaseSource batch device source.Key
        // Directories keep the full maximum-density candidate lattice; density capacity only selects
        // a monotonic subset at root generation, so density edits never rebuild the directory.
        let directoryStart = System.Diagnostics.Stopwatch.GetTimestamp ()
        let directory = Grass.createDirectory source.Key source.Transform source.GeometryRevision source.Submesh.Positions source.Submesh.Uvs source.Submesh.Indices
        batch.DirectoryBuildMs <- batch.DirectoryBuildMs + elapsedMs directoryStart
        match directory.Failure with
        | Some (LimitExceeded reason) ->
            diagnostics.Add reason
            let entry = entryOf source scale (discardDirectoryGeometry directory) IntPtr.Zero (Some (LimitExceeded reason)) (Some source.Effect)
            batch.Directories.[source.Key] <- entry
            ValueSome entry
        | Some (AllocationFailed reason) ->
            diagnostics.Add reason
            let entry = entryOf source scale (discardDirectoryGeometry directory) IntPtr.Zero (Some (AllocationFailed reason)) (Some source.Effect)
            batch.Directories.[source.Key] <- entry
            ValueSome entry
        | _ ->
        let bytes = directory.EstimatedBytes
        let zoneFits = batch.ZoneBytes + bytes <= GrassZonePatchBudgetBytes
        let globalFits = globalBytes + bytes <= GrassGlobalPatchBudgetBytes
        if not (zoneFits && globalFits) then
            let reason = sprintf "grass patch directory for '%s' needs %d bytes; zone/global budget is currently full" source.Key bytes
            diagnostics.Add reason
            let entry = entryOf source scale (discardDirectoryGeometry directory) IntPtr.Zero (Some (BudgetBlocked (reason, bytes))) (Some source.Effect)
            batch.Directories.[source.Key] <- entry
            ValueSome entry
        else
        try
            let descriptorStart = System.Diagnostics.Stopwatch.GetTimestamp ()
            let descriptorBuffer = GrassRender.createDescriptorBuffer device directory.ClippedTriangles
            batch.DirectoryBuildMs <- batch.DirectoryBuildMs + elapsedMs descriptorStart
            let entry = entryOf source scale directory descriptorBuffer None None
            batch.Directories.[source.Key] <- entry
            batch.ZoneBytes <- batch.ZoneBytes + bytes
            globalBytes <- globalBytes + bytes
            ValueSome entry
        with ex ->
            let reason = sprintf "grass patch directory allocation for '%s' failed: %s" source.Key ex.Message
            diagnostics.Add reason
            let entry = entryOf source scale (discardDirectoryGeometry directory) IntPtr.Zero (Some (AllocationFailed reason)) (Some source.Effect)
            batch.Directories.[source.Key] <- entry
            ValueSome entry
    else
        ValueSome existingEntry

let private mixHash64 (h: uint64) (value: uint64) : uint64 = (h ^^^ value) * 1099511628211UL

let private mixHashFloat (h: uint64) (value: float32) : uint64 = mixHash64 h (uint64 (BitConverter.SingleToInt32Bits value))

let private mixHashTransform (start: uint64) (m: Matrix4x4) : uint64 =
    let mutable h = start
    h <- mixHashFloat h m.M11; h <- mixHashFloat h m.M12; h <- mixHashFloat h m.M13; h <- mixHashFloat h m.M14
    h <- mixHashFloat h m.M21; h <- mixHashFloat h m.M22; h <- mixHashFloat h m.M23; h <- mixHashFloat h m.M24
    h <- mixHashFloat h m.M31; h <- mixHashFloat h m.M32; h <- mixHashFloat h m.M33; h <- mixHashFloat h m.M34
    h <- mixHashFloat h m.M41; h <- mixHashFloat h m.M42; h <- mixHashFloat h m.M43; h <- mixHashFloat h m.M44
    h

let private mixGrassBinding (h: uint64) (binding: Grass.GrassBinding) : uint64 =
    match binding with
    | ConstantValue v -> mixHashFloat (mixHash64 h 1UL) v
    | PaintedValue (source, zero, full) ->
        let mutable h = mixHash64 h 2UL
        h <- mixHash64 h (uint64 (String.GetHashCode(SplatMap.mapIdKey source.Map, StringComparison.Ordinal)))
        h <- mixHash64 h (uint64 (SplatMap.channelIndex source.Channel + 1))
        h <- mixHashFloat h zero
        mixHashFloat h full

// The authored contrast reaches the screen through the per-draw uniform push, so it belongs in the
// snapshot hash: a contrast edit must refresh resident patch effects without rebuilding any patch.
let private mixGrassContrast (h: uint64) (contrast: Grass.GrassContrast) : uint64 =
    let shading = contrast.Shading
    let mutable h = mixGrassBinding h contrast.ClumpBrightness
    h <- mixGrassBinding h contrast.ClumpContrast
    h <- mixGrassBinding h contrast.ColourGrouping
    h <- mixGrassBinding h contrast.ColourPatchScale
    h <- mixHashFloat h contrast.WarmTint.X
    h <- mixHashFloat h contrast.WarmTint.Y
    h <- mixHashFloat h contrast.WarmTint.Z
    h <- mixGrassBinding h shading.RootShadeSparse
    h <- mixGrassBinding h shading.RootShadeDense
    h <- mixGrassBinding h shading.TipLighten
    h <- mixGrassBinding h shading.Transmission
    h <- mixGrassBinding h shading.LeafGain
    h <- mixGrassBinding h shading.PerBladeLean
    h <- mixGrassBinding h shading.CurvatureLean
    h <- mixGrassBinding h shading.ClumpLean
    h <- mixGrassBinding h shading.DiffuseFloor
    mixGrassBinding h shading.SlopeBias

let private mixGrassEffect (h: uint64) (effect: Grass.GrassEffect) : uint64 =
    let mutable h = mixHash64 h (uint64 (if effect.Enabled then 1 else 0))
    h <- mixGrassBinding h effect.Density
    h <- mixGrassBinding h effect.Height
    h <- mixGrassBinding h effect.Width
    h <- mixGrassBinding h effect.Curvature
    h <- mixGrassBinding h effect.Variation
    h <- mixGrassBinding h effect.WindResponse
    h <- mixGrassBinding h effect.MaxSlopeDegrees
    let colourMode =
        match effect.ColourMode with
        | Grass.Surface -> 1UL
        | Grass.Tinted -> 2UL
        | Grass.Custom -> 3UL
    h <- mixHash64 h colourMode
    h <- mixHashFloat h effect.Tint.X
    h <- mixHashFloat h effect.Tint.Y
    h <- mixHashFloat h effect.Tint.Z
    h <- mixHashFloat h effect.Custom.X
    h <- mixHashFloat h effect.Custom.Y
    h <- mixHashFloat h effect.Custom.Z
    mixGrassContrast h effect.Contrast

let private sourceHash (sources: IReadOnlyList<GrassSource>) : uint64 =
    let mutable h = 14695981039346656037UL
    let mutable i = 0
    while i < sources.Count do
        let source = sources.[i]
        h <- mixHash64 h (uint64 (String.GetHashCode(source.Key, StringComparison.Ordinal)))
        let technique =
            match source.Technique with
            | Surface.StaticLayeredPbr -> 1UL
            | _ -> 0UL
        h <- mixHash64 h technique
        h <- mixHash64 h source.GeometryRevision
        h <- mixHashTransform h source.Transform
        h <- mixHashFloat h source.Footprint.X
        h <- mixHashFloat h source.Footprint.Y
        h <- mixHashFloat h source.Footprint.Z
        h <- mixHashFloat h source.Footprint.W
        // The effect hash carries each binding's source map identity and channel (the packed slice
        // mapping), so a source or slice mapping change refreshes resident patch bindings.
        h <- mixGrassEffect h source.Effect
        h <- mixHash64 h (uint64 (String.GetHashCode(source.LayeredKey, StringComparison.Ordinal)))
        h <- mixHash64 h (uint64 (String.GetHashCode(source.PaintKey, StringComparison.Ordinal)))
        h <- mixHash64 h (if source.PaintMap.IsSome then 1UL else 0UL)
        match source.PaintMap with
        | Some map -> h <- mixHash64 h (uint64 (Runtime.CompilerServices.RuntimeHelpers.GetHashCode map))
        | None -> ()
        i <- i + 1
    h

let private snapshotOf
    (sources: IReadOnlyList<GrassSource>)
    (cameraPos: Vector3)
    (frustum: Camera.Frustum voption)
    (quality: Grass.Quality)
    (wind: WindSettings)
    (interactiveSource: string option)
    (interactiveBounds: GrassBounds option)
    (interactiveBrush: Vector3 option)
    (zoneBytes: int64)
    (globalBytes: int64) : SyncSnapshot =
    let mutable hasBounds = false
    let mutable boundsMin = Vector3.Zero
    let mutable boundsMax = Vector3.Zero
    match interactiveBounds with
    | Some bounds ->
        hasBounds <- true
        boundsMin <- Vector3(bounds.Min.X, 0.0f, bounds.Min.Z)
        boundsMax <- Vector3(bounds.Max.X, 0.0f, bounds.Max.Z)
    | None -> ()
    let mutable hasBrush = false
    let mutable brush = Vector3.Zero
    match interactiveBrush with
    | Some point ->
        hasBrush <- true
        brush <- point
    | None -> ()
    let interactiveKey =
        match interactiveSource with
        | Some key -> key
        | None -> null
    let frustumActive =
        match frustum with
        | ValueSome _ -> true
        | ValueNone -> false
    let frustumValue =
        match frustum with
        | ValueSome f -> f
        | ValueNone -> Unchecked.defaultof<Camera.Frustum>
    { SourceHash = sourceHash sources
      SourceCount = sources.Count
      Camera = cameraPos
      QualityTag = qualityTag quality
      WindDirection = wind.DirectionDegrees
      WindSpeed = wind.SpeedMetresPerSecond
      WindStrength = wind.Strength
      InteractiveSource = interactiveKey
      HasBounds = hasBounds
      BoundsMin = boundsMin
      BoundsMax = boundsMax
      HasBrush = hasBrush
      Brush = brush
      FrustumActive = frustumActive
      Frustum = frustumValue
      ZoneBytes = zoneBytes
      GlobalBytes = globalBytes }

/// Build one resident patch's GPU roots and compact lookup. CPU root records are discarded once
/// uploaded; only the count and compact priority lookup remain resident.
let private createPatch (device: Gpu.Device) (batch: GrassBatch) (candidate: Candidate) : ResidentPatch =
    let buildStart = System.Diagnostics.Stopwatch.GetTimestamp ()
    let roots = Grass.generatePatchRootsAt candidate.Entry.Directory candidate.Patch candidate.Capacity
    let lookup = Grass.priorityLookup roots
    let rootBuffer = GrassRender.createRootBuffer device roots
    batch.PatchBuildMs <- batch.PatchBuildMs + elapsedMs buildStart
    let bytes = patchBytes roots.Length
    let keyString = sprintf "%s|%d" candidate.Source.Key candidate.Patch.Index
    { Key = keyString
      SourceKey = candidate.Source.Key
      PatchIndex = candidate.Patch.Index
      RootCount = roots.Length
      Lookup = lookup
      RootBuffer = rootBuffer
      Bytes = bytes
      MaxDensity = candidate.Capacity
      LocalBounds = candidate.Patch.LocalBounds
      Technique = candidate.Source.Technique
      LayeredKey = candidate.Source.LayeredKey
      PaintKey = candidate.Source.PaintKey
      BindingKey = (candidate.Source.LayeredKey, candidate.Source.PaintKey)
      Effect = candidate.Source.Effect
      Footprint = candidate.Source.Footprint
      Material = candidate.Source.Submesh.Material
      Transform = candidate.Source.Transform
      WorldBounds = candidate.WorldBounds
      DrawData = Unchecked.defaultof<GrassRender.GrassDrawData>
      DrawValid = false
      DrawEffect = candidate.Source.Effect
      DrawArrayKey = ""
      DrawImportedBase = false
      DrawLayerTile = null }

/// Sync one zone's grass sources for the frame: reuse/rebuild directories, rank relevant patches
/// into the desired resident set within budgets, evict out-of-set patches, and build newly
/// admitted patches in deterministic priority order within the background/interactive caps.
let private syncCore
    (device: Gpu.Device)
    (batch: GrassBatch)
    (sources: IReadOnlyList<GrassSource>)
    (cameraPos: Vector3)
    (frustum: Camera.Frustum voption)
    (quality: Grass.Quality)
    (wind: WindSettings)
    (interactiveSource: string option)
    (interactiveBounds: GrassBounds option)
    (interactiveBrush: Vector3 option) : unit =
    let snapshot = snapshotOf sources cameraPos frustum quality wind interactiveSource interactiveBounds interactiveBrush batch.ZoneBytes globalBytes
    if batch.Settled && batch.PaintInvalidations.Count = 0 && sameSnapshot batch.Snapshot snapshot then () else
    let parameters = Grass.qualityParams quality
    let evictionsBefore = batch.Evictions
    let diagnostics = batch.Diagnostics
    diagnostics.Clear()
    // Release sources that disappeared this frame (removed/hidden/unloaded placements).
    let present = batch.Present
    present.Clear()
    let mutable i = 0
    while i < sources.Count do
        present.Add sources.[i].Key |> ignore
        i <- i + 1
    let stale = batch.Stale
    stale.Clear()
    let mutable directoryEnumerator = batch.Directories.GetEnumerator()
    while directoryEnumerator.MoveNext() do
        if not (present.Contains directoryEnumerator.Current.Key) then stale.Add directoryEnumerator.Current.Key
    let mutable staleIndex = 0
    while staleIndex < stale.Count do
        releaseSource batch device stale.[staleIndex]
        staleIndex <- staleIndex + 1

    // A source that disappears (disabled grass, hidden/unloaded placement) is marked inactive so
    // re-enabling it is detected as an interactive activation even though collection omits it
    // while disabled.
    let touched = batch.Touched
    touched.Clear()
    let mutable activationEnumerator = batch.LastActivation.GetEnumerator()
    while activationEnumerator.MoveNext() do
        let current = activationEnumerator.Current
        if current.Value && not (present.Contains current.Key) then touched.Add current.Key
    let mutable touchedIndex = 0
    while touchedIndex < touched.Count do
        batch.LastActivation.[touched.[touchedIndex]] <- false
        touchedIndex <- touchedIndex + 1

    // Detect shared-edit activation (max density crossing from zero to positive) for the
    // interactive tier and retain pending sources until their newly non-zero patches are generated
    // or no longer desired.
    let interactiveSources = batch.InteractiveSources
    let lastBinding = batch.LastDensityBinding
    i <- 0
    while i < sources.Count do
        let source = sources.[i]
        let density = maxPossibleDensity source
        let binding = source.Effect.Density
        let bindingIsPainted (value: GrassBinding) =
            match value with
            | PaintedValue _ -> true
            | ConstantValue _ -> false
        let mutable previousBinding = binding
        let bindingChanged =
            lastBinding.TryGetValue(source.Key, &previousBinding)
            && previousBinding <> binding
            && (bindingIsPainted previousBinding || bindingIsPainted binding)
        // Only a known-active→inactive→active transition or a density-binding change (such as
        // switching painted channels) is an interactive shared edit; the first sight of a source
        // (cold load/enable) streams through the background budget.
        let mutable wasActive = false
        if batch.LastActivation.TryGetValue(source.Key, &wasActive) && density > 0.0f && not wasActive then
            interactiveSources.Add source.Key |> ignore
        if bindingChanged && density > 0.0f then interactiveSources.Add source.Key |> ignore
        lastBinding.[source.Key] <- binding
        batch.LastActivation.[source.Key] <- density > 0.0f
        i <- i + 1

    let candidates = batch.Candidates
    candidates.Clear()
    let pendingBrush = batch.PendingBrushPatches
    i <- 0
    while i < sources.Count do
        let source = sources.[i]
        let density = maxPossibleDensity source
        if density > 0.0f then
            let capacity = Grass.candidateLatticeDensity density
            match ensureDirectory device batch source diagnostics with
            | ValueNone -> ()
            | ValueSome entry ->
            match entry.Failure with
            | Some (LimitExceeded _) | Some (AllocationFailed _) -> ()
            | Some (BudgetBlocked _) -> ()
            | None ->
            // Cache per-patch root-count upper bounds per capacity so camera motion never
            // recomputes hashes/selection cuts during admission planning.
            if entry.RootCapacity <> capacity then
                let directoryPatches = entry.Directory.Patches
                let counts = Array.zeroCreate directoryPatches.Length
                let mutable pi = 0
                while pi < directoryPatches.Length do
                    counts.[pi] <- Grass.rootCountAt entry.Directory directoryPatches.[pi] capacity
                    pi <- pi + 1
                entry.RootCounts <- counts
                entry.RootCapacity <- capacity
            let rootCounts = entry.RootCounts
            let activeEdit = interactiveSources.Contains source.Key
            let patches = entry.Directory.Patches
            // Paint coverage is inspected only for painted bindings that can still drop to zero
            // somewhere (both endpoints positive always produces grass) and only for patches that
            // pass distance/frustum culling. Ranges are cached per patch until paint changes.
            let paintMap =
                match source.PaintMap with
                | Some map -> map
                | None -> Unchecked.defaultof<SplatMap.Map>
            let hasPaintMap = source.PaintMap.IsSome
            let mutable inspect = false
            let mutable inspectChannel = SplatMap.Red
            let mutable inspectZero = 0.0f
            let mutable inspectFull = 0.0f
            match source.Effect.Density with
            | PaintedValue (paintSource, zero, full) when not (zero > 0.0f && full > 0.0f) && max zero full > 0.0f ->
                inspect <- true
                inspectChannel <- paintSource.Channel
                inspectZero <- zero
                inspectFull <- full
            | _ -> ()
            let coverage = entry.Coverage
            if inspect && (
                coverage.Ranges.Length <> patches.Length
                || not (obj.ReferenceEquals(coverage.Map, paintMap))
                || coverage.Channel <> inspectChannel
                || coverage.Footprint <> source.Footprint) then
                coverage.Map <- paintMap
                coverage.Channel <- inspectChannel
                coverage.Footprint <- source.Footprint
                coverage.Ranges <- Array.zeroCreate patches.Length
                coverage.Valid <- Array.zeroCreate patches.Length
            // In-place paint edits (live strokes) invalidate only the cached patches they cover, by
            // local XZ region so tilted/offset placements match regardless of local height.
            if inspect && batch.PaintInvalidations.Count > 0 then
                let channelBit = 1 <<< SplatMap.channelIndex inspectChannel
                let mutable invalidationIndex = 0
                while invalidationIndex < batch.PaintInvalidations.Count do
                    let invalidation = batch.PaintInvalidations.[invalidationIndex]
                    invalidationIndex <- invalidationIndex + 1
                    let targetMatches =
                        source.Key = invalidation.TargetKey
                        || source.Key.StartsWith(invalidation.TargetKey + "|", StringComparison.Ordinal)
                    if (invalidation.ChannelMask &&& channelBit) <> 0 && targetMatches then
                        let mutable invalidateIndex = 0
                        while invalidateIndex < patches.Length do
                            if coverage.Valid.[invalidateIndex] then
                                let localBounds = patches.[invalidateIndex].LocalBounds
                                if localBounds.Min.X <= invalidation.MaxX && localBounds.Max.X >= invalidation.MinX
                                   && localBounds.Min.Z <= invalidation.MaxZ && localBounds.Max.Z >= invalidation.MinZ then
                                    coverage.Valid.[invalidateIndex] <- false
                            invalidateIndex <- invalidateIndex + 1
            let mutable pi = 0
            while pi < patches.Length do
                let patchIndex = pi
                let patch = patches.[pi]
                let rootCount = rootCounts.[pi]
                pi <- pi + 1
                let bounds = expandedWorldBounds source.Transform patch source.Effect wind
                let distance = nearestDistance cameraPos bounds
                if distance <= parameters.MaxRange + 1.0f then
                    let visible =
                        match frustum with
                        | ValueNone -> true
                        | ValueSome f -> Camera.intersectsBox f bounds
                    if visible then
                        let mutable hasDensity = true
                        if inspect then
                            if not coverage.Valid.[patchIndex] then
                                batch.CoverageScans <- batch.CoverageScans + 1
                                coverage.Ranges.[patchIndex] <-
                                    if not hasPaintMap then struct (0.0f, 0.0f)
                                    else patchCoverageRange paintMap source.Footprint inspectChannel patch.LocalBounds
                                coverage.Valid.[patchIndex] <- true
                            hasDensity <- paintedHasDensity inspectZero inspectFull coverage.Ranges.[patchIndex]
                        if hasDensity then
                            let key = struct (source.Key, patch.Index)
                            let brushMatches =
                                match interactiveSource with
                                | Some brushKey -> source.Key = brushKey || source.Key.StartsWith(brushKey + "|", StringComparison.Ordinal)
                                | None -> false
                            let brushAffected =
                                brushMatches
                                && (match interactiveBounds with
                                    | Some brush -> overlapsLocal patch.LocalBounds brush
                                    | None -> true)
                            let brushDistance =
                                if brushAffected then
                                    match interactiveBrush with
                                    | Some brushPoint -> nearestDistance brushPoint bounds
                                    | None -> distance
                                else distance
                            if brushAffected && not (batch.Residents.ContainsKey key) then
                                pendingBrush.[key] <- brushDistance
                            let mutable pendingDistance = distance
                            let pendingAffected = pendingBrush.TryGetValue(key, &pendingDistance)
                            let interactive =
                                activeEdit
                                || brushAffected
                                || pendingAffected
                            let orderDistance =
                                if brushAffected then brushDistance
                                elif pendingAffected then pendingDistance
                                else distance
                            let mutable resident = Unchecked.defaultof<ResidentPatch>
                            let residentBytes = if batch.Residents.TryGetValue(key, &resident) then resident.Bytes else 0L
                            let newBytes = patchBytes rootCount
                            candidates.Add
                                { Source = source
                                  Entry = entry
                                  Patch = patch
                                  Capacity = capacity
                                  RootCount = rootCount
                                  PatchBytes = newBytes
                                  ResidentBytes = residentBytes
                                  WorldBounds = bounds
                                  Interactive = interactive
                                  ActiveBrush = brushAffected
                                  Distance = orderDistance }

        i <- i + 1

    batch.PaintInvalidations.Clear()

    let ordered = batch.Ordered
    ordered.Clear()
    let mutable oi = 0
    while oi < candidates.Count do
        ordered.Add candidates.[oi]
        oi <- oi + 1
    ordered.Sort(candidateComparison)

    // Build the desired resident set greedily within the zone/global budget before allocating.
    let desired = batch.Desired
    desired.Clear()
    // Resident patches are replaceable and re-counted by the desired set below; only fixed
    // allocations (directory metadata, other zones) consume budget before admission planning.
    let mutable residentBytes = 0L
    let mutable residentEnumerator = batch.Residents.GetEnumerator()
    while residentEnumerator.MoveNext() do
        residentBytes <- residentBytes + residentEnumerator.Current.Value.Bytes
    let mutable plannedBytes = batch.ZoneBytes - residentBytes
    let mutable plannedGlobal = globalBytes - residentBytes
    oi <- 0
    while oi < ordered.Count do
        let candidate = ordered.[oi]
        oi <- oi + 1
        // Existing resident buffers stay accounted until their replacements are actually
        // installed; only after a shrinking replacement lands does the freed bytes return.
        let bytes = max candidate.PatchBytes candidate.ResidentBytes
        if plannedBytes + bytes <= GrassZonePatchBudgetBytes && plannedGlobal + bytes <= GrassGlobalPatchBudgetBytes then
            let key = struct (candidate.Source.Key, candidate.Patch.Index)
            if desired.Add key then
                plannedBytes <- plannedBytes + bytes
                plannedGlobal <- plannedGlobal + bytes

    // Evict residents outside the desired set; drop patches whose source changed scale/revision.
    let residentKeys = batch.EvictionKeys
    residentKeys.Clear()
    let mutable evictionEnumerator = batch.Residents.GetEnumerator()
    while evictionEnumerator.MoveNext() do
        residentKeys.Add evictionEnumerator.Current.Key
    let mutable evictionIndex = 0
    while evictionIndex < residentKeys.Count do
        let key = residentKeys.[evictionIndex]
        evictionIndex <- evictionIndex + 1
        if not (desired.Contains key) then evictKey batch device key

    // Build missing desired patches in deterministic order within per-frame caps.
    let mutable backgroundPatches = 0
    let mutable backgroundRoots = 0
    let mutable interactivePatches = 0
    let mutable interactiveRoots = 0
    let mutable built = false
    oi <- 0
    while oi < ordered.Count do
        let candidate = ordered.[oi]
        oi <- oi + 1
        let key = struct (candidate.Source.Key, candidate.Patch.Index)
        if desired.Contains key then
            let mutable existing = Unchecked.defaultof<ResidentPatch>
            let hasExisting = batch.Residents.TryGetValue(key, &existing)
            if hasExisting then
                // Translation/rigid rotation reuses the local directory and roots but the draw
                // model matrix, culling bounds and effect/paint bindings follow the current source.
                existing.Transform <- candidate.Source.Transform
                existing.WorldBounds <- candidate.WorldBounds
                existing.Effect <- candidate.Source.Effect
                existing.Footprint <- candidate.Source.Footprint
                existing.Technique <- candidate.Source.Technique
                if existing.LayeredKey <> candidate.Source.LayeredKey || existing.PaintKey <> candidate.Source.PaintKey then
                    existing.LayeredKey <- candidate.Source.LayeredKey
                    existing.PaintKey <- candidate.Source.PaintKey
                    existing.BindingKey <- (candidate.Source.LayeredKey, candidate.Source.PaintKey)
                existing.Material <- candidate.Source.Submesh.Material
            let needsBuild = if hasExisting then existing.MaxDensity <> candidate.Capacity else true
            if needsBuild then
                let rootCount = candidate.RootCount
                let allowed =
                    if candidate.Interactive then
                        interactivePatches < Grass.MaxInteractivePatchesBuiltPerFrame
                        && interactiveRoots + rootCount <= Grass.MaxInteractiveRootsBuiltPerFrame
                    else
                        backgroundPatches < Grass.MaxPatchesBuiltPerFrame
                        && backgroundRoots + rootCount <= Grass.MaxRootsBuiltPerFrame
                if allowed then
                    try
                        let patch = createPatch device batch candidate
                        if hasExisting then
                            batch.Residents.[key] <- patch
                            releasePatch device existing
                            batch.ZoneBytes <- batch.ZoneBytes + patch.Bytes - existing.Bytes
                            globalBytes <- globalBytes + patch.Bytes - existing.Bytes
                        else
                            batch.Residents.[key] <- patch
                            batch.ZoneBytes <- batch.ZoneBytes + patch.Bytes
                            globalBytes <- globalBytes + patch.Bytes
                        batch.PatchesBuilt <- batch.PatchesBuilt + 1
                        batch.RootsBuilt <- batch.RootsBuilt + patch.RootCount
                        built <- true
                        if candidate.Interactive then
                            interactivePatches <- interactivePatches + 1
                            interactiveRoots <- interactiveRoots + rootCount
                        else
                            backgroundPatches <- backgroundPatches + 1
                            backgroundRoots <- backgroundRoots + rootCount
                    with ex ->
                        diagnostics.Add (sprintf "grass patch '%s|%d' allocation/upload failed: %s" candidate.Source.Key candidate.Patch.Index ex.Message)
    // Retain brush-affected patches as interactive while they still need generation; once
    // resident (or no longer desired) they drop back to normal residency.
    if pendingBrush.Count > 0 then
        let brushPrune = batch.PendingBrushPrune
        brushPrune.Clear()
        let mutable brushEnumerator = pendingBrush.GetEnumerator()
        while brushEnumerator.MoveNext() do
            let key = brushEnumerator.Current.Key
            if batch.Residents.ContainsKey key || not (desired.Contains key) then brushPrune.Add key
        let mutable brushIndex = 0
        while brushIndex < brushPrune.Count do
            pendingBrush.Remove brushPrune.[brushIndex] |> ignore
            brushIndex <- brushIndex + 1
    if built || batch.DrawList.Length <> batch.Residents.Count then
        let list = ResizeArray<ResidentPatch>(batch.Residents.Count)
        // Deterministic draw order: by source key then patch index.
        let mutable drawEnumerator = batch.Residents.GetEnumerator()
        while drawEnumerator.MoveNext() do
            list.Add drawEnumerator.Current.Value
        list.Sort(fun a b ->
            match String.CompareOrdinal(a.SourceKey, b.SourceKey) with
            | 0 -> compare a.PatchIndex b.PatchIndex
            | result -> result)
        batch.DrawList <- list.ToArray()
    batch.ResidentPatches <- batch.Residents.Count
    let mutable residentDesired = 0
    let mutable desiredEnumerator = desired.GetEnumerator()
    while desiredEnumerator.MoveNext() do
        if batch.Residents.ContainsKey desiredEnumerator.Current then residentDesired <- residentDesired + 1
    // Retain interactive priority only while a pending source still has desired patches missing.
    let missingSources = batch.MissingSources
    missingSources.Clear()
    oi <- 0
    while oi < ordered.Count do
        let candidate = ordered.[oi]
        oi <- oi + 1
        let key = struct (candidate.Source.Key, candidate.Patch.Index)
        if desired.Contains key && not (batch.Residents.ContainsKey key) then missingSources.Add candidate.Source.Key |> ignore
    let pruning = batch.Touched
    pruning.Clear()
    let mutable interactiveEnumerator = interactiveSources.GetEnumerator()
    while interactiveEnumerator.MoveNext() do
        if not (missingSources.Contains interactiveEnumerator.Current) then pruning.Add interactiveEnumerator.Current
    let mutable pi = 0
    while pi < pruning.Count do
        interactiveSources.Remove pruning.[pi] |> ignore
        pi <- pi + 1
    batch.DesiredCount <- desired.Count
    batch.ResidentDesiredCount <- residentDesired
    batch.LastDiagnostics <- if diagnostics.Count = 0 then Array.empty else diagnostics.ToArray()
    // Surface each new failure through the process diagnostics tally exactly once.
    let reported = batch.ReportedDiagnostics
    let mutable diagnosticIndex = 0
    while diagnosticIndex < diagnostics.Count do
        let message = diagnostics.[diagnosticIndex]
        diagnosticIndex <- diagnosticIndex + 1
        if reported.Add message then Diagnostics.reportf "grass: %s" message
    let changed = built || batch.Evictions > evictionsBefore
    batch.Settled <- not changed && diagnostics.Count = 0 && stale.Count = 0
    batch.Snapshot <- snapshot

let sync
    (device: Gpu.Device)
    (batch: GrassBatch)
    (sources: IReadOnlyList<GrassSource>)
    (cameraPos: Vector3)
    (frustum: Camera.Frustum voption)
    (quality: Grass.Quality)
    (wind: WindSettings)
    (interactiveSource: string option)
    (interactiveBounds: GrassBounds option) : unit =
    syncCore device batch sources cameraPos frustum quality wind interactiveSource interactiveBounds None

/// Mark a source's grass as explicitly activated by the editor for the next sync.
let activateSource (batch: GrassBatch) (sourceKey: string) : unit =
    batch.InteractiveSources.Add sourceKey |> ignore

/// Sync with the active stroke's latest world brush position for brush-distance ordering.
let syncWithBrush
    (device: Gpu.Device)
    (batch: GrassBatch)
    (sources: IReadOnlyList<GrassSource>)
    (cameraPos: Vector3)
    (frustum: Camera.Frustum voption)
    (quality: Grass.Quality)
    (wind: WindSettings)
    (interactiveSource: string option)
    (interactiveBounds: GrassBounds option)
    (interactiveBrush: Vector3 option) : unit =
    syncCore device batch sources cameraPos frustum quality wind interactiveSource interactiveBounds interactiveBrush

/// Draw all resident patches for the active zone: grass after opaque geometry/actors and before
/// transparent geometry. Prefix counts use the retained CPU priority lookup with the inclusive
/// threshold bucket; the vertex shader applies exact per-root rejection.
let draw
    (batch: GrassBatch)
    (renderPass: Gpu.RenderPass)
    (cmd: Gpu.CommandBuffer)
    (pipelines: Gpu.GrassPipelineSet)
    (template: GrassRender.BladeTemplate)
    (layered: PaintStore.LayeredBindingView)
    (viewProjection: Matrix4x4)
    (light: Texture.Light)
    (cameraPos: Vector3)
    (parameters: Grass.QualityParams)
    (usePrefix: bool)
    (wind: Grass.WindSettings)
    (windTime: float32) : unit =
    let mutable draws = 0
    for patch in batch.DrawList do
        let mutable directoryEntry = Unchecked.defaultof<DirectoryEntry>
        if batch.Directories.TryGetValue(patch.SourceKey, &directoryEntry) && directoryEntry.Failure.IsNone then
            let entry = directoryEntry
            if patch.Effect.Enabled && layered.ContainsKey patch.BindingKey then
                let binding = layered.[patch.BindingKey]
                let grassBinding : GrassRender.GrassLayered =
                    { ImportedBase = binding.ImportedBase
                      Samplers = binding.Samplers
                      BaseColor = binding.BaseColor
                      Factors = binding.Factors
                      Emissive = binding.Emissive
                      BaseMode = binding.BaseMode
                      BaseInfo = binding.BaseInfo
                      LayerMode = binding.LayerMode
                      LayerTile = binding.LayerTile
                      ChannelRole = binding.ChannelRole
                      RoughBinding = binding.RoughBinding
                      MetalBinding = binding.MetalBinding }
                let maxDensity = Grass.maxBindingValue patch.Effect.Density
                let distance = nearestDistance cameraPos patch.WorldBounds
                let distanceFactor =
                    if distance <= parameters.NearRadius then 1.0f
                    elif distance >= parameters.MaxRange then 0.0f
                    else
                        let t = (distance - parameters.NearRadius) / (parameters.MaxRange - parameters.NearRadius)
                        let s = t * t * (3.0f - 2.0f * t)
                        1.0f - s
                let latticeDensity = max 1e-6f entry.Directory.MaxDensity
                let threshold =
                    max 0.0f (min 1.0f (maxDensity / latticeDensity))
                    * parameters.DensityScale
                    * distanceFactor
                let prefix =
                    if usePrefix then Grass.prefixCountForThreshold patch.Lookup threshold
                    else patch.RootCount
                if prefix > 0 then
                    let needsDrawData =
                        not patch.DrawValid
                        || patch.DrawEffect <> patch.Effect
                        || patch.DrawArrayKey <> binding.PaintArrayKey
                        || patch.DrawImportedBase <> grassBinding.ImportedBase
                        || not (obj.ReferenceEquals(patch.DrawLayerTile, binding.LayerTile))
                    if needsDrawData then
                        batch.SliceLookup.SetBinding binding
                        patch.DrawData <- GrassRender.prepareDrawData patch.Effect grassBinding.ImportedBase binding.LayerTile batch.SliceLookup.SliceOf
                        patch.DrawEffect <- patch.Effect
                        patch.DrawArrayKey <- binding.PaintArrayKey
                        patch.DrawImportedBase <- grassBinding.ImportedBase
                        patch.DrawLayerTile <- binding.LayerTile
                        patch.DrawValid <- true
                    GrassRender.pushUniformsWith cmd patch.Transform viewProjection cameraPos windTime patch.Effect patch.DrawData wind parameters patch.Footprint latticeDensity
                    GrassRender.drawPatch renderPass cmd pipelines template entry.DescriptorBuffer patch.RootBuffer prefix grassBinding patch.Material light cameraPos
                    draws <- draws + 1
    batch.DrawCalls <- draws
