module Skydome

// The zone's authored sky (spec 092): an on/off flag and a zenith and horizon colour, held on the zone
// beside its light and carried by a scenario as part of the zone's staging (`world/ZoneTemplate.fs`).
//
// The renderer is a full sphere drawn behind the scene, centred on the camera. The vertex stage is fed a
// sky-only view-projection — the camera's rotation but no translation — so the dome always surrounds the
// camera and never clips; the pipeline has depth test/write and culling disabled, so the dome neither
// occludes nor is occluded by geometry. The colours are linear RGB (the light colour's space) and are
// gamma-encoded in the shader.
//
// A trimmed port of `odin-game/src/skydome.odin`: the gradient and a simple sun, with the reference's
// procedural clouds and layered sun deliberately deferred.

open System
open System.Numerics
open SDL3
open Gpu
open Camera
open Texture
open TextureCompression

// ── the authored value ──

type SkyMode =
    | Disabled
    | Procedural
    | Panoramic

[<Struct>]
type Settings =
    { Mode : SkyMode
      Zenith : Vector3        // linear rgb, procedural overhead
      Horizon : Vector3       // linear rgb, procedural at and below the horizon
      Panorama : string option // assets-root-relative image reference, e.g. Some "skies/city.png"
      Rotation : float32      // degrees, normalized to [0, 360)
      Brightness : float32 }  // linear intensity multiplier, 0..2 inclusive

[<Struct>]
type Resident =
    { Key : ResidentKey
      Texture : Texture.Texture }

type Residency =
    | Unloaded
    | Loaded of Reference : string * Resident : Resident
    | Failed of Reference : string * Reason : string

// One sRGB channel (0..255) to linear, matching the shader's output encode.
let private toLinear (channel: float32) : float32 = MathF.Pow(channel / 255.0f, 2.2f)

// A zone's sky before it is authored: off (so an unedited zone is unchanged, spec 043's precedent), with
// `odin-game`'s zenith/horizon colours so enabling it shows a sensible blue. Panoramic defaults mirror
// the spec: rotation 0 and brightness 1 with no reference.
let defaultSettings : Settings =
    { Mode = Disabled
      Zenith = Vector3(toLinear 89.0f, toLinear 140.0f, toLinear 217.0f)
      Horizon = Vector3(toLinear 140.0f, toLinear 179.0f, toLinear 217.0f)
      Panorama = None
      Rotation = 0.0f
      Brightness = 1.0f }

// ── validation (device-free, FR-003/FR-006) ──

[<Literal>]
let MinBrightness = 0.0f

[<Literal>]
let MaxBrightness = 2.0f

/// Wrap a finite rotation in degrees into [0, 360); None when it is not finite.
let normalizeRotation (degrees: float32) : float32 option =
    if not (Single.IsFinite degrees) then None else
    let wrapped = degrees % 360.0f
    Some (if wrapped < 0.0f then wrapped + 360.0f else wrapped)

/// Validate a brightness multiplier: finite and within the closed 0..2 range (clarified).
let trySetBrightness (value: float32) : float32 option =
    if Single.IsFinite value && value >= MinBrightness && value <= MaxBrightness then Some value else None

// The expected-format suffix shared by every panorama validation failure.
let private expectedPanorama = "expected a readable 2:1 image (width = 2 × height)"

/// Wrap a decoder/load reason with the expected panorama format (shared wording for picker and load diagnostics).
let unreadableReason (reason: string) : string =
    sprintf "not a readable image: %s; %s" reason expectedPanorama

/// Validate an image's dimensions for the exact 2:1 equirectangular rule (FR-003, clarified).
let validateDimensions (width: int) (height: int) : Result<unit, string> =
    if width > 0 && height > 0 && width = 2 * height then Ok () else
    Error (sprintf "aspect %dx%d is not exactly 2:1; %s" width height expectedPanorama)

