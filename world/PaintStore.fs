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

type PaintTexture =
    { Device : Gpu.Device
      Handle : Gpu.Texture
      Sampler : Gpu.Sampler
      Width : int
      Height : int
      mutable Uploaded : Map }

/// Per-draw layered material data (base factors, layer modes/tiles, channel roles and PBR scalar
/// parameter bindings) plus its 11/7 sampler bindings. Keyed by (layered definition name, paint
/// key). `Samplers` is complete for a project base. For an imported base it holds the layer-array
/// and splat tail; the renderer prepends the submesh material's base bindings.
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
      MetalBinding : Vector4 }
    member this.ChannelRoles = this.ChannelRole
    member this.RoughnessBinding = this.RoughBinding
    member this.MetallicBinding = this.MetalBinding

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
      Paints : Dictionary<string, PaintTexture>
      // Last uploaded bytes per resident paint key, used by preflight to detect stale/cancelled
      // drafts and in-place mutations that keep the same map reference.
      Snapshots : Dictionary<string, byte[]>
      mutable ZeroSplat : PaintTexture option
      mutable LastError : string option
      Layers : Dictionary<string, LayerArrayTexture>
      mutable Layered : LayeredBindingView
      mutable LayeredErrors : Map<string * string, string>
      mutable LastShaders : ShaderLibrary.ShaderLibrary
      mutable LastTextures : TextureLibrary
      mutable LastProjectTextures : ProjectTextures.Store
      mutable LastPairs : struct (string * string) array
      mutable LayeredDirty : bool }

let private releaseArray (texture: LayerArrayTexture) : unit =
    if texture.Sampler <> IntPtr.Zero then SDL.ReleaseGPUSampler(texture.Device, texture.Sampler)
    if texture.Handle <> IntPtr.Zero then SDL.ReleaseGPUTexture(texture.Device, texture.Handle)

let create (device: Gpu.Device) : PaintStore =
    { Device = device
      Paints = Dictionary()
      Snapshots = Dictionary()
      ZeroSplat = None
      LastError = None
      Layers = Dictionary()
      Layered = emptyLayeredView
      LayeredErrors = Map.empty
      LastShaders = ShaderLibrary.empty
      LastTextures = TextureLibrary.empty
      LastProjectTextures = ProjectTextures.emptyStore ()
      LastPairs = Array.empty
      LayeredDirty = true }

let private createTexture (device: Gpu.Device) (map: Map) : PaintTexture =
    let mutable info = SDL.GPUTextureCreateInfo()
    info.Type <- SDL.GPUTextureType.TextureType2D
    info.Format <- SDL.GPUTextureFormat.R8G8B8A8Unorm
    info.Usage <- SDL.GPUTextureUsageFlags.Sampler
    info.Width <- uint32 map.Width
    info.Height <- uint32 map.Height
    info.LayerCountOrDepth <- 1u
    info.NumLevels <- 1u
    info.SampleCount <- SDL.GPUSampleCount.SampleCount1
    let handle = SDL.CreateGPUTexture(device, &info)
    if handle = IntPtr.Zero then failwith "paint store: failed to create paint texture"
    let sampler = Texture.createSampler device SDL.GPUSamplerAddressMode.ClampToEdge
    if sampler = IntPtr.Zero then
        do SDL.ReleaseGPUTexture(device, handle)
        failwith "paint store: failed to create paint sampler"
    try
        let batch = Gpu.beginUpload device None
        try
            Gpu.recordTexture batch handle map.Weights (uint32 map.Width) (uint32 map.Height) 1u
            Gpu.finishUpload batch
        with _ ->
            Gpu.abortUpload batch
            reraise ()
    with _ ->
        do SDL.ReleaseGPUSampler(device, sampler)
        do SDL.ReleaseGPUTexture(device, handle)
        reraise ()
    { Device = device; Handle = handle; Sampler = sampler; Width = map.Width; Height = map.Height; Uploaded = map }

