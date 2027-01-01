module PaintStore

// Paint payload blobs and GPU paint runtime (spec 127): fixed paint/<sha256>.splat
// files beside project.manifest, pure four-slice layer-array preparation/format
// selection, GPU paint textures and transactional layer-array creation.

open System
open System.Collections.Generic
open System.IO
open System.Numerics
open System.Runtime.InteropServices
open SDL3
open SplatMap
open TextureCompression
open TextureLibrary

let private paintDirectory = "paint"

let blobPath (root: string) (hash: string) : string =
    Path.Combine(root, paintDirectory, hash + ".splat")

let validateHash (hash: string) : Result<unit, string> =
    if isLowerHex64 hash then Ok ()
    else Error "paint hash must be 64 lowercase hex characters"

/// Write a map payload atomically to its content-addressed path, returning its reference.
let writeMap (root: string) (map: Map) : Result<Reference, string> =
    match validateMap map with
    | Error reason -> Error reason
    | Ok () ->
    let hash = hashMap map
    match validateHash hash with
    | Error reason -> Error reason
    | Ok () ->
    let directory = Path.Combine(root, paintDirectory)
    let path = blobPath root hash
    let temporary = path + ".tmp"
    try
        do Directory.CreateDirectory(directory) |> ignore
        do File.WriteAllBytes(temporary, encode map)
        do File.Move(temporary, path, true)
        Ok (referenceOf map hash)
    with ex ->
        if File.Exists temporary then
            try File.Delete temporary with _ -> ()
        Error (sprintf "paint payload could not be written: %s" ex.Message)

/// Read and validate a payload by reference. Any failure is reported with a reason.
let readMap (root: string) (reference: Reference) : Result<Map, string> =
    match validateReference reference with
    | Error reason -> Error reason
    | Ok () ->
    let path = blobPath root reference.Hash
    try
        if not (File.Exists path) then Error (sprintf "paint payload '%s' is missing" path)
        else
            let bytes = File.ReadAllBytes path
            decode reference bytes
    with ex -> Error (sprintf "paint payload '%s' could not be read: %s" path ex.Message)

let writeMapIfMissing (root: string) (map: Map) : Result<Reference, string> =
    let hash = hashMap map
    let path = blobPath root hash
    let reference = referenceOf map hash
    if File.Exists path then
        match readMap root reference with
        | Ok _ -> Ok reference
        | Error _ -> writeMap root map
    else writeMap root map

// ── pure layer-array preparation ──

type ArrayImage =
    { Width : int
      Height : int
      Pixels : byte[]
      Resource : string
      Revision : string }

type PreparedArray =
    { Width : int
      Height : int
      Format : TextureFormat
      Slices : byte[] array
      Present : bool array
      CacheKey : string
      Bytes : int64 }

let private roleInterpretation (role: TextureRole) : TextureInterpretation =
    match role with
    | TextureLibrary.Albedo | TextureLibrary.Emissive -> TextureInterpretation.Display
    | TextureLibrary.Normal -> TextureInterpretation.Normal
    | TextureLibrary.Roughness | TextureLibrary.Metallic -> TextureInterpretation.Numeric

let private roleCompressed (role: TextureRole) : TextureFormat =
    match role with
    | TextureLibrary.Albedo | TextureLibrary.Emissive -> TextureCompression.Bc7Srgb
    | TextureLibrary.Normal -> TextureCompression.Bc5Linear
    | TextureLibrary.Roughness | TextureLibrary.Metallic -> TextureCompression.Bc7Linear

let private roleUncompressed (role: TextureRole) : TextureFormat =
    match role with
    | TextureLibrary.Albedo | TextureLibrary.Emissive -> TextureCompression.Rgba8Srgb
    | TextureLibrary.Normal | TextureLibrary.Roughness | TextureLibrary.Metallic -> TextureCompression.Rgba8Linear

let private neutralPixel (role: TextureRole) : byte[] =
    match role with
    | Albedo | Emissive -> [| 255uy; 255uy; 255uy; 255uy |]
    | Normal -> [| 128uy; 128uy; 255uy; 255uy |]
    | Roughness -> [| 204uy; 204uy; 204uy; 255uy |]
    | Metallic -> [| 0uy; 0uy; 0uy; 255uy |]

let resample (sourceWidth: int) (sourceHeight: int) (pixels: byte[]) (targetWidth: int) (targetHeight: int) : byte[] =
    if sourceWidth <= 0 || sourceHeight <= 0 || targetWidth <= 0 || targetHeight <= 0 then
        invalidArg "resample" "dimensions must be positive"
    if pixels.Length <> sourceWidth * sourceHeight * 4 then
        invalidArg "pixels" "source pixel length does not match dimensions"
    if sourceWidth = targetWidth && sourceHeight = targetHeight then Array.copy pixels else
    let output = Array.zeroCreate<byte> (targetWidth * targetHeight * 4)
    for y in 0 .. targetHeight - 1 do
        let sy = (float32 y + 0.5f) * float32 sourceHeight / float32 targetHeight - 0.5f
        let y0 = max 0 (min (sourceHeight - 1) (int (MathF.Floor sy)))
        let y1 = min (sourceHeight - 1) (y0 + 1)
        let ty = max 0.0f (min 1.0f (sy - float32 y0))
        for x in 0 .. targetWidth - 1 do
            let sx = (float32 x + 0.5f) * float32 sourceWidth / float32 targetWidth - 0.5f
            let x0 = max 0 (min (sourceWidth - 1) (int (MathF.Floor sx)))
            let x1 = min (sourceWidth - 1) (x0 + 1)
            let tx = max 0.0f (min 1.0f (sx - float32 x0))
            let offset = (y * targetWidth + x) * 4
            for c in 0..3 do
                let p00 = float32 pixels.[(y0 * sourceWidth + x0) * 4 + c]
                let p10 = float32 pixels.[(y0 * sourceWidth + x1) * 4 + c]
                let p01 = float32 pixels.[(y1 * sourceWidth + x0) * 4 + c]
                let p11 = float32 pixels.[(y1 * sourceWidth + x1) * 4 + c]
                let top = p00 + (p10 - p00) * tx
                let bottom = p01 + (p11 - p01) * tx
                output.[offset + c] <- byte (MathF.Round(top + (bottom - top) * ty))
    output

/// Select one GPU format for the whole array from every contributing resampled image.
let arrayFormat (role: TextureRole) (width: int) (height: int) (presentSlices: byte[] list) : TextureFormat =
    if presentSlices.IsEmpty then roleUncompressed role else
    let interpretation = roleInterpretation role
    let compressed = roleCompressed role
    let uncompressed = roleUncompressed role
    let formats =
        presentSlices
        |> List.map (fun pixels ->
            let format, _ = selectFormat interpretation width height (fun () -> pixels)
            format)
    if formats |> List.forall (fun format -> format = compressed) then compressed else uncompressed

