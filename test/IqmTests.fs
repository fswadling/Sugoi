module IqmTests

open System
open System.IO
open System.Numerics
open Xunit
open Iqm
open TestSupport

// Locate the checked-in Akane IQM by walking up from the test output directory.
let private findAkane () : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, "assets", "actors", "Akane", "Akane.iqm")
        if File.Exists(candidate) then Some candidate
        else if dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo(AppContext.BaseDirectory)) 0 with
    | Some p -> p
    | None -> failwith "Akane.iqm not found relative to the test output directory"

[<Fact>]
let ``load parses the Akane IQM model`` () =
    let m = Iqm.load (findAkane ())
    Assert.Equal(40793, m.Positions.Length / 3)
    Assert.Equal(58346, m.Triangles.Length / 3)
    Assert.Equal(161, m.Joints.Length)
    Assert.Equal(161, m.Poses.Length)
    Assert.Equal(51, m.Anims.Length)
    Assert.Equal(1051, m.NumFrameChannels)
    // F-35: frame channels are narrowed to `uint16` and the retained fields still address their data.
    let channels : uint16 array = m.FrameChannels
    Assert.Equal(6960 * 1051, channels.Length)
    Assert.Equal(m.Poses.Length, m.PoseChannelOffsets.Length)
    for mesh in m.Meshes do
        Assert.True(mesh.FirstTriangle >= 0 && mesh.NumTriangles > 0)
        Assert.True((mesh.FirstTriangle + mesh.NumTriangles) * 3 <= m.Triangles.Length)
    // (`Tangents`, `FirstVertex`, `NumVertices` and `numText` were dropped; the compiler enforces
    // that no caller reads them.)
    Assert.True(Option.isSome m.Normals)
    Assert.True(Option.isSome m.Uvs)
    Assert.True(Option.isSome m.BlendIndices)
    Assert.True(Option.isSome m.BlendWeights)

    // Blend indices/weights are raw ubyte arrays (40793 vertices * 4 influences).
    let indices = Option.get m.BlendIndices
    let weights = Option.get m.BlendWeights
    Assert.Equal(40793 * 4, indices.Length)
    Assert.Equal(40793 * 4, weights.Length)

    // The model splits into 20 meshes; each IQM `material` field is a texture
    // name (not an index), naming the albedo PNG for that mesh.
    Assert.Equal(20, m.Meshes.Length)
    Assert.Equal("uniform00.png", m.Meshes.[0].Material)
    Assert.Equal("uniform19.png", m.Meshes.[19].Material)
    Assert.Equal("Face", m.Meshes.[0].Name)
    Assert.Equal("Body", m.Meshes.[7].Name)
    Assert.Equal("Hair", m.Meshes.[15].Name)

[<Fact>]
let ``load rejects a non-IQM file`` () =
    let tmp = Path.GetTempFileName()
    try
        File.WriteAllText(tmp, "this is not an iqm file")
        let failed =
            try Iqm.load tmp |> ignore; false
            with _ -> true
        Assert.True(failed)
    finally
        File.Delete(tmp)

// ── the outline's smoothed normals (spec 041) ──



[<Fact>]
let ``smoothNormals welds coincident vertices to one averaged direction`` () =
    // A cube corner: three vertices at the same position carry the three face normals. Their average
    // is the corner diagonal, and all three must share it — that is what closes the outline's seam.
    let positions = [| 1.0f; 1.0f; 1.0f;  1.0f; 1.0f; 1.0f;  1.0f; 1.0f; 1.0f |]
    let normals = [| 1.0f; 0.0f; 0.0f;  0.0f; 1.0f; 0.0f;  0.0f; 0.0f; 1.0f |]
    let s = smoothNormals positions normals
    let expected = Vector3.Normalize(Vector3(1.0f, 1.0f, 1.0f))
    for v in 0 .. 2 do
        assertVec3 1e-4f expected (Vector3(s.[v * 3], s.[v * 3 + 1], s.[v * 3 + 2]))

[<Fact>]
let ``smoothNormals leaves separated vertices with their own normal`` () =
    let positions = [| 0.0f; 0.0f; 0.0f;  1.0f; 0.0f; 0.0f;  0.0f; 1.0f; 0.0f |]
    let normals = [| 0.0f; 0.0f; 1.0f;  1.0f; 0.0f; 0.0f;  0.0f; 1.0f; 0.0f |]
    let s = smoothNormals positions normals
    assertVec3 1e-4f (Vector3(0.0f, 0.0f, 1.0f)) (Vector3(s.[0], s.[1], s.[2]))
    assertVec3 1e-4f (Vector3(1.0f, 0.0f, 0.0f)) (Vector3(s.[3], s.[4], s.[5]))
    assertVec3 1e-4f (Vector3(0.0f, 1.0f, 0.0f)) (Vector3(s.[6], s.[7], s.[8]))

[<Fact>]
let ``smoothNormals falls back to the vertex normal when a bucket cancels out`` () =
    // Two coincident vertices with opposing normals sum to zero; each must keep its own unit normal
    // rather than collapsing to a zero extrusion direction.
    let positions = [| 0.0f; 0.0f; 0.0f;  0.0f; 0.0f; 0.0f |]
    let normals = [| 1.0f; 0.0f; 0.0f;  -1.0f; 0.0f; 0.0f |]
    let s = smoothNormals positions normals
    assertVec3 1e-4f (Vector3(1.0f, 0.0f, 0.0f)) (Vector3(s.[0], s.[1], s.[2]))
    assertVec3 1e-4f (Vector3(-1.0f, 0.0f, 0.0f)) (Vector3(s.[3], s.[4], s.[5]))

