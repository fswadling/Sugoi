module GrassRender

// Grass GPU resources and draw helpers (spec 129): shared blade template, per-directory
// triangle-descriptor storage buffers, per-patch sorted root instance buffers and the
// pipeline/binding/draw sequence for the opaque double-sided blade pass.

open System
open System.Numerics
open System.Runtime.InteropServices
open SDL3
open Gpu
open SplatMap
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

let private vertexStaging = Array.zeroCreate<byte> 624
let private fragmentStaging = Array.zeroCreate<byte> 64
let private scratch = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 11
let private vertexBindings = Array.zeroCreate<SDL.GPUBufferBinding> 2
let private vertexSplat = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 1
let private storageBuffer = Array.zeroCreate<Gpu.Buffer> 1

/// Pack one binding for the vertex uniform: `Constant` bypasses the paint lookup, `Painted`
/// carries `4 × slice + channel` in `y` and reserves -1 for missing coverage.
let private bindingVector (sliceOf: SplatMap.PaintSource -> int) (binding: Grass.GrassBinding) : Vector4 =
    match binding with
    | ConstantValue value -> Vector4(0.0f, -1.0f, 0.0f, value)
    | PaintedValue (source, zero, full) ->
    let slice = sliceOf source
    let packed = if slice < 0 then -1.0f else float32 (4 * slice + SplatMap.channelIndex source.Channel)
    Vector4(1.0f, packed, zero, full)

let private colourModeCode (mode: Grass.GrassColourMode) : float32 =
    match mode with
    | Grass.Surface -> 0.0f
    | Grass.Tinted -> 1.0f
    | Grass.Custom -> 2.0f

/// Vertex-stage feature flags packed into `maxExtents`: `x` whether the paint maps are sampled
/// (any of the 21 painted bindings, or an enabled texture layer whose blended ground albedo reads
/// coverage), `y` the cosine of a constant slope limit (painted limits are mixed in the shader)
/// and `z` whether the layered material needs metric-space UVs (project base or any enabled layer).
let featureFlags (effect: Grass.GrassEffect) (binding: GrassLayered) : Vector4 =
    let isPainted (value: Grass.GrassBinding) =
        match value with
        | PaintedValue _ -> true
        | ConstantValue _ -> false
    let hasEnabledLayer =
        not (isNull binding.LayerTile) && binding.LayerTile |> Array.exists (fun tile -> tile.Y >= 0.5f)
    let usesPaint =
        Grass.bindingFields effect |> List.exists (fun (_, _, value) -> isPainted value)
        || hasEnabledLayer
    let maxSlopeCosine =
        match effect.MaxSlopeDegrees with
        | ConstantValue degrees -> MathF.Cos((degrees + 0.01f) * MathF.PI / 180.0f)
        | PaintedValue _ -> 0.0f
    let needsMetric = not binding.ImportedBase || hasEnabledLayer
    Vector4(
        (if usesPaint then 1.0f else 0.0f),
        maxSlopeCosine,
        (if needsMetric then 1.0f else 0.0f),
        0.0f)

/// Per-draw vertex descriptors and feature flags precomputed when the effect or its slice mapping
/// changes; the draw path reuses these values so it allocates nothing per patch. `MaxExtents.W`
/// carries the eligibility-stage paint-slice bitmask and `AppearanceMask` the appearance-stage
/// mask so each required paint slice is sampled at most once per vertex.
[<Struct>]
 type GrassDrawData =
    { Bindings : Vector4 array
      MaxExtents : Vector4
      AppearanceMask : float32 }

/// Bit for one painted binding's paint-array slice in a stage mask (24 layers maximum, so the
/// integer is exact in a float32 lane). Missing coverage (-1) never samples and sets no bit.
let private sliceBit (sliceOf: SplatMap.PaintSource -> int) (binding: Grass.GrassBinding) : int =
    match binding with
    | ConstantValue _ -> 0
    | PaintedValue (source, _, _) ->
    let slice = sliceOf source
    if slice >= 0 && slice < 24 then 1 <<< slice else 0