let private arrayDimensions (images: ArrayImage option array) : int * int =
    let dimensions =
        images
        |> Array.choose id
        |> Array.fold (fun (w, h) image -> (max w image.Width, max h image.Height)) (0, 0)
    if dimensions = (0, 0) then 1, 1 else dimensions

/// Metadata-only cache identity: role, resolved dimensions and the contributing source
/// resources/revisions. It is available before any resampling or pixel allocation.
let private arraySourceKey (role: TextureRole) (width: int) (height: int) (images: ArrayImage option array) : string =
    let sourceKey =
        images
        |> Array.map (fun image ->
            match image with
            | Some image -> sprintf "%s:%s" image.Resource image.Revision
            | None -> "-")
        |> String.concat ","
    sprintf "%s|%dx%d|%s" (TextureLibrary.roleLabel role) width height sourceKey

let prepareLayerArray (role: TextureRole) (images: ArrayImage option array) : PreparedArray =
    if images.Length <> 4 then invalidArg "images" "a layer array has exactly four channel slices"
    let present = images |> Array.map Option.isSome
    let width, height = arrayDimensions images
    let cacheKey = arraySourceKey role width height images
    let resampled =
        images
        |> Array.map (fun image ->
            match image with
            | Some image -> resample image.Width image.Height image.Pixels width height
            | None -> Array.empty)
    let presentPixels = images |> Array.mapi (fun i image -> if image.IsSome then Some resampled.[i] else None) |> Array.choose id |> Array.toList
    let format = arrayFormat role width height presentPixels
    let slices =
        images
        |> Array.mapi (fun i image ->
            if image.IsSome then resampled.[i]
            else
                let neutral = neutralPixel role
                Array.init (width * height * 4) (fun index -> neutral.[index % 4]))
    let uncompressedBytes = uncompressedChainBytes width height
    let perSliceBytes =
        match format with
        | Bc7Srgb | Bc7Linear | Bc5Linear -> compressedChainBytes width height
        | Rgba8Srgb | Rgba8Linear -> uncompressedBytes
    { Width = width
      Height = height
      Format = format
      Slices = slices
      Present = present
      CacheKey = cacheKey
      Bytes = perSliceBytes * 4L }

// ── GPU paint store ──
// ── GPU paint store ──

/// State of one uploaded per-target paint map. Paint arrays own the GPU residency; this keeps the
/// last uploaded map so repeated frames skip work and staleness checks can compare bytes.
type PaintState =
    { Width : int
      Height : int
      Uploaded : SplatMap.Map }

/// One resident paint array texture: layer zero is always Primary, consumed extras follow in
/// canonical map-ID order.
type PaintArrayTexture =
    { Device : Gpu.Device
      Handle : Gpu.Texture
      Sampler : Gpu.Sampler
      Width : int
      Height : int
      Layers : int
      CacheKey : string
      // Set when live painting changes the texture in place, so a content-keyed array is never
      // reused for its stale key.
      mutable ContentInvalid : bool }

/// Per-draw layered material data (base factors, layer modes/tiles, channel roles and PBR scalar
/// parameter bindings) plus its 11 sampler bindings. Keyed by (layered definition name, paint
/// key). `Samplers` is complete for a project base. For an imported base it holds the layer-array
/// and paint-array tail; the renderer prepends the submesh material's base bindings.
type LayeredBinding =
    { ImportedBase : bool
      Samplers : SDL.GPUTextureSamplerBinding array
      BaseColor : Vector4
      Factors : Vector4
      Emissive : Vector4
      BaseMode : Vector4
      BaseInfo : Vector4
      LayerMode : Vector4 array
      LayerTile : Vector4 array
      ChannelRole : Vector4
      RoughBinding : Vector4
      MetalBinding : Vector4
      Slices : Map<SplatMap.PaintMapId, int>
      PaintArrayKey : string }
    member this.ChannelRoles = this.ChannelRole
    member this.RoughnessBinding = this.RoughBinding
    member this.MetallicBinding = this.MetalBinding

/// Slice a painted source resolves to on this binding: layer of its map in the paint array, or -1
/// when the map has no paint asset (the shader then evaluates the zero endpoint).
let sliceOf (binding: LayeredBinding) (source: SplatMap.PaintSource) : int =
    match Map.tryFind source.Map binding.Slices with
    | Some slice -> slice
    | None -> -1

type LayeredBindingView = Map<string * string, LayeredBinding>

let emptyLayeredView : LayeredBindingView = Map.empty

type LayerArrayTexture =
    { Device : Gpu.Device
      Handle : Gpu.Texture
      Sampler : Gpu.Sampler
      Width : int
      Height : int
      Format : TextureFormat
      CacheKey : string
      Bytes : int64 }

type PaintStore =
    { Device : Gpu.Device
      /// Last uploaded per-target paint maps keyed by composite target/map key.
      Paints : Dictionary<string, PaintState>
      // Last uploaded bytes per composite paint key, used by preflight to detect stale/cancelled
      // drafts and in-place mutations that keep the same map reference.
      Snapshots : Dictionary<string, byte[]>
      /// Resident paint array textures keyed by their layout cache key.
      PaintArrays : Dictionary<string, PaintArrayTexture>
      mutable ZeroSplat : PaintArrayTexture option
      mutable LastError : string option
      Layers : Dictionary<string, LayerArrayTexture>
      mutable Layered : LayeredBindingView
      mutable LayeredErrors : Map<string * string, string>
      mutable LastShaders : ShaderLibrary.ShaderLibrary
      mutable LastTextures : TextureLibrary
      mutable LastProjectTextures : ProjectTextures.Store
      mutable LastPairs : struct (string * string) array
      mutable LayeredDirty : bool
      // Revision suffix for replacement arrays that collide with a retained (invalidated) key.
      mutable ArrayRevision : int }

/// Composite key for one target's map: the target paint key plus the map identity.
let paintKeyOf (targetKey: string) (map: SplatMap.PaintMapId) : string =
    targetKey + "|m|" + SplatMap.mapIdKey map

/// Resident paint array texture bytes (RGBA8); layers are width * height * 4.
let paintArrayBytes (texture: PaintArrayTexture) (slice: int) : int64 =
    int64 texture.Width * int64 texture.Height * 4L * int64 (max 1 slice)

/// Resident paint array layers and texture bytes across every live layered binding.
let residency (store: PaintStore) : struct (int * int64) =
    let mutable layers = 0
    let mutable bytes = 0L
    for KeyValue (_, texture) in store.PaintArrays do
        layers <- layers + texture.Layers
        bytes <- bytes + int64 texture.Width * int64 texture.Height * 4L * int64 texture.Layers
    struct (layers, bytes)

