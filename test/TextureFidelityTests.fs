module TextureFidelityTests

open System
open Xunit
open TextureCompression
open TestSupport

// ── synthetic image helpers ──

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

let private visibleCount (pixels: byte array) : int =
    let mutable count = 0
    for i in 0 .. pixels.Length / 4 - 1 do
        if pixels.[i * 4 + 3] >= 128uy then count <- count + 1
    count

// ── fidelity metrics ──

[<Fact>]
let ``BC7 preserves the visible alpha-cutout mask within one percent`` () =
    let w, h = 32, 32
    let pixels = Array.zeroCreate<byte> (w * h * 4)
    for y in 0 .. h - 1 do
        for x in 0 .. w - 1 do
            let cutout = (x - 16) * (x - 16) + (y - 16) * (y - 16) < 14 * 14
            let r = byte (40 + (x * 5) % 180)
            let g = byte (60 + (y * 3) % 150)
            let b = byte (100 + ((x + y) * 2) % 100)
            do setPixel pixels w x y r g b (if cutout then 255uy else 0uy)
    let levels = encodeCompressed Bc7Srgb w h pixels
    let decoded = decodeLevel Bc7Srgb levels.[0]
    let originalVisible = visibleCount pixels
    let decodedVisible = visibleCount decoded
    let tolerance = max 1 (originalVisible / 100)
    Assert.True(abs (originalVisible - decodedVisible) <= tolerance,
        sprintf "visible count %d -> %d (tolerance %d)" originalVisible decodedVisible tolerance)

[<Fact>]
let ``BC5 preserves normal directions within five degrees for at least ninety five percent of texels`` () =
    let w, h = 32, 32
    let source = Array.zeroCreate<byte> (w * h * 4)
    for y in 0 .. h - 1 do
        for x in 0 .. w - 1 do
            let fx = float32 (x - 16) / 40.0f
            let fy = float32 (y - 16) / 40.0f
            let length = sqrt (fx * fx + fy * fy + 1.0f)
            let nx = fx / length
            let ny = fy / length
            let nz = 1.0f / length
            do setPixel source w x y (byte (MathF.Round((nx + 1.0f) * 127.5f))) (byte (MathF.Round((ny + 1.0f) * 127.5f))) (byte (MathF.Round((nz + 1.0f) * 127.5f))) 255uy
    Assert.True(normalEligible w h source)
    let levels = encodeCompressed Bc5Linear w h source
    let decoded = decodeLevel Bc5Linear levels.[0]
    let mutable within = 0
    let mutable total = 0
    let cosLimit = MathF.Cos(5.0f * MathF.PI / 180.0f)
    for i in 0 .. w * h - 1 do
        let o = i * 4
        let sx = float32 source.[o] / 127.5f - 1.0f
        let sy = float32 source.[o + 1] / 127.5f - 1.0f
        let sz = float32 source.[o + 2] / 127.5f - 1.0f
        let slen = sqrt (sx * sx + sy * sy + sz * sz)
        let dx = float32 decoded.[o] / 127.5f - 1.0f
        let dy = float32 decoded.[o + 1] / 127.5f - 1.0f
        let dz = sqrt (max 0.0f (1.0f - dx * dx - dy * dy))
        let dlen = sqrt (dx * dx + dy * dy + dz * dz)
        if slen > 1e-6f && dlen > 1e-6f then
            let cos = Math.Clamp((sx * dx + sy * dy + sz * dz) / (slen * dlen), -1.0f, 1.0f)
            if cos >= cosLimit then within <- within + 1
        else
            within <- within + 1
        total <- total + 1
    let fraction = float within / float total
    Assert.True(fraction >= 0.95, sprintf "only %.3f of normals within 5 degrees" fraction)

[<Fact>]
let ``BC7 preserves opaque and constant alpha within one LSB`` () =
    for alpha in [ 255uy; 128uy ] do
        let w, h = 32, 32
        let pixels = Array.zeroCreate<byte> (w * h * 4)
        for y in 0 .. h - 1 do
            for x in 0 .. w - 1 do
                let r = byte ((40 + x * 5) % 180)
                let g = byte ((60 + y * 3) % 150)
                let b = byte ((100 + (x + y) * 2) % 100)
                do setPixel pixels w x y r g b alpha
        let levels = encodeCompressed Bc7Srgb w h pixels
        let decoded = decodeLevel Bc7Srgb levels.[0]
        for i in 0 .. w * h - 1 do
            let a = int decoded.[i * 4 + 3]
            Assert.True(abs (a - int alpha) <= 1, sprintf "texel %d alpha %d -> %d (source %d)" i (int alpha) a (int alpha))
            if alpha = 255uy then Assert.True(a >= 128, sprintf "opaque texel %d became %d" i a)

[<Fact>]
let ``normal eligibility rejects signed depth varying alpha and more than two percent outliers`` () =
    let matching = normalImage 8 8 (fun _ _ -> (128uy, 128uy, 255uy, 255uy))
    Assert.True(normalEligible 8 8 matching)
    let signedDepth = normalImage 8 8 (fun _ _ -> (128uy, 128uy, 64uy, 255uy))
    Assert.False(normalEligible 8 8 signedDepth)
    let varyingAlpha = normalImage 8 8 (fun x y -> (128uy, 128uy, 255uy, if x = 0 && y = 0 then 200uy else 255uy))
    Assert.False(normalEligible 8 8 varyingAlpha)
    let outliers count =
        normalImage 10 10 (fun x y ->
            if y = 0 && x < count then (230uy, 230uy, 255uy, 255uy)
            else (128uy, 128uy, 255uy, 255uy))
    Assert.True(normalEligible 10 10 (outliers 2))
    Assert.False(normalEligible 10 10 (outliers 3))
