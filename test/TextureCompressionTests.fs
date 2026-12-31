module TextureCompressionTests

open System
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text
open System.Threading.Tasks
open Xunit
open TextureCompression
open TestSupport

[<DllImport("texcodec", EntryPoint = "sugoi_bc7_encode", CallingConvention = CallingConvention.Cdecl)>]
extern int testBc7Encode(byte[] rgba, int width, int height, byte[] outBlocks, int threads)
[<DllImport("texcodec", EntryPoint = "sugoi_bc5_encode", CallingConvention = CallingConvention.Cdecl)>]
extern int testBc5Encode(byte[] rgba, int width, int height, byte[] outBlocks, int threads)
[<DllImport("texcodec", EntryPoint = "sugoi_bc7_decode", CallingConvention = CallingConvention.Cdecl)>]
extern int testBc7Decode(byte[] blocks, int width, int height, byte[] outRgba)
[<DllImport("texcodec", EntryPoint = "sugoi_bc5_decode", CallingConvention = CallingConvention.Cdecl)>]
extern int testBc5Decode(byte[] blocks, int width, int height, byte[] outRgba)

// ── helpers ──

let private independentMipLevels (w: int) (h: int) : int =
    let mutable m = max w h
    let mutable count = 0
    while m > 0 do
        count <- count + 1
        m <- m >>> 1
    count

let private independentBytes (compressed: bool) (w: int) (h: int) : int64 =
    let levels = independentMipLevels w h
    let mutable total = 0L
    for level in 0 .. levels - 1 do
        let lw = max 1 (w >>> level)
        let lh = max 1 (h >>> level)
        let bytes =
            if compressed then int64 ((lw + 3) / 4) * int64 ((lh + 3) / 4) * 16L
            else int64 lw * int64 lh * 4L
        total <- total + bytes
    total

let private solid (w: int) (h: int) (r: byte) (g: byte) (b: byte) (a: byte) : byte array =
    Array.init (w * h * 4) (fun i ->
        match i % 4 with
        | 0 -> r
        | 1 -> g
        | 2 -> b
        | _ -> a)

let private setPixel (pixels: byte array) (width: int) (x: int) (y: int) (r: byte) (g: byte) (b: byte) (a: byte) : unit =
    let o = (y * width + x) * 4
    pixels.[o] <- r
    pixels.[o + 1] <- g
    pixels.[o + 2] <- b
    pixels.[o + 3] <- a

let private normalImage (w: int) (h: int) (f: int -> int -> byte * byte * byte * byte) : byte array =
    let pixels = Array.zeroCreate<byte> (w * h * 4)
    for y in 0 .. h - 1 do
        for x in 0 .. w - 1 do
            let r, g, b, a = f x y
            do setPixel pixels w x y r g b a
    pixels

let private revisionOf (ch: char) : string = String.replicate 64 (string ch)

let private assertBytesEqual (expected: byte array) (actual: byte array) : unit =
    Assert.Equal(expected.Length, actual.Length)
    for i in 0 .. expected.Length - 1 do
        Assert.Equal(expected.[i], actual.[i])

let private encodeNativeBc7 (w: int) (h: int) (pixels: byte array) (threads: int) : byte array =
    let out = Array.zeroCreate<byte> (int (compressedLevelBytes w h))
    Assert.Equal(0, testBc7Encode(pixels, w, h, out, threads))
    out

let private encodeNativeBc5 (w: int) (h: int) (pixels: byte array) (threads: int) : byte array =
    let out = Array.zeroCreate<byte> (int (compressedLevelBytes w h))
    Assert.Equal(0, testBc5Encode(pixels, w, h, out, threads))
    out

// ── byte math and mip geometry ──

[<Fact>]
let ``byte accounting matches an independent calculation for edge and NPOT chains`` () =
    for (w, h) in [ (1, 1); (3, 7); (1025, 513); (4, 4); (5, 3); (2, 2) ] do
        Assert.Equal(independentMipLevels w h, mipLevelsOf w h)
        Assert.Equal<int64>(independentBytes true w h, compressedChainBytes w h)
        Assert.Equal<int64>(independentBytes false w h, uncompressedChainBytes w h)