let private releaseArray (texture: LayerArrayTexture) : unit =
    if texture.Sampler <> IntPtr.Zero then SDL.ReleaseGPUSampler(texture.Device, texture.Sampler)
    if texture.Handle <> IntPtr.Zero then SDL.ReleaseGPUTexture(texture.Device, texture.Handle)

let private releasePaintArray (texture: PaintArrayTexture) : unit =
    if texture.Sampler <> IntPtr.Zero then SDL.ReleaseGPUSampler(texture.Device, texture.Sampler)
    if texture.Handle <> IntPtr.Zero then SDL.ReleaseGPUTexture(texture.Device, texture.Handle)

let create (device: Gpu.Device) : PaintStore =
    { Device = device
      Paints = Dictionary()
      Snapshots = Dictionary()
      PaintArrays = Dictionary()
      ZeroSplat = None
      LastError = None
      Layers = Dictionary()
      Layered = emptyLayeredView
      LayeredErrors = Map.empty
      LastShaders = ShaderLibrary.empty
      LastTextures = TextureLibrary.empty
      LastProjectTextures = ProjectTextures.emptyStore ()
      LastPairs = Array.empty
      LayeredDirty = true
      ArrayRevision = 0 }

// ── paint arrays ──

type PaintArraySpec =
    { Width : int
      Height : int
      Layers : int
      /// One entry per layer; None is a zero-filled layer do not care (zero coverage).
      Slices : byte[] option array
      CacheKey : string }

let private createPaintArray (device: Gpu.Device) (spec: PaintArraySpec) : PaintArrayTexture =
    let layerCount = max 1 spec.Layers
    if device = IntPtr.Zero then
        { Device = device
          Handle = IntPtr.Zero
          Sampler = IntPtr.Zero
          Width = spec.Width
          Height = spec.Height
          Layers = layerCount
          CacheKey = spec.CacheKey
          ContentInvalid = false }
    else
        let mutable info = SDL.GPUTextureCreateInfo()
        info.Type <- SDL.GPUTextureType.TextureType2DArray
        info.Format <- SDL.GPUTextureFormat.R8G8B8A8Unorm
        info.Usage <- SDL.GPUTextureUsageFlags.Sampler
        info.Width <- uint32 spec.Width
        info.Height <- uint32 spec.Height
        info.LayerCountOrDepth <- uint32 layerCount
        info.NumLevels <- 1u
        info.SampleCount <- SDL.GPUSampleCount.SampleCount1
        let handle = SDL.CreateGPUTexture(device, &info)
        if handle = IntPtr.Zero then failwithf "paint store: failed to create paint array texture (%dx%d x %d)" spec.Width spec.Height layerCount
        let sampler = Texture.createSampler device SDL.GPUSamplerAddressMode.ClampToEdge
        if sampler = IntPtr.Zero then
            do SDL.ReleaseGPUTexture(device, handle)
            failwithf "paint store: failed to create paint array sampler (%dx%d x %d)" spec.Width spec.Height layerCount
        let zeroBytes = Array.zeroCreate<byte> (spec.Width * spec.Height * 4)
        try
            let batch = Gpu.beginUpload device None
            try
                for layer in 0 .. layerCount - 1 do
                    let bytes =
                        if layer < spec.Slices.Length then
                            match spec.Slices.[layer] with
                            | Some slice when slice.Length = zeroBytes.Length -> slice
                            | _ -> zeroBytes
                        else zeroBytes
                    Gpu.recordTextureSlice batch handle (uint32 layer) bytes (uint32 spec.Width) (uint32 spec.Height) 1u
                Gpu.finishUpload batch
            with _ ->
                Gpu.abortUpload batch
                reraise ()
        with _ ->
            do SDL.ReleaseGPUSampler(device, sampler)
            do SDL.ReleaseGPUTexture(device, handle)
            reraise ()
        { Device = device
          Handle = handle
          Sampler = sampler
          Width = spec.Width
          Height = spec.Height
          Layers = layerCount
          CacheKey = spec.CacheKey
          ContentInvalid = false }

let private uploadPaintSlice (texture: PaintArrayTexture) (layer: int) (map: SplatMap.Map) : Result<unit, string> =
    if texture.Handle = IntPtr.Zero then Ok () else
    if map.Width <> texture.Width || map.Height <> texture.Height then
        Error "paint map dimensions do not match the created paint array texture"
    else
    try
        let batch = Gpu.beginUpload texture.Device None
        try
            Gpu.recordTextureSlice batch texture.Handle (uint32 layer) map.Weights (uint32 map.Width) (uint32 map.Height) 1u
            Gpu.finishUpload batch
            Ok ()
        with ex ->
            Gpu.abortUpload batch
            Error (sprintf "paint upload failed: %s" ex.Message)
    with ex -> Error (sprintf "paint upload failed: %s" ex.Message)

let private uploadPaintSliceRegion (texture: PaintArrayTexture) (layer: int) (map: SplatMap.Map) (x0: int) (z0: int) (x1: int) (z1: int) : Result<unit, string> =
    if texture.Handle = IntPtr.Zero then Ok () else
    if map.Width <> texture.Width || map.Height <> texture.Height then
        Error "paint map dimensions do not match the created paint array texture"
    else
    try
        let width = uint32 (x1 - x0 + 1)
        let height = uint32 (z1 - z0 + 1)
        let batch = Gpu.beginUpload texture.Device None
        try
            Gpu.recordTextureUpdateSlice batch texture.Handle (uint32 layer) map.Weights (uint32 map.Width) (uint32 x0) (uint32 z0) width height
            Gpu.finishUpload batch
            Ok ()
        with ex ->
            Gpu.abortUpload batch
            Error (sprintf "paint region upload failed: %s" ex.Message)
    with ex -> Error (sprintf "paint region upload failed: %s" ex.Message)

let private arrayBindingOf (handle: Gpu.Texture) (sampler: Gpu.Sampler) : SDL.GPUTextureSamplerBinding =
    let mutable binding = SDL.GPUTextureSamplerBinding()
    binding.Texture <- handle
    binding.Sampler <- sampler
    binding

let private paintArrayBinding (texture: PaintArrayTexture) : SDL.GPUTextureSamplerBinding =
    arrayBindingOf texture.Handle texture.Sampler

/// Shared zero-coverage paint array (a single zero layer) used when nothing is painted.
let zeroSplatTexture (store: PaintStore) : Result<PaintArrayTexture, string> =
    match store.ZeroSplat with
    | Some texture -> Ok texture
    | None ->
        try
            let spec =
                { Width = 1
                  Height = 1
                  Layers = 1
                  Slices = [| None |]
                  CacheKey = "paint|zero" }
            let texture = createPaintArray store.Device spec
            store.ZeroSplat <- Some texture
            Ok texture
        with ex -> Error (sprintf "zero-coverage paint array could not be created: %s" ex.Message)

