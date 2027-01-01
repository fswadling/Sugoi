module GrassRender

// Grass GPU resources and draw helpers (spec 129): shared blade template, per-directory
// triangle-descriptor storage buffers, per-patch sorted root instance buffers and the
// pipeline/binding/draw sequence for the opaque double-sided blade pass.

open System
open System.Numerics
open System.Runtime.InteropServices
open SDL3
open Gpu
open Surface

/// The layered ground material binding fields the grass fragment stage reuses (mirrors
/// PaintStore.LayeredBinding without making render depend on world).
[<Struct>]
type GrassLayered =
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

[<Struct>]
type BladeTemplate =
    { Device : Device
      VertexBuffer : Buffer
      IndexBuffer : Buffer
      IndexCount : int }

// Blade template: a 2-segment tapered strip, 3 rows x 2 side vertices (6 vertices, 4 triangles).
// Attribute 0 is (side -1/1, t 0/1); the vertex shader expands the blade from its root record so
// curvature and wind bend the spine progressively from root to tip.
let createTemplate (device: Device) : BladeTemplate =
    let rows = 3
    let vertexFloats = ResizeArray<float32>()
    for row in 0 .. rows - 1 do
        let t = float32 row / float32 (rows - 1)
        vertexFloats.Add -1.0f; vertexFloats.Add t
        vertexFloats.Add 1.0f; vertexFloats.Add t
    let indexData = ResizeArray<int>()
    for row in 0 .. rows - 2 do
        let a = row * 2
        let b = a + 1
        let c = a + 2
        let d = a + 3
        indexData.Add a; indexData.Add c; indexData.Add b
        indexData.Add b; indexData.Add c; indexData.Add d
    let vertexBytes = Array.zeroCreate<byte> (vertexFloats.Count * 4)
    Buffer.BlockCopy(vertexFloats.ToArray(), 0, vertexBytes, 0, vertexBytes.Length)
    let indexBytes = Array.zeroCreate<byte> (indexData.Count * 4)
    Buffer.BlockCopy(indexData.ToArray(), 0, indexBytes, 0, indexBytes.Length)
    let vertexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Vertex (uint32 vertexBytes.Length) None
    try
        let indexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Index (uint32 indexBytes.Length) None
        try
            uploadBufferOnce device vertexBuffer vertexBytes None
            uploadBufferOnce device indexBuffer indexBytes None
            { Device = device; VertexBuffer = vertexBuffer; IndexBuffer = indexBuffer; IndexCount = indexData.Count }
        with _ ->
            releaseBuffer device indexBuffer
            reraise ()
    with _ ->
        releaseBuffer device vertexBuffer
        reraise ()

let releaseTemplate (template: BladeTemplate) : unit =
    releaseBuffer template.Device template.VertexBuffer
    releaseBuffer template.Device template.IndexBuffer

let private templates = System.Collections.Generic.Dictionary<Device, BladeTemplate>()

/// Shared blade template for a device, created once and reused by every zone/draw.
let templateFor (device: Device) : BladeTemplate =
    match templates.TryGetValue device with
    | true, template -> template
    | false, _ ->
        let template = if device = IntPtr.Zero then { Device = device; VertexBuffer = IntPtr.Zero; IndexBuffer = IntPtr.Zero; IndexCount = 0 } else createTemplate device
        templates.[device] <- template
        template

// ── triangle descriptors ──

[<Literal>]
let DescriptorStride = 112

let descriptorBytes (triangles: Grass.GrassTriangleDescriptor array) : byte array =
    let bytes = Array.zeroCreate<byte> (triangles.Length * DescriptorStride)
    for i in 0 .. triangles.Length - 1 do
        let triangle = triangles.[i]
        let offset = i * DescriptorStride
        writeVector4 bytes offset (Vector4(triangle.P0, 0.0f))
        writeVector4 bytes (offset + 16) (Vector4(triangle.P1, 0.0f))
        writeVector4 bytes (offset + 32) (Vector4(triangle.P2, 0.0f))
        writeVector4 bytes (offset + 48) (Vector4(triangle.Normal, 0.0f))
        writeVector4 bytes (offset + 64) (Vector4(triangle.Uv0, 0.0f, 0.0f))
        writeVector4 bytes (offset + 80) (Vector4(triangle.Uv1, 0.0f, 0.0f))
        writeVector4 bytes (offset + 96) (Vector4(triangle.Uv2, 0.0f, 0.0f))
    bytes

