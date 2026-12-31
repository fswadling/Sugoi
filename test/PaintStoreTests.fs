module PaintStoreTests

open System
open System.IO
open System.Numerics
open Xunit
open TextureCompression
open TextureLibrary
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
        { Device = System.IntPtr.Zero
          Handle = System.IntPtr.Zero
          Sampler = System.IntPtr.Zero
          Width = 1
          Height = 1
          Uploaded = map }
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
    let definition (resource: string) =
        let texture : Surface.LayeredTexture = { Resource = resource; TileMetres = 1.0f }
        let composition : Surface.Composition =
            { Lighting = Surface.Pbr
              Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = None; Blue = None; Alpha = None } }
        match ShaderLibrary.tryCreate "L" composition ShaderLibrary.empty with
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
            { Device = System.IntPtr.Zero
              Handle = System.IntPtr.Zero
              Sampler = System.IntPtr.Zero
              Width = 1
              Height = 1
              Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let composition () : Surface.Composition =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = 1.0f }
        { Lighting = Surface.Pbr
          Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = None; Blue = None; Alpha = None } }
    let definition (name: string) =
        match ShaderLibrary.tryCreate name (composition ()) ShaderLibrary.empty with
        | Ok library -> library
        | Error reason -> failwith reason
    let library =
        match ShaderLibrary.tryCreate "L2" (composition ()) (definition "L1") with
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
        { Device = System.IntPtr.Zero
          Handle = System.IntPtr.Zero
          Sampler = System.IntPtr.Zero
          Width = 1
          Height = 1
          Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let composition : Surface.Composition =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = 1.0f }
        { Lighting = Surface.Pbr
          Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = None; Blue = None; Alpha = None } }
    let original =
        match ShaderLibrary.tryCreate "Old" composition ShaderLibrary.empty with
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
        { Device = System.IntPtr.Zero
          Handle = System.IntPtr.Zero
          Sampler = System.IntPtr.Zero
          Width = 1
          Height = 1
          Uploaded = map }
    let projectStore = ProjectTextures.emptyStore ()
    projectStore.Images.["textures/a.png"] <-
        { Width = 1; Height = 1; Pixels = [| 255uy; 0uy; 0uy; 255uy |]; Revision = "rev" }
    let textures =
        match TextureLibrary.tryCreate "a" "textures/a.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let definition (tile: float32) =
        let texture : Surface.LayeredTexture = { Resource = "a"; TileMetres = tile }
        let composition : Surface.Composition =
            { Lighting = Surface.Pbr
              Surface = Surface.Layered { Base = Surface.ImportedBase; Red = Some texture; Green = None; Blue = None; Alpha = None } }
        match ShaderLibrary.tryCreate "L" composition ShaderLibrary.empty with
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
let ``cel layer flags include emissive but ignore roughness and metallic`` () =
    let cel = PaintStore.layerModeFlags Surface.Cel true 2.0f true true true true
    Assert.Equal(2.0f, cel.X)
    Assert.Equal(1.0f, cel.Y)
    Assert.Equal(0.0f, cel.Z)
    Assert.Equal(0.0f, cel.W)
    let pbr = PaintStore.layerModeFlags Surface.Pbr true 1.0f true true true true
    Assert.Equal(Vector4(1.0f, 1.0f, 1.0f, 1.0f), pbr)
    let omitted = PaintStore.layerModeFlags Surface.Cel true 2.0f false false false false
    Assert.Equal(Vector4.Zero, omitted)

[<Fact>]
let ``blob write read missing corruption and reuse`` () =
    withTempDir (fun root ->
        let map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 2.0f; ExtentZ = 1.0f
              Width = 2; Height = 1; Weights = [| 1uy; 2uy; 3uy; 4uy; 5uy; 6uy; 7uy; 8uy |] }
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