/// Validate a panorama file through a decoder seam (the production decoder is `Texture.decode`).
/// A missing/corrupt file is an expected failure (FR-003/FR-009), never an exception to the caller.
let validateWith (decode: string -> DecodedImage) (path: string) : Result<int * int, string> =
    try
        let image = decode path
        match validateDimensions image.Width image.Height with
        | Ok () -> Ok (image.Width, image.Height)
        | Error message -> Error message
    with error ->
        Error (unreadableReason error.Message)

/// Validate a panorama file with the real SDL_image decoder (CPU-only; no GPU device).
let validateFile (path: string) : Result<int * int, string> =
    validateWith Texture.decode path

/// Validate and normalize authored sky settings (structural rules; image contents are validated
/// separately by the picker/residency so a broken stored reference can be retained per FR-009).
let validateSettings (settings: Settings) : Result<Settings, string> =
    match normalizeRotation settings.Rotation with
    | None -> Error "sky rotation must be a finite number of degrees"
    | Some rotation ->
    match trySetBrightness settings.Brightness with
    | None -> Error "sky brightness must be a finite value between 0 and 2"
    | Some brightness ->
    let emptyReference =
        match settings.Panorama with
        | None -> false
        | Some reference -> String.IsNullOrWhiteSpace reference
    if emptyReference then
        Error "panorama image reference must not be empty"
    elif settings.Mode = Panoramic && settings.Panorama.IsNone then
        Error "panoramic mode requires a panorama image reference"
    else
        Ok { settings with Rotation = rotation; Brightness = brightness }

// ── geometry ──

// The dome's radius, in world units. Large enough to sit beyond any scene geometry; the projection's far
// plane is sized from it, so it does not interact with the camera's own near/far.
let private radius = 900.0f

[<Literal>]
let private rings = 16
[<Literal>]
let private segments = 32

// A full UV sphere as positions (12-byte stride, y up) and a triangle index list, the `odin-game` shape.
let private sphereGeometry () : float32 array * uint32 array =
    let fullRings = rings * 2
    let levelCount = fullRings + 1
    let positions = Array.zeroCreate<float32> (levelCount * segments * 3)

    for level in 0 .. levelCount - 1 do
        // phi from -PI/2 (south pole) to +PI/2 (north pole).
        let phi = -MathF.PI * 0.5f + MathF.PI * float32 level / float32 fullRings
        let y = MathF.Sin(phi) * radius
        let r = MathF.Cos(phi) * radius
        for seg in 0 .. segments - 1 do
            let theta = 2.0f * MathF.PI * float32 seg / float32 segments
            let idx = (level * segments + seg) * 3
            positions.[idx] <- r * MathF.Cos(theta)
            positions.[idx + 1] <- y
            positions.[idx + 2] <- r * MathF.Sin(theta)

    let triCount = fullRings * segments * 2
    let indices = Array.zeroCreate<uint32> (triCount * 3)
    let mutable i = 0
    for level in 0 .. fullRings - 1 do
        for seg in 0 .. segments - 1 do
            let nextSeg = (seg + 1) % segments
            let a = uint32 (level * segments + seg)
            let b = uint32 (level * segments + nextSeg)
            let c = uint32 ((level + 1) * segments + seg)
            let d = uint32 ((level + 1) * segments + nextSeg)
            indices.[i] <- a; indices.[i + 1] <- c; indices.[i + 2] <- d
            indices.[i + 3] <- a; indices.[i + 4] <- d; indices.[i + 5] <- b
            i <- i + 6
    positions, indices

// ── the renderer ──

// The shared skydome resource: the sphere's GPU buffers, uploaded once, and the reused uniform/binding
// buffers the draws fill each frame. The pipelines live on `Gpu` (device-level, like the others) and
// are passed to `draw`/`drawPanoramic`.
[<Struct>]
type Skydome =
    { Device : Device
      VertexBuffer : Buffer
      IndexBuffer : Buffer
      IndexCount : int
      VertexBytes : byte array       // one mat4, the sky-only view-projection
      FragmentBytes : byte array     // three vec4: zenith, horizon, sun direction
      PanoramaBytes : byte array     // one vec4: rotationRadians, brightness, 0, 0
      VertexBinding : SDL.GPUBufferBinding array
      IndexBinding : SDL.GPUBufferBinding
      PanoramaSampler : Gpu.Sampler
      SamplerBinding : SDL.GPUTextureSamplerBinding array }