[<Fact>]
let ``mip levels have the expected dimensions and stop at 1x1`` () =
    let dims3x7 = mipChain 3 7 (solid 3 7 1uy 2uy 3uy 4uy) |> List.map (fun (w, h, _) -> (w, h))
    Assert.Equal<(int * int) list>([ (3, 7); (1, 3); (1, 1) ], dims3x7)
    let dims1x1 = mipChain 1 1 (solid 1 1 1uy 2uy 3uy 4uy) |> List.map (fun (w, h, _) -> (w, h))
    Assert.Equal<(int * int) list>([ (1, 1) ], dims1x1)
    let dims4x4 = mipChain 4 4 (solid 4 4 1uy 1uy 1uy 1uy) |> List.map (fun (w, h, _) -> (w, h))
    Assert.Equal<(int * int) list>([ (4, 4); (2, 2); (1, 1) ], dims4x4)

[<Fact>]
let ``box mip generation preserves a constant image at every level`` () =
    for (w, h, pixels) in mipChain 4 4 (solid 4 4 100uy 50uy 200uy 255uy) do
        Assert.Equal(w * h * 4, pixels.Length)
        for i in 0 .. w * h - 1 do
            Assert.Equal(100uy, pixels.[i * 4])
            Assert.Equal(50uy, pixels.[i * 4 + 1])
            Assert.Equal(200uy, pixels.[i * 4 + 2])
            Assert.Equal(255uy, pixels.[i * 4 + 3])

// ── clamp-to-edge padding ──

[<Fact>]
let ``partial blocks replicate the last valid pixel row and column`` () =
    let w, h = 3, 7
    let pixels = Array.init (w * h * 4) (fun i -> byte ((i / 4) % 200))
    let pw, ph, padded = padToBlocks w h pixels
    Assert.Equal(4, pw)
    Assert.Equal(8, ph)
    let pixelAt x y =
        let o = (y * pw + x) * 4
        [| padded.[o]; padded.[o + 1]; padded.[o + 2]; padded.[o + 3] |]
    for y in 0 .. h - 1 do
        assertBytesEqual (pixelAt 2 y) (pixelAt 3 y)
    for x in 0 .. pw - 1 do
        assertBytesEqual (pixelAt x 6) (pixelAt x 7)
    assertBytesEqual (Array.sub pixels (2 * 4) 4) (pixelAt 2 0)

[<Fact>]
let ``1x1 padding replicates the single pixel across the block`` () =
    let pixels = solid 1 1 10uy 20uy 30uy 40uy
    let pw, ph, padded = padToBlocks 1 1 pixels
    Assert.Equal(4, pw)
    Assert.Equal(4, ph)
    for i in 0 .. 15 do
        assertBytesEqual pixels (Array.sub padded (i * 4) 4)

// ── normal eligibility ──

[<Fact>]
let ``normal eligibility accepts a flat opaque normal map and rejects signed depth or alpha data`` () =
    let matching = normalImage 10 10 (fun _ _ -> (128uy, 128uy, 255uy, 255uy))
    Assert.True(normalEligible 10 10 matching)
    let signedDepth = normalImage 4 4 (fun _ _ -> (128uy, 128uy, 64uy, 255uy))
    Assert.False(normalEligible 4 4 signedDepth)
    let extraAlpha = normalImage 4 4 (fun x y -> (128uy, 128uy, 255uy, if x = 0 && y = 0 then 254uy else 255uy))
    Assert.False(normalEligible 4 4 extraAlpha)

[<Fact>]
let ``normal eligibility allows up to two percent outlier texels`` () =
    let withMismatches count =
        normalImage 10 10 (fun x y ->
            if y = 0 && x < count then (230uy, 230uy, 255uy, 255uy)
            else (128uy, 128uy, 255uy, 255uy))
    Assert.True(normalEligible 10 10 (withMismatches 2))
    Assert.False(normalEligible 10 10 (withMismatches 3))

// ── format selection and role mapping ──

[<Fact>]
let ``role to interpretation mapping covers every material role`` () =
    Assert.Equal(Display, interpretationOf Albedo)
    Assert.Equal(Display, interpretationOf Emissive)
    Assert.Equal(Numeric, interpretationOf MetallicRoughness)
    Assert.Equal(TextureInterpretation.Normal, interpretationOf MaterialRole.Normal)
    Assert.Equal(Excluded, interpretationOf Portrait)