let private uploadInto (texture: PaintTexture) (map: Map) : Result<unit, string> =
    if map.Width <> texture.Width || map.Height <> texture.Height then
        Error "paint map dimensions do not match the created GPU texture"
    else
    try
        let batch = Gpu.beginUpload texture.Device None
        try
            Gpu.recordTexture batch texture.Handle map.Weights (uint32 map.Width) (uint32 map.Height) 1u
            Gpu.finishUpload batch
            texture.Uploaded <- map
            Ok ()
        with ex ->
            Gpu.abortUpload batch
            Error (sprintf "paint upload failed: %s" ex.Message)
    with ex -> Error (sprintf "paint upload failed: %s" ex.Message)

let private releasePaintTexture (device: Gpu.Device) (texture: PaintTexture) : unit =
    if texture.Sampler <> IntPtr.Zero then SDL.ReleaseGPUSampler(device, texture.Sampler)
    if texture.Handle <> IntPtr.Zero then SDL.ReleaseGPUTexture(device, texture.Handle)

let private syncPaintCore (force: bool) (store: PaintStore) (key: string) (map: Map) : Result<unit, string> =
    match store.Paints.TryGetValue key with
    | true, texture ->
        if not force && obj.ReferenceEquals(texture.Uploaded, map) then Ok ()
        else
            match uploadInto texture map with
            | Ok () ->
                store.Snapshots.[key] <- Array.copy map.Weights
                Ok ()
            | Error reason -> Error reason
    | false, _ ->
        try
            let texture = createTexture store.Device map
            store.Paints.[key] <- texture
            store.Snapshots.[key] <- Array.copy map.Weights
            store.LastError <- None
            store.LayeredDirty <- true
            Ok ()
        with ex ->
            store.LastError <- Some ex.Message
            Error (sprintf "paint texture could not be created: %s" ex.Message)

/// Sync a live paint map to its GPU texture. A map whose reference differs from the last
/// uploaded map (including restoring the stroke-start map after cancellation) uploads fully.
let syncPaint (store: PaintStore) (key: string) (map: Map) : Result<unit, string> =
    syncPaintCore false store key map

/// Force a full upload even when the map reference is unchanged (an in-place draft mutation).
let syncPaintForced (store: PaintStore) (key: string) (map: Map) : Result<unit, string> =
    syncPaintCore true store key map

/// Upload a dirty sample rectangle of an existing paint map (creating the texture on first use).
let syncPaintRegion (store: PaintStore) (key: string) (map: Map) (minX: int) (minZ: int) (maxX: int) (maxZ: int) : Result<unit, string> =
    let x0 = max 0 minX
    let z0 = max 0 minZ
    let x1 = min (map.Width - 1) maxX
    let z1 = min (map.Height - 1) maxZ
    if x1 < x0 || z1 < z0 then Ok () else
    match store.Paints.TryGetValue key with
    | false, _ -> syncPaintCore false store key map
    | true, texture when texture.Width <> map.Width || texture.Height <> map.Height ->
        store.Paints.Remove key |> ignore
        store.Snapshots.Remove key |> ignore
        store.LayeredDirty <- true
        releasePaintTexture store.Device texture
        syncPaintCore false store key map
    | true, texture ->
        try
            let width = uint32 (x1 - x0 + 1)
            let height = uint32 (z1 - z0 + 1)
            let batch = Gpu.beginUpload texture.Device None
            try
                Gpu.recordTextureUpdate batch texture.Handle map.Weights (uint32 map.Width) (uint32 x0) (uint32 z0) width height
                Gpu.finishUpload batch
                texture.Uploaded <- map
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
                Ok ()
            with ex ->
                Gpu.abortUpload batch
                Error (sprintf "paint region upload failed: %s" ex.Message)
        with ex -> Error (sprintf "paint region upload failed: %s" ex.Message)

let private bindingOfTexture (texture: PaintTexture) : SDL.GPUTextureSamplerBinding =
    let mutable binding = SDL.GPUTextureSamplerBinding()
    binding.Texture <- texture.Handle
    binding.Sampler <- texture.Sampler
    binding

let paintBinding (store: PaintStore) (key: string) : SDL.GPUTextureSamplerBinding option =
    match store.Paints.TryGetValue key with
    | false, _ -> None
    | true, texture -> Some (bindingOfTexture texture)

