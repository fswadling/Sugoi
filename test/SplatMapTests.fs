module SplatMapTests

open System
open Xunit
open SplatMap

[<Fact>]
let ``planMap derives dimensions from local extents and physical scale`` () =
    let plan = planMap 0.0f 0.0f 20.0f 10.0f 1.0f 1.0f 32.0f |> Result.toOption |> Option.get
    Assert.Equal(640, plan.Width)
    Assert.Equal(320, plan.Height)
    Assert.False(plan.Reduced)
    // Moving the origin does not change the footprint dimensions.
    let moved = planMap 5.0f -3.0f 25.0f 7.0f 1.0f 1.0f 32.0f |> Result.toOption |> Option.get
    Assert.Equal(plan.Width, moved.Width)
    Assert.Equal(plan.Height, moved.Height)
    // Non-uniform scale changes physical size per axis.
    let scaled = planMap 0.0f 0.0f 20.0f 10.0f 2.0f 0.5f 32.0f |> Result.toOption |> Option.get
    Assert.Equal(1280, scaled.Width)
    Assert.Equal(160, scaled.Height)

[<Fact>]
let ``planMap caps the longest axis and refuses zero extent`` () =
    let plan = planMap 0.0f 0.0f 200.0f 10.0f 1.0f 1.0f 32.0f |> Result.toOption |> Option.get
    Assert.Equal(4096, plan.Width)
    Assert.True(plan.Reduced)
    Assert.True(plan.Height > 0)
    let zero = planMap 0.0f 0.0f 0.0f 10.0f 1.0f 1.0f 32.0f
    match zero with
    | Error reason -> Assert.Contains("zero", reason)
    | Ok _ -> Assert.Fail "zero extent should be refused"

[<Fact>]
let ``applySample replaces all channels in floating point before quantizing`` () =
    let weights = Array.zeroCreate<byte> 4
    let mutable strokes = 0
    for _ in 1 .. 100 do
        if applySample weights 0 Red false 0.01f then strokes <- strokes + 1
    let coverage = float32 weights.[0] / 255.0f
    Assert.InRange(coverage, 0.59f, 0.64f)
    Assert.True(strokes > 0)

[<Fact>]
let ``repeated half strength strokes accumulate predictably`` () =
    let weights = Array.zeroCreate<byte> 4
    ignore (applySample weights 0 Green false 0.5f)
    Assert.InRange(weights.[1], 127uy, 129uy)
    ignore (applySample weights 0 Green false 0.5f)
    Assert.InRange(weights.[1], 190uy, 193uy)
    ignore (applySample weights 0 Green false 0.5f)
    Assert.InRange(weights.[1], 222uy, 225uy)

[<Fact>]
let ``weak strength increases never reduce coverage and weights sum within bounds`` () =
    let weights = Array.zeroCreate<byte> 4
    let mutable previous = 0
    for step in 0 .. 25 do
        let strength = 0.0024f + float32 step * 0.0002f
        ignore (applySample weights 0 Red false strength)
        Assert.True(int weights.[0] >= previous)
        previous <- int weights.[0]
        Assert.True(int weights.[0] + int weights.[1] + int weights.[2] + int weights.[3] <= 255)
    // A full-coverage channel leaves room for another channel proportionally.
    let overlap = [| 255uy; 0uy; 0uy; 0uy |]
    ignore (applySample overlap 0 Green false 1.0f)
    Assert.Equal(0uy, overlap.[0])
    Assert.Equal(255uy, overlap.[1])

[<Fact>]
let ``applySample allocates nothing in the paint loop`` () =
    let weights = Array.zeroCreate<byte> 4
    TestSupport.assertAllocatesNothing 100 10000 (fun () -> ignore (applySample weights 0 Red false 0.5f))

[<Fact>]
let ``erase halves coverage on each retrace and preserves other channels`` () =
    let weights = [| 200uy; 55uy; 0uy; 0uy |]
    ignore (applySample weights 0 Red true 0.5f)
    Assert.Equal(100uy, weights.[0])
    Assert.Equal(55uy, weights.[1])
    ignore (applySample weights 0 Red true 0.5f)
    Assert.Equal(50uy, weights.[0])