let zeroSplatBinding (store: PaintStore) : Result<SDL.GPUTextureSamplerBinding, string> =
    match zeroSplatTexture store with
    | Error reason -> Error reason
    | Ok texture -> Ok (paintArrayBinding texture)

let zeroCoverageBinding (store: PaintStore) : Result<SDL.GPUTextureSamplerBinding, string> =
    zeroSplatBinding store

/// Upload or update the paint maps of one target into the resident arrays that expose them. Only
/// composite keys and slices are touched; membership changes mark the layered view dirty.
let private pushToArrays (store: PaintStore) (targetKey: string) (mapId: SplatMap.PaintMapId) (map: SplatMap.Map) : Result<unit, string> =
    let mutable failure : string option = None
    for KeyValue ((_, bindingKey), binding) in store.Layered do
        if failure.IsNone && bindingKey = targetKey && binding.PaintArrayKey <> "" then
            match Map.tryFind mapId binding.Slices with
            | Some slice when slice >= 0 ->
                match store.PaintArrays.TryGetValue binding.PaintArrayKey with
                | true, texture ->
                    match uploadPaintSlice texture slice map with
                    | Ok () -> texture.ContentInvalid <- true
                    | Error reason -> failure <- Some reason
                | false, _ -> ()
            | _ -> ()
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Sync a live target map: record its state and upload any resident array slice that consumes it.
/// A map arriving for the first time changes binding membership, so the layered view rebuilds.
let private syncMapCore (force: bool) (store: PaintStore) (targetKey: string) (mapId: SplatMap.PaintMapId) (map: SplatMap.Map) : Result<unit, string> =
    let key = paintKeyOf targetKey mapId
    let known = store.Paints.ContainsKey key
    match store.Paints.TryGetValue key with
    | true, state when not force && obj.ReferenceEquals(state.Uploaded, map) -> Ok ()
    | _, _ ->
        store.Paints.[key] <- { Width = map.Width; Height = map.Height; Uploaded = map }
        store.Snapshots.[key] <- Array.copy map.Weights
        store.LastError <- None
        if not known then store.LayeredDirty <- true
        pushToArrays store targetKey mapId map

let syncPaint (store: PaintStore) (targetKey: string) (mapId: SplatMap.PaintMapId) (map: SplatMap.Map) : Result<unit, string> =
    syncMapCore false store targetKey mapId map

let syncPaintForced (store: PaintStore) (targetKey: string) (mapId: SplatMap.PaintMapId) (map: SplatMap.Map) : Result<unit, string> =
    syncMapCore true store targetKey mapId map

/// Upload a dirty sample rectangle of one target map into its resident array slice(s).
let syncPaintRegion (store: PaintStore) (targetKey: string) (mapId: SplatMap.PaintMapId) (map: SplatMap.Map) (minX: int) (minZ: int) (maxX: int) (maxZ: int) : Result<unit, string> =
    let x0 = max 0 minX
    let z0 = max 0 minZ
    let x1 = min (map.Width - 1) maxX
    let z1 = min (map.Height - 1) maxZ
    if x1 < x0 || z1 < z0 then Ok () else
    let key = paintKeyOf targetKey mapId
    match store.Paints.TryGetValue key with
    | false, _ -> syncMapCore false store targetKey mapId map
    | true, state when state.Width <> map.Width || state.Height <> map.Height ->
        store.Paints.Remove key |> ignore
        store.Snapshots.Remove key |> ignore
        store.LayeredDirty <- true
        syncMapCore false store targetKey mapId map
    | true, state ->
        store.Paints.[key] <- { state with Uploaded = map }
        let snapshot =
            match store.Snapshots.TryGetValue key with
            | true, existing when existing.Length = map.Weights.Length -> existing
            | _ ->
                let created = Array.copy map.Weights
                store.Snapshots.[key] <- created
                created
        let rowBytes = (x1 - x0 + 1) * 4
        for z in z0 .. z1 do
            let offset = (z * map.Width + x0) * 4
            Buffer.BlockCopy(map.Weights, offset, snapshot, offset, rowBytes)
        let mutable failure : string option = None
        for KeyValue ((_, bindingKey), binding) in store.Layered do
            if failure.IsNone && bindingKey = targetKey && binding.PaintArrayKey <> "" then
                match Map.tryFind mapId binding.Slices with
                | Some slice when slice >= 0 ->
                    match store.PaintArrays.TryGetValue binding.PaintArrayKey with
                    | true, texture ->
                        match uploadPaintSliceRegion texture slice map x0 z0 x1 z1 with
                        | Ok () -> texture.ContentInvalid <- true
                        | Error reason -> failure <- Some reason
                    | false, _ -> ()
                | _ -> ()
        match failure with
        | Some reason -> Error reason
        | None -> Ok ()

/// Remove every uploaded map of one target (used when a target no longer paints or fails upload).
let removeTargetPaints (store: PaintStore) (targetKey: string) : unit =
    let prefix = targetKey + "|m|"
    let stale = ResizeArray<string>()
    for KeyValue (key, _) in store.Paints do
        if key.StartsWith(prefix, StringComparison.Ordinal) then stale.Add key
    if stale.Count > 0 then
        for key in stale do
            store.Paints.Remove key |> ignore
            store.Snapshots.Remove key |> ignore
        store.LayeredDirty <- true

/// Remove one uploaded map by its composite key.
let removePaint (store: PaintStore) (key: string) : unit =
    if store.Paints.Remove key then
        store.Snapshots.Remove key |> ignore
        store.LayeredDirty <- true

let release (store: PaintStore) : unit =
    store.Paints.Clear()
    store.Snapshots.Clear()
    for KeyValue (_, array) in store.PaintArrays do releasePaintArray array
    store.PaintArrays.Clear()
    match store.ZeroSplat with
    | Some texture ->
        releasePaintArray texture
        store.ZeroSplat <- None
    | None -> ()
    for KeyValue (_, array) in store.Layers do releaseArray array
    store.Layers.Clear()
    store.Layered <- emptyLayeredView
    store.LayeredErrors <- Map.empty
    store.LastPairs <- Array.empty
    store.LayeredDirty <- true

// ── layered binding view and four-slice layer arrays ──

