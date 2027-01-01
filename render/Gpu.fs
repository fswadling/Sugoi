module Gpu

// SDL_gpu device/pass/buffer/pipeline wrappers for the phase-3 mesh path. The
// device and swapchain are created in `Shell.fs`; this module owns the shared
// mesh pipeline (depth-tested, position/normal/uv) and the depth texture that
// the scene pass attaches.

open System
open System.Diagnostics
open System.IO
open System.Numerics
open System.Runtime.InteropServices
open SDL3
open TextureCompression

// SDL_gpu object handles. All are opaque native pointers returned by SDL's
// CreateGPU* functions; the aliases make the signatures self-documenting.
type Device = nativeint
type Shader = nativeint
type Buffer = nativeint
type TransferBuffer = nativeint
type CommandBuffer = nativeint
type CopyPass = nativeint
type Pipeline = nativeint
type Texture = nativeint
type Sampler = nativeint
type RenderPass = nativeint

// Maximum joint count for the GPU skinning bone palette. Mirrored as BONES_MAX
// in shaders/mesh.vert; a model exceeding this fails at load.
let BonesMax = 205

// Maximum morph count for the vertex-stage morph weights. Mirrored as MORPHS_MAX in
// shaders/mesh.vert; it is the length of the pushed weights array and the loop's ceiling,
// and an asset exceeding it fails at load (spec 037, extended by spec 107).
let MorphsMax = 128

// Physical weight lanes (128 floats = 512 bytes) plus the four-word uvec4 metadata
// (count, activity, entry base B in words, zero), pushed as 528 bytes (spec 107).
let MorphPayloadBytes = 528

// The scene is rendered at this many samples per pixel (spec 042): the multisampled colour and depth
// targets and every scene-pass pipeline share it. The editor overlay draws in its own pass over the
// resolved image and is not multisampled. Fixed — there is no authoring surface (FR-010).
let SampleCount = SDL.GPUSampleCount.SampleCount4

// ── static instance layout (spec 123) ──
// One instance record: four model rows (64 bytes), three normal-matrix rows (48), then three
// optional vec4 vectors at 112/128/144 (window local min + enabled flag, local max, local inside).
[<Literal>]
let InstancePitch = 160

[<Literal>]
let InstanceModelOffset = 0

[<Literal>]
let InstanceNormalOffset = 64

[<Literal>]
let InstanceVectorOffset = 112

[<Literal>]
let InstanceVectorStride = 16

[<Literal>]
let InstanceVectorCount = 3

/// The optional per-instance vector layout a static pipeline declares in its vertex attributes.
[<Struct>]
type InstanceLayout =
    { ExtraVectors : int }

let private plainInstanceLayout : InstanceLayout = { ExtraVectors = 0 }
let private windowInstanceLayout : InstanceLayout = { ExtraVectors = int InstanceVectorCount }
let private textureInstanceLayout : InstanceLayout = { ExtraVectors = 1 }

// Map a resident texture format to the SDL_gpu format used for the GPU texture.
let sdlTextureFormat (format: TextureFormat) : SDL.GPUTextureFormat =
    match format with
    | Bc7Srgb -> SDL.GPUTextureFormat.BC7RGBAUnormSRGB
    | Bc7Linear -> SDL.GPUTextureFormat.BC7RGBAUnorm
    | Bc5Linear -> SDL.GPUTextureFormat.BC5RGUnorm
    | Rgba8Srgb -> SDL.GPUTextureFormat.R8G8B8A8UnormSRGB
    | Rgba8Linear -> SDL.GPUTextureFormat.R8G8B8A8Unorm

// ── texture capability gate (spec 110 FR-004) ──

[<Struct>]
type TextureCapability =
    { DeviceName : string
      SupportsBc7 : bool
      SupportsBc5 : bool }

/// Parse the validation-only `FFS_SIMULATE_GPU_CAPS` value (`both`, `bc7`, `bc5`, `none`).
let parseSimulatedCaps (value: string) : (bool * bool) option =
    match value.Trim().ToLowerInvariant() with
    | "both" -> Some (true, true)
    | "bc7" -> Some (true, false)
    | "bc5" -> Some (false, true)
    | "none" -> Some (false, false)
    | _ -> None

/// Pure capability decision: None iff both formats are supported; otherwise one message naming
/// the device, both requirements and every missing format (in BC7, BC5 order).
let capabilityFailure (capability: TextureCapability) : string option =
    let missing =
        [ if not capability.SupportsBc7 then "BC7"
          if not capability.SupportsBc5 then "BC5" ]
    if List.isEmpty missing then None
    else
        Some (sprintf "texture compression requires hardware sampling support for BC7 and BC5 on the selected GPU device '%s'; missing: %s"
                capability.DeviceName (String.concat ", " missing))

let private gpuDeviceName (device: Device) : string =
    let name = SDL.GetStringProperty(SDL.GetGPUDeviceProperties device, "SDL.gpu.device.name", "unknown device")
    if String.IsNullOrWhiteSpace name then "unknown device" else name

/// Actual selected GPU device and driver description for benchmark reports.
let deviceDescription (device: Device) : string =
    let properties = SDL.GetGPUDeviceProperties device
    let read key fallback =
        let value = SDL.GetStringProperty(properties, key, fallback)
        if String.IsNullOrWhiteSpace value then fallback.Trim() else value.Trim()
    let name = read "SDL.gpu.device.name" "unknown device"
    let driver = read "SDL.gpu.device.driver_name" ""
    let version = read "SDL.gpu.device.driver_version" ""
    let driverInfo = read "SDL.gpu.device.driver_info" ""
    let joined =
        match driver, version with
        | "", "" -> driverInfo
        | d, "" -> d
        | "", v -> v
        | d, v -> sprintf "%s %s" d v
    let os = System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()
    if joined = "" then sprintf "%s / %s" os name
    else sprintf "%s / %s driver %s" os name joined

/// Query the selected device for BC7 (linear + sRGB) and BC5 2D sampler support. The validation-only
/// `FFS_SIMULATE_GPU_CAPS` override replaces only the two support booleans; it never enables a
/// fallback or compatibility mode.
let probeTextureCapability (device: Device) : TextureCapability =
    let supports (format: SDL.GPUTextureFormat) : bool =
        SDL.GPUTextureSupportsFormat(device, format, SDL.GPUTextureType.TextureType2D, SDL.GPUTextureUsageFlags.Sampler)
    let supportsBc7 = supports SDL.GPUTextureFormat.BC7RGBAUnorm && supports SDL.GPUTextureFormat.BC7RGBAUnormSRGB
    let supportsBc5 = supports SDL.GPUTextureFormat.BC5RGUnorm
    let simulated =
        match Environment.GetEnvironmentVariable "FFS_SIMULATE_GPU_CAPS" with
        | null | "" -> None
        | value -> parseSimulatedCaps value
    match simulated with
    | Some (bc7, bc5) ->
        { DeviceName = gpuDeviceName device; SupportsBc7 = bc7; SupportsBc5 = bc5 }
    | None ->
        { DeviceName = gpuDeviceName device; SupportsBc7 = supportsBc7; SupportsBc5 = supportsBc5 }

// ── shaders + buffers ──

let loadShader (device: Device) (stage: SDL.GPUShaderStage) (path: string) (uniformBuffers: uint32) (storageBuffers: uint32) (samplers: uint32) : Shader =
    let code = File.ReadAllBytes(path)
    let mutable info = SDL.GPUShaderCreateInfo()
    info.Format <- SDL.GPUShaderFormat.SPIRV
    info.Stage <- stage
    info.NumSamplers <- samplers
    info.NumStorageTextures <- 0u
    info.NumStorageBuffers <- storageBuffers
    info.NumUniformBuffers <- uniformBuffers
    info.Props <- 0u
    SDL.CreateGPUShader(device, &info, ReadOnlySpan<byte>(code), "main")