let createDescriptorBuffer (device: Device) (triangles: Grass.GrassTriangleDescriptor array) : Buffer =
    if device = IntPtr.Zero || triangles.Length = 0 then IntPtr.Zero
    else createStorageBuffer device (descriptorBytes triangles) None

let releaseDescriptorBuffer (device: Device) (buffer: Buffer) : unit =
    releaseBuffer device buffer

// ── root records ──

[<Literal>]
let RootStride = 16

let rootBytes (roots: Grass.GrassRootRecord array) : byte array =
    let bytes = Array.zeroCreate<byte> (roots.Length * RootStride)
    for i in 0 .. roots.Length - 1 do
        let root = roots.[i]
        let offset = i * RootStride
        writeVector4 bytes offset (Vector4(float32 root.TriangleIndex, root.BaryU, root.BaryV, root.Priority))
    bytes

let createRootBuffer (device: Device) (roots: Grass.GrassRootRecord array) : Buffer =
    if device = IntPtr.Zero || roots.Length = 0 then IntPtr.Zero
    else
    let bytes = rootBytes roots
    let buffer = createBuffer device SDL.GPUBufferUsageFlags.Vertex (uint32 bytes.Length) None
    try
        uploadBufferOnce device buffer bytes None
        buffer
    with _ ->
        releaseBuffer device buffer
        reraise ()

let releaseBuffer (device: Device) (buffer: Buffer) : unit =
    Gpu.releaseBuffer device buffer

// ── per-draw uniforms ──

let private vertexStaging = Array.zeroCreate<byte> 416
let private fragmentStaging = Array.zeroCreate<byte> 96
let private scratch = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 11
let private vertexBindings = Array.zeroCreate<SDL.GPUBufferBinding> 2
let private vertexSplat = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 1
let private storageBuffer = Array.zeroCreate<Gpu.Buffer> 1

let private channelIndex (channel: SplatMap.PaintChannel) : float32 =
    float32 (SplatMap.channelIndex channel)

let private bindingVector (binding: Grass.GrassBinding) : Vector4 =
    match binding with
    | Grass.Constant value -> Vector4(0.0f, 0.0f, 0.0f, value)
    | Grass.Painted (channel, zero, full) -> Vector4(1.0f, channelIndex channel, zero, full)

let private colourModeCode (mode: Grass.GrassColourMode) : float32 =
    match mode with
    | Grass.Surface -> 0.0f
    | Grass.Tinted -> 1.0f
    | Grass.Custom -> 2.0f

/// Vertex-stage feature flags packed into the previously unused `maxExtents` uniform: `x` whether
/// the paint map is sampled (any Painted binding, or an enabled texture layer whose blended ground
/// albedo reads coverage), `y` the cosine of the slope limit (with the same tiny tolerance the
/// angle test used) and `z` whether the layered material needs metric-space UVs (project base or
/// any enabled layer).
let featureFlags (effect: Grass.GrassEffect) (binding: GrassLayered) : Vector4 =
    let isPainted (value: Grass.GrassBinding) =
        match value with
        | Grass.Painted _ -> true
        | Grass.Constant _ -> false
    let hasEnabledLayer =
        not (isNull binding.LayerTile) && binding.LayerTile |> Array.exists (fun tile -> tile.Y >= 0.5f)
    let usesPaint =
        isPainted effect.Density || isPainted effect.Height || isPainted effect.Width
        || isPainted effect.Curvature || isPainted effect.Variation || isPainted effect.WindResponse
        || hasEnabledLayer
    let needsMetric = not binding.ImportedBase || hasEnabledLayer
    Vector4(
        (if usesPaint then 1.0f else 0.0f),
        MathF.Cos((effect.MaxSlopeDegrees + 0.01f) * MathF.PI / 180.0f),
        (if needsMetric then 1.0f else 0.0f),
        0.0f)