let private createLayerArray (device: Gpu.Device) (prepared: PreparedArray) : LayerArrayTexture =
    if device = IntPtr.Zero then
        // Headless stores only track the binding shape; no GPU resource is created.
        { Device = device
          Handle = IntPtr.Zero
          Sampler = IntPtr.Zero
          Width = prepared.Width
          Height = prepared.Height
          Format = prepared.Format
          CacheKey = prepared.CacheKey
          Bytes = prepared.Bytes }
    else
    let compressed =
        match prepared.Format with
        | Bc7Srgb | Bc7Linear | Bc5Linear -> true
        | Rgba8Srgb | Rgba8Linear -> false
    let levels = mipLevelsOf prepared.Width prepared.Height
    let mutable info = SDL.GPUTextureCreateInfo()
    info.Type <- SDL.GPUTextureType.TextureType2DArray
    info.Format <- Gpu.sdlTextureFormat prepared.Format
    info.Usage <- if compressed then SDL.GPUTextureUsageFlags.Sampler else SDL.GPUTextureUsageFlags.Sampler ||| SDL.GPUTextureUsageFlags.ColorTarget
    info.Width <- uint32 prepared.Width
    info.Height <- uint32 prepared.Height
    info.LayerCountOrDepth <- 4u
    info.NumLevels <- uint32 levels
    info.SampleCount <- SDL.GPUSampleCount.SampleCount1
    let handle = SDL.CreateGPUTexture(device, &info)
    if handle = IntPtr.Zero then failwithf "paint store: failed to create layer array texture (%A %dx%d)" prepared.Format prepared.Width prepared.Height
    let sampler = Texture.createSampler device SDL.GPUSamplerAddressMode.Repeat
    if sampler = IntPtr.Zero then
        SDL.ReleaseGPUTexture(device, handle)
        failwithf "paint store: failed to create layer array sampler (%A %dx%d)" prepared.Format prepared.Width prepared.Height
    try
        let batch = Gpu.beginUpload device None
        try
            if compressed then
                for slice in 0 .. 3 do
                    let encoded = encodeCompressed prepared.Format prepared.Width prepared.Height prepared.Slices.[slice]
                    for level in 0 .. encoded.Length - 1 do
                        let item = encoded.[level]
                        Gpu.recordCompressedLevelSlice batch handle level (uint32 slice) (uint32 item.Width) (uint32 item.Height) item.Data
            else
                for slice in 0 .. 3 do
                    Gpu.recordTextureSlice batch handle (uint32 slice) prepared.Slices.[slice] (uint32 prepared.Width) (uint32 prepared.Height) (uint32 levels)
            Gpu.finishUpload batch
        with _ ->
            Gpu.abortUpload batch
            reraise ()
    with _ ->
        SDL.ReleaseGPUSampler(device, sampler)
        SDL.ReleaseGPUTexture(device, handle)
        reraise ()
    { Device = device
      Handle = handle
      Sampler = sampler
      Width = prepared.Width
      Height = prepared.Height
      Format = prepared.Format
      CacheKey = prepared.CacheKey
      Bytes = prepared.Bytes }

let private arrayBinding (texture: LayerArrayTexture) : SDL.GPUTextureSamplerBinding =
    arrayBindingOf texture.Handle texture.Sampler

let private blendTexture (ground: Surface.Ground) (channel: int) : Surface.LayeredTexture option =
    let paintChannel =
        match channel with
        | 0 -> SplatMap.Red
        | 1 -> SplatMap.Green
        | 2 -> SplatMap.Blue
        | _ -> SplatMap.Alpha
    Surface.channelDefinition ground.Channels paintChannel |> Surface.blendTexture

/// Per-channel layer sampling flags: x normal mode, y hasEmissive, z hasRoughness, w hasMetallic.
let layerModeFlags (enabled: bool) (normalMode: float32) (normalPresent : bool) (emissivePresent : bool) (roughnessPresent : bool) (metallicPresent : bool) : Vector4 =
    let normalFlag = if enabled && normalPresent then normalMode else 0.0f
    let emissiveFlag = if emissivePresent then 1.0f else 0.0f
    let roughnessFlag = if roughnessPresent then 1.0f else 0.0f
    let metallicFlag = if metallicPresent then 1.0f else 0.0f
    Vector4(normalFlag, emissiveFlag, roughnessFlag, metallicFlag)

/// Primary channel role vector: 0 for `Blend`, 1 for `Independent` and `Unused` (the renderer
/// excludes `Unused` from sampling and blending; the paint system treats it as no declaration).
let channelRoleVector (ground: Surface.Ground) : Vector4 =
    let flag channel =
        match Surface.channelDefinition ground.Channels channel with
        | Surface.Blend _ -> 0.0f
        | Surface.Independent _ | Surface.Unused -> 1.0f
    Vector4(flag SplatMap.Red, flag SplatMap.Green, flag SplatMap.Blue, flag SplatMap.Alpha)

/// Encode one PBR scalar binding for the layered uniform block: x mode, y packed `4 * slice +
/// channel` (or -1 for missing coverage), z explicit zero, w constant/full endpoint. Mode 0 = no
/// override, 1 constant, 2 explicit zero, 3 original material.
let scalarBindingVectorWith (slices: Map<SplatMap.PaintMapId, int>) (binding: Surface.ScalarBinding option) : Vector4 =
    match binding with
    | None -> Vector4.Zero
    | Some (ConstantValue value) -> Vector4(1.0f, 0.0f, 0.0f, value)
    | Some (PaintedValue (source, zero, full)) ->
        let packed =
            match Map.tryFind source.Map slices with
            | Some slice when slice >= 0 -> float32 (4 * slice + SplatMap.channelIndex source.Channel)
            | _ -> -1.0f
        match zero with
        | Surface.Explicit value -> Vector4(2.0f, packed, value, full)
        | Surface.OriginalMaterial -> Vector4(3.0f, packed, 0.0f, full)

let scalarBindingVector (slices: Map<SplatMap.PaintMapId, int>) (binding: Surface.ScalarBinding option) : Vector4 =
    scalarBindingVectorWith slices binding

type private PreparedLayered =
    { View : LayeredBindingView
      Errors : Map<string * string, string>
      CreatedArrays : ResizeArray<string>
      CreatedPaintArrays : ResizeArray<string> }

let private discardCreatedArrays (store: PaintStore) (created: ResizeArray<string>) (createdPaint: ResizeArray<string>) : unit =
    for key in created do
        match store.Layers.TryGetValue key with
        | true, texture ->
            store.Layers.Remove key |> ignore
            releaseArray texture
        | false, _ -> ()
    for key in createdPaint do
        match store.PaintArrays.TryGetValue key with
        | true, texture ->
            store.PaintArrays.Remove key |> ignore
            releasePaintArray texture
        | false, _ -> ()