// ── upload instrumentation (spec 052 FR-008/FR-010; spec 105) ──
//
// The asset loader creates one `UploadStats` per load and passes it through the GPU creation calls,
// so the per-load log can report where the time goes: `CreateNs`/`Creates` (GPU buffer creation),
// `StageNs`/`StageBuffers` (staging create + map/unmap), `MemcpyNs`/`Copies` (host copies into
// staging), and `SubmitNs`/`Submissions` (command-buffer acquire, copy pass, submit). `None` means
// the call is not measured (creations outside an asset load); not thread-safe, as a load is
// synchronous on the render thread.
type UploadStats =
    { mutable CreateNs : int64
      mutable Creates : int
      mutable StageNs : int64
      mutable StageBuffers : int
      mutable MemcpyNs : int64
      mutable Copies : int
      mutable SubmitNs : int64
      mutable Submissions : int }

let createUploadStats () : UploadStats =
    { CreateNs = 0L; Creates = 0; StageNs = 0L; StageBuffers = 0; MemcpyNs = 0L; Copies = 0; SubmitNs = 0L; Submissions = 0 }

let private tstamp () : int64 = Stopwatch.GetTimestamp()

let createBuffer (device: Device) (usage: SDL.GPUBufferUsageFlags) (byteSize: uint32) (stats: UploadStats option) : Buffer =
    let mutable info = SDL.GPUBufferCreateInfo()
    info.Usage <- usage
    info.Size <- byteSize
    info.Props <- 0u
    let buffer =
        match stats with
        | Some stats ->
            let t0 = tstamp ()
            let created = SDL.CreateGPUBuffer(device, &info)
            stats.CreateNs <- stats.CreateNs + (tstamp () - t0)
            stats.Creates <- stats.Creates + 1
            created
        | None -> SDL.CreateGPUBuffer(device, &info)
    if device <> IntPtr.Zero && buffer = IntPtr.Zero then failwithf "gpu: failed to create buffer (%A, %d bytes)" usage byteSize
    buffer

// Release a GPU buffer, if one was created.
let releaseBuffer (device: Device) (buffer: Buffer) : unit =
    if buffer <> IntPtr.Zero then SDL.ReleaseGPUBuffer(device, buffer)

let createTransferBuffer (device: Device) (byteSize: uint32) : TransferBuffer =
    let mutable info = SDL.GPUTransferBufferCreateInfo()
    info.Usage <- SDL.GPUTransferBufferUsage.Upload
    info.Size <- byteSize
    info.Props <- 0u
    SDL.CreateGPUTransferBuffer(device, &info)

// ── batched uploads (spec 052) ──

// The maximum staging bound. Copies are packed into a staging buffer and flushed (submitted) when
// it fills, so peak staging memory is bounded and submissions scale with flushes, not resources
// (FR-001/FR-004). The first buffer is sized to the workload (up to `InitialStaging`) so a small
// asset does not allocate the maximum; once an asset has flushed, later buffers use this.
[<Literal>]
let StagingCapacity = 256 * 1024 * 1024

// The first staging buffer's size: a small asset stays small (SC-005); a large asset grows to
// `StagingCapacity` after its first flush.
[<Literal>]
let InitialStaging = 4 * 1024 * 1024

// The current staging transfer buffer: mapped once and filled with packed copies until full.
type Staging =
    { Transfer : TransferBuffer
      Capacity : int
      mutable Filled : int
      mutable Mapped : nativeint }

// One recorded copy: its byte offset in the current staging, and its destination.
type Copy =
    | BufferCopy of SrcOffset : int * Dest : Buffer * DestOffset : uint32 * Size : uint32
    | TextureCopy of SrcOffset : int * Tex : Texture * W : uint32 * Y : uint32 * H : uint32 * Layer : uint32
    | TextureRegionCopy of SrcOffset : int * Tex : Texture * X : uint32 * Y : uint32 * W : uint32 * H : uint32
    | TextureLevelCopy of SrcOffset : int * Tex : Texture * MipLevel : uint32 * W : uint32 * H : uint32 * Layer : uint32

// One asset's uploads. Recording packs copies into the current staging buffer and flushes it (one
// submit) when it fills; the final flush also generates mips. Peak staging is one buffer, not the
// asset's size (research D2, amended).
type UploadBatch =
    { Device : Device
      mutable Staging : Staging option
      Copies : ResizeArray<Copy>
      MipTextures : ResizeArray<Texture>
      mutable StagingAllocs : int
      Stats : UploadStats option }

let beginUpload (device: Device) (stats: UploadStats option) : UploadBatch =
    { Device = device
      Staging = None
      Copies = ResizeArray()
      MipTextures = ResizeArray()
      StagingAllocs = 0
      Stats = stats }

// Copy offsets must be aligned to the format's texel size (4 bytes for RGBA8); pad each reservation.
let private alignUp (n: int) : int = (n + 3) &&& ~~~3

// Release the current staging buffer, if any. Clears `Staging` first so a throwing release cannot
// leave it to be released twice.
let private releaseStaging (batch: UploadBatch) : unit =
    match batch.Staging with
    | None -> ()
    | Some staging ->
        batch.Staging <- None
        let t0 = match batch.Stats with Some _ -> tstamp () | None -> 0L
        if staging.Mapped <> IntPtr.Zero then
            SDL.UnmapGPUTransferBuffer(batch.Device, staging.Transfer)
        SDL.ReleaseGPUTransferBuffer(batch.Device, staging.Transfer)
        match batch.Stats with
        | Some stats -> stats.StageNs <- stats.StageNs + (tstamp () - t0)
        | None -> ()

// Submit the copies recorded so far — and, on the final flush, generate mips — then release the
// staging so the next recording starts fresh. A failure cancels the command buffer.
let private submit (batch: UploadBatch) (final: bool) : unit =
    let hasCopies = batch.Copies.Count > 0
    let hasMips = final && batch.MipTextures.Count > 0
    if hasCopies || hasMips then
        match batch.Staging with
        | Some staging when staging.Mapped <> IntPtr.Zero ->
            SDL.UnmapGPUTransferBuffer(batch.Device, staging.Transfer)
            staging.Mapped <- IntPtr.Zero
        | _ -> ()
        let t0 = tstamp ()
        let cmd = SDL.AcquireGPUCommandBuffer(batch.Device)
        if cmd = IntPtr.Zero then failwith "gpu: failed to acquire upload command buffer"
        let mutable submitted = false
        try
            if hasCopies then
                let transfer =
                    match batch.Staging with
                    | Some staging -> staging.Transfer
                    | None -> failwith "gpu: a batch has copies but no staging buffer"
                let copyPass = SDL.BeginGPUCopyPass(cmd)
                if copyPass = IntPtr.Zero then failwith "gpu: failed to begin upload copy pass"
                for copy in batch.Copies do
                    match copy with
                    | BufferCopy (srcOffset, dst, destOffset, size) ->
                        let mutable loc = SDL.GPUTransferBufferLocation()
                        loc.TransferBuffer <- transfer
                        loc.Offset <- uint32 srcOffset
                        let mutable region = SDL.GPUBufferRegion()
                        region.Buffer <- dst
                        region.Offset <- destOffset
                        region.Size <- size
                        SDL.UploadToGPUBuffer(copyPass, &loc, &region, false)
                    | TextureCopy (srcOffset, tex, w, y, h, layer) ->
                        let mutable transferInfo = SDL.GPUTextureTransferInfo()
                        transferInfo.TransferBuffer <- transfer
                        transferInfo.Offset <- uint32 srcOffset
                        // Read the band as `h` rows of `w` pixels with no padding from `srcOffset`
                        // (explicit rather than relying on the 0-default to the region size).
                        transferInfo.PixelsPerRow <- w
                        transferInfo.RowsPerLayer <- h
                        let mutable region = SDL.GPUTextureRegion()
                        region.Texture <- tex
                        region.MipLevel <- 0u
                        region.Layer <- layer
                        region.X <- 0u
                        region.Y <- y
                        region.Z <- 0u
                        region.W <- w
                        region.H <- h
                        region.D <- 1u
                        SDL.UploadToGPUTexture(copyPass, &transferInfo, &region, false)
                    | TextureRegionCopy (srcOffset, tex, x, y, w, h) ->
                        let mutable transferInfo = SDL.GPUTextureTransferInfo()
                        transferInfo.TransferBuffer <- transfer
                        transferInfo.Offset <- uint32 srcOffset
                        transferInfo.PixelsPerRow <- w
                        transferInfo.RowsPerLayer <- h
                        let mutable region = SDL.GPUTextureRegion()
                        region.Texture <- tex
                        region.MipLevel <- 0u
                        region.Layer <- 0u
                        region.X <- x
                        region.Y <- y
                        region.Z <- 0u
                        region.W <- w
                        region.H <- h
                        region.D <- 1u
                        SDL.UploadToGPUTexture(copyPass, &transferInfo, &region, false)
                    | TextureLevelCopy (srcOffset, tex, mipLevel, w, h, layer) ->
                        // A whole compressed level, tightly packed: PixelsPerRow/RowsPerLayer stay 0,
                        // so SDL derives the pitch from the region's logical dimensions (SDL_gpu.h).
                        let mutable transferInfo = SDL.GPUTextureTransferInfo()
                        transferInfo.TransferBuffer <- transfer
                        transferInfo.Offset <- uint32 srcOffset
                        let mutable region = SDL.GPUTextureRegion()
                        region.Texture <- tex
                        region.MipLevel <- mipLevel
                        region.Layer <- layer
                        region.X <- 0u
                        region.Y <- 0u
                        region.Z <- 0u
                        region.W <- w
                        region.H <- h
                        region.D <- 1u
                        SDL.UploadToGPUTexture(copyPass, &transferInfo, &region, false)
                SDL.EndGPUCopyPass(copyPass)
            if hasMips then
                for tex in batch.MipTextures do SDL.GenerateMipmapsForGPUTexture(cmd, tex)
            submitted <- true
            if not (SDL.SubmitGPUCommandBuffer cmd) then failwith "gpu: failed to submit upload command buffer"
            match batch.Stats with
            | Some stats ->
                stats.SubmitNs <- stats.SubmitNs + (tstamp () - t0)
                stats.Submissions <- stats.Submissions + 1
            | None -> ()
        with _ ->
            if not submitted then SDL.CancelGPUCommandBuffer(cmd) |> ignore
            reraise ()
    releaseStaging batch
    batch.Copies.Clear()
    if hasMips then batch.MipTextures.Clear()

