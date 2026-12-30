module StaticMesh

// Static GPU vertex/index buffers + draw for unskinned geometry (environments
// and props). The vertex buffer is position + normal + uv (32-byte stride),
// uploaded once at create; no blend attributes, no bone storage buffer. Draw is
// instanced: the caller binds the static pipeline, pushes the shared viewProj
// uniform and the surface's material binding (render/SurfaceBinding.fs), while
// per-instance model/normal transforms come from a second vertex buffer slot
// (see render/InstanceBuffer.fs).

open System
open System.IO
open SDL3
open Gpu

// ── GPU buffers ──

[<Struct>]
type StaticMesh =
    { Device : Gpu.Device
      VertexBuffer : Gpu.Buffer
      IndexBuffer : Gpu.Buffer
      IndexCount : int
      VertexBinding : SDL.GPUBufferBinding array  // [0] mesh vertices, [1] instance transforms
      IndexBinding : SDL.GPUBufferBinding }

// Interleave the static vertex data into a 32-byte stride buffer:
// float3 position (12) + float3 normal (12) + float2 uv (8).
let private interleave (positions: float32 array) (normals: float32 array) (uvs: float32 array) : byte array =
    let vertexCount = positions.Length / 3
    use ms = new MemoryStream(vertexCount * 32)
    use bw = new BinaryWriter(ms)
    for v in 0 .. vertexCount - 1 do
        let p = v * 3
        let u = v * 2
        do bw.Write(positions.[p]); bw.Write(positions.[p + 1]); bw.Write(positions.[p + 2])
        do bw.Write(normals.[p]); bw.Write(normals.[p + 1]); bw.Write(normals.[p + 2])
        do bw.Write(uvs.[u]); bw.Write(uvs.[u + 1])
    ms.ToArray()

let create (batch: Gpu.UploadBatch) (device: Gpu.Device) (positions: float32 array) (normals: float32 array) (uvs: float32 array) (indices: int array) : StaticMesh =
    let vertexBytes = interleave positions normals uvs

    let vertexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Vertex (uint32 vertexBytes.Length) batch.Stats
    let indexBuffer = createBuffer device SDL.GPUBufferUsageFlags.Index (uint32 (indices.Length * 4)) batch.Stats

    // Record the two uploads into the caller's batch: they are submitted once for the whole asset
    // (spec 052), not one command buffer per buffer.
    Gpu.recordBuffer batch vertexBuffer vertexBytes
    let indexBytes = Array.zeroCreate<byte> (indices.Length * 4)
    do Buffer.BlockCopy(indices, 0, indexBytes, 0, indices.Length * 4)
    Gpu.recordBuffer batch indexBuffer indexBytes

    let mutable indexBinding = SDL.GPUBufferBinding()
    indexBinding.Buffer <- indexBuffer
    indexBinding.Offset <- 0u

    { Device = device
      VertexBuffer = vertexBuffer
      IndexBuffer = indexBuffer
      IndexCount = indices.Length
      VertexBinding = Array.zeroCreate<SDL.GPUBufferBinding> 2
      IndexBinding = indexBinding }

// Release the submesh's vertex and index buffers.
let release (m: StaticMesh) : unit =
    releaseBuffer m.Device m.VertexBuffer
    releaseBuffer m.Device m.IndexBuffer

// ── instanced draw ──

// Bind the mesh vertices (slot 0), the caller's instance range (slot 1), and the
// index buffer, then issue an indexed instanced draw. The static pipeline, shared
// viewProj uniform and material binding are the caller's (see render/SurfaceBinding.fs).
let drawInstanced (m: StaticMesh) (renderPass: Gpu.RenderPass) (cmd: Gpu.CommandBuffer) (instanceBinding: SDL.GPUBufferBinding) (instanceCount: uint32) : unit =
    let bindings = m.VertexBinding
    bindings.[0].Buffer <- m.VertexBuffer
    bindings.[0].Offset <- 0u
    bindings.[1] <- instanceBinding
    do SDL.BindGPUVertexBuffers(renderPass, 0u, bindings, 2u)

    let mutable indexBinding = m.IndexBinding
    do SDL.BindGPUIndexBuffer(renderPass, &indexBinding, SDL.GPUIndexElementSize.IndexElementSize32Bit)
    do SDL.DrawGPUIndexedPrimitives(renderPass, uint32 m.IndexCount, instanceCount, 0u, 0, 0u)