/// Shared zero-coverage splat texture used by map-less parameterized layered bindings. Headless
/// stores (zero device) keep a sentinel texture with the same shape so pure tests can inspect the
/// binding without device allocation.
let zeroSplatTexture (store: PaintStore) : Result<PaintTexture, string> =
    match store.ZeroSplat with
    | Some texture -> Ok texture
    | None ->
        try
            let map = emptyMap 1 1
            let texture =
                if store.Device = IntPtr.Zero then
                    { Device = store.Device
                      Handle = IntPtr.Zero
                      Sampler = IntPtr.Zero
                      Width = 1
                      Height = 1
                      Uploaded = map }
                else createTexture store.Device map
            store.ZeroSplat <- Some texture
            Ok texture
        with ex -> Error (sprintf "zero-coverage splat texture could not be created: %s" ex.Message)

let zeroSplatBinding (store: PaintStore) : Result<SDL.GPUTextureSamplerBinding, string> =
    match zeroSplatTexture store with
    | Error reason -> Error reason
    | Ok texture -> Ok (bindingOfTexture texture)

let zeroCoverageBinding (store: PaintStore) : Result<SDL.GPUTextureSamplerBinding, string> =
    zeroSplatBinding store

let removePaint (store: PaintStore) (key: string) : unit =
    match store.Paints.TryGetValue key with
    | false, _ -> ()
    | true, texture ->
    store.Paints.Remove key |> ignore
    store.Snapshots.Remove key |> ignore
    store.LayeredDirty <- true
    releasePaintTexture store.Device texture

let release (store: PaintStore) : unit =
    for KeyValue (_, texture) in store.Paints do releasePaintTexture store.Device texture
    store.Paints.Clear()
    store.Snapshots.Clear()
    match store.ZeroSplat with
    | Some texture ->
        releasePaintTexture store.Device texture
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
    let mutable binding = SDL.GPUTextureSamplerBinding()
    binding.Texture <- texture.Handle
    binding.Sampler <- texture.Sampler
    binding

let private channelTexture (layered: Surface.LayeredSurface) (channel: int) : Surface.LayeredTexture option =
    match channel with
    | 0 -> layered.Red
    | 1 -> layered.Green
    | 2 -> layered.Blue
    | _ -> layered.Alpha

let private roleOrder (lighting: Surface.Lighting) : TextureRole list =
    match lighting with
    | Surface.Pbr -> [ Albedo; Normal; Emissive; Roughness; Metallic ]
    | Surface.Cel -> [ Albedo; Normal; Emissive ]

/// Per-channel layer sampling flags: x normal mode, y hasEmissive, z hasRoughness, w hasMetallic.
/// Emissive is supported by both lighting models; cel ignores roughness/metallic.
let layerModeFlags (lighting: Surface.Lighting) (enabled: bool) (normalMode: float32) (normalPresent: bool) (emissivePresent: bool) (roughnessPresent: bool) (metallicPresent: bool) : Vector4 =
    let normalFlag = if enabled && normalPresent then normalMode else 0.0f
    let emissiveFlag = if emissivePresent then 1.0f else 0.0f
    let roughnessFlag = if lighting = Surface.Pbr && roughnessPresent then 1.0f else 0.0f
    let metallicFlag = if lighting = Surface.Pbr && metallicPresent then 1.0f else 0.0f
    Vector4(normalFlag, emissiveFlag, roughnessFlag, metallicFlag)

let private roleFlag (role: ChannelRole) : float32 =
    match role with
    | Blend -> 0.0f
    | Independent -> 1.0f

let private roleVectorOf (layered: Surface.LayeredSurface) : Vector4 =
    let flag channel =
        match Surface.roleFor layered channel with
        | Some role -> roleFlag role
        | None -> 0.0f
    Vector4(flag Red, flag Green, flag Blue, flag Alpha)

/// Encode one PBR scalar binding for the layered uniform block: x mode, y channel index,
/// z explicit zero, w constant/full endpoint. Mode 0 = no override.
let scalarBindingVector (binding: Surface.ScalarBinding option) : Vector4 =
    match binding with
    | None -> Vector4.Zero
    | Some (Surface.Constant value) -> Vector4(1.0f, 0.0f, 0.0f, value)
    | Some (Surface.Painted (channel, zero, full)) ->
        let channelIndex = float32 (SplatMap.channelIndex channel)
        match zero with
        | Surface.Explicit value -> Vector4(2.0f, channelIndex, value, full)
        | Surface.OriginalMaterial -> Vector4(3.0f, channelIndex, 0.0f, full)

