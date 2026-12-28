module GltfTests

open System
open System.IO
open System.Numerics
open Xunit
open Gltf

// Locate a checked-in asset by walking up from the test output directory.
let private findAsset (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists(candidate) then Some candidate
        else if dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo(AppContext.BaseDirectory)) 0 with
    | Some p -> p
    | None -> failwithf "%s not found relative to the test output directory" relative

[<Fact>]
let ``load parses the Island environment`` () =
    let m = Gltf.load (findAsset "assets/environments/Island/Island.gltf")
    Assert.Equal(1, m.Submeshes.Length)
    let sub = m.Submeshes.[0]
    Assert.Equal(65478, sub.Positions.Length / 3)
    Assert.Equal(65478, sub.Normals.Length / 3)
    Assert.Equal(65478, sub.Uvs.Length / 2)
    Assert.True(sub.Indices.Length % 3 = 0)
    // no material -> the submesh references none; no materials are defined.
    Assert.Equal(-1, sub.Material)
    Assert.Empty(m.Materials)

[<Fact>]
let ``load reports a cyclic node graph rather than overflowing the stack`` () =
    // spec 080, US7: a node that is its own ancestor is a reported error, not an uncatchable stack overflow.
    let tmp = Path.Combine(Path.GetTempPath(), sprintf "sugoi-gltf-%s.gltf" (Guid.NewGuid().ToString("N")))
    File.WriteAllText(tmp, """{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"name":"a","children":[1]},{"name":"b","children":[0]}]}""")
    try
        let raised =
            try Gltf.load tmp |> ignore; false
            with _ -> true
        Assert.True(raised)
    finally
        File.Delete tmp

[<Fact>]
let ``load parses the multi-primitive Beech prop`` () =
    let m = Gltf.load (findAsset "assets/props/Beech/Beech.gltf")
    Assert.Equal(2, m.Submeshes.Length)
    let bark = m.Submeshes.[0]
    let leaves = m.Submeshes.[1]
    Assert.Equal(131015, bark.Positions.Length / 3)
    Assert.Equal(230832, leaves.Positions.Length / 3)
    // Bark has an explicit baseColorFactor (black) and an emissive texture; the
    // leaves have no factor (white), a normal map, an albedo map, and a
    // metallic-roughness map.
    Assert.Equal(2, m.Materials.Length)
    Assert.Equal(0, bark.Material)
    Assert.Equal(1, leaves.Material)
    let barkMat = m.Materials.[0]
    let leavesMat = m.Materials.[1]
    Assert.Equal(System.Numerics.Vector4(0.0f, 0.0f, 0.0f, 1.0f), barkMat.BaseColor)
    Assert.Equal(System.Numerics.Vector4(1.0f, 1.0f, 1.0f, 1.0f), leavesMat.BaseColor)
    Assert.Equal(1.0f, barkMat.Metallic)   // default metallicFactor
    Assert.Equal(1.0f, barkMat.Roughness)  // default roughnessFactor
    Assert.Equal(0.0f, leavesMat.Metallic) // explicit metallicFactor
    Assert.Equal(Some { Uri = "textures/SingleBeechNormal.png" }, leavesMat.NormalTexture)
    Assert.Equal(Some { Uri = "textures/SingleBeechColour-SingleBeechOpacity2.png" }, leavesMat.AlbedoTexture)
    Assert.Equal(Some { Uri = "textures/SingleBeechRoughness.png" }, leavesMat.MetallicRoughnessTexture)
    Assert.Equal(None, leavesMat.EmissiveTexture)
    Assert.Equal(Some { Uri = "textures/Bark001_2K-JPG_Color.jpg" }, barkMat.EmissiveTexture)
    Assert.Equal(None, barkMat.AlbedoTexture)

[<Fact>]
let ``load rejects a non-glTF file`` () =
    let tmp = Path.GetTempFileName()
    try
        File.WriteAllText(tmp, "this is not json")
        let failed =
            try Gltf.load tmp |> ignore; false
            with _ -> true
        Assert.True(failed)
    finally
        File.Delete(tmp)

[<Fact>]
let ``load rejects a data-URI embedded image`` () =
    let tmp = Directory.CreateTempSubdirectory "sugoi-gltf-"
    try
        let json = """{"images": [{"uri": "data:image/png;base64,AAAA"}]}"""
        let gltfPath = Path.Combine(tmp.FullName, "test.gltf")
        File.WriteAllText(gltfPath, json)
        let failed =
            try Gltf.load gltfPath |> ignore; false
            with _ -> true
        Assert.True(failed)
    finally
        tmp.Delete(recursive = true)