/// Build a candidate layered binding view transactionally. New layer arrays and paint arrays are
/// created in the cache but left in place for the caller to commit or discard; a prepare failure
/// releases them itself and keeps the previous view live.
let private prepareLayeredUsing
    (createArray: PreparedArray -> LayerArrayTexture)
    (createPaintArray: PaintArraySpec -> PaintArrayTexture)
    (paintLookup: string -> SplatMap.Map option)
    (missingPaintIsError: bool)
    (contentKeyed: bool)
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : Result<PreparedLayered, string list> =
    let created = ResizeArray<string>()
    let createdPaint = ResizeArray<string>()
    let errors = ResizeArray<string>()
    let bindings = ResizeArray<string * string * LayeredBinding>()
    let errorsMap = ResizeArray<string * string * string>()
    let requiredByDefinition = Dictionary<string, ResizeArray<string>>()
    for struct (definitionName, paintKey) in requiredPairs do
        match requiredByDefinition.TryGetValue definitionName with
        | true, keys -> keys.Add paintKey
        | false, _ ->
            let keys = ResizeArray<string>()
            keys.Add paintKey
            requiredByDefinition.[definitionName] <- keys

    let ensureArray (prepared: PreparedArray) : Result<LayerArrayTexture, string> =
        match store.Layers.TryGetValue prepared.CacheKey with
        | true, existing -> Ok existing
        | false, _ ->
            try
                let texture = createArray prepared
                store.Layers.[prepared.CacheKey] <- texture
                created.Add prepared.CacheKey
                Ok texture
            with ex -> Error (sprintf "layer array %s: %s" prepared.CacheKey ex.Message)

    let ensurePaintArray (contentKeyed: bool) (spec: PaintArraySpec) : Result<PaintArrayTexture * string, string> =
        match store.PaintArrays.TryGetValue spec.CacheKey with
        | true, existing when not contentKeyed || not existing.ContentInvalid -> Ok (existing, spec.CacheKey)
        | _ ->
        // A content-keyed array invalidated by live painting is never reused; a replacement takes
        // a fresh cache key so the retained array stays live until the new view commits.
        let key =
            if store.PaintArrays.ContainsKey spec.CacheKey then
                store.ArrayRevision <- store.ArrayRevision + 1
                sprintf "%s|r%d" spec.CacheKey store.ArrayRevision
            else spec.CacheKey
        try
            let texture = createPaintArray { spec with CacheKey = key }
            store.PaintArrays.[key] <- texture
            createdPaint.Add key
            Ok (texture, key)
        with ex -> Error (sprintf "paint array %s: %s" spec.CacheKey ex.Message)

    let projectBindings = ProjectTextures.bindingView projectTextures
    let roles : TextureRole list = [ Albedo; Normal; Emissive; Roughness; Metallic ]

    for definition in ShaderLibrary.definitions shaders do
        let layeredGround =
            match definition.Program with
            | Surface.Static (Surface.Standard ground) when Surface.groundIsLayered ground -> Some ground
            | Surface.Static (Surface.Grass (ground, _)) -> Some ground
            | _ -> None
        match layeredGround, requiredByDefinition.TryGetValue definition.Name with
        | Some ground, (true, paintKeys) ->
            let mutable availability : string option = None
            let mutable fatal : string option = None
            let preparedByRole = Dictionary<TextureRole, PreparedArray>()

            for role in roles do
                if availability.IsNone && fatal.IsNone then
                    let mutable images : ArrayImage option array = Array.zeroCreate 4
                    let mutable channelFailure : string option = None
                    for channel in 0 .. 3 do
                        if channelFailure.IsNone then
                            match blendTexture ground channel with
                            | None -> ()
                            | Some layerTexture ->
                            match TextureLibrary.tryFind layerTexture.Resource textures with
                            | None -> channelFailure <- Some (sprintf "texture resource '%s' is missing" (TextureLibrary.trimName layerTexture.Resource))
                            | Some resource ->
                            match TextureLibrary.mapPath role resource with
                            | None -> ()
                            | Some path ->
                            match ProjectTextures.trySourceImage projectTextures path with
                            | None -> channelFailure <- Some (sprintf "texture '%s' %s image '%s' is missing or unreadable" resource.Name (TextureLibrary.roleLabel role) path)
                            | Some image ->
                            images.[channel] <-
                                Some { Width = image.Width
                                       Height = image.Height
                                       Pixels = image.Pixels
                                       Resource = path
                                       Revision = image.Revision }
                    match channelFailure with
                    | Some reason -> availability <- Some reason
                    | None ->
                    let width, height = arrayDimensions images
                    let cacheKey = arraySourceKey role width height images
                    match store.Layers.TryGetValue cacheKey with
                    | true, existing ->
                        // Cache hit: reuse the existing array's format/dimensions without resampling
                        // or allocating any slice pixels.
                        preparedByRole.[role] <-
                            { Width = existing.Width
                              Height = existing.Height
                              Format = existing.Format
                              Slices = Array.empty
                              Present = images |> Array.map Option.isSome
                              CacheKey = cacheKey
                              Bytes = existing.Bytes }
                    | false, _ ->
                        preparedByRole.[role] <- prepareLayerArray role images

            let normalMode =
                match preparedByRole.TryGetValue Normal with
                | true, prepared when prepared.Present |> Array.exists id ->
                    if prepared.Format = Bc5Linear then 2.0f else 1.0f
                | _ -> 0.0f

            let layerMode = Array.create 4 (Vector4.Zero)
            let layerTile = Array.create 4 (Vector4.Zero)
            for channel in 0 .. 3 do
                let enabled, tile =
                    match blendTexture ground channel with
                    | Some layerTexture -> true, layerTexture.TileMetres
                    | None -> false, 1.0f
                let present role =
                    match preparedByRole.TryGetValue role with
                    | true, prepared when channel < prepared.Present.Length && prepared.Present.[channel] -> true
                    | _ -> false
                layerMode.[channel] <- layerModeFlags enabled normalMode (present Normal) (present Emissive) (present Roughness) (present Metallic)
                let enabledFlag = if enabled then 1.0f else 0.0f
                layerTile.[channel] <- Vector4(tile, enabledFlag, 0.0f, 0.0f)

            let layerBindings = ResizeArray<SDL.GPUTextureSamplerBinding>()
            if availability.IsNone && fatal.IsNone then
                for role in roles do
                    match ensureArray preparedByRole.[role] with
                    | Ok texture -> layerBindings.Add(arrayBinding texture)
                    | Error reason -> fatal <- Some reason

            let baseResult : Result<(bool * SDL.GPUTextureSamplerBinding array * Vector4 * Vector4 * Vector4 * Vector4 * Vector4), string> =
                match availability with
                | Some reason -> Error reason
                | None ->
                match ground.Base with
                | Surface.ImportedBase ->
                    Ok (true, layerBindings.ToArray(), Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero)
                | Surface.ProjectBase baseTexture ->
                    match TextureLibrary.tryFind baseTexture.Resource textures with
                    | None -> Error (sprintf "base texture resource '%s' is missing" (TextureLibrary.trimName baseTexture.Resource))
                    | Some resource ->
                    match Map.tryFind resource.Name projectBindings with
                    | None -> Error (sprintf "base texture '%s' is unavailable" resource.Name)
                    | Some binding ->
                    let combined = Array.append binding.Bindings (layerBindings.ToArray())
                    let hasEmissive = if binding.HasEmissive then 1.0f else 0.0f
                    let hasRoughness = if binding.HasRoughness then 1.0f else 0.0f
                    let hasMetallic = if binding.HasMetallic then 1.0f else 0.0f
                    let baseMode = Vector4(binding.NormalMode, hasEmissive, hasRoughness, hasMetallic)
                    let baseInfo = Vector4(1.0f, baseTexture.TileMetres, 0.0f, 0.0f)
                    Ok (false, combined, Vector4.One, Vector4.Zero, Vector4.Zero, baseMode, baseInfo)

            let channelRole = channelRoleVector ground

            match fatal with
            | Some reason -> errors.Add (sprintf "shader '%s': %s" definition.Name reason)
            | None ->
            match baseResult with
            | Error reason ->
                for paintKey in paintKeys do
                    errorsMap.Add((definition.Name, paintKey, reason))
            | Ok (importedBase, samplers, baseColor, factors, emissive, baseMode, baseInfo) ->
            let consumed = Surface.consumedMaps definition.Program
            for paintKey in paintKeys do
                let paintResult : Result<(SDL.GPUTextureSamplerBinding * Map<SplatMap.PaintMapId, int> * string), string> =
                    if paintKey = "" then
                        match zeroSplatBinding store with
                        | Error reason -> Error reason
                        | Ok binding ->
                            let slices =
                                consumed
                                |> List.mapi (fun index id -> id, (if index = 0 && id = SplatMap.Primary then 0 else -1))
                                // Only Primary binds the shared zero layer; extras read zero endpoints.
                                |> List.filter (fun (_, slice) -> slice >= 0)
                                |> Map.ofList
                            Ok (binding, slices, "")
                    else
                        let presentMaps =
                            consumed
                            |> List.choose (fun id ->
                                match paintLookup (paintKeyOf paintKey id) with
                                | Some map -> Some (id, map)
                                | None -> None)
                        match presentMaps with
                        | [] when missingPaintIsError -> Error (sprintf "paint texture for key '%s' is missing" paintKey)
                        | [] ->
                            match zeroSplatBinding store with
                            | Error reason -> Error reason
                            | Ok binding -> Ok (binding, Map.empty, "")
                        | first :: _ ->
                            let primaryMap = presentMaps |> List.tryFind (fun (id, _) -> id = SplatMap.Primary)
                            let extras = presentMaps |> List.filter (fun (id, _) -> id <> SplatMap.Primary)
                            let width, height =
                                match primaryMap with
                                | Some (_, map) -> map.Width, map.Height
                                | None -> (snd first).Width, (snd first).Height
                            let layers = 1 + extras.Length
                            let sliceBytes (map: SplatMap.Map) =
                                if map.Width = width && map.Height = height then map.Weights
                                else resample map.Width map.Height map.Weights width height
                            let slices = Array.zeroCreate<byte[] option> layers
                            match primaryMap with
                            | Some (_, map) -> slices.[0] <- Some (sliceBytes map)
                            | None -> ()
                            for i in 0 .. extras.Length - 1 do
                                slices.[i + 1] <- Some (sliceBytes (snd extras.[i]))
                            // Layer zero is always reserved for Primary, but whether Primary carries
                            // paint is part of the array identity: removing Primary must not reuse its
                            // old slice, and an unpainted Primary keeps its zero placeholder.
                            let layout =
                                (if primaryMap.IsSome then "p" else "-")
                                :: (extras |> List.map (fun (id, _) -> SplatMap.mapIdKey id))
                                |> String.concat ","
                            // Transactional preflight keys by content as well, so changed paint
                            // creates a replacement texture instead of mutating a retained one; the
                            // live refresh path syncs slices in place under the layout-only key.
                            let contentKey =
                                if contentKeyed then
                                    presentMaps
                                    |> List.map (fun (id, map) -> SplatMap.mapIdKey id + ":" + SplatMap.hashMap map)
                                    |> String.concat ","
                                    |> fun digest -> "|" + digest
                                else ""
                            let cacheKey = sprintf "paint|%s|%s|%dx%d|%s%s" definition.Name paintKey width height layout contentKey
                            let spec = { Width = width; Height = height; Layers = layers; Slices = slices; CacheKey = cacheKey }
                            match ensurePaintArray contentKeyed spec with
                            | Error reason -> Error reason
                            | Ok (texture, arrayKey) ->
                                // Only painted maps own a slice: an absent Primary leaves the reserved
                                // zero layer unaddressable so no upload can write into it.
                                let sliceMap =
                                    [ if primaryMap.IsSome then SplatMap.Primary, 0
                                      for i in 0 .. extras.Length - 1 do
                                          fst extras.[i], i + 1 ]
                                    |> Map.ofList
                                Ok (paintArrayBinding texture, sliceMap, arrayKey)
                match paintResult with
                | Error reason -> errors.Add (sprintf "shader '%s' paint key '%s': %s" definition.Name paintKey reason)
                | Ok (splatBinding, slices, paintArrayKey) ->
                    let complete = Array.append samplers [| splatBinding |]
                    let binding =
                        { ImportedBase = importedBase
                          Samplers = complete
                          BaseColor = baseColor
                          Factors = factors
                          Emissive = emissive
                          BaseMode = baseMode
                          BaseInfo = baseInfo
                          LayerMode = Array.copy layerMode
                          LayerTile = Array.copy layerTile
                          ChannelRole = channelRole
                          RoughBinding = scalarBindingVectorWith slices ground.Roughness
                          MetalBinding = scalarBindingVectorWith slices ground.Metallic
                          Slices = slices
                          PaintArrayKey = paintArrayKey }
                    bindings.Add((definition.Name, paintKey, binding))
        | _ -> ()

    if errors.Count > 0 then
        discardCreatedArrays store created createdPaint
        Error (List.ofSeq errors)
    else
        let view = bindings |> Seq.map (fun (name, paintKey, binding) -> (name, paintKey), binding) |> Map.ofSeq
        let mutable errorView = Map.empty
        for (name, paintKey, reason) in errorsMap do
            errorView <- Map.add (name, paintKey) reason errorView
        Ok { View = view; Errors = errorView; CreatedArrays = created; CreatedPaintArrays = createdPaint }