[<Fact>]
let ``format selection implements display numeric normal and exception rules`` () =
    let unused () = failwith "pixels should not be requested"
    let display4, display4Bypass = selectFormat Display 4 4 unused
    Assert.Equal(Bc7Srgb, display4)
    Assert.True(display4Bypass.IsNone)
    let display1, display1Bypass = selectFormat Display 1 1 unused
    Assert.Equal(Rgba8Srgb, display1)
    Assert.Equal(Some NoMemorySaving, display1Bypass)
    let numeric4, _ = selectFormat Numeric 4 4 unused
    Assert.Equal(Bc7Linear, numeric4)
    let excluded, excludedBypass = selectFormat Excluded 4 4 unused
    Assert.Equal(Rgba8Linear, excluded)
    Assert.Equal(Some OutOfScope, excludedBypass)
    let matching = normalImage 4 4 (fun _ _ -> (128uy, 128uy, 255uy, 255uy))
    let normal4, normal4Bypass = selectFormat TextureInterpretation.Normal 4 4 (fun () -> matching)
    Assert.Equal(Bc5Linear, normal4)
    Assert.True(normal4Bypass.IsNone)
    let signed = normalImage 4 4 (fun _ _ -> (128uy, 128uy, 64uy, 255uy))
    let signedFormat, signedBypass = selectFormat TextureInterpretation.Normal 4 4 (fun () -> signed)
    Assert.Equal(Rgba8Linear, signedFormat)
    Assert.Equal(Some ExtraChannels, signedBypass)

[<Fact>]
let ``preparePixels returns exact bytes levels and bypass for edge sizes`` () =
    let key3x7 : ResidentKey = { Path = "edge.png"; Revision = "r"; Interpretation = Display }
    let prepared3x7 = preparePixels key3x7 3 7 (solid 3 7 10uy 20uy 30uy 255uy)
    Assert.Equal(Bc7Srgb, prepared3x7.Format)
    Assert.Equal<int64>(64L, prepared3x7.Bytes)
    Assert.Equal<int64>(independentBytes true 3 7, prepared3x7.Bytes)
    Assert.Equal(3, prepared3x7.MipLevels)
    match prepared3x7.Payload with
    | CompressedLevels levels ->
        Assert.Equal(3, levels.Length)
        Assert.Equal<int array>([| 3; 1; 1 |], levels |> Array.map (fun l -> l.Width))
        Assert.Equal<int array>([| 7; 3; 1 |], levels |> Array.map (fun l -> l.Height))
    | RawPixels _ -> failwith "3x7 display texture should compress"
    let key1x1 : ResidentKey = { Path = "tiny.png"; Revision = "r"; Interpretation = Display }
    let prepared1x1 = preparePixels key1x1 1 1 (solid 1 1 10uy 20uy 30uy 255uy)
    Assert.Equal(Rgba8Srgb, prepared1x1.Format)
    Assert.Equal(4L, prepared1x1.Bytes)
    Assert.Equal(Some NoMemorySaving, prepared1x1.Bypass)
    Assert.Equal(1, prepared1x1.MipLevels)

// ── native decode edge cases and BC5 fill ──

[<Fact>]
let ``native decode crops padded blocks to logical dimensions and BC5 fills red green only`` () =
    for (w, h) in [ (3, 7); (1, 1) ] do
        let pixels = solid w h 10uy 20uy 30uy 255uy
        let levels = encodeCompressed Bc7Srgb w h pixels
        let decoded = decodeLevel Bc7Srgb levels.[0]
        Assert.Equal(w * h * 4, decoded.Length)
        for i in 0 .. w * h - 1 do
            let o = i * 4
            Assert.InRange(int decoded.[o], 8, 12)
            Assert.InRange(int decoded.[o + 1], 18, 22)
            Assert.InRange(int decoded.[o + 2], 28, 32)
            Assert.InRange(int decoded.[o + 3], 253, 255)
    let pixels5 = solid 4 4 50uy 100uy 0uy 255uy
    let levels5 = encodeCompressed Bc5Linear 4 4 pixels5
    let decoded5 = decodeLevel Bc5Linear levels5.[0]
    Assert.Equal(4 * 4 * 4, decoded5.Length)
    for i in 0 .. 15 do
        let o = i * 4
        Assert.InRange(int decoded5.[o], 48, 52)
        Assert.InRange(int decoded5.[o + 1], 98, 102)
        Assert.Equal(0uy, decoded5.[o + 2])
        Assert.Equal(255uy, decoded5.[o + 3])