let create (device: Device) : Skydome =
    let positions, indices = sphereGeometry ()

    let vertexBytes = Array.zeroCreate<byte> (positions.Length * 4)
    do Buffer.BlockCopy(positions, 0, vertexBytes, 0, vertexBytes.Length)
    let indexBytes = Array.zeroCreate<byte> (indices.Length * 4)
    do Buffer.BlockCopy(indices, 0, indexBytes, 0, indexBytes.Length)

    let vertexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Vertex (uint32 vertexBytes.Length) None
    let indexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Index (uint32 indexBytes.Length) None

    // One batched upload for both buffers, submitted once (the loader's pattern).
    let batch = beginUpload device None
    do recordBuffer batch vertexBuffer vertexBytes
    do recordBuffer batch indexBuffer indexBytes
    do finishUpload batch

    let mutable indexBinding = SDL.GPUBufferBinding()
    indexBinding.Buffer <- indexBuffer
    indexBinding.Offset <- 0u

    // The panoramic sampler: U repeats so the equirectangular seam meets, V clamps so the poles stay
    // distinct and never bleed across the top/bottom edges.
    let mutable samplerInfo = SDL.GPUSamplerCreateInfo()
    samplerInfo.MinFilter <- SDL.GPUFilter.Linear
    samplerInfo.MagFilter <- SDL.GPUFilter.Linear
    samplerInfo.MipmapMode <- SDL.GPUSamplerMipmapMode.Linear
    samplerInfo.AddressModeU <- SDL.GPUSamplerAddressMode.Repeat
    samplerInfo.AddressModeV <- SDL.GPUSamplerAddressMode.ClampToEdge
    samplerInfo.AddressModeW <- SDL.GPUSamplerAddressMode.ClampToEdge
    let panoramaSampler = SDL.CreateGPUSampler(device, &samplerInfo)
    if panoramaSampler = IntPtr.Zero then failwith "skydome: failed to create the panorama sampler"

    { Device = device
      VertexBuffer = vertexBuffer
      IndexBuffer = indexBuffer
      IndexCount = indices.Length
      VertexBytes = Array.zeroCreate<byte> 64
      FragmentBytes = Array.zeroCreate<byte> 48
      PanoramaBytes = Array.zeroCreate<byte> 16
      VertexBinding = Array.zeroCreate<SDL.GPUBufferBinding> 1
      IndexBinding = indexBinding
      PanoramaSampler = panoramaSampler
      SamplerBinding = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 1 }

// Free the sphere's GPU buffers and the panorama sampler. Called at shutdown, before the device is destroyed.
let release (sky: Skydome) : unit =
    do releaseBuffer sky.Device sky.VertexBuffer
    do releaseBuffer sky.Device sky.IndexBuffer
    if sky.PanoramaSampler <> IntPtr.Zero then do SDL.ReleaseGPUSampler(sky.Device, sky.PanoramaSampler)

// The camera-centred sky view-projection shared by both sky stages: a view from the origin looking along
// the camera's forward, and a projection whose far plane sits just past the dome.
let private skyViewProjection (camera: Camera) : Matrix4x4 =
    let view = Matrix4x4.CreateLookAt(Vector3.Zero, Camera.forward camera, camera.Up)
    let proj = Matrix4x4.CreatePerspectiveFieldOfView(camera.Fov, camera.Aspect, 0.1f, radius * 1.5f)
    view * proj