// Reserve `size` bytes in the current staging buffer, flushing and starting a new one when it does
// not fit. Returns the byte offset. Callers pre-split at `StagingCapacity`, so `need ≤ capacity`
// except for a single texture row larger than the capacity — not reachable with real assets, whose
// row width SDL would reject long before — which is given a buffer of its own (defensive).
let private reserve (batch: UploadBatch) (size: int) : int =
    let need = alignUp size
    let fits =
        match batch.Staging with
        | Some staging -> staging.Filled + need <= staging.Capacity
        | None -> false
    if not fits then
        submit batch false
        // The first buffer is sized to the workload (up to `InitialStaging`) so a small asset stays
        // small; after a flush the asset is known to be large, so later buffers use `StagingCapacity`.
        // A single copy larger than the capacity (a pathological texture row) gets its own buffer.
        let capacity =
            if need > StagingCapacity then need
            elif batch.StagingAllocs = 0 then max need InitialStaging
            else StagingCapacity
        let t0 = match batch.Stats with Some _ -> tstamp () | None -> 0L
        let transfer = createTransferBuffer batch.Device (uint32 capacity)
        if transfer = IntPtr.Zero then failwithf "gpu: failed to create staging transfer buffer (%d bytes)" capacity
        let mapped = SDL.MapGPUTransferBuffer(batch.Device, transfer, false)
        if mapped = IntPtr.Zero then
            SDL.ReleaseGPUTransferBuffer(batch.Device, transfer)
            failwithf "gpu: failed to map staging transfer buffer (%d bytes)" capacity
        match batch.Stats with
        | Some stats ->
            stats.StageNs <- stats.StageNs + (tstamp () - t0)
            stats.StageBuffers <- stats.StageBuffers + 1
        | None -> ()
        batch.StagingAllocs <- batch.StagingAllocs + 1
        batch.Staging <- Some { Transfer = transfer; Capacity = capacity; Filled = 0; Mapped = mapped }
    let staging = batch.Staging.Value
    let offset = staging.Filled
    staging.Filled <- staging.Filled + need
    offset

// Copy `size` bytes from `data.[dataOffset..]` into the staging at `offset`.
let private write (batch: UploadBatch) (offset: int) (data: byte array) (dataOffset: int) (size: int) : unit =
    let t0 = match batch.Stats with Some _ -> tstamp () | None -> 0L
    Marshal.Copy(data, dataOffset, IntPtr.Add(batch.Staging.Value.Mapped, offset), size)
    match batch.Stats with
    | Some stats ->
        stats.MemcpyNs <- stats.MemcpyNs + (tstamp () - t0)
        stats.Copies <- stats.Copies + 1
    | None -> ()

// Record a buffer upload, splitting data larger than the staging bound into copies.
let recordBuffer (batch: UploadBatch) (dst: Buffer) (data: byte array) : unit =
    let mutable offset = 0
    while offset < data.Length do
        let size = min StagingCapacity (data.Length - offset)
        let srcOffset = reserve batch size
        write batch srcOffset data offset size
        batch.Copies.Add(BufferCopy(srcOffset, dst, uint32 offset, uint32 size))
        offset <- offset + size

// Record a texture level-0 upload, splitting data larger than the staging bound into whole-row
// bands. `mipLevels > 1` schedules mip generation at the final flush.
let recordTexture (batch: UploadBatch) (tex: Texture) (data: byte array) (width: uint32) (height: uint32) (mipLevels: uint32) : unit =
    let rowBytes = int width * 4
    let rowsPerChunk = max 1 (StagingCapacity / max 1 rowBytes)
    let mutable y = 0u
    while y < height do
        let rows = min (uint32 rowsPerChunk) (height - y)
        let start = int y * rowBytes
        let length = int rows * rowBytes
        let srcOffset = reserve batch length
        write batch srcOffset data start length
        batch.Copies.Add(TextureCopy(srcOffset, tex, width, y, rows, 0u))
        y <- y + rows
    if mipLevels > 1u then batch.MipTextures.Add tex

// Record one compressed mip level as a single tightly packed copy. The level's block bytes are
// already the exact storage size for `ceil(width/4)*ceil(height/4)` blocks.
let recordCompressedLevel (batch: UploadBatch) (tex: Texture) (mipLevel: int) (width: uint32) (height: uint32) (data: byte array) : unit =
    let srcOffset = reserve batch data.Length
    write batch srcOffset data 0 data.Length
    batch.Copies.Add(TextureLevelCopy(srcOffset, tex, uint32 mipLevel, width, height, 0u))

// Record one rectangular RGBA8 update of a 2D texture from a full-width source map.
// Copies packed rows of the requested sub-rectangle into staging and uploads it at (x, y).
let recordTextureUpdate (batch: UploadBatch) (tex: Texture) (data: byte array) (mapWidth: uint32) (x: uint32) (y: uint32) (width: uint32) (height: uint32) : unit =
    let rowBytes = int width * 4
    let sourceRowBytes = int mapWidth * 4
    let rowsPerChunk = max 1 (StagingCapacity / max 1 rowBytes)
    let mutable band = 0u
    while band < height do
        let rows = min (uint32 rowsPerChunk) (height - band)
        let length = int rows * rowBytes
        let srcOffset = reserve batch length
        let mutable mapped = IntPtr.Add(batch.Staging.Value.Mapped, srcOffset)
        for row in 0 .. int rows - 1 do
            let sourceOffset = int (y + band + uint32 row) * sourceRowBytes + int x * 4
            Marshal.Copy(data, sourceOffset, mapped, rowBytes)
            mapped <- IntPtr.Add(mapped, rowBytes)
        batch.Copies.Add(TextureRegionCopy(srcOffset, tex, x, y + band, width, rows))
        band <- band + rows