/// Push the grass vertex uniform (slot 0) and fragment grass uniform (slot 1).
let pushUniforms
    (cmd: CommandBuffer)
    (model: Matrix4x4)
    (viewProjection: Matrix4x4)
    (cameraPos: Vector3)
    (windTime: float32)
    (effect: Grass.GrassEffect)
    (binding: GrassLayered)
    (wind: Grass.WindSettings)
    (quality: Grass.QualityParams)
    (mapFootprint: Vector4)
    (candidateDensity: float32) : unit =
    let bytes = vertexStaging
    do writeMatrix bytes 0 model
    do writeMatrix bytes 64 (normalMatrix model)
    do writeMatrix bytes 128 viewProjection
    do writeVector4 bytes 192 (Vector4(cameraPos, windTime))
    do writeVector4 bytes 208 (bindingVector effect.Density)
    do writeVector4 bytes 224 (bindingVector effect.Height)
    do writeVector4 bytes 240 (bindingVector effect.Width)
    do writeVector4 bytes 256 (bindingVector effect.Curvature)
    do writeVector4 bytes 272 (bindingVector effect.Variation)
    do writeVector4 bytes 288 (bindingVector effect.WindResponse)
    let windDirection = Grass.windVector wind
    do writeVector4 bytes 304 (Vector4(windDirection.X, windDirection.Z, wind.SpeedMetresPerSecond, wind.Strength))
    do writeVector4 bytes 320 (Vector4(quality.NearRadius, quality.MaxRange, quality.DensityScale, effect.MaxSlopeDegrees))
    do writeVector4 bytes 336 mapFootprint
    do writeVector4 bytes 352 (featureFlags effect binding)
    // Spec 131 authored contrast: vertex lanes normalise local density, bias slopes and feed the
    // coherent lighting normal; fragment lanes carry root/tip shading, transmission, bands, the
    // PBR diffuse floor and the backlight tint.
    let contrast = effect.Contrast
    let shading = contrast.Shading
    do writeVector4 bytes 368 (Vector4(1.0f / max 1e-6f candidateDensity, 1.0f / Grass.MaxSupportedDensity, shading.SlopeBias, 0.0f))
    do writeVector4 bytes 384 (Vector4(shading.CurvatureLean, shading.ClumpLean, shading.LeafGain, shading.PerBladeLean))
    do writeVector4 bytes 400 (Vector4(contrast.ClumpBrightness, contrast.ClumpContrast, contrast.ColourGrouping, contrast.ColourPatchScale))
    do SDL.PushGPUVertexUniformData(cmd, 0u, bytes, 416u)
    let fragment = fragmentStaging
    do writeVector4 fragment 0 (Vector4(colourModeCode effect.ColourMode, 0.0f, 0.0f, 0.0f))
    do writeVector4 fragment 16 (Vector4(effect.Tint, 0.0f))
    do writeVector4 fragment 32 (Vector4(effect.Custom, 0.0f))
    do writeVector4 fragment 48 (Vector4(shading.RootShadeSparse, shading.RootShadeDense, shading.Transmission, shading.TipLighten))
    do writeVector4 fragment 64 (Vector4(shading.BandLow, shading.BandHigh, shading.BandSoftness, shading.DiffuseFloor))
    do writeVector4 fragment 80 (Vector4(contrast.WarmTint, 0.0f))
    do SDL.PushGPUFragmentUniformData(cmd, 1u, fragment, 96u)

