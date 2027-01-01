module PaintStoreTests

open System
open System.IO
open System.Numerics
open Xunit
open TextureCompression
open TextureLibrary
open SDL3
open PaintStore
open SplatMap
open TestSupport

let private paintDirectoryRef = "paint"

let private image (width: int) (height: int) (revision: string) (pixels: byte array) : ArrayImage =
    { Width = width; Height = height; Pixels = pixels; Resource = "textures/test.png"; Revision = revision }

let private solid (width: int) (height: int) (r: byte) (g: byte) (b: byte) (a: byte) : byte array =
    Array.init (width * height * 4) (fun index ->
        match index % 4 with
        | 0 -> r
        | 1 -> g
        | 2 -> b
        | _ -> a)

[<Fact>]
let ``resample is deterministic and repeats identical dimensions`` () =
    let pixels = solid 2 2 10uy 20uy 30uy 255uy
    let same = resample 2 2 pixels 2 2
    Assert.Equal<byte[]>(pixels, same)
    Assert.False(obj.ReferenceEquals(pixels, same))
    let scaled = resample 2 2 pixels 4 4
    Assert.Equal(64, scaled.Length)
    Assert.Equal<byte[]>(scaled, resample 2 2 pixels 4 4)
    Assert.Equal(10uy, scaled.[0])
    Assert.Equal(30uy, scaled.[2])

[<Fact>]
let ``role matrix selects compressed or uncompressed formats consistently with sRGB rules`` () =
    let display8 = solid 8 8 128uy 128uy 255uy 255uy
    let display2 = solid 2 2 128uy 128uy 255uy 255uy
    Assert.Equal(Bc7Srgb, arrayFormat Albedo 8 8 [ display8 ])
    Assert.Equal(Bc7Srgb, arrayFormat Emissive 8 8 [ display8 ])
    Assert.Equal(Bc7Linear, arrayFormat Roughness 8 8 [ display8 ])
    Assert.Equal(Bc7Linear, arrayFormat Metallic 8 8 [ display8 ])
    Assert.Equal(Bc5Linear, arrayFormat Normal 8 8 [ display8 ])
    Assert.Equal(Rgba8Srgb, arrayFormat Albedo 2 2 [ display2 ])
    Assert.Equal(Rgba8Srgb, arrayFormat Emissive 2 2 [ display2 ])
    Assert.Equal(Rgba8Linear, arrayFormat Roughness 2 2 [ display2 ])
    Assert.Equal(Rgba8Linear, arrayFormat Metallic 2 2 [ display2 ])
    Assert.Equal(Rgba8Linear, arrayFormat Normal 2 2 [ display2 ])
    Assert.Equal(Rgba8Srgb, arrayFormat Albedo 1 1 [ solid 1 1 1uy 1uy 1uy 255uy ])

[<Fact>]
let ``mixed normal eligibility selects one RGBA8 linear format for every slice`` () =
    let eligible = solid 8 8 128uy 128uy 255uy 255uy
    let withAlpha = solid 8 8 128uy 128uy 255uy 128uy
    Assert.Equal(Bc5Linear, arrayFormat Normal 8 8 [ eligible ])
    Assert.Equal(Rgba8Linear, arrayFormat Normal 8 8 [ eligible; withAlpha ])
    let images : ArrayImage option array = [| Some (image 8 8 "a" eligible); Some (image 8 8 "b" withAlpha); None; None |]
    let prepared = prepareLayerArray Normal images
    Assert.Equal(Rgba8Linear, prepared.Format)
    Assert.Equal(8, prepared.Width)
    Assert.Equal(8, prepared.Height)
    Assert.Equal(4, prepared.Slices.Length)
    Assert.True(prepared.Present.[0])
    Assert.True(prepared.Present.[1])
    Assert.False(prepared.Present.[2])
    // All slices are the same size and neutral placeholders use the role neutral value.
    let sliceBytes = 8 * 8 * 4
    Assert.Equal(sliceBytes, prepared.Slices.[0].Length)
    Assert.Equal(sliceBytes, prepared.Slices.[2].Length)
    Assert.Equal(128uy, prepared.Slices.[2].[0])
    Assert.Equal(128uy, prepared.Slices.[2].[1])
    Assert.Equal(255uy, prepared.Slices.[2].[2])
    Assert.Equal(255uy, prepared.Slices.[2].[3])

[<Fact>]
let ``prepareLayerArray resamples to the maximum dimensions across contributing images`` () =
    let images : ArrayImage option array =
        [| Some (image 2 2 "a" (solid 2 2 255uy 0uy 0uy 255uy))
           Some (image 4 4 "b" (solid 4 4 0uy 255uy 0uy 255uy))
           None
           Some (image 8 4 "c" (solid 8 4 0uy 0uy 255uy 255uy)) |]
    let prepared = prepareLayerArray Albedo images
    Assert.Equal(8, prepared.Width)
    Assert.Equal(4, prepared.Height)
    Assert.Equal(Bc7Srgb, prepared.Format)
    Assert.True(prepared.Present.[0])
    Assert.True(prepared.Present.[1])
    Assert.False(prepared.Present.[2])
    Assert.True(prepared.Present.[3])
    Assert.Equal(8 * 4 * 4, prepared.Slices.[0].Length)
    Assert.Equal(255uy, prepared.Slices.[2].[0])

[<Fact>]
let ``absent roles prepare a neutral placeholder array`` () =
    let prepared = prepareLayerArray Roughness [| None; None; None; None |]
    Assert.Equal(1, prepared.Width)
    Assert.Equal(1, prepared.Height)
    Assert.Equal(Rgba8Linear, prepared.Format)
    Assert.False(prepared.Present |> Array.exists id)
    Assert.Equal(204uy, prepared.Slices.[0].[0])