let channelRoleVector (layered: Surface.LayeredSurface) : Vector4 = roleVectorOf layered

let roughnessBindingVector (layered: Surface.LayeredSurface) : Vector4 = scalarBindingVector layered.Roughness

let metallicBindingVector (layered: Surface.LayeredSurface) : Vector4 = scalarBindingVector layered.Metallic

type private PreparedLayered =
    { View : LayeredBindingView
      Errors : Map<string * string, string>
      CreatedArrays : ResizeArray<string> }

let private discardCreatedArrays (store: PaintStore) (created: ResizeArray<string>) : unit =
    for key in created do
        match store.Layers.TryGetValue key with
        | true, texture ->
            store.Layers.Remove key |> ignore
            releaseArray texture
        | false, _ -> ()

/// Build a candidate layered binding view transactionally. New arrays are created in the cache but
/// left in place for the caller to commit or discard; a prepare failure releases them itself and
/// keeps the previous view live.
let private prepareLayeredUsing
    (createArray: PreparedArray -> LayerArrayTexture)
    (paintLookup: string -> PaintTexture option)
    (missingPaintIsError: bool)
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : Result<PreparedLayered, string list> =
    let created = ResizeArray<string>()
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

    let projectBindings = ProjectTextures.bindingView projectTextures

    for definition in ShaderLibrary.definitions shaders do
        match definition.Composition.Surface, requiredByDefinition.TryGetValue definition.Name with
        | Surface.Layered layered, (true, paintKeys) ->
            let lighting = definition.Composition.Lighting
            let roles = roleOrder lighting
            let mutable availability : string option = None
            let mutable fatal : string option = None
            let preparedByRole = Dictionary<TextureRole, PreparedArray>()

            for role in roles do
                if availability.IsNone && fatal.IsNone then
                    let mutable images : ArrayImage option array = Array.zeroCreate 4
                    let mutable channelFailure : string option = None
                    for channel in 0 .. 3 do
                        if channelFailure.IsNone then
                            match channelTexture layered channel with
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
                    match channelTexture layered channel with
                    | Some layerTexture -> true, layerTexture.TileMetres
                    | None -> false, 1.0f
                let present role =
                    match preparedByRole.TryGetValue role with
                    | true, prepared when channel < prepared.Present.Length && prepared.Present.[channel] -> true
                    | _ -> false
                layerMode.[channel] <- layerModeFlags lighting enabled normalMode (present Normal) (present Emissive) (present Roughness) (present Metallic)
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
                match layered.Base with
                | Surface.ImportedBase ->
                    Ok (true, layerBindings.ToArray(), Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero)
                | Surface.ProjectBase baseTexture ->
                    match TextureLibrary.tryFind baseTexture.Resource textures with
                    | None -> Error (sprintf "base texture resource '%s' is missing" (TextureLibrary.trimName baseTexture.Resource))
                    | Some resource ->
                    match Map.tryFind resource.Name projectBindings with
                    | None -> Error (sprintf "base texture '%s' is unavailable" resource.Name)
                    | Some binding ->
                    let baseTake =
                        match lighting with
                        | Surface.Pbr -> binding.Bindings
                        | Surface.Cel -> binding.Bindings.[0..2]
                    let combined = Array.append baseTake (layerBindings.ToArray())
                    let hasEmissive = if binding.HasEmissive then 1.0f else 0.0f
                    let hasRoughness = if binding.HasRoughness then 1.0f else 0.0f
                    let hasMetallic = if binding.HasMetallic then 1.0f else 0.0f
                    let baseMode = Vector4(binding.NormalMode, hasEmissive, hasRoughness, hasMetallic)
                    let baseInfo = Vector4(1.0f, baseTexture.TileMetres, 0.0f, 0.0f)
                    Ok (false, combined, Vector4.One, Vector4.Zero, Vector4.Zero, baseMode, baseInfo)

            let channelRole = roleVectorOf layered
            let pbr = lighting = Surface.Pbr
            let roughBinding = if pbr then scalarBindingVector layered.Roughness else Vector4.Zero
            let metalBinding = if pbr then scalarBindingVector layered.Metallic else Vector4.Zero

            match fatal with
            | Some reason -> errors.Add (sprintf "shader '%s': %s" definition.Name reason)
            | None ->
            match baseResult with
            | Error reason ->
                for paintKey in paintKeys do
                    errorsMap.Add((definition.Name, paintKey, reason))
            | Ok (importedBase, samplers, baseColor, factors, emissive, baseMode, baseInfo) ->
            for paintKey in paintKeys do
                let splatResult : Result<SDL.GPUTextureSamplerBinding option, string> =
                    if paintKey = "" then
                        match zeroSplatTexture store with
                        | Error reason -> Error reason
                        | Ok texture -> Ok (Some (bindingOfTexture texture))
                    else
                        match paintLookup paintKey with
                        | None when missingPaintIsError -> Error (sprintf "paint texture for key '%s' is missing" paintKey)
                        | None -> Ok None
                        | Some texture -> Ok (Some (bindingOfTexture texture))
                match splatResult with
                | Error reason -> errors.Add (sprintf "shader '%s' paint key '%s': %s" definition.Name paintKey reason)
                | Ok None -> ()
                | Ok (Some splatBinding) ->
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
                          RoughBinding = roughBinding
                          MetalBinding = metalBinding }
                    bindings.Add((definition.Name, paintKey, binding))
        | _ -> ()

    if errors.Count > 0 then
        discardCreatedArrays store created
        Error (List.ofSeq errors)
    else
        let view = bindings |> Seq.map (fun (name, paintKey, binding) -> (name, paintKey), binding) |> Map.ofSeq
        let mutable errorView = Map.empty
        for (name, paintKey, reason) in errorsMap do
            errorView <- Map.add (name, paintKey) reason errorView
        Ok { View = view; Errors = errorView; CreatedArrays = created }