/// Draw one grass patch: its sorted root prefix as instances of the shared blade template,
/// reusing the layered ground material binding and paint splat (vertex sampler 0).
let drawPatch
    (renderPass: RenderPass)
    (cmd: CommandBuffer)
    (pipelines: GrassPipelineSet)
    (template: BladeTemplate)
    (descriptorBuffer: Buffer)
    (rootBuffer: Buffer)
    (rootCount: int)
    (technique: Surface.Technique)
    (binding: GrassLayered)
    (material: Texture.Material)
    (light: Texture.Light)
    (cameraPos: Vector3) : unit =
    if rootCount <= 0 || rootBuffer = IntPtr.Zero || descriptorBuffer = IntPtr.Zero then () else
    let cel = technique = Surface.StaticLayeredCel
    let pipeline = if cel then pipelines.GrassCel else pipelines.GrassPbr
    do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)

    // Vertex buffers: template slot 0, root records slot 1 (instance rate).
    let bindings = vertexBindings
    bindings.[0].Buffer <- template.VertexBuffer
    bindings.[0].Offset <- 0u
    bindings.[1].Buffer <- rootBuffer
    bindings.[1].Offset <- 0u
    do SDL.BindGPUVertexBuffers(renderPass, 0u, bindings, 2u)
    let mutable indexBinding = SDL.GPUBufferBinding()
    indexBinding.Buffer <- template.IndexBuffer
    indexBinding.Offset <- 0u
    do SDL.BindGPUIndexBuffer(renderPass, &indexBinding, SDL.GPUIndexElementSize.IndexElementSize32Bit)

    // Vertex storage buffer (descriptor array) and vertex paint sampler.
    storageBuffer.[0] <- descriptorBuffer
    do SDL.BindGPUVertexStorageBuffers(renderPass, 0u, storageBuffer, 1u)
    let splatIndex = binding.Samplers.Length - 1
    if splatIndex >= 0 then
        vertexSplat.[0] <- binding.Samplers.[splatIndex]
        do SDL.BindGPUVertexSamplers(renderPass, 0u, vertexSplat, 1u)

    // Fragment samplers: imported bases prepend the submesh material bindings exactly as the
    // ground batch does; project bases already carry the complete 11/7 array.
    let samplerCount = if cel then 7 else 11
    if binding.ImportedBase then
        let baseCount =
            if cel then
                scratch.[0] <- material.Bindings.[0]
                scratch.[1] <- material.Bindings.[0]
                scratch.[2] <- material.Bindings.[0]
                3
            elif material.Bindings.Length > 3 then
                scratch.[0] <- material.Bindings.[0]
                scratch.[1] <- material.Bindings.[1]
                scratch.[2] <- material.Bindings.[3]
                scratch.[3] <- material.Bindings.[2]
                scratch.[4] <- material.Bindings.[2]
                5
            else
                scratch.[0] <- material.Bindings.[0]
                1
        let tail = min binding.Samplers.Length (samplerCount - baseCount)
        for i in 0 .. tail - 1 do
            scratch.[baseCount + i] <- binding.Samplers.[i]
    else
        let count = min binding.Samplers.Length samplerCount
        for i in 0 .. count - 1 do
            scratch.[i] <- binding.Samplers.[i]

    do SDL.BindGPUFragmentSamplers(renderPass, 0u, scratch, uint32 samplerCount)
    // Imported bases take their base factors from the submesh material exactly like the ground
    // batch; project bases carry them in the layered binding.
    let baseColor, factors, emissive, baseMode, baseInfo =
        if binding.ImportedBase then
            let normalMode = if not material.HasNormal then 0.0f elif material.NormalTwoComponent then 2.0f else 1.0f
            let hasEmissive = if material.HasEmissive then 1.0f else 0.0f
            let hasRoughness = if material.HasMetallicRoughness then 1.0f else 0.0f
            let mode = if cel then Vector4.Zero else Vector4(normalMode, hasEmissive, hasRoughness, 0.0f)
            material.BaseColor, Vector4(material.Metallic, material.Roughness, material.AlphaCutoff, 0.0f), Vector4(material.Emissive, 0.0f), mode, Vector4.Zero
        else
            binding.BaseColor, binding.Factors, binding.Emissive, binding.BaseMode, binding.BaseInfo
    do SurfaceBinding.pushLayered cmd baseColor factors emissive baseMode baseInfo binding.LayerMode binding.LayerTile light cameraPos binding.ChannelRole binding.RoughBinding binding.MetalBinding
    do SDL.DrawGPUIndexedPrimitives(renderPass, uint32 template.IndexCount, uint32 rootCount, 0u, 0, 0u)