[<Fact>]
let ``array cache key depends on role sources dimensions and format but not tile`` () =
    let a = image 8 8 "revA" (solid 8 8 255uy 0uy 0uy 255uy)
    let b = image 8 8 "revB" (solid 8 8 0uy 255uy 0uy 255uy)
    let first = prepareLayerArray Albedo [| Some a; Some b; None; None |]
    let same = prepareLayerArray Albedo [| Some (image 8 8 "revA" a.Pixels); Some b; None; None |]
    Assert.Equal(first.CacheKey, same.CacheKey)
    let changedRevision = prepareLayerArray Albedo [| Some (image 8 8 "revA2" a.Pixels); Some b; None; None |]
    Assert.NotEqual(first.CacheKey, changedRevision.CacheKey)
    let changedRole = prepareLayerArray Roughness [| Some a; Some b; None; None |]
    Assert.NotEqual(first.CacheKey, changedRole.CacheKey)
    let reordered = prepareLayerArray Albedo [| Some b; Some a; None; None |]
    Assert.NotEqual(first.CacheKey, reordered.CacheKey)

[<Fact>]
let ``failed layered array rebuild keeps the previous bindings live`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let map = emptyMap 1 1
    let paintKey = "target"
    store.Paints.[paintKey] <-
        { Width = 1; Height = 1; Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    let image (path: string) =
        projectStore.Images.[path] <-
            { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    image "textures/a.png"
    image "textures/b.png"
    let textures =
        [ "a", "textures/a.png"; "b", "textures/b.png" ]
        |> List.fold (fun library (name, path) ->
            match TextureLibrary.tryCreate name path None None None None library with
            | Ok value -> value
            | Error reason -> failwith reason) TextureLibrary.empty
    let program (resource: string) =
        let texture : Surface.LayeredTexture = { Resource = resource; TileMetres = 1.0f }
        let ground =
            TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ SplatMap.Red, texture ])
                [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
                None None
        TestSupport.standardProgram ground
    let definition (resource: string) =
        match ShaderLibrary.tryCreate "L" (program resource) ShaderLibrary.empty with
        | Ok library -> library
        | Error reason -> failwith reason
    let fakeArray (prepared: PreparedArray) : LayerArrayTexture =
        { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
          Width = prepared.Width; Height = prepared.Height; Format = prepared.Format
          CacheKey = prepared.CacheKey; Bytes = prepared.Bytes }
    let pairs = [| struct ("L", paintKey) |]
    match refreshLayeredUsing fakeArray store (definition "a") textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let beforeView = store.Layered
        let beforeKeys = store.Layers.Keys |> Seq.sort |> Seq.toArray
        Assert.Contains(("L", paintKey), beforeView |> Map.toSeq |> Seq.map fst |> Seq.toList)
        let failed =
            refreshLayeredUsing (fun _ -> failwith "simulated GPU allocation failure") store (definition "b") textures projectStore pairs
        Assert.True(failed |> Result.isError)
        Assert.True(obj.ReferenceEquals(beforeView, store.Layered))
        Assert.Equal<string array>(beforeKeys, store.Layers.Keys |> Seq.sort |> Seq.toArray)

[<Fact>]
let ``only required layered definition and paint pairs build bindings`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let map = emptyMap 1 1
    for paintKey in [ "p1"; "p2" ] do
        store.Paints.[paintKey] <-
            { Width = 1; Height = 1; Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let program () : Surface.Program =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = 1.0f }
        let ground =
            TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ SplatMap.Red, texture ])
                [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
                None None
        TestSupport.standardProgram ground
    let definition (name: string) =
        match ShaderLibrary.tryCreate name (program ()) ShaderLibrary.empty with
        | Ok library -> library
        | Error reason -> failwith reason
    let library =
        match ShaderLibrary.tryCreate "L2" (program ()) (definition "L1") with
        | Ok value -> value
        | Error reason -> failwith reason
    let mutable created = 0
    let fakeArray (prepared: PreparedArray) : LayerArrayTexture =
        created <- created + 1
        { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
          Width = prepared.Width; Height = prepared.Height; Format = prepared.Format
          CacheKey = prepared.CacheKey; Bytes = prepared.Bytes }
    let pairs = [| struct ("L1", "p1") |]
    match refreshLayeredUsing fakeArray store library textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let generated = store.Layered |> Map.toSeq |> Seq.map fst |> Seq.toList
        Assert.Equal<(string * string) list>([ ("L1", "p1") ], generated)
        Assert.Equal(5, created)

[<Fact>]
let ``rename preflight reuses cached arrays through projected required pairs`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let map = emptyMap 1 1
    store.Paints.["target"] <-
        { Width = 1; Height = 1; Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let program =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = 1.0f }
        let ground =
            TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ SplatMap.Red, texture ])
                [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
                None None
        TestSupport.standardProgram ground
    let original =
        match ShaderLibrary.tryCreate "Old" program ShaderLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let renamed =
        match ShaderLibrary.tryRename "Old" "New" original with
        | Ok value -> value
        | Error reason -> failwith reason
    let mutable created = 0
    let fakeArray (prepared: PreparedArray) : LayerArrayTexture =
        created <- created + 1
        { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
          Width = prepared.Width; Height = prepared.Height; Format = prepared.Format
          CacheKey = prepared.CacheKey; Bytes = prepared.Bytes }
    match refreshLayeredUsing fakeArray store original textures projectStore [| struct ("Old", "target") |] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let firstCreated = created
        let projected = PaintRequirements.renamePairs "Old" "New" [| struct ("Old", "target") |]
        match refreshLayeredUsing fakeArray store renamed textures projectStore projected with
        | Error reasons -> Assert.Fail (String.concat "; " reasons)
        | Ok () ->
            Assert.Equal(firstCreated, created)
            Assert.Equal<(string * string) list>([ ("New", "target") ], store.Layered |> Map.toSeq |> Seq.map fst |> Seq.toList)

[<Fact>]
let ``cached layer arrays are reused without touching source pixels`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let map = emptyMap 1 1
    store.Paints.["target"] <-
        { Width = 1; Height = 1; Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let definition (tile: float32) =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = tile }
        let ground =
            TestSupport.layeredSurface
                Surface.ImportedBase
                (Map.ofList [ SplatMap.Red, texture ])
                [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend |]
                None None
        match ShaderLibrary.tryCreate "L" (TestSupport.standardProgram ground) ShaderLibrary.empty with
        | Ok library -> library
        | Error reason -> failwith reason
    let mutable created = 0
    let fakeArray (prepared: PreparedArray) : LayerArrayTexture =
        created <- created + 1
        { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
          Width = prepared.Width; Height = prepared.Height; Format = prepared.Format
          CacheKey = prepared.CacheKey; Bytes = prepared.Bytes }
    let pairs = [| struct ("L", "target") |]
    match refreshLayeredUsing fakeArray store (definition 1.0f) textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let createdFirst = created
        Assert.True(createdFirst > 0)
        // Keep the same resource identity/revision but invalidate the pixel payload: a cache hit
        // must not resample, copy or otherwise inspect source pixels.
        projectStore.Images.["textures/a.png"] <-
            { Width = 1; Height = 1; Pixels = Array.empty; Revision = "rev" }
        match refreshLayeredUsing fakeArray store (definition 2.0f) textures projectStore pairs with
        | Error reasons -> Assert.Fail (String.concat "; " reasons)
        | Ok () -> Assert.Equal(createdFirst, created)

[<Fact>]
let ``layer mode flags follow the enabled layer and its present roles`` () =
    let pbr = PaintStore.layerModeFlags true 1.0f true true true true
    Assert.Equal(Vector4(1.0f, 1.0f, 1.0f, 1.0f), pbr)
    let twoComponent = PaintStore.layerModeFlags true 2.0f true true true true
    Assert.Equal(Vector4(2.0f, 1.0f, 1.0f, 1.0f), twoComponent)
    let omitted = PaintStore.layerModeFlags false 2.0f true true true true
    Assert.Equal(Vector4(0.0f, 1.0f, 1.0f, 1.0f), omitted)
    let empty = PaintStore.layerModeFlags true 1.0f false false false false
    Assert.Equal(Vector4.Zero, empty)

[<Fact>]
let ``blob write read missing corruption and reuse`` () =
    withTempDir (fun root ->
        let map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 2.0f; ExtentZ = 1.0f
              Width = 2; Height = 1; Weights = [| 1uy; 2uy; 3uy; 4uy; 5uy; 6uy; 7uy; 8uy |]; Roles = allBlendRoles }
        match writeMap root map with
        | Error reason -> Assert.Fail reason
        | Ok reference ->
            Assert.Equal(paintDirectoryRef, Path.GetFileName(Path.GetDirectoryName(blobPath root reference.Hash)))
            Assert.True(File.Exists(blobPath root reference.Hash))
            match readMap root reference with
            | Ok read -> Assert.True(sameMap map read)
            | Error reason -> Assert.Fail reason
            match writeMapIfMissing root map with
            | Ok again -> Assert.Equal(reference.Hash, again.Hash)
            | Error reason -> Assert.Fail reason
            let bytes = File.ReadAllBytes(blobPath root reference.Hash)
            bytes.[3] <- bytes.[3] + 1uy
            File.WriteAllBytes(blobPath root reference.Hash, bytes)
            match readMap root reference with
            | Error reason -> Assert.Contains("hash", reason)
            | Ok _ -> Assert.Fail "corrupt payload must be rejected"
            File.Delete(blobPath root reference.Hash)
            match readMap root reference with
            | Error reason -> Assert.Contains("missing", reason)
            | Ok _ -> Assert.Fail "missing payload must be rejected")