let private commitLayered
    (store: PaintStore)
    (prepared: PreparedLayered)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array) : unit =
    let referencedHandles = HashSet<nativeint>()
    for KeyValue (_, binding) in prepared.View do
        for item in binding.Samplers do
            referencedHandles.Add item.Texture |> ignore
    let stale = ResizeArray<string>()
    for KeyValue (key, texture) in store.Layers do
        if not (referencedHandles.Contains texture.Handle) then stale.Add key
    for key in stale do
        match store.Layers.TryGetValue key with
        | true, texture ->
            store.Layers.Remove key |> ignore
            releaseArray texture
        | false, _ -> ()
    store.Layered <- prepared.View
    store.LayeredErrors <- prepared.Errors
    store.LastShaders <- shaders
    store.LastTextures <- textures
    store.LastProjectTextures <- projectTextures
    store.LastPairs <- Array.copy requiredPairs
    store.LayeredDirty <- false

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
    let paintLookup (key: string) : PaintTexture option =
        match store.Paints.TryGetValue key with
        | true, texture -> Some texture
        | false, _ -> None
    match prepareLayeredUsing createArray paintLookup false store shaders textures projectTextures requiredPairs with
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

let private defaultCreatePaint (store: PaintStore) (map: Map) : PaintTexture =
    if store.Device = IntPtr.Zero then
        { Device = store.Device
          Handle = IntPtr.Zero
          Sampler = IntPtr.Zero
          Width = map.Width
          Height = map.Height
          Uploaded = map }
    else createTexture store.Device map

let private paintTextureMatches (store: PaintStore) (key: string) (texture: PaintTexture) (map: Map) : bool =
    if texture.Width <> map.Width || texture.Height <> map.Height || isNull map.Weights then false
    else
    match store.Snapshots.TryGetValue key with
    | true, snapshot ->
        snapshot.Length = map.Weights.Length
        && snapshot.AsSpan().SequenceEqual(map.Weights.AsSpan())
    | false, _ ->
        // A manually-seeded headless texture has no recorded snapshot yet; capture the current
        // matching bytes so a later in-place revision is detected as stale.
        let matches = sameMap texture.Uploaded map
        if matches then store.Snapshots.[key] <- Array.copy map.Weights
        matches