// Record one uncompressed level-0 slice of a 2D array texture, splitting into row bands.
let recordTextureSlice (batch: UploadBatch) (tex: Texture) (layer: uint32) (data: byte array) (width: uint32) (height: uint32) (mipLevels: uint32) : unit =
    let rowBytes = int width * 4
    let rowsPerChunk = max 1 (StagingCapacity / max 1 rowBytes)
    let mutable y = 0u
    while y < height do
        let rows = min (uint32 rowsPerChunk) (height - y)
        let start = int y * rowBytes
        let length = int rows * rowBytes
        let srcOffset = reserve batch length
        write batch srcOffset data start length
        batch.Copies.Add(TextureCopy(srcOffset, tex, width, y, rows, layer))
        y <- y + rows
    if mipLevels > 1u then
        if not (batch.MipTextures.Contains tex) then batch.MipTextures.Add tex

// Record one compressed mip level of one array slice.
let recordCompressedLevelSlice (batch: UploadBatch) (tex: Texture) (mipLevel: int) (layer: uint32) (width: uint32) (height: uint32) (data: byte array) : unit =
    let srcOffset = reserve batch data.Length
    write batch srcOffset data 0 data.Length
    batch.Copies.Add(TextureLevelCopy(srcOffset, tex, uint32 mipLevel, width, height, layer))

// Finish the batch: flush the remaining copies and generate mips, in one submit.
let finishUpload (batch: UploadBatch) : unit =
    submit batch true

// Abandon a batch: release the staging and drop the records. No GPU work is submitted.
let abortUpload (batch: UploadBatch) : unit =
    releaseStaging batch
    batch.Copies.Clear()
    batch.MipTextures.Clear()

// One-time buffer upload (static data like an index buffer): its own transfer buffer, sized to the
// data (not to `StagingCapacity`), submitted once. A failure cancels the command buffer. Its cost is
// attributed to the caller-supplied stats (`None` outside a measured load; this path is not part of
// the measured per-asset cursor line).
let private uploadBufferOnceCore (device: Device) (dst: Buffer) (data: byte array) (dataOffset: int) (length: int) (stats: UploadStats option) : unit =
    if length <= 0 then () else
    if dst = IntPtr.Zero then failwith "gpu: cannot upload into an empty buffer" else
    let measure () = match stats with Some _ -> tstamp () | None -> 0L
    let t0 = measure ()
    let transfer = createTransferBuffer device (uint32 length)
    if transfer = IntPtr.Zero then failwithf "gpu: failed to create upload transfer buffer (%d bytes)" length
    try
        let mapped = SDL.MapGPUTransferBuffer(device, transfer, false)
        if mapped = IntPtr.Zero then failwithf "gpu: failed to map upload transfer buffer (%d bytes)" length
        match stats with
        | Some stats ->
            stats.StageNs <- stats.StageNs + (tstamp () - t0)
            stats.StageBuffers <- stats.StageBuffers + 1
        | None -> ()
        try
            let t1 = measure ()
            Marshal.Copy(data, dataOffset, mapped, length)
            match stats with
            | Some stats ->
                stats.MemcpyNs <- stats.MemcpyNs + (tstamp () - t1)
                stats.Copies <- stats.Copies + 1
            | None -> ()
        finally
            SDL.UnmapGPUTransferBuffer(device, transfer)
        let cmd = SDL.AcquireGPUCommandBuffer(device)
        if cmd = IntPtr.Zero then failwith "gpu: failed to acquire upload command buffer"
        let t2 = measure ()
        let mutable submitted = false
        try
            let copyPass = SDL.BeginGPUCopyPass(cmd)
            if copyPass = IntPtr.Zero then failwith "gpu: failed to begin upload copy pass"
            let mutable loc = SDL.GPUTransferBufferLocation()
            loc.TransferBuffer <- transfer
            loc.Offset <- 0u
            let mutable region = SDL.GPUBufferRegion()
            region.Buffer <- dst
            region.Offset <- 0u
            region.Size <- uint32 length
            SDL.UploadToGPUBuffer(copyPass, &loc, &region, false)
            SDL.EndGPUCopyPass(copyPass)
            submitted <- true
            if not (SDL.SubmitGPUCommandBuffer cmd) then failwith "gpu: failed to submit upload command buffer"
            match stats with
            | Some stats ->
                stats.SubmitNs <- stats.SubmitNs + (tstamp () - t2)
                stats.Submissions <- stats.Submissions + 1
            | None -> ()
        with _ ->
            if not submitted then SDL.CancelGPUCommandBuffer(cmd) |> ignore
            reraise ()
    finally
        let t3 = measure ()
        SDL.ReleaseGPUTransferBuffer(device, transfer)
        match stats with
        | Some stats -> stats.StageNs <- stats.StageNs + (tstamp () - t3)
        | None -> ()

let uploadBufferOnce (device: Device) (dst: Buffer) (data: byte array) (stats: UploadStats option) : unit =
    do uploadBufferOnceCore device dst data 0 data.Length stats

// Create a static GraphicsStorageRead buffer and upload `data` into it once — the shape a
// shader reads from a storage buffer (the bone palette, the morph offsets).
let createStorageBuffer (device: Device) (data: byte array) (stats: UploadStats option) : Buffer =
    let buffer = createBuffer device SDL.GPUBufferUsageFlags.GraphicsStorageRead (uint32 data.Length) stats
    try
        do uploadBufferOnce device buffer data stats
        buffer
    with _ ->
        releaseBuffer device buffer
        reraise ()

// Upload a byte range of `data` directly (used for the embedded morph geometry slice).
let createStorageBufferSlice (device: Device) (data: byte array) (offset: int) (length: int) (stats: UploadStats option) : Buffer =
    let buffer = createBuffer device SDL.GPUBufferUsageFlags.GraphicsStorageRead (uint32 length) stats
    try
        do uploadBufferOnceCore device buffer data offset length stats
        buffer
    with _ ->
        releaseBuffer device buffer
        reraise ()

// ── uniform helpers (shared by Mesh + ActorRender) ──

// Write a System.Numerics Matrix4x4's raw floats (M11..M44) at `offset`. The
// raw row-major storage is already the column-major GLSL layout (see DebugDraw).
let writeMatrix (bytes: byte array) (offset: int) (m: Matrix4x4) : unit =
    let s = MemoryMarshal.Cast<byte, float32>(bytes.AsSpan(offset, 64))
    s.[0] <- m.M11; s.[1] <- m.M12; s.[2] <- m.M13; s.[3] <- m.M14
    s.[4] <- m.M21; s.[5] <- m.M22; s.[6] <- m.M23; s.[7] <- m.M24
    s.[8] <- m.M31; s.[9] <- m.M32; s.[10] <- m.M33; s.[11] <- m.M34
    s.[12] <- m.M41; s.[13] <- m.M42; s.[14] <- m.M43; s.[15] <- m.M44

let writeVector4 (bytes: byte array) (offset: int) (v: Vector4) : unit =
    let s = MemoryMarshal.Cast<byte, float32>(bytes.AsSpan(offset, 16))
    s.[0] <- v.X; s.[1] <- v.Y; s.[2] <- v.Z; s.[3] <- v.W

// Inverse-transpose of the model's upper 3x3 (the normal matrix), returned as a
// mat4 so the shader can read `mat3(normalMatrix)`. Falls back to identity when
// the upper 3x3 is singular (degenerate scale).
let normalMatrix (model: Matrix4x4) : Matrix4x4 =
    let m3 =
        Matrix4x4(
            model.M11, model.M12, model.M13, 0.0f,
            model.M21, model.M22, model.M23, 0.0f,
            model.M31, model.M32, model.M33, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f)
    let mutable inv = Matrix4x4.Identity
    if Matrix4x4.Invert(m3, &inv) then Matrix4x4.Transpose(inv) else Matrix4x4.Identity

// ── graphics pipelines ──

