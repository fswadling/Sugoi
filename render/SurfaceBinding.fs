module SurfaceBinding

// Static surface bindings (spec 123): pack the material/light uniforms for one resolved technique
// and bind its samplers. Geometry binding and the indexed draw stay in StaticMesh; the pipeline is
// selected by the batch. Static PBR/cel push 128 bytes (eight vec4s); window variants append the
// optional finish vector at 128 and push 144 bytes.

open System.Numerics
open SDL3
open Gpu
open Texture
open Surface

// ── fragment uniform packing ──

// Reusable fragment-uniform staging for one draw; a single render thread writes and pushes it.
let private staging = Array.zeroCreate<byte> 320

let private alphaModeCode (mode: Gltf.AlphaMode) : float32 =
    match mode with
    | Gltf.Opaque -> 0.0f
    | Gltf.Mask -> 1.0f
    | Gltf.Blend -> 2.0f

let samplerCount (technique: Technique) : uint32 =
    match technique with
    | StaticCel | StaticWindowCel | StaticDiagnostic | ActorCel | ActorOutline -> 1u
    | StaticPbr | StaticWindowPbr -> 4u
    | StaticTextureCel -> 3u
    | StaticTexturePbr -> 5u
    | StaticLayeredCel -> 7u
    | StaticLayeredPbr -> 11u

/// Fixed conspicuous diagnostic material for the engine-owned missing-shader presentation.
let diagnosticMaterial (material: Material) : Material =
    { material with
        BaseColor = Surface.diagnosticBaseColor
        Metallic = 0.0f
        Roughness = 1.0f
        Emissive = Vector3.Zero
        HasAlbedo = false
        HasNormal = false
        HasMetallicRoughness = false
        HasEmissive = false
        NormalTwoComponent = false
        AlphaMode = Gltf.Opaque
        AlphaCutoff = 0.5f
        DoubleSided = false }

/// Pack and push the static fragment uniform block for a technique; window variants append finish.
let push (cmd: CommandBuffer) (technique: Technique) (material: Material) (light: Light) (cameraPos: Vector3) : unit =
    let material = if technique = StaticDiagnostic then diagnosticMaterial material else material
    let bytes = staging
    do writeVector4 bytes 0 material.BaseColor
    do writeVector4 bytes 16 (Vector4(material.Metallic, material.Roughness, material.AlphaCutoff, alphaModeCode material.AlphaMode))
    do writeVector4 bytes 32 (Vector4(material.Emissive, 0.0f))
    let hasAlbedo = if material.HasAlbedo then 1.0f else 0.0f
    let normalMode = if material.HasNormal then (if material.NormalTwoComponent then 2.0f else 1.0f) else 0.0f
    let hasMR = if material.HasMetallicRoughness then 1.0f else 0.0f
    let hasEmissive = if material.HasEmissive then 1.0f else 0.0f
    do writeVector4 bytes 48 (Vector4(hasAlbedo, normalMode, hasMR, hasEmissive))
    do writeVector4 bytes 64 (Vector4(light.Direction, 0.0f))
    do writeVector4 bytes 80 (Vector4(light.Color, 0.0f))
    do writeVector4 bytes 96 (Vector4(light.Ambient, 0.0f))
    do writeVector4 bytes 112 (Vector4(cameraPos, 0.0f))
    let window = Surface.isWindow technique
    if window then
        do writeVector4 bytes 128 (defaultArg material.PaneFinish (Vector4(0.0f, 0.0f, 0.0f, -1.0f)))
    let length = if window then 144 else 128
    do SDL.PushGPUFragmentUniformData(cmd, 0u, bytes, uint32 length)

// ── sampler binding ──

/// The first vec4 of the texture-surface material uniform.
let textureMode (normalMode: float32) (hasEmissive: bool) (hasRoughness: bool) (hasMetallic: bool) : Vector4 =
    Vector4(normalMode, (if hasEmissive then 1.0f else 0.0f), (if hasRoughness then 1.0f else 0.0f), (if hasMetallic then 1.0f else 0.0f))