[<Fact>]
let ``falloff is full inside hardness and zero at the radius`` () =
    Assert.Equal(1.0f, falloff 0.0f 2.0f 0.5f)
    Assert.Equal(1.0f, falloff 1.0f 2.0f 0.5f)
    Assert.Equal(0.0f, falloff 2.0f 2.0f 0.5f)
    Assert.Equal(0.0f, falloff 3.0f 2.0f 0.5f)
    Assert.InRange(falloff 1.5f 2.0f 0.5f, 0.1f, 0.9f)

[<Fact>]
let ``distanceToSegment handles endpoints and segment interior`` () =
    Assert.Equal(0.0f, distanceToSegment 0.0f 0.0f 0.0f 0.0f 10.0f 0.0f)
    Assert.Equal(0.0f, distanceToSegment 5.0f 0.0f 0.0f 0.0f 10.0f 0.0f)
    Assert.Equal(2.0f, distanceToSegment 5.0f 2.0f 0.0f 0.0f 10.0f 0.0f)

[<Fact>]
let ``samePaint compares mapping and payload semantically with reference fast path`` () =
    let weights = [| 10uy; 20uy; 30uy; 40uy |]
    let a = { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Weights = weights }
    let b = { a with Weights = Array.copy weights }
    Assert.True(sameMap a b)
    Assert.False(sameMap a { b with OriginX = 1.0f })
    Assert.False(sameMap a { b with Weights = [| 10uy; 20uy; 30uy; 41uy |] })
    Assert.True(samePaint (Some (Painted a)) (Some (Painted b)))
    Assert.False(samePaint (Some (Painted a)) None)

[<Fact>]
let ``payload hash and decode validate dimensions and bytes`` () =
    let map =
        { OriginX = 1.0f; OriginZ = 2.0f; ExtentX = 3.0f; ExtentZ = 4.0f
          Width = 2; Height = 2; Weights = Array.init 16 byte }
    let hash = hashMap map
    Assert.True(isLowerHex64 hash)
    let reference = referenceOf map hash
    match decode reference (encode map) with
    | Ok decoded -> Assert.True(sameMap map decoded)
    | Error reason -> Assert.Fail reason
    let bytes = Array.copy (encode map)
    bytes.[0] <- bytes.[0] + 1uy
    match decode reference bytes with
    | Error reason -> Assert.Contains("hash", reason)
    | Ok _ -> Assert.Fail "corrupt payload must be rejected"
    match decode { reference with Width = 3 } (encode map) with
    | Error reason -> Assert.Contains("length", reason)
    | Ok _ -> Assert.Fail "length mismatch must be rejected"

[<Fact>]
let ``stroke patch creates a map from nothing and reverses without retaining versions`` () =
    let layout : MapLayout =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 2; Height = 1 }
    let changes = [| { Index = 1; Before = 0u; After = 0x000000FFu } |]
    match applyStrokePatch true None layout changes with
    | Error reason -> Assert.Fail reason
    | Ok (Some (Painted map)) ->
        Assert.Equal(2, map.Width)
        Assert.Equal(255uy, map.Weights.[4])
        Assert.Equal(0uy, map.Weights.[0])
        match applyStrokePatch false (Some (Painted map)) layout changes with
        | Ok (Some (Painted restored)) ->
            for i in 0 .. restored.Weights.Length - 1 do Assert.Equal(0uy, restored.Weights.[i])
        | _ -> Assert.Fail "expected reverse patch"
    | _ -> Assert.Fail "expected a painted map"

[<Fact>]
let ``paint patch apply and reverse restore sample words`` () =
    let map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1; Weights = [| 1uy; 2uy; 3uy; 4uy |] }
    let change = PaintPatch (layoutOf map, [| { Index = 0; Before = sampleUInt32 map.Weights 0; After = sampleUInt32 [| 9uy; 8uy; 7uy; 6uy |] 0 } |])
    let after = applyChange true (Some (Painted map)) change |> Result.toOption |> Option.get
    match after with
    | Some (Painted updated) -> Assert.Equal<uint32>(sampleUInt32 [| 9uy; 8uy; 7uy; 6uy |] 0, sampleUInt32 updated.Weights 0)
    | _ -> Assert.Fail "expected a patched map"
    let before = applyChange false after change |> Result.toOption |> Option.get
    match before with
    | Some (Painted restored) -> Assert.True(sameMap map restored)
    | _ -> Assert.Fail "expected the original map"