[<Fact>]
let ``hash validation rejects malformed references`` () =
    Assert.True(validateHash (String.replicate 64 "a") |> Result.isOk)
    Assert.True(validateHash (String.replicate 64 "A") |> Result.isError)
    Assert.True(validateHash "abc" |> Result.isError)
    Assert.True(validateHash (String.replicate 63 "a") |> Result.isError)

// ── spec 128 roles, binding vectors, no-map targets and transactional preflight ──

let private fakeArrayOf (prepared: PreparedArray) : LayerArrayTexture =
    { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
      Width = prepared.Width; Height = prepared.Height; Format = prepared.Format
      CacheKey = prepared.CacheKey; Bytes = prepared.Bytes }

let private fakePaintArray (spec: PaintArraySpec) : PaintArrayTexture =
    { Device = System.IntPtr.Zero; Handle = System.IntPtr.Zero; Sampler = System.IntPtr.Zero
      Width = spec.Width; Height = spec.Height; Layers = max 1 spec.Layers; CacheKey = spec.CacheKey
      ContentInvalid = false }

[<Fact>]
let ``scalar binding vectors encode modes slices channels endpoints and channel roles`` () =
    let primary channel = TestSupport.primarySource channel
    let primarySlices = Map.ofList [ SplatMap.Primary, 0 ]
    Assert.Equal(Vector4.Zero, PaintStore.scalarBindingVector primarySlices None)
    Assert.Equal(Vector4(1.0f, 0.0f, 0.0f, 0.7f), PaintStore.scalarBindingVector primarySlices (Some (ConstantValue 0.7f)))
    Assert.Equal(
        Vector4(2.0f, 2.0f, 0.2f, 0.8f),
        PaintStore.scalarBindingVector primarySlices (Some (PaintedValue (primary Blue, Surface.Explicit 0.2f, 0.8f))))
    Assert.Equal(
        Vector4(3.0f, 0.0f, 0.0f, 0.2f),
        PaintStore.scalarBindingVector primarySlices (Some (PaintedValue (primary Red, Surface.OriginalMaterial, 0.2f))))
    // A missing slice reserves -1 so the shader evaluates the zero endpoint.
    Assert.Equal(
        Vector4(2.0f, -1.0f, 0.2f, 0.8f),
        PaintStore.scalarBindingVector Map.empty (Some (PaintedValue (primary Blue, Surface.Explicit 0.2f, 0.8f))))
    // An extra map's slice is packed as 4 * slice + channel.
    let extraId = Guid.NewGuid()
    let slices = Map.ofList [ SplatMap.Primary, 0; SplatMap.Extra extraId, 1 ]
    Assert.Equal(
        Vector4(2.0f, 5.0f, 0.2f, 0.8f),
        PaintStore.scalarBindingVector slices (Some (PaintedValue ({ Map = SplatMap.Extra extraId; Channel = Green }, Surface.Explicit 0.2f, 0.8f))))
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
               TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
               TestSupport.declaration SplatMap.Alpha "Metal" SplatMap.Independent |]
            (Some (ConstantValue 0.7f))
            (Some (PaintedValue (primary Blue, Surface.OriginalMaterial, 0.2f)))
    // Blend is 0; Independent and Unused are 1 (Unused declares no role in the paint system).
    Assert.Equal(Vector4(0.0f, 1.0f, 1.0f, 1.0f), PaintStore.channelRoleVector surface)
    Assert.Equal(Vector4(1.0f, 0.0f, 0.0f, 0.7f), PaintStore.scalarBindingVectorWith primarySlices surface.Roughness)
    Assert.Equal(Vector4(3.0f, 2.0f, 0.0f, 0.2f), PaintStore.scalarBindingVectorWith primarySlices surface.Metallic)
    Assert.Equal(11u, SurfaceBinding.samplerCount Surface.StaticLayeredPbr)