[<Fact>]
let ``load emits one part per mesh node with a world transform and submesh range`` () =
    let m = Gltf.load (findAsset "assets/environments/Island/Island.gltf")
    Assert.Equal(1, m.Parts.Length)
    let part = m.Parts.[0]
    Assert.Equal(0, part.SubmeshIndex)
    Assert.Equal(1, part.SubmeshCount)
    // The island node's uniform scale (~32.496) lives in the part transform; the
    // submesh positions stay local (un-scaled unit plane).
    let sx = MathF.Sqrt(part.World.M11 * part.World.M11 + part.World.M12 * part.World.M12 + part.World.M13 * part.World.M13)
    Assert.True(abs (sx - 32.496166f) < 0.001f)
    let sub = m.Submeshes.[0]
    let mutable maxAbs = 0.0f
    for i in 0 .. sub.Positions.Length - 1 do
        maxAbs <- max maxAbs (abs sub.Positions.[i])
    Assert.True(maxAbs <= 1.0f + 0.001f)

[<Fact>]
let ``load spans a multi-primitive mesh as one part`` () =
    let m = Gltf.load (findAsset "assets/props/Beech/Beech.gltf")
    Assert.Equal(1, m.Parts.Length)
    Assert.Equal(0, m.Parts.[0].SubmeshIndex)
    Assert.Equal(2, m.Parts.[0].SubmeshCount)
    Assert.Equal(Matrix4x4.Identity, m.Parts.[0].World)

[<Fact>]
let ``load composes parent and child node transforms in row-vector order`` () =
    let tmp = Directory.CreateTempSubdirectory "sugoi-gltf-"
    try
        // Parent: rotate 90° about Y then translate (10,0,0). Child: translate
        // (0,0,5) in parent space -> world (15,0,0).
        let bin =
            use ms = new MemoryStream()
            use bw = new BinaryWriter(ms)
            for v in [| 0.0f; 0.0f; 0.0f; 1.0f; 0.0f; 0.0f; 0.0f; 1.0f; 0.0f |] do
                bw.Write(v)
            ms.ToArray()
        File.WriteAllBytes(Path.Combine(tmp.FullName, "test.bin"), bin)
        let json =
            """{
              "asset": {"version": "2.0"},
              "scene": 0,
              "scenes": [{"nodes": [0]}],
              "nodes": [
                {"name": "parent", "children": [1], "rotation": [0, 0.7071067811865476, 0, 0.7071067811865476], "translation": [10, 0, 0]},
                {"name": "child", "mesh": 0, "translation": [0, 0, 5]}
              ],
              "meshes": [{"name": "tri", "primitives": [{"attributes": {"POSITION": 0}}]}],
              "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3"}],
              "bufferViews": [{"buffer": 0, "byteLength": 36, "byteOffset": 0}],
              "buffers": [{"byteLength": 36, "uri": "test.bin"}]
            }"""
        let gltfPath = Path.Combine(tmp.FullName, "test.gltf")
        File.WriteAllText(gltfPath, json)

        let m = Gltf.load gltfPath
        Assert.Equal(1, m.Parts.Length)
        let child = m.Parts.[0]
        Assert.Equal("child", child.Name)
        let mutable s = Vector3.Zero
        let mutable q = Quaternion.Identity
        let mutable t = Vector3.Zero
        Matrix4x4.Decompose(child.World, &s, &q, &t) |> ignore
        Assert.True(Vector3.Distance(t, Vector3(15.0f, 0.0f, 0.0f)) < 0.001f)
    finally
        tmp.Delete(recursive = true)

// ── bounds helpers (spec 113) ──

[<Fact>]
let ``boundsValid rejects inverted and non-finite boxes`` () =
    Assert.True(Gltf.boundsValid { Min = Vector3(-1.0f); Max = Vector3(1.0f) })
    Assert.False(Gltf.boundsValid { Min = Vector3(1.0f); Max = Vector3(-1.0f) })
    Assert.False(Gltf.boundsValid { Min = Vector3(System.Single.NaN, 0.0f, 0.0f); Max = Vector3.One })
    Assert.False(Gltf.boundsValid { Min = Vector3.Zero; Max = Vector3(System.Single.PositiveInfinity, 1.0f, 1.0f) })