// ── native determinism, concurrency budget and error paths ──

[<Fact>]
let ``native encode is byte-identical across thread counts and concurrent preparations`` () =
    let pixels = Array.init (64 * 64 * 4) (fun i -> byte ((i * 37 + 11) % 256))
    let bc7One = encodeNativeBc7 64 64 pixels 1
    let bc7All = encodeNativeBc7 64 64 pixels 0
    assertBytesEqual bc7One bc7All
    let levels7 = encodeCompressed Bc7Srgb 64 64 pixels
    assertBytesEqual bc7All levels7.[0].Data
    let bc5One = encodeNativeBc5 64 64 pixels 1
    let bc5All = encodeNativeBc5 64 64 pixels 0
    assertBytesEqual bc5One bc5All
    let levels5 = encodeCompressed Bc5Linear 64 64 pixels
    assertBytesEqual bc5All levels5.[0].Data
    let key : ResidentKey = { Path = "concurrent.png"; Revision = "r"; Interpretation = Display }
    let results = Array.zeroCreate<byte array> 8
    do Parallel.For(0, results.Length, fun i ->
        let prepared = preparePixels key 64 64 pixels
        results.[i] <-
            match prepared.Payload with
            | CompressedLevels levels -> levels.[0].Data
            | RawPixels _ -> failwith "64x64 display should compress") |> ignore
    for i in 1 .. results.Length - 1 do
        assertBytesEqual results.[0] results.[i]

[<Fact>]
let ``shared codec pool never exceeds its worker budget`` () =
    Assert.True(codecWorkerCount() >= 1)
    let pixels = Array.init (128 * 128 * 4) (fun i -> byte ((i * 13 + 7) % 256))
    let results = Array.zeroCreate<byte array> 4
    do Parallel.For(0, results.Length, fun i ->
        let prepared = preparePixels { Path = "budget.png"; Revision = "r"; Interpretation = Display } 128 128 pixels
        results.[i] <-
            match prepared.Payload with
            | CompressedLevels levels -> levels.[0].Data
            | RawPixels _ -> failwith "128x128 display should compress") |> ignore
    for i in 1 .. results.Length - 1 do
        assertBytesEqual results.[0] results.[i]
    let peak = codecPeakActiveWorkers()
    Assert.InRange(peak, 1, codecWorkerCount())

[<Fact>]
let ``native codec rejects invalid arguments and wrapper rejects invalid inputs`` () =
    let pixels = Array.zeroCreate<byte> (4 * 4 * 4)
    let outBlocks = Array.zeroCreate<byte> 16
    Assert.NotEqual(0, testBc7Encode(pixels, 3, 4, outBlocks, 0))
    Assert.NotEqual(0, testBc7Encode(pixels, 4, 4, outBlocks, -1))
    Assert.NotEqual(0, testBc7Encode(pixels, 0, 4, outBlocks, 0))
    Assert.NotEqual(0, testBc5Encode(pixels, 4, 6, outBlocks, 0))
    Assert.NotEqual(0, testBc7Decode([||], 0, 1, pixels))
    Assert.NotEqual(0, testBc5Decode(outBlocks, 4, 0, pixels))
    Assert.Throws<ArgumentException>(fun () -> encodeCompressed Bc7Srgb 0 4 (Array.zeroCreate<byte> 0) |> ignore) |> ignore
    let badLevel : EncodedLevel = { Width = 4; Height = 4; Data = Array.zeroCreate<byte> 8 }
    Assert.ThrowsAny<Exception>(fun () -> decodeLevel Bc7Srgb badLevel |> ignore) |> ignore

// ── derived-data cache ──