[<Fact>]
let ``no-map layered bindings build zero-coverage sampler roles and binding vectors`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let grass : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let textures =
        match TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ Red, grass ])
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.OriginalMaterial, 0.0f)))
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/grass.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let mutable created = 0
    let fakeArray (prepared: PreparedArray) : LayerArrayTexture =
        created <- created + 1
        fakeArrayOf prepared
    match refreshLayeredUsing fakeArray store library textures projectStore [| struct ("L", "") |] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let binding = store.Layered.[("L", "")]
        Assert.True(binding.ImportedBase)
        // Red is Blend (0) and Blue Independent (1).
        Assert.Equal(Vector4(0.0f, 1.0f, 1.0f, 1.0f), binding.ChannelRole)
        // A blank paint key binds only layer zero (Primary), so packed indices use slice zero.
        Assert.Equal<Map<SplatMap.PaintMapId, int>>(Map.ofList [ SplatMap.Primary, 0 ], binding.Slices)
        Assert.Equal(Vector4(2.0f, 2.0f, 0.8f, 0.2f), binding.RoughBinding)
        Assert.Equal(Vector4(3.0f, 2.0f, 0.0f, 0.0f), binding.MetalBinding)
        Assert.Equal(binding.ChannelRole, binding.ChannelRoles)
        Assert.Equal(binding.RoughBinding, binding.RoughnessBinding)
        Assert.Equal(binding.MetalBinding, binding.MetallicBinding)
        Assert.Equal(-1, PaintStore.sliceOf binding { Map = SplatMap.Extra (Guid.NewGuid()); Channel = Red })
        // Five PBR layer-array samplers plus the shared zero-coverage paint array.
        Assert.Equal(6, binding.Samplers.Length)
        let zero = store.ZeroSplat |> Option.get
        Assert.Equal(1, zero.Width)
        Assert.Equal(1, zero.Height)
        Assert.Equal(1, zero.Layers)
        Assert.Equal(5, created)

[<Fact>]
let ``role and binding refresh updates vectors without a stale cache`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let pbrSurface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" SplatMap.Independent |]
            (Some (PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.Explicit 0.8f, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.Explicit 0.0f, 1.0f)))
    let pbrLibrary = addLayeredDefinition "L" (TestSupport.standardProgram pbrSurface) ShaderLibrary.empty
    let pairs = [| struct ("L", "") |]
    match refreshLayeredUsing fakeArrayOf store pbrLibrary textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let pbr = store.Layered.[("L", "")]
        Assert.NotEqual(Vector4.Zero, pbr.RoughBinding)
        Assert.NotEqual(Vector4.Zero, pbr.MetalBinding)
        Assert.Equal(Vector4(1.0f, 1.0f, 1.0f, 1.0f), pbr.ChannelRole)
        Assert.Equal(6, pbr.Samplers.Length)
    // Refresh after a binding edit exposes the new vectors without a stale cache.
    let edited =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Blend |]
            (Some (ConstantValue 0.3f))
            None
    let editedLibrary = addLayeredDefinition "L" (TestSupport.standardProgram edited) ShaderLibrary.empty
    match refreshLayeredUsing fakeArrayOf store editedLibrary textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let binding = store.Layered.[("L", "")]
        Assert.Equal(Vector4(1.0f, 1.0f, 0.0f, 1.0f), binding.ChannelRole)
        Assert.Equal(Vector4(1.0f, 0.0f, 0.0f, 0.3f), binding.RoughBinding)
        Assert.Equal(Vector4.Zero, binding.MetalBinding)