/// Pack the 21 binding descriptors, the feature flags and the two paint-slice stage masks once
/// for one effect and slice mapping.
let prepareDrawData
    (effect: Grass.GrassEffect)
    (importedBase: bool)
    (layerTile: Vector4 array)
    (sliceOf: SplatMap.PaintSource -> int) : GrassDrawData =
    let bindings = Array.zeroCreate<Vector4> 21
    let mutable painted = false
    let mutable beforeRejection = 0
    let mutable afterRejection = 0
    let write (eligibility: bool) (index: int) (binding: Grass.GrassBinding) =
        bindings.[index] <- bindingVector sliceOf binding
        match binding with
        | PaintedValue _ ->
            painted <- true
            let bit = sliceBit sliceOf binding
            if eligibility then beforeRejection <- beforeRejection ||| bit else afterRejection <- afterRejection ||| bit
        | ConstantValue _ -> ()
    let contrast = effect.Contrast
    let shading = contrast.Shading
    // Density and maximum slope decide eligibility, so their slices are sampled before rejection.
    write true 0 effect.Density
    write false 1 effect.Height
    write false 2 effect.Width
    write false 3 effect.Curvature
    write false 4 effect.Variation
    write false 5 effect.WindResponse
    write true 6 effect.MaxSlopeDegrees
    write false 7 contrast.ClumpBrightness
    write false 8 contrast.ClumpContrast
    write false 9 contrast.ColourGrouping
    write false 10 contrast.ColourPatchScale
    write false 11 shading.RootShadeSparse
    write false 12 shading.RootShadeDense
    write false 13 shading.TipLighten
    write false 14 shading.Transmission
    write false 15 shading.LeafGain
    write false 16 shading.PerBladeLean
    write false 17 shading.CurvatureLean
    write false 18 shading.ClumpLean
    write false 19 shading.DiffuseFloor
    write false 20 shading.SlopeBias
    let hasEnabledLayer =
        not (isNull layerTile) && layerTile |> Array.exists (fun tile -> tile.Y >= 0.5f)
    let usesPaint = painted || hasEnabledLayer
    let maxSlopeCosine =
        match effect.MaxSlopeDegrees with
        | ConstantValue degrees -> MathF.Cos((degrees + 0.01f) * MathF.PI / 180.0f)
        | PaintedValue _ -> 0.0f
    let needsMetric = not importedBase || hasEnabledLayer
    // When paint is in use the primary layer is sampled for coverage (ground albedo, far fade and
    // vCoverage), so slice zero joins the eligibility mask. Slices shared with the eligibility
    // stage are sampled there once and reused by appearance bindings.
    let eligibilityMask = if usesPaint then beforeRejection ||| 1 else 0
    let appearanceMask = afterRejection &&& ~~~eligibilityMask
    { Bindings = bindings
      MaxExtents =
        Vector4(
            (if usesPaint then 1.0f else 0.0f),
            maxSlopeCosine,
            (if needsMetric then 1.0f else 0.0f),
            float32 eligibilityMask)
      AppearanceMask = float32 appearanceMask }