/// Create a graphics pipeline from prepared state. The descriptor arrays are pinned only for the
/// native call (which stores their pointers in the vertex-input/target structs), then released;
/// the shaders remain the caller's to release. `ValueNone` selects a depth-less pipeline.
let createGraphicsPipeline
    (device: Device)
    (vertexShader: Shader)
    (fragmentShader: Shader)
    (primitiveType: SDL.GPUPrimitiveType)
    (vertexBufferDescriptions: SDL.GPUVertexBufferDescription array)
    (attributes: SDL.GPUVertexAttribute array)
    (colorTargets: SDL.GPUColorTargetDescription array)
    (raster: SDL.GPURasterizerState)
    (multisample: SDL.GPUMultisampleState)
    (depthStencil: SDL.GPUDepthStencilState voption)
    (depthFormat: SDL.GPUTextureFormat) : Pipeline =
    let mutable info = SDL.GPUGraphicsPipelineCreateInfo()
    info.VertexShader <- vertexShader
    info.FragmentShader <- fragmentShader
    info.PrimitiveType <- primitiveType
    info.RasterizerState <- raster
    info.MultisampleState <- multisample
    match depthStencil with
    | ValueSome depth -> info.DepthStencilState <- depth
    | ValueNone -> ()

    let vbufHandle = GCHandle.Alloc(vertexBufferDescriptions, GCHandleType.Pinned)
    let attrHandle = GCHandle.Alloc(attributes, GCHandleType.Pinned)
    let colorHandle = GCHandle.Alloc(colorTargets, GCHandleType.Pinned)
    try
        let mutable vertexInput = SDL.GPUVertexInputState()
        vertexInput.VertexBufferDescriptions <- vbufHandle.AddrOfPinnedObject()
        vertexInput.NumVertexBuffers <- uint32 vertexBufferDescriptions.Length
        vertexInput.VertexAttributes <- attrHandle.AddrOfPinnedObject()
        vertexInput.NumVertexAttributes <- uint32 attributes.Length
        info.VertexInputState <- vertexInput

        let mutable targetInfo = SDL.GPUGraphicsPipelineTargetInfo()
        targetInfo.ColorTargetDescriptions <- colorHandle.AddrOfPinnedObject()
        targetInfo.NumColorTargets <- uint32 colorTargets.Length
        targetInfo.DepthStencilFormat <- depthFormat
        targetInfo.HasDepthStencilTarget <- match depthStencil with ValueSome _ -> true | ValueNone -> false
        info.TargetInfo <- targetInfo

        SDL.CreateGPUGraphicsPipeline(device, &info)
    finally
        vbufHandle.Free()
        attrHandle.Free()
        colorHandle.Free()

// ── actor pipelines (cel surface + outline, specs 040/041) ──

// Shared builder for the two actor pipelines: the same 6-attribute, 52-byte vertex layout and the
// `mesh.vert` stage (skinning + morphs + the outline extrusion), differing only in the fragment
// shader, the cull mode and whether depth bias is enabled. The vertex shader is the caller's:
// both actor pipelines are built from one compiled `mesh.vert`.
let private createActorPipeline (device: Device) (vertexShader: Shader) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) (fragmentPath: string) (fragmentUniformBuffers: uint32) (fragmentSamplers: uint32) (cullMode: SDL.GPUCullMode) (useDepthBias: bool) : Pipeline =
    let fragmentShader = loadShader device SDL.GPUShaderStage.Fragment fragmentPath fragmentUniformBuffers 0u fragmentSamplers

    let mutable vbufDesc = SDL.GPUVertexBufferDescription()
    vbufDesc.Slot <- 0u
    vbufDesc.Pitch <- 52u
    vbufDesc.InputRate <- SDL.GPUVertexInputRate.Vertex
    vbufDesc.InstanceStepRate <- 0u

    let mutable attr0 = SDL.GPUVertexAttribute()
    attr0.Location <- 0u
    attr0.BufferSlot <- 0u
    attr0.Format <- SDL.GPUVertexElementFormat.Float3
    attr0.Offset <- 0u

    let mutable attr1 = SDL.GPUVertexAttribute()
    attr1.Location <- 1u
    attr1.BufferSlot <- 0u
    attr1.Format <- SDL.GPUVertexElementFormat.Float3
    attr1.Offset <- 12u

    let mutable attr2 = SDL.GPUVertexAttribute()
    attr2.Location <- 2u
    attr2.BufferSlot <- 0u
    attr2.Format <- SDL.GPUVertexElementFormat.Float2
    attr2.Offset <- 24u

    let mutable attr3 = SDL.GPUVertexAttribute()
    attr3.Location <- 3u
    attr3.BufferSlot <- 0u
    attr3.Format <- SDL.GPUVertexElementFormat.Ubyte4
    attr3.Offset <- 32u

    let mutable attr4 = SDL.GPUVertexAttribute()
    attr4.Location <- 4u
    attr4.BufferSlot <- 0u
    attr4.Format <- SDL.GPUVertexElementFormat.Ubyte4Norm
    attr4.Offset <- 36u

    // The outline's smoothed extrusion normal (spec 041).
    let mutable attr5 = SDL.GPUVertexAttribute()
    attr5.Location <- 5u
    attr5.BufferSlot <- 0u
    attr5.Format <- SDL.GPUVertexElementFormat.Float3
    attr5.Offset <- 40u

    let vbufDescs = [| vbufDesc |]
    let attrs = [| attr0; attr1; attr2; attr3; attr4; attr5 |]

    let mutable raster = SDL.GPURasterizerState()
    raster.FillMode <- SDL.GPUFillMode.Fill
    raster.CullMode <- cullMode
    // The IQM actor mesh is clockwise-wound: its triangle cross-products oppose the vertex normals
    // (verified on Akane.iqm), so its outward faces are front-facing only under Clockwise. The cel
    // surface does not cull (CullMode.None), so this only steers the outline hull's front-face cull.
    raster.FrontFace <- SDL.GPUFrontFace.Clockwise
    // The outline hull biases its depth back so it cannot bleed through thin/concave geometry
    // (spec 041, FR-007). The cel surface leaves bias off.
    raster.EnableDepthBias <- useDepthBias
    if useDepthBias then
        raster.DepthBiasConstantFactor <- 1.0f
        raster.DepthBiasSlopeFactor <- 1.0f
        raster.DepthBiasClamp <- 0.0f

    let mutable ms = SDL.GPUMultisampleState()
    ms.SampleCount <- SampleCount
    ms.SampleMask <- 0u

    let mutable depth = SDL.GPUDepthStencilState()
    depth.EnableDepthTest <- true
    depth.EnableDepthWrite <- true
    depth.CompareOp <- SDL.GPUCompareOp.LessOrEqual

    let mutable colorTarget = SDL.GPUColorTargetDescription()
    colorTarget.Format <- swapchainFormat
    // BlendState stays default: opaque.

    let colorTargets = [| colorTarget |]

    let pipeline =
        createGraphicsPipeline device vertexShader fragmentShader SDL.GPUPrimitiveType.TriangleList vbufDescs attrs colorTargets raster ms (ValueSome depth) depthFormat

    do SDL.ReleaseGPUShader(device, fragmentShader)
    pipeline

// Build both actor pipelines from one compiled `mesh.vert`: the cel-shaded surface (double-sided,
[<Struct>]
type ActorPipelineSet =
    { Cel : Pipeline
      Outline : Pipeline }

// no depth bias) and the outline hull (front faces culled, depth-biased back).
let private createActorPipelines (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) : ActorPipelineSet =
    let vertexShader = loadShader device SDL.GPUShaderStage.Vertex "shaders/mesh.vert.spv" 3u 2u 0u
    let cel = createActorPipeline device vertexShader swapchainFormat depthFormat "shaders/cel.frag.spv" 1u 1u SDL.GPUCullMode.None false
    let outline = createActorPipeline device vertexShader swapchainFormat depthFormat "shaders/outline.frag.spv" 0u 1u SDL.GPUCullMode.Front true
    do SDL.ReleaseGPUShader(device, vertexShader)
    { Cel = cel; Outline = outline }

[<Struct>]
type CullPipelines =
    { DoubleSided : Pipeline
      SingleSided : Pipeline
      Mirrored : Pipeline }

[<Struct>]
type StaticPipelineSet =
    { PbrOpaque : CullPipelines
      PbrBlend : CullPipelines
      PbrWindow : CullPipelines
      CelOpaque : CullPipelines
      CelBlend : CullPipelines
      CelWindow : CullPipelines
      TexturePbrOpaque : CullPipelines
      TextureCelOpaque : CullPipelines
      LayeredPbrOpaque : CullPipelines
      LayeredCelOpaque : CullPipelines }