[<Fact>]
let ``no-map technique selection keeps layered PBR only when a binding is active`` () =
    let renderer = EnvironmentRender.create (crateAsset ()) Quaternion.Identity 0 1 bounds
    let makeState (shader: string) : Entity.PropState =
        { Base = entity "prop"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (testAssignment shader); Slots = [||] }
          Paints = Map.empty }
    let active =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (ConstantValue 0.7f))
            None
    let inactive =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            None None
    let layeredBase =
        TestSupport.layeredSurface
            (Surface.ProjectBase { Resource = "stone"; TileMetres = 1.0f })
            Map.empty
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            None None
    let library =
        ShaderLibrary.empty
        |> addLayeredDefinition "Active" (TestSupport.standardProgram active)
        |> addLayeredDefinition "Inactive" (TestSupport.standardProgram inactive)
        |> addLayeredDefinition "Stone" (TestSupport.standardProgram layeredBase)
    let slice shader paint =
        let state = { makeState shader with Paints = paint }
        SurfaceResolver.propSliceWithKey library state renderer "key"
    let activeSlice = slice "Active" Map.empty
    Assert.Equal(Surface.StaticLayeredPbr, activeSlice.[0].Technique)
    Assert.Equal("Active", activeSlice.[0].LayeredKey)
    Assert.Equal("", activeSlice.[0].PaintKey)
    let inactiveSlice = slice "Inactive" Map.empty
    Assert.Equal(Surface.StaticPbr, inactiveSlice.[0].Technique)
    Assert.Equal("", inactiveSlice.[0].LayeredKey)
    Assert.Equal("", inactiveSlice.[0].PaintKey)
    let stoneSlice = slice "Stone" Map.empty
    Assert.Equal(Surface.StaticTexturePbr, stoneSlice.[0].Technique)
    Assert.Equal("stone", stoneSlice.[0].Resource)
    Assert.Equal("", stoneSlice.[0].PaintKey)
    let paintedSlice = slice "Active" (TestSupport.paintSetOf (Some (SplatMap.Painted (emptyMap 1 1))))
    Assert.Equal(Surface.StaticLayeredPbr, paintedSlice.[0].Technique)
    Assert.Equal("key", paintedSlice.[0].PaintKey)
    // A plain ground binds no paint array even when its maps carry samples.
    let paintedPlain = slice "Inactive" (TestSupport.paintSetOf (Some (SplatMap.Painted (emptyMap 1 1))))
    Assert.Equal(Surface.StaticPbr, paintedPlain.[0].Technique)
    Assert.Equal("", paintedPlain.[0].PaintKey)

[<Fact>]
let ``preflight stages stale and missing paint textures verifies bindings and evicts only unneeded keys`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (ConstantValue 0.7f))
            None
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let mutable createdPaints = 0
    let createPaint (spec: PaintArraySpec) : PaintArrayTexture =
        createdPaints <- createdPaints + 1
        fakePaintArray spec
    let draft = mapWith 1 1 [| 0uy; 0uy; 128uy; 0uy |] allBlendRoles
    let authored = mapWith 1 1 [| 0uy; 0uy; 64uy; 0uy |] allBlendRoles
    let key = paintKeyOf "k" SplatMap.Primary
    let staleKey = paintKeyOf "stale" SplatMap.Primary
    store.Paints.[key] <- { Width = 1; Height = 1; Uploaded = draft }
    store.Snapshots.[key] <- Array.copy draft.Weights
    store.Paints.[staleKey] <- { Width = 1; Height = 1; Uploaded = authored }
    store.Snapshots.[staleKey] <- Array.copy authored.Weights
    let pairs = [| struct ("L", "k") |]
    let paints = [| struct (key, authored) |]
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs paints with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        // The stale draft snapshot was replaced by the proposed authored map.
        Assert.Equal(1, createdPaints)
        Assert.Equal(authored, store.Paints.[key].Uploaded)
        Assert.Equal<byte array>(authored.Weights, store.Snapshots.[key])
        Assert.False(store.Paints.ContainsKey staleKey)
        Assert.True(store.Layered.ContainsKey ("L", "k"))
        match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs paints with
        | Error reasons -> Assert.Fail (String.concat "; " reasons)
        | Ok () -> ()
        // Matching resident textures and cached arrays are reused.
        Assert.Equal(1, createdPaints)
    // Missing paint binding fails and preserves the existing view and paint entries.
    let viewBefore = store.Layered
    let keysBefore = store.Paints.Keys |> Seq.sort |> Seq.toArray
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore [| struct ("L", "missing") |] [||] with
    | Ok () -> Assert.Fail "a missing paint binding must fail preflight"
    | Error reasons ->
        Assert.Contains("missing", String.concat "; " reasons)
        Assert.True(obj.ReferenceEquals(viewBefore, store.Layered))
        Assert.Equal<string array>(keysBefore, store.Paints.Keys |> Seq.sort |> Seq.toArray)
    // A staging failure rolls back staged resources and preserves live bindings and paints.
    let failingPaint (_: PaintArraySpec) : PaintArrayTexture = failwith "simulated texture creation failure"
    match preflightLayeredUsing fakeArrayOf failingPaint store library textures projectStore [| struct ("L", "new") |] [| struct (paintKeyOf "new" SplatMap.Primary, authored) |] with
    | Ok () -> Assert.Fail "a staging failure must fail preflight"
    | Error reasons ->
        Assert.Contains("paint array", String.concat "; " reasons)
        Assert.True(obj.ReferenceEquals(viewBefore, store.Layered))
        Assert.Equal<string array>(keysBefore, store.Paints.Keys |> Seq.sort |> Seq.toArray)

[<Fact>]
let ``project-texture-base layered bindings without added texture layers use the base and neutral arrays`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let baseTexture : Surface.LayeredTexture = { Resource = "stone"; TileMetres = 2.0f }
    let surface =
        TestSupport.layeredSurface
            (Surface.ProjectBase baseTexture)
            Map.empty
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            None
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let textures =
        match TextureLibrary.tryCreate "stone" "textures/stone.png" None (Some "textures/stone_r.png") None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let projectStore = ProjectTextures.emptyStore ()
    let baseBinding : ProjectTextures.Binding =
        { Bindings = [| for _ in 1 .. 5 -> SDL.GPUTextureSamplerBinding() |]
          NormalMode = 1.0f
          HasEmissive = false
          HasRoughness = true
          HasMetallic = false }
    projectStore.Bindings <- Map.ofList [ "stone", baseBinding ]
    let pairs = [| struct ("L", "") |]
    match refreshLayeredUsing fakeArrayOf store library textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        let binding = store.Layered.[("L", "")]
        Assert.False(binding.ImportedBase)
        Assert.Equal(Vector4.One, binding.BaseColor)
        Assert.Equal(Vector4(1.0f, 2.0f, 0.0f, 0.0f), binding.BaseInfo)
        Assert.Equal(Vector4(1.0f, 0.0f, 1.0f, 0.0f), binding.BaseMode)
        Assert.Equal(Vector4(3.0f, 2.0f, 0.0f, 0.2f), binding.RoughBinding)
        // Five base samplers + five neutral layer-array samplers + the zero-coverage paint array.
        Assert.Equal(11, binding.Samplers.Length)