let private cornerBounds (m : Matrix4x4) (b : Gltf.Bounds) : Gltf.Bounds =
    let mutable minV = Vector3(System.Single.PositiveInfinity)
    let mutable maxV = Vector3(System.Single.NegativeInfinity)
    for i in 0 .. 7 do
        let x = if (i &&& 1) = 0 then b.Min.X else b.Max.X
        let y = if (i &&& 2) = 0 then b.Min.Y else b.Max.Y
        let z = if (i &&& 4) = 0 then b.Min.Z else b.Max.Z
        let p = Vector3.Transform(Vector3(x, y, z), m)
        minV <- Vector3.Min(minV, p)
        maxV <- Vector3.Max(maxV, p)
    { Min = minV; Max = maxV }

let private assertBoundsNear (expected : Gltf.Bounds) (actual : Gltf.Bounds) : unit =
    Assert.True((expected.Min - actual.Min).Length() < 1e-3f, sprintf "min expected %A got %A" expected.Min actual.Min)
    Assert.True((expected.Max - actual.Max).Length() < 1e-3f, sprintf "max expected %A got %A" expected.Max actual.Max)

[<Fact>]
let ``transformBounds matches corner min-max for rotation non-uniform and negative scale`` () =
    let b : Gltf.Bounds = { Min = Vector3(1.0f, 2.0f, 3.0f); Max = Vector3(4.0f, 6.0f, 8.0f) }
    let cases =
        [ Matrix4x4.Identity
          Matrix4x4.CreateTranslation(Vector3(10.0f, -3.0f, 2.0f))
          Matrix4x4.CreateScale(2.0f, 0.5f, 3.0f) * Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.3f, 0.7f) * Matrix4x4.CreateTranslation(Vector3(-1.0f, 4.0f, 0.5f))
          Matrix4x4.CreateScale(-1.0f, 2.0f, 0.5f) * Matrix4x4.CreateFromAxisAngle(Vector3.UnitZ, 1.1f) ]
    for m in cases do
        assertBoundsNear (cornerBounds m b) (Gltf.transformBounds m b)

// ── material alpha parsing (spec 116) ──

let private withTempGltf (json: string) (body: string -> unit) : unit =
    let tmp = Directory.CreateTempSubdirectory "sugoi-gltf-alpha-"
    try
        let path = Path.Combine(tmp.FullName, "test.gltf")
        File.WriteAllText(path, json)
        body path
    finally
        tmp.Delete(recursive = true)

[<Fact>]
let ``pane finish is optional and independent of the close glass colour`` () =
    let json = """{"asset":{"version":"2.0"},"materials":[{},{"alphaMode":"BLEND","extras":{"sugoiPaneFinish":[0.105,0.235,0.32,0.5]}}]}"""
    withTempGltf json (fun path ->
        let materials = (Gltf.load path).Materials
        Assert.True(materials.[0].PaneFinish.IsNone)
        Assert.Equal(Vector4.One, materials.[1].BaseColor)
        Assert.Equal(Vector4(0.105f, 0.235f, 0.32f, 0.5f), materials.[1].PaneFinish.Value))

[<Fact>]
let ``load parses alpha mode default blend and base colour alpha`` () =
    let json =
        """{"asset":{"version":"2.0"},"materials":[
            {"name":"opaque","pbrMetallicRoughness":{"baseColorFactor":[0.2,0.3,0.4,0.5]}},
            {"name":"glass","alphaMode":"BLEND"}]}"""
    withTempGltf json (fun path ->
        let m = Gltf.load path
        Assert.Equal(2, m.Materials.Length)
        let opaqueMat = m.Materials.[0]
        Assert.Equal(Opaque, opaqueMat.AlphaMode)
        Assert.Equal(0.5f, opaqueMat.BaseColor.W)
        Assert.Equal(0.5f, opaqueMat.AlphaCutoff)
        let glassMat = m.Materials.[1]
        Assert.Equal(Blend, glassMat.AlphaMode)
        Assert.Equal(1.0f, glassMat.BaseColor.W)
        Assert.Equal(0.5f, glassMat.AlphaCutoff))

[<Fact>]
let ``load parses mask alpha mode cutoff and rejects unknown alpha mode`` () =
    let maskJson =
        """{"asset":{"version":"2.0"},"materials":[
            {"name":"cut","alphaMode":"MASK","alphaCutoff":0.25},
            {"name":"maskdefault","alphaMode":"MASK"}]}"""
    withTempGltf maskJson (fun path ->
        let m = Gltf.load path
        Assert.Equal(Mask, m.Materials.[0].AlphaMode)
        Assert.Equal(0.25f, m.Materials.[0].AlphaCutoff)
        Assert.Equal(Mask, m.Materials.[1].AlphaMode)
        Assert.Equal(0.5f, m.Materials.[1].AlphaCutoff))
    let badJson =
        """{"asset":{"version":"2.0"},"materials":[{"name":"badmaterial","alphaMode":"SORT_OF_BLEND"}]}"""
    withTempGltf badJson (fun path ->
        let message =
            try
                Gltf.load path |> ignore
                failwith "unsupported alphaMode should fail"
            with ex -> ex.Message
        Assert.Contains("badmaterial", message)
        Assert.Contains("SORT_OF_BLEND", message)
        Assert.Contains("unsupported alphaMode", message))