// Depth-tested triangle pipeline for static position/normal/uv geometry (no
// blend attributes, no bone storage buffer). Used by environments and props,
// which must not pay the skinning cost of the actor mesh pipeline. Window variants
// additionally declare the three optional vec4 instance vectors at locations 10-12.
let private createStaticPipelineWith (device: Device) (vertexShader: Shader) (fragmentShader: Shader) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) (blend: SDL.GPUColorTargetBlendState voption) (depthWrite: bool) (cullMode: SDL.GPUCullMode) (layout: InstanceLayout) : Pipeline =

    let mutable vbufDesc = SDL.GPUVertexBufferDescription()
    vbufDesc.Slot <- 0u
    vbufDesc.Pitch <- 32u
    vbufDesc.InputRate <- SDL.GPUVertexInputRate.Vertex
    vbufDesc.InstanceStepRate <- 0u

    // Instance stream (slot 1): one 160-byte record per instance — four model rows,
    // three normal-matrix rows, then three optional vec4 vectors.
    let mutable instanceDesc = SDL.GPUVertexBufferDescription()
    instanceDesc.Slot <- 1u
    instanceDesc.Pitch <- uint32 InstancePitch
    instanceDesc.InputRate <- SDL.GPUVertexInputRate.Instance
    instanceDesc.InstanceStepRate <- 0u

    let mutable attr0 = SDL.GPUVertexAttribute()
    attr0.Location <- 0u
    attr0.BufferSlot <- 0u
    attr0.Format <- SDL.GPUVertexElementFormat.Float3
    attr0.Offset <- 0u

    let mutable attr1 = SDL.GPUVertexAttribute()
    attr1.Location <- 1u
    attr1.BufferSlot <- 0u
    attr1.Format <- SDL.GPUVertexElementFormat.Float3
    attr1.Offset <- 12u

    let mutable attr2 = SDL.GPUVertexAttribute()
    attr2.Location <- 2u
    attr2.BufferSlot <- 0u
    attr2.Format <- SDL.GPUVertexElementFormat.Float2
    attr2.Offset <- 24u

    let instanceAttr (location: uint32) (offset: uint32) : SDL.GPUVertexAttribute =
        let mutable a = SDL.GPUVertexAttribute()
        a.Location <- location
        a.BufferSlot <- 1u
        a.Format <- SDL.GPUVertexElementFormat.Float4
        a.Offset <- offset
        a

    let vbufDescs = [| vbufDesc; instanceDesc |]
    let instanceAttrs =
        [| instanceAttr 3u (uint32 InstanceModelOffset)
           instanceAttr 4u (uint32 (InstanceModelOffset + 16))
           instanceAttr 5u (uint32 (InstanceModelOffset + 32))
           instanceAttr 6u (uint32 (InstanceModelOffset + 48))
           instanceAttr 7u (uint32 InstanceNormalOffset)
           instanceAttr 8u (uint32 (InstanceNormalOffset + 16))
           instanceAttr 9u (uint32 (InstanceNormalOffset + 32)) |]
    let extraAttrs =
        Array.init layout.ExtraVectors (fun i -> instanceAttr (uint32 (10 + i)) (uint32 (InstanceVectorOffset + i * InstanceVectorStride)))
    let attrs = Array.append (Array.append [| attr0; attr1; attr2 |] instanceAttrs) extraAttrs

    let mutable raster = SDL.GPURasterizerState()
    raster.FillMode <- SDL.GPUFillMode.Fill
    raster.CullMode <- cullMode
    raster.FrontFace <- SDL.GPUFrontFace.CounterClockwise

    let mutable ms = SDL.GPUMultisampleState()
    ms.SampleCount <- SampleCount
    ms.SampleMask <- 0u

    let mutable depth = SDL.GPUDepthStencilState()
    depth.EnableDepthTest <- true
    depth.EnableDepthWrite <- depthWrite
    depth.CompareOp <- SDL.GPUCompareOp.LessOrEqual

    let mutable colorTarget = SDL.GPUColorTargetDescription()
    colorTarget.Format <- swapchainFormat
    match blend with
    | ValueSome state -> colorTarget.BlendState <- state
    | ValueNone -> ()

    let colorTargets = [| colorTarget |]

    createGraphicsPipeline device vertexShader fragmentShader SDL.GPUPrimitiveType.TriangleList vbufDescs attrs colorTargets raster ms (ValueSome depth) depthFormat

let private createCullPipelines (device: Device) (vertexShader: Shader) (fragmentShader: Shader) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) (blend: SDL.GPUColorTargetBlendState voption) (depthWrite: bool) (layout: InstanceLayout) : CullPipelines =
    { DoubleSided = createStaticPipelineWith device vertexShader fragmentShader swapchainFormat depthFormat blend depthWrite SDL.GPUCullMode.None layout
      SingleSided = createStaticPipelineWith device vertexShader fragmentShader swapchainFormat depthFormat blend depthWrite SDL.GPUCullMode.Back layout
      Mirrored = createStaticPipelineWith device vertexShader fragmentShader swapchainFormat depthFormat blend depthWrite SDL.GPUCullMode.Front layout }

// Build the 18 static pipeline variants from shared shader stages: PBR/Cel ordinary have
// opaque/mask and blend passes; PBR/Cel window have the blend pass only; each pass has the
// three facing classes (no-cull, back-cull, mirrored front-cull).
let private createStaticPipelines (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) : StaticPipelineSet =
    let mutable shaders : Shader list = []
    let mutable created : Pipeline list = []
    let load (stage: SDL.GPUShaderStage) (path: string) (uniformBuffers: uint32) (samplers: uint32) : Shader =
        let shader = loadShader device stage path uniformBuffers 0u samplers
        shaders <- shader :: shaders
        if shader = IntPtr.Zero then failwithf "gpu: failed to load static shader '%s'" path
        shader
    let makeCull (vertexShader: Shader) (fragmentShader: Shader) (blend: SDL.GPUColorTargetBlendState voption) (depthWrite: bool) (layout: InstanceLayout) : CullPipelines =
        let set = createCullPipelines device vertexShader fragmentShader swapchainFormat depthFormat blend depthWrite layout
        created <- set.DoubleSided :: set.SingleSided :: set.Mirrored :: created
        if set.DoubleSided = IntPtr.Zero || set.SingleSided = IntPtr.Zero || set.Mirrored = IntPtr.Zero then
            failwith "gpu: failed to create a static pipeline"
        set
    try
        let staticVert = load SDL.GPUShaderStage.Vertex "shaders/static.vert.spv" 1u 0u
        let windowVert = load SDL.GPUShaderStage.Vertex "shaders/window.vert.spv" 1u 0u
        let textureVert = load SDL.GPUShaderStage.Vertex "shaders/texture.vert.spv" 1u 0u
        let pbrFrag = load SDL.GPUShaderStage.Fragment "shaders/static.frag.spv" 1u 4u
        let celFrag = load SDL.GPUShaderStage.Fragment "shaders/static-cel.frag.spv" 1u 1u
        let windowPbrFrag = load SDL.GPUShaderStage.Fragment "shaders/window.frag.spv" 1u 4u
        let windowCelFrag = load SDL.GPUShaderStage.Fragment "shaders/window-cel.frag.spv" 1u 1u
        let texturePbrFrag = load SDL.GPUShaderStage.Fragment "shaders/texture-pbr.frag.spv" 1u 5u
        let textureCelFrag = load SDL.GPUShaderStage.Fragment "shaders/texture-cel.frag.spv" 1u 3u
        let layeredVert = load SDL.GPUShaderStage.Vertex "shaders/layered.vert.spv" 1u 0u
        let layeredPbrFrag = load SDL.GPUShaderStage.Fragment "shaders/layered-pbr.frag.spv" 1u 11u
        let layeredCelFrag = load SDL.GPUShaderStage.Fragment "shaders/layered-cel.frag.spv" 1u 7u
        let mutable blend = SDL.GPUColorTargetBlendState()
        blend.EnableBlend <- true
        blend.SrcColorBlendFactor <- SDL.GPUBlendFactor.SrcAlpha
        blend.DstColorBlendFactor <- SDL.GPUBlendFactor.OneMinusSrcAlpha
        blend.ColorBlendOp <- SDL.GPUBlendOp.Add
        blend.SrcAlphaBlendFactor <- SDL.GPUBlendFactor.SrcAlpha
        blend.DstAlphaBlendFactor <- SDL.GPUBlendFactor.OneMinusSrcAlpha
        blend.AlphaBlendOp <- SDL.GPUBlendOp.Add
        let result =
            { PbrOpaque = makeCull staticVert pbrFrag ValueNone true plainInstanceLayout
              PbrBlend = makeCull staticVert pbrFrag (ValueSome blend) false plainInstanceLayout
              PbrWindow = makeCull windowVert windowPbrFrag (ValueSome blend) false windowInstanceLayout
              CelOpaque = makeCull staticVert celFrag ValueNone true plainInstanceLayout
              CelBlend = makeCull staticVert celFrag (ValueSome blend) false plainInstanceLayout
              CelWindow = makeCull windowVert windowCelFrag (ValueSome blend) false windowInstanceLayout
              TexturePbrOpaque = makeCull textureVert texturePbrFrag ValueNone true textureInstanceLayout
              TextureCelOpaque = makeCull textureVert textureCelFrag ValueNone true textureInstanceLayout
              LayeredPbrOpaque = makeCull layeredVert layeredPbrFrag ValueNone true textureInstanceLayout
              LayeredCelOpaque = makeCull layeredVert layeredCelFrag ValueNone true textureInstanceLayout }
        for shader in shaders do
            if shader <> IntPtr.Zero then do SDL.ReleaseGPUShader(device, shader)
        result
    with ex ->
        for pipeline in created do
            if pipeline <> IntPtr.Zero then do SDL.ReleaseGPUGraphicsPipeline(device, pipeline)
        for shader in shaders do
            if shader <> IntPtr.Zero then do SDL.ReleaseGPUShader(device, shader)
        reraise ()