let private commitLayered
    (store: PaintStore)
    (prepared: PreparedLayered)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : unit =
    let referencedHandles = HashSet<nativeint>()
    let referencedPaintArrays = HashSet<string>()
    for KeyValue (_, binding) in prepared.View do
        for item in binding.Samplers do
            referencedHandles.Add item.Texture |> ignore
        if binding.PaintArrayKey <> "" then referencedPaintArrays.Add binding.PaintArrayKey |> ignore
    let stale = ResizeArray<string>()
    for KeyValue (key, texture) in store.Layers do
        if not (referencedHandles.Contains texture.Handle) then stale.Add key
    for key in stale do
        match store.Layers.TryGetValue key with
        | true, texture ->
            store.Layers.Remove key |> ignore
            releaseArray texture
        | false, _ -> ()
    let stalePaint = ResizeArray<string>()
    for KeyValue (key, _) in store.PaintArrays do
        if not (referencedPaintArrays.Contains key) then stalePaint.Add key
    for key in stalePaint do
        match store.PaintArrays.TryGetValue key with
        | true, texture ->
            store.PaintArrays.Remove key |> ignore
            releasePaintArray texture
        | false, _ -> ()
    store.Layered <- prepared.View
    store.LayeredErrors <- prepared.Errors
    store.LastShaders <- shaders
    store.LastTextures <- textures
    store.LastProjectTextures <- projectTextures
    store.LastPairs <- Array.copy requiredPairs
    store.LayeredDirty <- false