/// Push the grass vertex uniform (slot 0, 624 bytes) and fragment grass uniform (slot 1, 64 bytes)
/// from precomputed draw data.
let pushUniformsWith
    (cmd: CommandBuffer)
    (model: Matrix4x4)
    (viewProjection: Matrix4x4)
    (cameraPos: Vector3)
    (windTime: float32)
    (effect: Grass.GrassEffect)
    (data: GrassDrawData)
    (wind: Grass.WindSettings)
    (quality: Grass.QualityParams)
    (mapFootprint: Vector4)
    (candidateDensity: float32) : unit =
    let bytes = vertexStaging
    do writeMatrix bytes 0 model
    do writeMatrix bytes 64 (normalMatrix model)
    do writeMatrix bytes 128 viewProjection
    do writeVector4 bytes 192 (Vector4(cameraPos, windTime))
    for i in 0 .. data.Bindings.Length - 1 do
        do writeVector4 bytes (208 + 16 * i) data.Bindings.[i]
    let windDirection = Grass.windVector wind
    do writeVector4 bytes 544 (Vector4(windDirection.X, windDirection.Z, wind.SpeedMetresPerSecond, wind.Strength))
    do writeVector4 bytes 560 (Vector4(quality.NearRadius, quality.MaxRange, quality.DensityScale, 0.0f))
    do writeVector4 bytes 576 mapFootprint
    do writeVector4 bytes 592 data.MaxExtents
    do writeVector4 bytes 608 (Vector4(1.0f / max 1e-6f candidateDensity, 1.0f / Grass.MaxSupportedDensity, data.AppearanceMask, 0.0f))
    do SDL.PushGPUVertexUniformData(cmd, 0u, bytes, 624u)
    let fragment = fragmentStaging
    do writeVector4 fragment 0 (Vector4(colourModeCode effect.ColourMode, 0.0f, 0.0f, 0.0f))
    do writeVector4 fragment 16 (Vector4(effect.Tint, 0.0f))
    do writeVector4 fragment 32 (Vector4(effect.Custom, 0.0f))
    do writeVector4 fragment 48 (Vector4(effect.Contrast.WarmTint, 0.0f))
    do SDL.PushGPUFragmentUniformData(cmd, 1u, fragment, 64u)

/// Push the grass uniforms for one draw, preparing draw data on the spot. Callers that draw many
/// patches reuse `prepareDrawData`/`pushUniformsWith` instead.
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
    (candidateDensity: float32)
    (sliceOf: SplatMap.PaintSource -> int) : unit =
    let data = prepareDrawData effect binding.ImportedBase binding.LayerTile sliceOf
    pushUniformsWith cmd model viewProjection cameraPos windTime effect data wind quality mapFootprint candidateDensity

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
    (binding: GrassLayered)
    (material: Texture.Material)
    (light: Texture.Light)
    (cameraPos: Vector3) : unit =
    if rootCount <= 0 || rootBuffer = IntPtr.Zero || descriptorBuffer = IntPtr.Zero then () else
    do SDL.BindGPUGraphicsPipeline(renderPass, pipelines.GrassPbr)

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

    // Vertex storage buffer (descriptor array) and vertex paint sampler array.
    storageBuffer.[0] <- descriptorBuffer
    do SDL.BindGPUVertexStorageBuffers(renderPass, 0u, storageBuffer, 1u)
    let splatIndex = binding.Samplers.Length - 1
    if splatIndex >= 0 then
        vertexSplat.[0] <- binding.Samplers.[splatIndex]
        do SDL.BindGPUVertexSamplers(renderPass, 0u, vertexSplat, 1u)

    // Fragment samplers: imported bases prepend the submesh material bindings exactly as the
    // ground batch does; project bases already carry the complete 11-sampler array.
    let samplerCount = 11
    if binding.ImportedBase then
        let baseCount =
            if material.Bindings.Length > 3 then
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
            let mode = Vector4(normalMode, hasEmissive, hasRoughness, 0.0f)
            material.BaseColor, Vector4(material.Metallic, material.Roughness, material.AlphaCutoff, 0.0f), Vector4(material.Emissive, 0.0f), mode, Vector4.Zero
        else
            binding.BaseColor, binding.Factors, binding.Emissive, binding.BaseMode, binding.BaseInfo
    do SurfaceBinding.pushLayered cmd baseColor factors emissive baseMode baseInfo binding.LayerMode binding.LayerTile light cameraPos binding.ChannelRole binding.RoughBinding binding.MetalBinding
    do SDL.DrawGPUIndexedPrimitives(renderPass, uint32 template.IndexCount, uint32 rootCount, 0u, 0, 0u)