[<Fact>]
let ``preflight no-map zero-coverage pairs need no paint texture`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (ConstantValue 0.5f))
            None
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    match preflightLayeredUsing fakeArrayOf fakePaintArray store library textures projectStore [| struct ("L", "") |] [||] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () ->
        Assert.True(store.Layered.ContainsKey ("L", ""))
        Assert.Empty(store.Paints)


[<Fact>]
let ``removing the primary map while an extra remains replaces the array and clears the primary slice`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap = { Id = extraId; Name = "Vegetation"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let extraSource : SplatMap.PaintSource = { Map = SplatMap.Extra extraId; Channel = Red }
    let ground =
        { Surface.defaultGround with
            ExtraMaps = [| extra |]
            Roughness = Some (PaintedValue (extraSource, Surface.Explicit 0.2f, 0.9f)) }
    let library = addLayeredDefinition "L" (TestSupport.standardProgram ground) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let specs = ResizeArray<PaintArraySpec>()
    let createPaint (spec: PaintArraySpec) : PaintArrayTexture =
        specs.Add spec
        fakePaintArray spec
    let independentRoles = TestSupport.rolesOf Independent Independent Independent Independent
    let primaryMap = TestSupport.mapWith 1 1 [| 255uy; 0uy; 0uy; 0uy |] allBlendRoles
    let extraMap = TestSupport.mapWith 1 1 [| 0uy; 0uy; 0uy; 0uy |] independentRoles
    let pairs = [| struct ("L", "k") |]
    let bothPaints =
        [| struct (paintKeyOf "k" SplatMap.Primary, primaryMap)
           struct (paintKeyOf "k" (SplatMap.Extra extraId), extraMap) |]
    let extraOnly = [| struct (paintKeyOf "k" (SplatMap.Extra extraId), extraMap) |]
    // Both maps: two slices with Primary populated.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs bothPaints with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(1, specs.Count)
    Assert.Equal(2, specs.[0].Layers)
    Assert.True(specs.[0].Slices.[0].IsSome)
    let bothKey = store.Layered.[("L", "k")].PaintArrayKey
    let bothTexture = store.PaintArrays.[bothKey]
    // Reset Primary while the extra stays painted: the array is replaced and its primary slice cleared.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs extraOnly with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(2, specs.Count)
    Assert.Equal(2, specs.[1].Layers)
    Assert.True(specs.[1].Slices.[0].IsNone)
    Assert.True(specs.[1].Slices.[1].IsSome)
    let clearedKey = store.Layered.[("L", "k")].PaintArrayKey
    Assert.NotEqual(bothKey, clearedKey)
    Assert.False(obj.ReferenceEquals(bothTexture, store.PaintArrays.[clearedKey]))
    Assert.False(store.PaintArrays.ContainsKey bothKey)
    Assert.False(store.Paints.ContainsKey (paintKeyOf "k" SplatMap.Primary))
    // Undo restores Primary's content with a freshly built populated slice.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs bothPaints with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(3, specs.Count)
    Assert.Equal(2, specs.[2].Layers)
    Assert.True(specs.[2].Slices.[0].IsSome)
    // Redo (same reset again) and an identical redo state reuse the content-keyed array without churn.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs extraOnly with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(4, specs.Count)
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs extraOnly with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(4, specs.Count)

[<Fact>]
let ``a failed replacement paint upload leaves the accepted arrays snapshots and bindings untouched`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let surface =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] (Some (ConstantValue 0.7f)) None
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let key = paintKeyOf "k" SplatMap.Primary
    let pairs = [| struct ("L", "k") |]
    let accepted = TestSupport.mapWith 1 1 [| 0uy; 0uy; 128uy; 0uy |] allBlendRoles
    match preflightLayeredUsing fakeArrayOf fakePaintArray store library textures projectStore pairs [| struct (key, accepted) |] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    let viewBefore = store.Layered
    let arraysBefore = store.PaintArrays.Keys |> Seq.sort |> Seq.toArray
    let paintBefore = store.Paints.[key]
    let snapshotBefore = Array.copy store.Snapshots.[key]
    let changed = TestSupport.mapWith 1 1 [| 0uy; 0uy; 200uy; 0uy |] allBlendRoles
    let failingPaint (_: PaintArraySpec) : PaintArrayTexture = failwith "simulated upload failure"
    match preflightLayeredUsing fakeArrayOf failingPaint store library textures projectStore pairs [| struct (key, changed) |] with
    | Ok () -> Assert.Fail "a failed replacement upload must fail preflight"
    | Error reasons -> Assert.Contains("paint array", String.concat "; " reasons)
    Assert.True(obj.ReferenceEquals(viewBefore, store.Layered))
    Assert.Equal<string array>(arraysBefore, store.PaintArrays.Keys |> Seq.sort |> Seq.toArray)
    Assert.True(obj.ReferenceEquals(paintBefore.Uploaded, store.Paints.[key].Uploaded))
    Assert.Equal<byte array>(snapshotBefore, store.Snapshots.[key])


[<Fact>]
let ``live painting invalidates a content-keyed array so preflight restores the original content`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let surface =
        TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |] (Some (ConstantValue 0.7f)) None
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let pairs = [| struct ("L", "k") |]
    let key = paintKeyOf "k" SplatMap.Primary
    let specs = ResizeArray<PaintArraySpec>()
    let createPaint (spec: PaintArraySpec) : PaintArrayTexture =
        specs.Add spec
        fakePaintArray spec
    let original = TestSupport.mapWith 1 1 [| 160uy; 0uy; 0uy; 0uy |] allBlendRoles
    let painted = TestSupport.mapWith 1 1 [| 0uy; 0uy; 0uy; 0uy |] allBlendRoles
    // Preflight a map holding 160.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs [| struct (key, original) |] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(1, specs.Count)
    let firstKey = store.Layered.[("L", "k")].PaintArrayKey
    // Live painting mutates the resident array in place to 0.
    match syncPaintRegion store "k" SplatMap.Primary painted 0 0 0 0 with
    | Ok () -> ()
    | Error reason -> Assert.Fail reason
    Assert.True(store.PaintArrays.[firstKey].ContentInvalid)
    // Preflighting the original 160 again must build a replacement array carrying that data.
    match preflightLayeredUsing fakeArrayOf createPaint store library textures projectStore pairs [| struct (key, original) |] with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.Equal(2, specs.Count)
    match specs.[1].Slices.[0] with
    | Some slice -> Assert.Equal(160uy, slice.[0])
    | None -> Assert.Fail "the replacement array must upload the restored primary slice"
    let secondKey = store.Layered.[("L", "k")].PaintArrayKey
    Assert.NotEqual(firstKey, secondKey)
    Assert.False(store.PaintArrays.ContainsKey firstKey)
    Assert.Equal(original, store.Paints.[key].Uploaded)