// ── the skydome pipeline (spec 092) ──

// A position-only, unlit pipeline for the zone's sky: one vertex + one fragment uniform buffer, optional
// fragment samplers (the panoramic stage samples one image), no culling, and depth test/write disabled
// so the dome is drawn behind the scene without occluding or being occluded by geometry. The
// depth-stencil target format is still declared because the scene pass carries a depth target; the
// tests/write flags are what make it inert.
let private createSkyPipeline (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) (fragmentPath: string) (fragmentSamplers: uint32) : Pipeline =
    let vertexShader = loadShader device SDL.GPUShaderStage.Vertex "shaders/skydome.vert.spv" 1u 0u 0u
    let fragmentShader = loadShader device SDL.GPUShaderStage.Fragment fragmentPath 1u 0u fragmentSamplers

    let mutable vbufDesc = SDL.GPUVertexBufferDescription()
    vbufDesc.Slot <- 0u
    vbufDesc.Pitch <- 12u
    vbufDesc.InputRate <- SDL.GPUVertexInputRate.Vertex
    vbufDesc.InstanceStepRate <- 0u

    let mutable attr0 = SDL.GPUVertexAttribute()
    attr0.Location <- 0u
    attr0.BufferSlot <- 0u
    attr0.Format <- SDL.GPUVertexElementFormat.Float3
    attr0.Offset <- 0u

    let mutable raster = SDL.GPURasterizerState()
    raster.FillMode <- SDL.GPUFillMode.Fill
    raster.CullMode <- SDL.GPUCullMode.None
    raster.FrontFace <- SDL.GPUFrontFace.CounterClockwise

    let mutable ms = SDL.GPUMultisampleState()
    ms.SampleCount <- SampleCount
    ms.SampleMask <- 0u

    let mutable depth = SDL.GPUDepthStencilState()
    depth.EnableDepthTest <- false
    depth.EnableDepthWrite <- false
    depth.CompareOp <- SDL.GPUCompareOp.Always

    let mutable colorTarget = SDL.GPUColorTargetDescription()
    colorTarget.Format <- swapchainFormat

    let vbufDescs = [| vbufDesc |]
    let attrs = [| attr0 |]
    let colorTargets = [| colorTarget |]

    let pipeline =
        createGraphicsPipeline device vertexShader fragmentShader SDL.GPUPrimitiveType.TriangleList vbufDescs attrs colorTargets raster ms (ValueSome depth) depthFormat

    do SDL.ReleaseGPUShader(device, vertexShader)
    do SDL.ReleaseGPUShader(device, fragmentShader)
    pipeline

/// The procedural sky pipeline (spec 092): no samplers.
let createSkydomePipeline (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) : Pipeline =
    createSkyPipeline device swapchainFormat depthFormat "shaders/skydome.frag.spv" 0u

/// The panoramic sky pipeline (spec 112): one fragment sampler for the equirectangular image.
let createSkydomePanoramicPipeline (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) : Pipeline =
    createSkyPipeline device swapchainFormat depthFormat "shaders/skydome_pano.frag.spv" 1u

// ── grass pipelines (spec 129) ──

[<Struct>]
type GrassPipelineSet =
    { GrassPbr : Pipeline
      GrassCel : Pipeline }

// Opaque double-sided depth-tested/written blade pipeline: slot 0 is the shared blade template
// (two shorts per vertex: side -1/1, t 0/1), slot 1 the 16-byte root instance record. The vertex
// stage declares one uniform block, one descriptor storage buffer and one paint sampler; the
// fragment stage declares the layered material uniform plus the grass fragment uniform and the
// exact layered sampler counts (11 PBR / 7 cel).
let private createGrassPipeline
    (device: Device)
    (vertexShader: Shader)
    (swapchainFormat: SDL.GPUTextureFormat)
    (depthFormat: SDL.GPUTextureFormat)
    (fragmentPath: string)
    (fragmentSamplers: uint32) : Pipeline =
    let fragmentShader = loadShader device SDL.GPUShaderStage.Fragment fragmentPath 2u 0u fragmentSamplers

    let mutable templateDesc = SDL.GPUVertexBufferDescription()
    templateDesc.Slot <- 0u
    templateDesc.Pitch <- 8u
    templateDesc.InputRate <- SDL.GPUVertexInputRate.Vertex
    templateDesc.InstanceStepRate <- 0u

    let mutable rootDesc = SDL.GPUVertexBufferDescription()
    rootDesc.Slot <- 1u
    rootDesc.Pitch <- 16u
    rootDesc.InputRate <- SDL.GPUVertexInputRate.Instance
    rootDesc.InstanceStepRate <- 0u

    let mutable bladeAttr = SDL.GPUVertexAttribute()
    bladeAttr.Location <- 0u
    bladeAttr.BufferSlot <- 0u
    bladeAttr.Format <- SDL.GPUVertexElementFormat.Float2
    bladeAttr.Offset <- 0u

    let mutable rootAttr = SDL.GPUVertexAttribute()
    rootAttr.Location <- 1u
    rootAttr.BufferSlot <- 1u
    rootAttr.Format <- SDL.GPUVertexElementFormat.Float4
    rootAttr.Offset <- 0u

    let mutable raster = SDL.GPURasterizerState()
    raster.FillMode <- SDL.GPUFillMode.Fill
    raster.CullMode <- SDL.GPUCullMode.None
    raster.FrontFace <- SDL.GPUFrontFace.CounterClockwise

    let mutable ms = SDL.GPUMultisampleState()
    ms.SampleCount <- SampleCount
    ms.SampleMask <- 0u

    let mutable depth = SDL.GPUDepthStencilState()
    depth.EnableDepthTest <- true
    depth.EnableDepthWrite <- true
    depth.CompareOp <- SDL.GPUCompareOp.LessOrEqual

    let mutable colorTarget = SDL.GPUColorTargetDescription()
    colorTarget.Format <- swapchainFormat

    let pipeline =
        createGraphicsPipeline device vertexShader fragmentShader SDL.GPUPrimitiveType.TriangleList [| templateDesc; rootDesc |] [| bladeAttr; rootAttr |] [| colorTarget |] raster ms (ValueSome depth) depthFormat
    do SDL.ReleaseGPUShader(device, fragmentShader)
    pipeline