let private uploadedMap (store: PaintStore) (key: string) : SplatMap.Map option =
    match store.Paints.TryGetValue key with
    | true, state -> Some state.Uploaded
    | false, _ -> None

/// Build the complete layered binding view transactionally: replacement arrays are prepared
/// and created before the view is swapped; a failure releases the new arrays and keeps the
/// previous view and its arrays live.
let refreshLayeredUsing
    (createArray: PreparedArray -> LayerArrayTexture)
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : Result<unit, string list> =
    let samePairs =
        store.LastPairs.Length = requiredPairs.Length
        && Array.forall2 (fun (struct (name1, paint1)) (struct (name2, paint2)) -> name1 = name2 && paint1 = paint2) store.LastPairs requiredPairs
    let unchanged =
        not store.LayeredDirty
        && samePairs
        && obj.ReferenceEquals(store.LastShaders, shaders)
        && obj.ReferenceEquals(store.LastTextures, textures)
        && obj.ReferenceEquals(store.LastProjectTextures, projectTextures)
    if unchanged then Ok () else
    match prepareLayeredUsing createArray (createPaintArray store.Device) (uploadedMap store) false false store shaders textures projectTextures requiredPairs with
    | Error reasons -> Error reasons
    | Ok prepared ->
        commitLayered store prepared shaders textures projectTextures requiredPairs
        Ok ()

let refreshLayered
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : Result<unit, string list> =
    refreshLayeredUsing (createLayerArray store.Device) store shaders textures projectTextures requiredPairs

// ── transactional preflight for candidate bindings and retained paint maps ──

let private snapshotMatches (store: PaintStore) (key: string) (map: SplatMap.Map) : bool =
    if isNull map.Weights then false
    else
    match store.Snapshots.TryGetValue key with
    | true, snapshot -> snapshot.Length = map.Weights.Length && snapshot.AsSpan().SequenceEqual(map.Weights.AsSpan())
    | false, _ -> false

/// Transactionally verify candidate layered bindings and retained paint maps, creating any
/// replacement paint arrays before the view is swapped. On failure newly created arrays are
/// released and the previous view, maps and history remain live. `requiredPaints` are the proposed
/// non-empty target maps keyed by their composite target/map key; `requiredPairs` are the proposed
/// (definition, target paint key) bindings.
let preflightLayeredUsing
    (createArray: PreparedArray -> LayerArrayTexture)
    (createPaintArray: PaintArraySpec -> PaintArrayTexture)
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * SplatMap.Map) array) : Result<unit, string list> =
    let proposed = Dictionary<string, SplatMap.Map>()
    for struct (key, map) in requiredPaints do
        if key <> "" then proposed.[key] <- map
    // Only the proposed maps count: a map absent from the candidate state is absent from the
    // candidate bindings, so a removed map's stale slice can never be carried over.
    let lookup (key: string) : SplatMap.Map option =
        match proposed.TryGetValue key with
        | true, map -> Some map
        | false, _ -> None
    match prepareLayeredUsing createArray createPaintArray lookup true true store shaders textures projectTextures requiredPairs with
    | Error reasons -> Error reasons
    | Ok prepared ->
    let missingPair =
        let mutable missing : string option = None
        let mutable p = 0
        while missing.IsNone && p < requiredPairs.Length do
            let struct (definitionName, paintKey) = requiredPairs.[p]
            if not (prepared.View.ContainsKey (definitionName, paintKey)) then
                missing <- Some (sprintf "layered binding for shader '%s' paint key '%s' is missing" definitionName paintKey)
            p <- p + 1
        missing
    match missingPair with
    | Some reason ->
        discardCreatedArrays store prepared.CreatedArrays prepared.CreatedPaintArrays
        Error [ reason ]
    | None ->
    // Promote proposed maps, then evict composite keys the candidate state no longer requires.
    for KeyValue (key, map) in proposed do
        if not (snapshotMatches store key map) then
            store.Snapshots.[key] <- Array.copy map.Weights
        store.Paints.[key] <- { Width = map.Width; Height = map.Height; Uploaded = map }
        store.LastError <- None
    // Only the proposed painted maps are required: retained keys must match the candidate state,
    // so a map the candidate no longer paints is never carried over.
    let requiredKeys = HashSet<string>()
    for KeyValue (key, _) in proposed do requiredKeys.Add key |> ignore
    let stalePaints = ResizeArray<string>()
    for KeyValue (key, _) in store.Paints do
        if not (requiredKeys.Contains key) then stalePaints.Add key
    for key in stalePaints do
        store.Paints.Remove key |> ignore
        store.Snapshots.Remove key |> ignore
    commitLayered store prepared shaders textures projectTextures requiredPairs
    Ok ()

let preflightLayered
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * SplatMap.Map) array) : Result<unit, string list> =
    preflightLayeredUsing (createLayerArray store.Device) (createPaintArray store.Device) store shaders textures projectTextures requiredPairs requiredPaints

/// Alternate name for callers that prefer an explicit "with paints" spelling.
let preflightLayeredWithPaints
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * SplatMap.Map) array) : Result<unit, string list> =
    preflightLayered store shaders textures projectTextures requiredPairs requiredPaints