[<Fact>]
let ``cache round-trips compressed payloads and treats corruption or key changes as misses`` () =
    withTempDir (fun dir ->
        let sourcePath = Path.Combine(dir, "tex.png")
        let key : ResidentKey = { Path = sourcePath; Revision = revisionOf 'a'; Interpretation = Display }
        let pixels = solid 4 4 10uy 20uy 30uy 255uy
        let prepared = preparePixels key 4 4 pixels
        match prepared.Payload with
        | CompressedLevels _ -> ()
        | RawPixels _ -> failwith "4x4 display texture should compress"
        do storeCache dir prepared
        let cacheFile = Path.Combine(dir, cacheKeyFileName key)
        Assert.True(File.Exists cacheFile)
        match tryReadCache dir key with
        | Some loaded ->
            Assert.Equal(prepared.Format, loaded.Format)
            Assert.Equal(prepared.Bytes, loaded.Bytes)
            Assert.Equal(prepared.MipLevels, loaded.MipLevels)
            match loaded.Payload with
            | CompressedLevels levels -> Assert.Equal(prepared.MipLevels, levels.Length)
            | RawPixels _ -> failwith "cache round-trip must stay compressed"
        | None -> failwith "cache hit expected"
        let newRevisionKey = { key with Revision = revisionOf 'b' }
        Assert.True((tryReadCache dir newRevisionKey).IsNone)
        let numericKey = { key with Interpretation = Numeric }
        Assert.True((tryReadCache dir numericKey).IsNone)
        let originalBytes = File.ReadAllBytes cacheFile
        do File.WriteAllBytes(cacheFile, originalBytes.[0 .. originalBytes.Length / 2])
        Assert.True((tryReadCache dir key).IsNone)
        do storeCache dir prepared
        do File.WriteAllBytes(cacheFile, Array.zeroCreate<byte> 8)
        Assert.True((tryReadCache dir key).IsNone)
        let tempKey = { key with Revision = revisionOf 'c' }
        do File.WriteAllBytes(Path.Combine(dir, cacheKeyFileName tempKey + ".tmp-dead"), originalBytes)
        Assert.True((tryReadCache dir tempKey).IsNone))

[<Fact>]
let ``cache entries from the previous codec version are not served`` () =
    withTempDir (fun dir ->
        let sourcePath = Path.Combine(dir, "legacy.png")
        let key : ResidentKey = { Path = sourcePath; Revision = revisionOf 'a'; Interpretation = Display }
        let prepared = preparePixels key 4 4 (solid 4 4 10uy 20uy 30uy 255uy)
        do storeCache dir prepared
        let currentFile = Path.Combine(dir, cacheKeyFileName key)
        let validBytes = File.ReadAllBytes currentFile
        let legacyMaterial =
            String.concat "\0" [ Path.GetFullPath sourcePath; key.Revision; interpretationTag key.Interpretation; "bcnencoder-2.2.1/balanced/v2" ]
        let legacyHash =
            SHA256.HashData(Encoding.UTF8.GetBytes legacyMaterial) |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()
        let legacyFile = Path.Combine(dir, legacyHash + ".texcache")
        do File.WriteAllBytes(legacyFile, validBytes)
        do File.Delete currentFile
        Assert.True((tryReadCache dir key).IsNone)
        do storeCache dir prepared
        Assert.True(File.Exists currentFile)
        Assert.True((tryReadCache dir key).IsSome))

[<Fact>]
let ``raw and excluded payloads are not written to the cache`` () =
    withTempDir (fun dir ->
        let key : ResidentKey = { Path = Path.Combine(dir, "portrait.png"); Revision = "r"; Interpretation = Excluded }
        let prepared = preparePixels key 4 4 (solid 4 4 1uy 2uy 3uy 255uy)
        Assert.Equal(Rgba8Linear, prepared.Format)
        do storeCache dir prepared
        Assert.False(File.Exists(Path.Combine(dir, cacheKeyFileName key))))

// ── alpha classification and cache (spec 116) ──

let private gltfMaterial (mode: Gltf.AlphaMode) (factorAlpha: float32) (cutoff: float32) : Gltf.Material =
    { PaneFinish = None
      BaseColor = System.Numerics.Vector4(1.0f, 1.0f, 1.0f, factorAlpha)
      Metallic = 0.0f
      Roughness = 0.8f
      Emissive = System.Numerics.Vector3.Zero
      AlbedoTexture = None
      MetallicRoughnessTexture = None
      NormalTexture = None
      EmissiveTexture = None
      AlphaMode = mode
      AlphaCutoff = cutoff
      DoubleSided = false }