let pushTexture (cmd: CommandBuffer) (normalMode: float32) (hasEmissive: bool) (hasRoughness: bool) (hasMetallic: bool) (light: Light) (cameraPos: Vector3) : unit =
    let bytes = staging
    do writeVector4 bytes 0 (textureMode normalMode hasEmissive hasRoughness hasMetallic)
    do writeVector4 bytes 16 Vector4.Zero
    do writeVector4 bytes 32 Vector4.Zero
    do writeVector4 bytes 48 Vector4.Zero
    do writeVector4 bytes 64 (Vector4(light.Direction, 0.0f))
    do writeVector4 bytes 80 (Vector4(light.Color, 0.0f))
    do writeVector4 bytes 96 (Vector4(light.Ambient, 0.0f))
    do writeVector4 bytes 112 (Vector4(cameraPos, 0.0f))
    do SDL.PushGPUFragmentUniformData(cmd, 0u, bytes, 128u)

/// Bind the technique's samplers: albedo only for cel, all four for PBR.
let bind (renderPass: RenderPass) (technique: Technique) (material: Material) : unit =
    let count = samplerCount technique
    if technique = StaticDiagnostic && material.Bindings.Length = 0 then () else
    do SDL.BindGPUFragmentSamplers(renderPass, 0u, material.Bindings, count)

let bindTexture (renderPass: RenderPass) (technique: Technique) (bindings: SDL.GPUTextureSamplerBinding array) : unit =
    do SDL.BindGPUFragmentSamplers(renderPass, 0u, bindings, samplerCount technique)

/// Pack the 320-byte layered uniform block (20 vec4s) and push it for one draw group. Offsets
/// 0–271 are preserved; channel roles and PBR roughness/metallic bindings append at 272/288/304.
let pushLayered
    (cmd: CommandBuffer)
    (baseColor: Vector4)
    (factors: Vector4)
    (emissive: Vector4)
    (baseMode: Vector4)
    (baseInfo: Vector4)
    (layerMode: Vector4 array)
    (layerTile: Vector4 array)
    (light: Light)
    (cameraPos: Vector3)
    (channelRole: Vector4)
    (roughBinding: Vector4)
    (metalBinding: Vector4) : unit =
    let bytes = staging
    do writeVector4 bytes 0 baseColor
    do writeVector4 bytes 16 factors
    do writeVector4 bytes 32 emissive
    do writeVector4 bytes 48 baseMode
    do writeVector4 bytes 64 baseInfo
    for i in 0..3 do writeVector4 bytes (80 + i * 16) layerMode.[i]
    for i in 0..3 do writeVector4 bytes (144 + i * 16) layerTile.[i]
    do writeVector4 bytes 208 (Vector4(light.Direction, 0.0f))
    do writeVector4 bytes 224 (Vector4(light.Color, 0.0f))
    do writeVector4 bytes 240 (Vector4(light.Ambient, 0.0f))
    do writeVector4 bytes 256 (Vector4(cameraPos, 0.0f))
    do writeVector4 bytes 272 channelRole
    do writeVector4 bytes 288 roughBinding
    do writeVector4 bytes 304 metalBinding
    do SDL.PushGPUFragmentUniformData(cmd, 0u, bytes, 320u)

// ── pipeline selection ──

/// Select the static pipeline for a resolved technique, material alpha mode and facing class.
let staticPipeline (pipelines: StaticPipelineSet) (technique: Technique) (material: Material) (mirrored: bool) : Pipeline =
    let set =
        match technique with
        | StaticPbr ->
            if material.AlphaMode = Gltf.Blend then pipelines.PbrBlend else pipelines.PbrOpaque
        | StaticCel ->
            if material.AlphaMode = Gltf.Blend then pipelines.CelBlend else pipelines.CelOpaque
        | StaticWindowPbr -> pipelines.PbrWindow
        | StaticWindowCel -> pipelines.CelWindow
        | StaticTexturePbr -> pipelines.TexturePbrOpaque
        | StaticTextureCel -> pipelines.TextureCelOpaque
        | StaticLayeredPbr -> pipelines.LayeredPbrOpaque
        | StaticLayeredCel -> pipelines.LayeredCelOpaque
        | StaticDiagnostic -> pipelines.CelOpaque
        | ActorCel | ActorOutline ->
            invalidOp (sprintf "surface binding: technique %A is not a static technique" technique)
    if material.DoubleSided then set.DoubleSided
    elif mirrored then set.Mirrored
    else set.SingleSided

/// Select the separate skinned-actor pipeline for a resolved actor technique.
let actorPipeline (pipelines: ActorPipelineSet) (technique: Technique) : Pipeline =
    match technique with
    | ActorCel -> pipelines.Cel
    | ActorOutline -> pipelines.Outline
    | _ -> invalidOp (sprintf "surface binding: technique %A is not an actor technique" technique)