[<Fact>]
let ``smoothNormals returns one unit vector per vertex on the real asset`` () =
    let m = Iqm.load (findAkane ())
    let s = smoothNormals m.Positions (Option.get m.Normals)
    Assert.Equal(m.Positions.Length, s.Length)
    for v in 0 .. s.Length / 3 - 1 do
        let len = MathF.Sqrt(s.[v * 3] * s.[v * 3] + s.[v * 3 + 1] * s.[v * 3 + 1] + s.[v * 3 + 2] * s.[v * 3 + 2])
        Assert.True(abs (len - 1.0f) < 1e-3f, sprintf "vertex %d has a non-unit direction (len %f)" v len)

// ── IQM extensions (spec 109) ──

[<Fact>]
let ``extensions are empty without an extension and decoding stays unchanged`` () =
    let positions = [| 1f; 2f; 3f |]
    let anims = [| "Idle", 2 |]
    let bytes = iqmBytes positions anims
    Assert.Empty(Iqm.extensions bytes)
    let model = Iqm.decode bytes
    Assert.Equal<float32 array>(positions, model.Positions)
    Assert.Equal(1, model.Anims.Length)
    Assert.Equal("Idle", model.Anims.[0].Name)
    Assert.Equal(2, model.Anims.[0].NumFrames)

[<Fact>]
let ``extensions walk unknown and Sugoi nodes while decoding ignores them`` () =
    let positions = [| 1f; 2f; 3f |]
    let anims = [| "Idle", 2 |]
    let payload = [| 1uy; 2uy; 3uy; 4uy; 5uy; 6uy; 7uy; 8uy |]
    let withForeign = appendExtension (fourCC "OTHR") payload (iqmBytes positions anims)
    let withBoth = appendExtension sugmFourCC payload withForeign
    let extensions = Iqm.extensions withBoth
    Assert.Equal(2, extensions.Length)
    Assert.Equal(fourCC "OTHR", extensions.[0].Name)
    Assert.Equal(sugmFourCC, extensions.[1].Name)
    for extension in extensions do
        Assert.Equal(payload.Length, extension.Length)
        Assert.Equal(0, extension.Offset % 16)
        Assert.Equal<byte array>(payload, withBoth.[extension.Offset .. extension.Offset + extension.Length - 1])
    let model = Iqm.decode withBoth
    Assert.Equal<float32 array>(positions, model.Positions)
    Assert.Equal(1, model.Anims.Length)
    Assert.Equal(2, model.Anims.[0].NumFrames)

[<Fact>]
let ``extensions reject malformed truncated cyclic and out-of-bounds nodes`` () =
    let positions = [| 0f; 0f; 0f |]
    let baseBytes = iqmBytes positions [| "Idle", 1 |]
    let payload = [| 0uy; 0uy; 0uy; 0uy |]
    let withForeign = appendExtension (fourCC "OTHR") payload baseBytes
    let nodeOffset = int (BitConverter.ToUInt32(withForeign, 120))
    let payloadOffset = int (BitConverter.ToUInt32(withForeign, nodeOffset + 8))
    let reject (label: string) (bytes: byte array) =
        let error = Assert.ThrowsAny<Exception>(fun () -> Iqm.extensions bytes |> ignore)
        Assert.Contains(label, error.Message)
    let badTable = Array.copy withForeign
    writeUInt32 badTable 116 0u
    writeUInt32 badTable 120 (uint32 nodeOffset)
    reject "invalid extension table" badTable
    let beyond = Array.copy withForeign
    writeUInt32 beyond 120 (uint32 beyond.Length)
    reject "invalid extension node" beyond
    let truncated = Array.copy withForeign
    writeUInt32 truncated 120 (uint32 (truncated.Length - 8))
    reject "invalid extension node" truncated
    let cycle = Array.copy withForeign
    writeUInt32 cycle 116 2u
    writeUInt32 cycle (nodeOffset + 12) (uint32 nodeOffset)
    reject "invalid extension node" cycle
    let dangling = Array.copy withForeign
    writeUInt32 dangling (nodeOffset + 12) (uint32 nodeOffset)
    reject "invalid extension list" dangling
    let outOfBounds = Array.copy withForeign
    writeUInt32 outOfBounds (nodeOffset + 4) (uint32 (payload.Length + 1000))
    reject "invalid extension data" outOfBounds
    let unaligned = Array.copy withForeign
    writeUInt32 unaligned (nodeOffset + 8) (uint32 (payloadOffset + 1))
    reject "invalid extension data" unaligned
    let fourAligned = Array.copy withForeign
    writeUInt32 fourAligned (nodeOffset + 8) (uint32 (payloadOffset - 4))
    reject "invalid extension data" fourAligned

[<Fact>]
let ``the shipped Akane model carries one SUGM extension and still decodes`` () =
    let bytes = File.ReadAllBytes(findAkane ())
    let extensions = Iqm.extensions bytes
    Assert.Equal(1, extensions.Length)
    Assert.Equal(sugmFourCC, extensions.[0].Name)
    Assert.Equal(0, extensions.[0].Offset % 16)
    let m = Iqm.decode bytes
    Assert.Equal(40793, m.Positions.Length / 3)
    Assert.Equal(51, m.Anims.Length)