// Draw the procedural dome behind the scene (spec 092). `settings` is the active zone's sky and `light`
// its resolved sun (so the sky's sun and the scene's lighting agree). Assumes the caller has checked
// `settings.Mode = Procedural` and passes the skydome pipeline; draws first in the scene pass so
// geometry overwrites it.
let draw (sky: Skydome) (renderPass: RenderPass) (cmd: CommandBuffer) (pipeline: Pipeline) (camera: Camera) (settings: Settings) (light: Light) : unit =
    do writeMatrix sky.VertexBytes 0 (skyViewProjection camera)

    do writeVector4 sky.FragmentBytes 0 (Vector4(settings.Zenith, 0.0f))
    do writeVector4 sky.FragmentBytes 16 (Vector4(settings.Horizon, 0.0f))
    do writeVector4 sky.FragmentBytes 32 (Vector4(light.Direction, 0.0f))

    do SDL.PushGPUVertexUniformData(cmd, 0u, sky.VertexBytes, 64u)
    do SDL.PushGPUFragmentUniformData(cmd, 0u, sky.FragmentBytes, 48u)
    do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)

    let bindings = sky.VertexBinding
    bindings.[0].Buffer <- sky.VertexBuffer
    bindings.[0].Offset <- 0u
    do SDL.BindGPUVertexBuffers(renderPass, 0u, bindings, 1u)

    let mutable indexBinding = sky.IndexBinding
    do SDL.BindGPUIndexBuffer(renderPass, &indexBinding, SDL.GPUIndexElementSize.IndexElementSize32Bit)
    do SDL.DrawGPUIndexedPrimitives(renderPass, uint32 sky.IndexCount, 1u, 0u, 0, 0u)

// Draw the equirectangular panorama behind the scene (spec 112). `resident` is the active zone's shared
// sky texture; the rotation and brightness ride the fragment uniform, so changing them uploads nothing.
// Assumes the caller has checked `Mode = Panoramic` with a matching `Loaded` residency and passes the
// panoramic pipeline; draws first in the scene pass so geometry overwrites it.
let drawPanoramic (sky: Skydome) (renderPass: RenderPass) (cmd: CommandBuffer) (pipeline: Pipeline) (camera: Camera) (settings: Settings) (resident: Resident) : unit =
    // Primitive checks, not the option-returning helpers: this runs every frame and allocates nothing.
    let rotation =
        if not (Single.IsFinite settings.Rotation) then invalidOp "skydome: sky rotation is not finite" else
        let wrapped = settings.Rotation % 360.0f
        if wrapped < 0.0f then wrapped + 360.0f else wrapped
    let brightness = settings.Brightness
    if not (Single.IsFinite brightness && brightness >= MinBrightness && brightness <= MaxBrightness) then
        invalidOp "skydome: sky brightness is outside 0..2 or not finite"
    let rotationRadians = rotation * (MathF.PI / 180.0f)

    do writeMatrix sky.VertexBytes 0 (skyViewProjection camera)
    do writeVector4 sky.PanoramaBytes 0 (Vector4(rotationRadians, brightness, 0.0f, 0.0f))

    do SDL.PushGPUVertexUniformData(cmd, 0u, sky.VertexBytes, 64u)
    do SDL.PushGPUFragmentUniformData(cmd, 0u, sky.PanoramaBytes, 16u)
    do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)

    let bindings = sky.VertexBinding
    bindings.[0].Buffer <- sky.VertexBuffer
    bindings.[0].Offset <- 0u
    do SDL.BindGPUVertexBuffers(renderPass, 0u, bindings, 1u)

    let samplerBindings = sky.SamplerBinding
    samplerBindings.[0].Texture <- resident.Texture.Handle
    samplerBindings.[0].Sampler <- sky.PanoramaSampler
    do SDL.BindGPUFragmentSamplers(renderPass, 0u, samplerBindings, 1u)

    let mutable indexBinding = sky.IndexBinding
    do SDL.BindGPUIndexBuffer(renderPass, &indexBinding, SDL.GPUIndexElementSize.IndexElementSize32Bit)
    do SDL.DrawGPUIndexedPrimitives(renderPass, uint32 sky.IndexCount, 1u, 0u, 0, 0u)