// ── material sidedness parsing (spec 119) ──

[<Fact>]
let ``load parses doubleSided and defaults an omitted declaration to single-sided`` () =
    let json =
        """{"asset":{"version":"2.0"},"materials":[
            {"name":"defaulted"},
            {"name":"front","doubleSided":false},
            {"name":"both","doubleSided":true}]}"""
    withTempGltf json (fun path ->
        let m = Gltf.load path
        Assert.Equal(3, m.Materials.Length)
        Assert.False(m.Materials.[0].DoubleSided)
        Assert.False(m.Materials.[1].DoubleSided)
        Assert.True(m.Materials.[2].DoubleSided))

[<Fact>]
let ``load rejects a malformed doubleSided with the material identity and raw value`` () =
    let cases =
        [ "string", "\"yes\""
          "number", "1"
          "null", "null" ]
    for (label, raw) in cases do
        let json = sprintf """{"asset":{"version":"2.0"},"materials":[{"name":"badside","doubleSided":%s}]}""" raw
        withTempGltf json (fun path ->
            let message =
                try
                    Gltf.load path |> ignore
                    failwithf "%s doubleSided should fail" label
                with ex -> ex.Message
            Assert.Contains("badside", message)
            Assert.Contains("invalid doubleSided", message)
            Assert.Contains(raw.Trim('"'), message))

// ── scene bounds metadata (spec 118 US2) ──

let private boundsJson (accessors: string) (nodes: string) (meshes: string) (scenes: string) : string =
    sprintf
        """{"asset":{"version":"2.0"},"scene":0,"scenes":%s,"nodes":%s,"meshes":%s,"accessors":%s}"""
        scenes nodes meshes accessors

let private assertBoundsClose (expected: Gltf.Bounds) (actual: Gltf.Bounds) : unit =
    Assert.True((expected.Min - actual.Min).Length() < 1e-3f, sprintf "min expected %A got %A" expected.Min actual.Min)
    Assert.True((expected.Max - actual.Max).Length() < 1e-3f, sprintf "max expected %A got %A" expected.Max actual.Max)

[<Fact>]
let ``loadBounds unions transformed instanced scene nodes and ignores unreferenced meshes`` () =
    let json =
        boundsJson
            """[{"min":[0,0,0],"max":[1,2,3]},{"min":[0,0,0],"max":[9,9,9]}]"""
            """[{"mesh":0,"translation":[10,0,0]},{"children":[3]},{"mesh":0,"scale":[2,2,4],"translation":[-5,1,0]},{"mesh":1,"translation":[0,100,0]}]"""
            """[{"primitives":[{"attributes":{"POSITION":0}}]},{"primitives":[{"attributes":{"POSITION":1}}]}]"""
            """[{"nodes":[0,2]}]"""
    withTempGltf json (fun path ->
        let actual = Gltf.loadBounds path
        assertBoundsClose { Min = Vector3(-5.0f, 0.0f, 0.0f); Max = Vector3(11.0f, 5.0f, 12.0f) } actual)

[<Fact>]
let ``loadBounds applies parent rotation and child translation in row-vector order`` () =
    let json =
        boundsJson
            """[{"min":[0,0,0],"max":[1,2,3]}]"""
            """[{"children":[1],"rotation":[0,0.7071067811865476,0,0.7071067811865476],"translation":[10,0,0]},{"mesh":0,"translation":[0,0,5]}]"""
            """[{"primitives":[{"attributes":{"POSITION":0}}]}]"""
            """[{"nodes":[0]}]"""
    withTempGltf json (fun path ->
        let matrix =
            Matrix4x4.CreateTranslation(Vector3(0.0f, 0.0f, 5.0f))
            * Matrix4x4.CreateFromQuaternion(Quaternion(0.0f, 0.7071067811865476f, 0.0f, 0.7071067811865476f))
            * Matrix4x4.CreateTranslation(Vector3(10.0f, 0.0f, 0.0f))
        let local : Gltf.Bounds = { Min = Vector3(0.0f); Max = Vector3(1.0f, 2.0f, 3.0f) }
        let expected = cornerBounds matrix local
        assertBoundsClose expected (Gltf.loadBounds path))