let private createGrassPipelines (device: Device) (swapchainFormat: SDL.GPUTextureFormat) (depthFormat: SDL.GPUTextureFormat) : GrassPipelineSet =
    let vertexShader = loadShader device SDL.GPUShaderStage.Vertex "shaders/grass.vert.spv" 1u 1u 1u
    if vertexShader = IntPtr.Zero then failwith "gpu: failed to load grass vertex shader"
    try
        let pbr = createGrassPipeline device vertexShader swapchainFormat depthFormat "shaders/grass-pbr.frag.spv" 11u
        let cel = createGrassPipeline device vertexShader swapchainFormat depthFormat "shaders/grass-cel.frag.spv" 7u
        if pbr = IntPtr.Zero || cel = IntPtr.Zero then failwith "gpu: failed to create grass pipelines"
        { GrassPbr = pbr; GrassCel = cel }
    finally
        do SDL.ReleaseGPUShader(device, vertexShader)

// ── GPU context (pipeline + depth texture) ──

[<Struct>]
type Gpu =
    { Device : Device
      SwapchainFormat : SDL.GPUTextureFormat
      DepthFormat : SDL.GPUTextureFormat
      ActorPipelines : ActorPipelineSet
      StaticPipelines : StaticPipelineSet
      GrassPipelines : GrassPipelineSet
      SkydomePipeline : Pipeline
      SkydomePanoramicPipeline : Pipeline
      mutable MsaaTexture : Texture
      mutable DepthTexture : Texture
      mutable DepthW : int
      mutable DepthH : int }

let create (device: Device) (swapchainFormat: SDL.GPUTextureFormat) : Gpu =
    let depthFormat = SDL.GPUTextureFormat.D32Float
    // Fail loudly if the scene cannot be multisampled (spec 042, FR-009): both the colour and the depth
    // format must support the fixed sample count. There is no silent single-sample fallback.
    if not (SDL.GPUTextureSupportsSampleCount(device, swapchainFormat, SampleCount)) then
        failwithf "gpu: swapchain format %A does not support %A multisampling (spec 042)" swapchainFormat SampleCount
    if not (SDL.GPUTextureSupportsSampleCount(device, depthFormat, SampleCount)) then
        failwithf "gpu: depth format %A does not support %A multisampling (spec 042)" depthFormat SampleCount
    let actorPipelines = createActorPipelines device swapchainFormat depthFormat
    { Device = device
      SwapchainFormat = swapchainFormat
      DepthFormat = depthFormat
      ActorPipelines = actorPipelines
      StaticPipelines = createStaticPipelines device swapchainFormat depthFormat
      GrassPipelines = createGrassPipelines device swapchainFormat depthFormat
      SkydomePipeline = createSkydomePipeline device swapchainFormat depthFormat
      SkydomePanoramicPipeline = createSkydomePanoramicPipeline device swapchainFormat depthFormat
      MsaaTexture = IntPtr.Zero
      DepthTexture = IntPtr.Zero
      DepthW = 0
      DepthH = 0 }

let private createDepthTexture (device: Device) (w: uint32) (h: uint32) : Texture =
    let mutable info = SDL.GPUTextureCreateInfo()
    info.Type <- SDL.GPUTextureType.TextureType2D
    info.Format <- SDL.GPUTextureFormat.D32Float
    info.Usage <- SDL.GPUTextureUsageFlags.DepthStencilTarget
    info.Width <- w
    info.Height <- h
    info.LayerCountOrDepth <- 1u
    info.NumLevels <- 1u
    info.SampleCount <- SampleCount
    SDL.CreateGPUTexture(device, &info)

// The multisampled colour target the scene renders into (spec 042); the engine resolves it into the
// acquired swapchain texture. Same format as the swapchain, so the resolve is a plain sample-average.
let private createMsaaTexture (device: Device) (format: SDL.GPUTextureFormat) (w: uint32) (h: uint32) : Texture =
    let mutable info = SDL.GPUTextureCreateInfo()
    info.Type <- SDL.GPUTextureType.TextureType2D
    info.Format <- format
    info.Usage <- SDL.GPUTextureUsageFlags.ColorTarget
    info.Width <- w
    info.Height <- h
    info.LayerCountOrDepth <- 1u
    info.NumLevels <- 1u
    info.SampleCount <- SampleCount
    SDL.CreateGPUTexture(device, &info)

// Recreate the multisampled colour and depth targets when the swapchain size changes (resize). Mutates
// the context's mutable fields in place through a byref (runs every frame). Both are `SampleCount`×.
let ensureSceneTargets (g: byref<Gpu>) (w: uint32) (h: uint32) : unit =
    if g.MsaaTexture <> IntPtr.Zero && g.DepthW = int w && g.DepthH = int h then
        ()
    else

    if g.MsaaTexture <> IntPtr.Zero then
        do SDL.ReleaseGPUTexture(g.Device, g.MsaaTexture)
    if g.DepthTexture <> IntPtr.Zero then
        do SDL.ReleaseGPUTexture(g.Device, g.DepthTexture)
    g.MsaaTexture <- createMsaaTexture g.Device g.SwapchainFormat w h
    g.DepthTexture <- createDepthTexture g.Device w h
    if g.MsaaTexture = IntPtr.Zero || g.DepthTexture = IntPtr.Zero then
        failwithf "gpu: failed to create the %A scene targets at %ux%u (spec 042)" SampleCount w h
    g.DepthW <- int w
    g.DepthH <- int h

let depthTargetInfo (g: Gpu) : SDL.GPUDepthStencilTargetInfo =
    let mutable t = SDL.GPUDepthStencilTargetInfo()
    t.Texture <- g.DepthTexture
    t.ClearDepth <- 1.0f
    t.LoadOp <- SDL.GPULoadOp.Clear
    t.StoreOp <- SDL.GPUStoreOp.Store
    t.StencilLoadOp <- SDL.GPULoadOp.DontCare
    t.StencilStoreOp <- SDL.GPUStoreOp.DontCare
    t.Cycle <- 0uy
    t.ClearStencil <- 0uy
    t.Layer <- 0uy
    t.MipLevel <- 0uy
    t

let destroy (g: Gpu) : unit =
    if g.ActorPipelines.Cel <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.ActorPipelines.Cel)
    if g.ActorPipelines.Outline <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.ActorPipelines.Outline)
    let releaseCull (set: CullPipelines) =
        if set.DoubleSided <> IntPtr.Zero then do SDL.ReleaseGPUGraphicsPipeline(g.Device, set.DoubleSided)
        if set.SingleSided <> IntPtr.Zero then do SDL.ReleaseGPUGraphicsPipeline(g.Device, set.SingleSided)
        if set.Mirrored <> IntPtr.Zero then do SDL.ReleaseGPUGraphicsPipeline(g.Device, set.Mirrored)
    releaseCull g.StaticPipelines.PbrOpaque
    releaseCull g.StaticPipelines.PbrBlend
    releaseCull g.StaticPipelines.PbrWindow
    releaseCull g.StaticPipelines.CelOpaque
    releaseCull g.StaticPipelines.CelBlend
    releaseCull g.StaticPipelines.CelWindow
    releaseCull g.StaticPipelines.TexturePbrOpaque
    releaseCull g.StaticPipelines.TextureCelOpaque
    releaseCull g.StaticPipelines.LayeredPbrOpaque
    releaseCull g.StaticPipelines.LayeredCelOpaque
    if g.GrassPipelines.GrassPbr <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.GrassPipelines.GrassPbr)
    if g.GrassPipelines.GrassCel <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.GrassPipelines.GrassCel)
    if g.SkydomePipeline <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.SkydomePipeline)
    if g.SkydomePanoramicPipeline <> IntPtr.Zero then
        do SDL.ReleaseGPUGraphicsPipeline(g.Device, g.SkydomePanoramicPipeline)
    if g.MsaaTexture <> IntPtr.Zero then
        do SDL.ReleaseGPUTexture(g.Device, g.MsaaTexture)
    if g.DepthTexture <> IntPtr.Zero then
        do SDL.ReleaseGPUTexture(g.Device, g.DepthTexture)