[<Fact>]
let ``a primary-less binding leaves the reserved zero layer untouched for a rolled back first primary stroke`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = extraId; Name = "Vegetation"; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let ground =
        { Surface.defaultGround with
            ExtraMaps = [| extra |]
            Roughness = Some (PaintedValue ({ Map = SplatMap.Extra extraId; Channel = Red }, Surface.Explicit 0.2f, 0.9f)) }
    let library = addLayeredDefinition "L" (TestSupport.standardProgram ground) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let pairs = [| struct ("L", "k") |]
    let extraMap = TestSupport.mapWith 1 1 [| 0uy; 0uy; 0uy; 0uy |] (TestSupport.rolesOf Independent Independent Independent Independent)
    let extraOnly = [| struct (paintKeyOf "k" (SplatMap.Extra extraId), extraMap) |]
    match preflightLayeredUsing fakeArrayOf fakePaintArray store library textures projectStore pairs extraOnly with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    let binding = store.Layered.[("L", "k")]
    Assert.False(binding.Slices.ContainsKey SplatMap.Primary)
    Assert.Equal(Some 1, Map.tryFind (SplatMap.Extra extraId) binding.Slices)
    let arrayKey = binding.PaintArrayKey
    let texture = store.PaintArrays.[arrayKey]
    // The first Primary stroke must not write into the array's reserved zero layer.
    let primaryMap = TestSupport.mapWith 1 1 [| 220uy; 0uy; 0uy; 0uy |] allBlendRoles
    match syncPaintRegion store "k" SplatMap.Primary primaryMap 0 0 0 0 with
    | Ok () -> ()
    | Error reason -> Assert.Fail reason
    Assert.False(texture.ContentInvalid)
    // Rolling the stroke back refreshes the layout-keyed view without a primary slice.
    removePaint store (paintKeyOf "k" SplatMap.Primary)
    match refreshLayeredUsing fakeArrayOf store library textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    let restored = store.Layered.[("L", "k")]
    Assert.False(restored.Slices.ContainsKey SplatMap.Primary)
    Assert.Equal(Some 1, Map.tryFind (SplatMap.Extra extraId) restored.Slices)
    Assert.Equal(2, store.PaintArrays.[restored.PaintArrayKey].Layers)
    Assert.False(store.Paints.ContainsKey (paintKeyOf "k" SplatMap.Primary))

[<Fact>]
let ``residency ignores unused map declarations and unassigned duplicates`` () =
    let store = PaintStore.create System.IntPtr.Zero
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = extraId; Name = "Lighting"; Channels = { Red = Some "Shade"; Green = None; Blue = None; Alpha = None } }
    let primaryMap = TestSupport.mapWith 2 2 (Array.create 16 255uy) allBlendRoles
    let extraMap = TestSupport.mapWith 2 2 (Array.create 16 255uy) (TestSupport.rolesOf Independent Independent Independent Independent)
    let surface =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    let pairs = [| struct ("L", "k") |]
    let paints = [| struct (paintKeyOf "k" Primary, primaryMap); struct (paintKeyOf "k" (Extra extraId), extraMap) |]
    match preflightLayeredUsing fakeArrayOf fakePaintArray store library textures projectStore pairs paints with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    let binding = store.Layered.[("L", "k")]
    Assert.Equal<Map<SplatMap.PaintMapId, int>>(Map.ofList [ Primary, 0 ], binding.Slices)
    // Two by two RGBA8: one consumed map is one layer of 16 bytes; the unused declaration adds none.
    let struct (layers, bytes) = PaintStore.residency store
    Assert.Equal(1, layers)
    Assert.Equal(16L, bytes)
    // Duplicating the definition without assigning it allocates no further layers or bytes.
    let duplicated =
        match ShaderLibrary.tryDuplicate "L" "L copy" library with
        | Ok value -> value
        | Error reason -> failwith reason
    match refreshLayeredUsing fakeArrayOf store duplicated textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    Assert.False(store.Layered.ContainsKey (("L copy", "k")))
    Assert.Equal(1, store.PaintArrays.Count)
    let struct (duplicateLayers, duplicateBytes) = PaintStore.residency store
    Assert.Equal(1, duplicateLayers)
    Assert.Equal(16L, duplicateBytes)

[<Fact>]
let ``residency adds grass-only layers only while enabled and returns to baseline across preview cycles`` () =
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap =
        { Id = extraId; Name = "Lighting"; Channels = { Red = Some "Shade"; Green = None; Blue = None; Alpha = None } }
    let primaryMap = TestSupport.mapWith 2 2 (Array.create 16 255uy) allBlendRoles
    let extraMap = TestSupport.mapWith 2 2 (Array.create 16 255uy) (TestSupport.rolesOf Independent Independent Independent Independent)
    let ground =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
               TestSupport.declaration SplatMap.Red "Density" SplatMap.Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Surface.Explicit 0.2f, 0.9f)))
            None with
            ExtraMaps = [| extra |] }
    let effect =
        { Grass.defaultEffect with
            Density = PaintedValue ({ Map = SplatMap.Extra extraId; Channel = Red }, 0.0f, 400.0f) }
    let libraryFor (enabled: bool) =
        addLayeredDefinition "Grass" (TestSupport.grassProgram ground { effect with Enabled = enabled }) ShaderLibrary.empty
    let textures = TextureLibrary.empty
    let projectStore = ProjectTextures.emptyStore ()
    let pairs = [| struct ("Grass", "k") |]
    let paints = [| struct (paintKeyOf "k" Primary, primaryMap); struct (paintKeyOf "k" (Extra extraId), extraMap) |]
    let enabledLibrary = libraryFor true
    let disabledLibrary = libraryFor false
    let store = PaintStore.create System.IntPtr.Zero
    match preflightLayeredUsing fakeArrayOf fakePaintArray store enabledLibrary textures projectStore pairs paints with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    // Enabled grass consumes the grass-only map: two layers, 32 bytes; disabled drops it to one.
    let struct (enabledLayers, enabledBytes) = PaintStore.residency store
    Assert.Equal(2, enabledLayers)
    Assert.Equal(32L, enabledBytes)
    Assert.True(store.Layered.[("Grass", "k")].Slices.ContainsKey (SplatMap.Extra extraId))
    match refreshLayeredUsing fakeArrayOf store disabledLibrary textures projectStore pairs with
    | Error reasons -> Assert.Fail (String.concat "; " reasons)
    | Ok () -> ()
    let struct (disabledLayers, disabledBytes) = PaintStore.residency store
    Assert.Equal(1, disabledLayers)
    Assert.Equal(16L, disabledBytes)
    Assert.False(store.Layered.[("Grass", "k")].Slices.ContainsKey (SplatMap.Extra extraId))
    // Each cancelled preview retires its replacement array and restores the baseline residency.
    for _ in 1 .. 5 do
        match refreshLayeredUsing fakeArrayOf store disabledLibrary textures projectStore pairs with
        | Error reasons -> Assert.Fail (String.concat "; " reasons)
        | Ok () -> ()
        let struct (previewLayers, previewBytes) = PaintStore.residency store
        Assert.Equal(1, previewLayers)
        Assert.Equal(16L, previewBytes)
        match refreshLayeredUsing fakeArrayOf store enabledLibrary textures projectStore pairs with
        | Error reasons -> Assert.Fail (String.concat "; " reasons)
        | Ok () -> ()
        let struct (layers, bytes) = PaintStore.residency store
        Assert.Equal(2, layers)
        Assert.Equal(32L, bytes)
        Assert.Equal(1, store.PaintArrays.Count)
        Assert.True(store.Layered.[("Grass", "k")].Slices.ContainsKey (SplatMap.Extra extraId))