[<Fact>]
let ``analyzeAlpha classifies opaque partial and binary pixels`` () =
    Assert.Equal(AlphaOpaque, analyzeAlpha 4 4 (solid 4 4 10uy 20uy 30uy 255uy))
    let partial = solid 4 4 10uy 20uy 30uy 255uy
    partial.[7] <- 128uy
    Assert.Equal(AlphaPartial, analyzeAlpha 4 4 partial)
    let nearOpaque = solid 4 4 10uy 20uy 30uy 255uy
    nearOpaque.[3] <- 250uy
    Assert.Equal(AlphaPartial, analyzeAlpha 4 4 nearOpaque)
    let binary = solid 4 4 10uy 20uy 30uy 255uy
    binary.[3] <- 0uy
    Assert.Equal(AlphaBinary, analyzeAlpha 4 4 binary)
    Assert.Equal(AlphaBinary, analyzeAlpha 4 4 (solid 4 4 0uy 0uy 0uy 0uy))
    Assert.Throws<ArgumentException>(fun () -> analyzeAlpha 4 4 (Array.zeroCreate<byte> 15) |> ignore) |> ignore

[<Fact>]
let ``alpha class round-trips through the cache and rejects invalid codes`` () =
    withTempDir (fun dir ->
        let key : ResidentKey = { Path = Path.Combine(dir, "glass.png"); Revision = revisionOf 'a'; Interpretation = Display }
        let pixels = solid 4 4 10uy 20uy 30uy 255uy
        pixels.[7] <- 100uy
        let prepared = preparePixels key 4 4 pixels
        Assert.Equal(AlphaPartial, prepared.Alpha)
        do storeCache dir prepared
        match tryReadCache dir key with
        | Some loaded -> Assert.Equal(AlphaPartial, loaded.Alpha)
        | None -> failwith "cache hit expected"
        let cacheFile = Path.Combine(dir, cacheKeyFileName key)
        let valid = File.ReadAllBytes cacheFile
        valid.[10] <- 9uy
        do File.WriteAllBytes(cacheFile, valid)
        Assert.True((tryReadCache dir key).IsNone)
        do storeCache dir prepared
        let again = File.ReadAllBytes cacheFile
        again.[11] <- 1uy
        do File.WriteAllBytes(cacheFile, again)
        Assert.True((tryReadCache dir key).IsNone))

[<Fact>]
let ``effectiveAlphaMode renders factor and texture glass as blend`` () =
    let factorGlass = gltfMaterial Gltf.Blend 0.16f 0.5f
    let textureGlass = gltfMaterial Gltf.Blend 1.0f 0.5f
    let opaque = gltfMaterial Gltf.Opaque 1.0f 0.5f
    Assert.Equal(Gltf.Blend, Texture.effectiveAlphaMode factorGlass None)
    Assert.Equal(Gltf.Blend, Texture.effectiveAlphaMode textureGlass (Some AlphaPartial))
    Assert.Equal(Gltf.Opaque, Texture.effectiveAlphaMode opaque (Some AlphaPartial))

[<Fact>]
let ``effectiveAlphaMode applies the full classification table`` () =
    let mode (mode: Gltf.AlphaMode) (factor: float32) (alpha: AlphaClass option) =
        Texture.effectiveAlphaMode (gltfMaterial mode factor 0.5f) alpha
    Assert.Equal(Gltf.Opaque, mode Gltf.Opaque 0.2f (Some AlphaPartial))
    Assert.Equal(Gltf.Mask, mode Gltf.Mask 0.2f (Some AlphaPartial))
    Assert.Equal(Gltf.Blend, mode Gltf.Blend 0.5f None)
    Assert.Equal(Gltf.Blend, mode Gltf.Blend 0.5f (Some AlphaOpaque))
    Assert.Equal(Gltf.Blend, mode Gltf.Blend 0.5f (Some AlphaBinary))
    Assert.Equal(Gltf.Opaque, mode Gltf.Blend 1.0f None)
    Assert.Equal(Gltf.Opaque, mode Gltf.Blend 1.0f (Some AlphaOpaque))
    Assert.Equal(Gltf.Mask, mode Gltf.Blend 1.0f (Some AlphaBinary))
    Assert.Equal(Gltf.Blend, mode Gltf.Blend 1.0f (Some AlphaPartial))
    Assert.Equal(Gltf.Opaque, mode Gltf.Blend 1.5f (Some AlphaOpaque))
    Assert.Equal(Gltf.Blend, mode Gltf.Blend 0.98f (Some AlphaOpaque))