[<Fact>]
let ``loadBounds ignores an unreferenced mesh with missing bounds`` () =
    let json =
        boundsJson
            """[{"min":[0,0,0],"max":[1,2,3]},{"count":3,"type":"VEC3"}]"""
            """[{"mesh":0}]"""
            """[{"primitives":[{"attributes":{"POSITION":0}}]},{"primitives":[{"attributes":{"POSITION":1}}]}]"""
            """[{"nodes":[0]}]"""
    withTempGltf json (fun path ->
        let actual = Gltf.loadBounds path
        assertBoundsClose { Min = Vector3(0.0f); Max = Vector3(1.0f, 2.0f, 3.0f) } actual)

[<Fact>]
let ``loadBounds fails loudly for missing or invalid POSITION bounds and non-triangle primitives`` () =
    let missing = boundsJson """[{"count":3,"type":"VEC3"}]""" """[{"mesh":0}]""" """[{"primitives":[{"attributes":{"POSITION":0}}]}]""" """[{"nodes":[0]}]"""
    let inverted = boundsJson """[{"min":[2,0,0],"max":[1,3,3]}]""" """[{"mesh":0}]""" """[{"primitives":[{"attributes":{"POSITION":0}}]}]""" """[{"nodes":[0]}]"""
    let nonTriangle = boundsJson """[{"min":[0,0,0],"max":[1,1,1]}]""" """[{"mesh":0}]""" """[{"primitives":[{"mode":1,"attributes":{"POSITION":0}}]}]""" """[{"nodes":[0]}]"""
    for (label, json) in [ "missing bounds", missing; "inverted", inverted; "non-triangle", nonTriangle ] do
        withTempGltf json (fun path ->
            let raised =
                try Gltf.loadBounds path |> ignore; false
                with _ -> true
            Assert.True(raised, sprintf "expected %s to fail" label))

[<Fact>]
let ``loadBounds fails loudly for a node matrix a cycle and an asset with no rendered geometry`` () =
    let matrixNode = boundsJson """[{"min":[0,0,0],"max":[1,1,1]}]""" """[{"matrix":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],"mesh":0}]""" """[{"primitives":[{"attributes":{"POSITION":0}}]}]""" """[{"nodes":[0]}]"""
    let cycle = boundsJson """[{"min":[0,0,0],"max":[1,1,1]}]""" """[{"children":[1]},{"children":[0]}]""" """[]""" """[{"nodes":[0]}]"""
    let noGeometry = boundsJson """[]""" """[{}]""" """[]""" """[{"nodes":[0]}]"""
    for (label, json) in [ "matrix", matrixNode; "cycle", cycle; "no geometry", noGeometry ] do
        withTempGltf json (fun path ->
            let raised =
                try Gltf.loadBounds path |> ignore; false
                with _ -> true
            Assert.True(raised, sprintf "expected %s to fail" label))

[<Fact>]
let ``loadBounds fails on non-finite node transforms and overflowing bounds`` () =
    let overflowing =
        boundsJson
            """[{"min":[0,0,0],"max":[3e38,3e38,3e38]}]"""
            """[{"mesh":0,"scale":[3e38,3e38,3e38]}]"""
            """[{"primitives":[{"attributes":{"POSITION":0}}]}]"""
            """[{"nodes":[0]}]"""
    let nonFiniteTranslation =
        boundsJson
            """[{"min":[0,0,0],"max":[1,1,1]}]"""
            """[{"mesh":0,"translation":[3e38,3e38,3e38],"scale":[3e38,3e38,3e38]}]"""
            """[{"primitives":[{"attributes":{"POSITION":0}}]}]"""
            """[{"nodes":[0]}]"""
    for (label, json) in [ "overflowing", overflowing; "non-finite translation", nonFiniteTranslation ] do
        withTempGltf json (fun path ->
            let raised =
                try Gltf.loadBounds path |> ignore; false
                with _ -> true
            Assert.True(raised, sprintf "expected %s to fail" label))

[<Fact>]
let ``loadBounds reads the Island scene bounds from JSON metadata`` () =
    let bounds = Gltf.loadBounds (findAsset "assets/environments/Island/Island.gltf")
    Assert.True(Gltf.boundsValid bounds)
    Assert.True(bounds.Max.X - bounds.Min.X > 1.0f)