/// Transactionally prepare required non-empty retained paint textures (staging missing, stale or
/// outdated resident replacements), build/verify the candidate layered view and promote both on
/// success. On any failure staged textures and newly created arrays are released and the previous
/// view/resources remain live. `requiredPaints` are the proposed non-empty paint-key maps;
/// `requiredPairs` are the proposed (definition, paint key) bindings.
let preflightLayeredUsing
    (createArray: PreparedArray -> LayerArrayTexture)
    (createPaint: Map -> PaintTexture)
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * Map) array) : Result<unit, string list> =
    let staged = ResizeArray<string * Map * PaintTexture>()
    let stagedByKey = Dictionary<string, PaintTexture>()
    let releaseStaged () =
        for (_, _, texture) in staged do releasePaintTexture store.Device texture
    let mutable failure : string option = None
    let mutable i = 0
    while failure.IsNone && i < requiredPaints.Length do
        let struct (key, map) = requiredPaints.[i]
        if key <> "" && not (stagedByKey.ContainsKey key) then
            let needsStage =
                match store.Paints.TryGetValue key with
                | false, _ -> true
                | true, texture -> not (paintTextureMatches store key texture map)
            if needsStage then
                try
                    let texture = createPaint map
                    if texture.Width <> map.Width || texture.Height <> map.Height then
                        releasePaintTexture store.Device texture
                        failure <- Some (sprintf "paint texture for key '%s' does not match the proposed map dimensions" key)
                    else
                        staged.Add(key, map, texture)
                        stagedByKey.[key] <- texture
                with ex ->
                    failure <- Some (sprintf "paint texture for key '%s' could not be prepared: %s" key ex.Message)
        i <- i + 1
    match failure with
    | Some reason ->
        releaseStaged ()
        Error [ reason ]
    | None ->
    let paintLookup (key: string) : PaintTexture option =
        match stagedByKey.TryGetValue key with
        | true, texture -> Some texture
        | false, _ ->
            match store.Paints.TryGetValue key with
            | true, texture -> Some texture
            | false, _ -> None
    match prepareLayeredUsing createArray paintLookup true store shaders textures projectTextures requiredPairs with
    | Error reasons ->
        releaseStaged ()
        Error reasons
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
        discardCreatedArrays store prepared.CreatedArrays
        releaseStaged ()
        Error [ reason ]
    | None ->
    // Promote staged textures, then evict only keys the candidate state no longer requires.
    let requiredKeys = HashSet<string>()
    for struct (key, _) in requiredPaints do
        if key <> "" then requiredKeys.Add key |> ignore
    for struct (_, key) in requiredPairs do
        if key <> "" then requiredKeys.Add key |> ignore
    let replaced = ResizeArray<PaintTexture>()
    for (key, map, texture) in staged do
        match store.Paints.TryGetValue key with
        | true, existing -> replaced.Add existing
        | false, _ -> ()
        store.Paints.[key] <- texture
        store.Snapshots.[key] <- Array.copy map.Weights
        store.LastError <- None
    let stalePaints = ResizeArray<string>()
    for KeyValue (key, _) in store.Paints do
        if not (requiredKeys.Contains key) then stalePaints.Add key
    for key in stalePaints do removePaint store key
    commitLayered store prepared shaders textures projectTextures requiredPairs
    for texture in replaced do releasePaintTexture store.Device texture
    Ok ()

let preflightLayered
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * Map) array) : Result<unit, string list> =
    preflightLayeredUsing (createLayerArray store.Device) (defaultCreatePaint store) store shaders textures projectTextures requiredPairs requiredPaints

/// Alternate name for callers that prefer an explicit "with paints" spelling.
let preflightLayeredWithPaints
    (store: PaintStore)
    (shaders: ShaderLibrary.ShaderLibrary)
    (textures: TextureLibrary)
    (projectTextures: ProjectTextures.Store)
    (requiredPairs: struct (string * string) array)
    (requiredPaints: struct (string * Map) array) : Result<unit, string list> =
    preflightLayered store shaders textures projectTextures requiredPairs requiredPaints
