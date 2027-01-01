module SplatMapTests

open System
open Xunit
open SplatMap
open TestSupport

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
let ``validateMap scans the Blend budget without allocating`` () =
    let map = emptyMap 64 64
    TestSupport.assertAllocatesNothing 100 10000 (fun () ->
        match validateMap map with
        | Ok () -> ()
        | Error reason -> failwith reason)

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
    let a = { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Weights = weights; Roles = allBlendRoles }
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
          Width = 2; Height = 2; Weights = Array.init 16 byte; Roles = allBlendRoles }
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
          Width = 1; Height = 1; Weights = [| 1uy; 2uy; 3uy; 4uy |]; Roles = allBlendRoles }
    let change = PaintPatch (layoutOf map, [| { Index = 0; Before = sampleUInt32 map.Weights 0; After = sampleUInt32 [| 9uy; 8uy; 7uy; 6uy |] 0 } |])
    let after = applyChange true (Some (Painted map)) change |> Result.toOption |> Option.get
    match after with
    | Some (Painted updated) -> Assert.Equal<uint32>(sampleUInt32 [| 9uy; 8uy; 7uy; 6uy |] 0, sampleUInt32 updated.Weights 0)
    | _ -> Assert.Fail "expected a patched map"
    let before = applyChange false after change |> Result.toOption |> Option.get
    match before with
    | Some (Painted restored) -> Assert.True(sameMap map restored)
    | _ -> Assert.Fail "expected the original map"

// ── spec 128 mixed roles and independent targets ──

let private unpack (packed: uint32) : byte array =
    [| byte (packed &&& 0xFFu)
       byte ((packed >>> 8) &&& 0xFFu)
       byte ((packed >>> 16) &&& 0xFFu)
       byte ((packed >>> 24) &&& 0xFFu) |]

let private pack (red: byte) (green: byte) (blue: byte) (alpha: byte) : uint32 =
    uint32 red ||| (uint32 green <<< 8) ||| (uint32 blue <<< 16) ||| (uint32 alpha <<< 24)

[<Fact>]
let ``role vectors default all Blend and update channels independently`` () =
    Assert.Equal(allBlendRoles, { Red = Blend; Green = Blend; Blue = Blend; Alpha = Blend })
    let roles = allBlendRoles |> withRole Blue Independent |> withRole Alpha Independent
    Assert.Equal(Independent, roleOf Blue roles)
    Assert.Equal(Independent, roleOf Alpha roles)
    Assert.Equal(Blend, roleOf Red roles)
    Assert.Equal(Blend, roleOf Green roles)
    Assert.Equal<ChannelRoles>(roles, rolesOfArray (roleArray roles))
    let plan = planMap 0.0f 0.0f 1.0f 1.0f 1.0f 1.0f 1.0f |> Result.toOption |> Option.get
    Assert.Equal(roles, (createMapWithRoles plan roles).Roles)
    Assert.Equal(allBlendRoles, (createMap plan).Roles)
    Assert.Throws<ArgumentException>(fun () -> rolesOfArray [| Blend; Blend |] |> ignore) |> ignore

[<Fact>]
let ``mixed role Blend paint scales only Blend bytes and leaves Independent bytes`` () =
    let roles = rolesOf Blend Blend Independent Independent
    let packed = pack 10uy 20uy 30uy 40uy
    let struct (next, changed) = applyPackedSampleWithRoles packed roles Red false 0.5f 1.0f
    Assert.True(changed)
    let bytes = unpack next
    // Selected Red blends toward 1, Green scales down, Independent Blue/Alpha are untouched.
    Assert.InRange(bytes.[0], 131uy, 133uy)
    Assert.InRange(bytes.[1], 9uy, 11uy)
    Assert.Equal(30uy, bytes.[2])
    Assert.Equal(40uy, bytes.[3])
    let struct (_, noChange) = applyPackedSampleWithRoles packed roles Red false 0.0f 1.0f
    Assert.False(noChange)

[<Fact>]
let ``independent target coverage moves 20 and 80 percent to 30 and 60 percent at half strength`` () =
    let roles = rolesOf Blend Blend Independent Independent
    let coverage (packed: uint32) : float32 = float32 ((packed >>> 16) &&& 0xFFu) / 255.0f
    let start20 = pack 0uy 0uy 51uy 0uy
    let start80 = pack 0uy 0uy 204uy 0uy
    let struct (from20, changed20) = applyPackedSampleWithRoles start20 roles Blue false 0.5f 0.4f
    let struct (from80, changed80) = applyPackedSampleWithRoles start80 roles Blue false 0.5f 0.4f
    Assert.True(changed20 && changed80)
    Assert.InRange(coverage from20, 0.28f, 0.32f)
    Assert.InRange(coverage from80, 0.58f, 0.62f)
    // A full-strength stroke reaches the requested target directly.
    let struct (full, _) = applyPackedSampleWithRoles start20 roles Blue false 1.0f 0.4f
    Assert.InRange(coverage full, 0.39f, 0.41f)
    // Repeating the same independent update from the same stroke-start value is identical (no compounding).
    let struct (repeat20, _) = applyPackedSampleWithRoles start20 roles Blue false 0.5f 0.4f
    Assert.Equal(from20, repeat20)
    // Painting a full-strength stroke at the existing target is a no-op.
    let atTarget = pack 0uy 0uy 102uy 0uy
    let struct (_, atTargetChanged) = applyPackedSampleWithRoles atTarget roles Blue false 1.0f 0.4f
    Assert.False(atTargetChanged)
    // Painting a fully covered Blend channel at full strength is also a no-op.
    let struct (_, blendNoop) = applyPackedSampleWithRoles (pack 255uy 0uy 0uy 0uy) allBlendRoles Red false 1.0f 1.0f
    Assert.False(blendNoop)

[<Fact>]
let ``erase scales only the selected channel regardless of role`` () =
    let roles = rolesOf Blend Blend Independent Independent
    let packed = pack 200uy 55uy 100uy 80uy
    let struct (next, changed) = applyPackedSampleWithRoles packed roles Blue true 0.5f 1.0f
    Assert.True(changed)
    let bytes = unpack next
    Assert.Equal(200uy, bytes.[0])
    Assert.Equal(55uy, bytes.[1])
    Assert.InRange(bytes.[2], 49uy, 51uy)
    Assert.Equal(80uy, bytes.[3])
    let struct (blendErase, _) = applyPackedSampleWithRoles packed roles Red true 0.5f 1.0f
    let blendBytes = unpack blendErase
    Assert.InRange(blendBytes.[0], 99uy, 101uy)
    Assert.Equal(55uy, blendBytes.[1])
    Assert.Equal(100uy, blendBytes.[2])
    Assert.Equal(80uy, blendBytes.[3])

[<Fact>]
let ``mix of Blend and Independent strokes keeps the Blend budget`` () =
    let roles = rolesOf Blend Blend Independent Blend
    let weights = Array.zeroCreate<byte> 4
    let channels = [| Red; Green; Blue; Alpha |]
    for step in 0 .. 80 do
        let channel = channels.[step % channels.Length]
        let strength = 0.03f + float32 (step % 7) * 0.07f
        ignore (applySampleWithRoles weights 0 roles channel false strength 0.65f)
        Assert.True(int weights.[0] + int weights.[1] + int weights.[3] <= 255)
    // Independent blue may hold 255 without consuming any Blend budget.
    let map = mapWith 1 1 [| 255uy; 255uy; 255uy; 255uy |] (rolesOf Independent Independent Independent Blend)
    Assert.True(validateMap map |> Result.isOk)

[<Fact>]
let ``validateMap enforces the Blend budget using the stored roles`` () =
    let valid = mapWith 1 1 [| 255uy; 255uy; 255uy; 0uy |] (rolesOf Independent Independent Independent Blend)
    Assert.True(validateMap valid |> Result.isOk)
    let invalid = mapWith 1 1 [| 200uy; 200uy; 0uy; 0uy |] allBlendRoles
    match validateMap invalid with
    | Error reason -> Assert.Contains("Blend", reason)
    | Ok () -> Assert.Fail "a sample exceeding the Blend budget must be rejected"
    let blendedAsWell = { invalid with Roles = rolesOf Blend Blend Blend Blend }
    Assert.True(validateMap blendedAsWell |> Result.isError)
    // Independent bytes do not participate in the budget.
    Assert.True(validateMap { invalid with Roles = rolesOf Independent Independent Blend Blend } |> Result.isOk)

[<Fact>]
let ``roles round-trip through reference decode payload patch and equality`` () =
    let roles = rolesOf Blend Independent Blend Independent
    let map = mapWith 2 1 [| 10uy; 20uy; 30uy; 40uy; 50uy; 60uy; 70uy; 80uy |] roles
    let hash = hashMap map
    // Roles are metadata: the payload hash is over raw bytes only.
    Assert.Equal(hash, hashMap { map with Roles = allBlendRoles })
    let reference = referenceOf map hash
    Assert.Equal(roles, reference.Roles)
    match decode reference (encode map) with
    | Error reason -> Assert.Fail reason
    | Ok decoded ->
        Assert.Equal(roles, decoded.Roles)
        Assert.True(sameMap map decoded)
    Assert.False(sameMap map { map with Roles = allBlendRoles })
    Assert.True(samePaint (Some (Painted map)) (Some (Painted { map with Weights = Array.copy map.Weights })))
    Assert.False(samePaint (Some (Painted map)) (Some (Painted { map with Roles = allBlendRoles })))
    // Patches preserve the map's retained roles.
    let layout = layoutOf map
    let change = PaintPatch (layout, [| { Index = 0; Before = sampleUInt32 map.Weights 0; After = pack 1uy 2uy 3uy 4uy } |])
    match applyChange true (Some (Painted map)) change with
    | Error reason -> Assert.Fail reason
    | Ok (Some (Painted patched)) ->
        Assert.Equal(roles, patched.Roles)
        Assert.Equal<uint32>(pack 1uy 2uy 3uy 4uy, sampleUInt32 patched.Weights 0)
    | _ -> Assert.Fail "expected a patched map"
    let changes = [| { Index = 1; Before = 0u; After = pack 5uy 6uy 7uy 8uy } |]
    match applyStrokePatchWithRoles true None layout roles changes with
    | Error reason -> Assert.Fail reason
    | Ok (Some (Painted created)) ->
        Assert.Equal(roles, created.Roles)
        Assert.Equal<uint32>(pack 5uy 6uy 7uy 8uy, sampleUInt32 created.Weights 1)
        match applyStrokePatchWithRoles false (Some (Painted created)) layout roles changes with
        | Ok (Some (Painted reversed)) -> Assert.Equal(roles, reversed.Roles)
        | _ -> Assert.Fail "expected a reversed patch"
    | _ -> Assert.Fail "expected a created map"

[<Fact>]
let ``paint map ids canonicalise and order and paint sources and sparse paint sets compare by identity`` () =
    let extraId = Guid.Parse "B7F3A0C1-2D4E-4F60-8A91-C2D3E4F50617"
    let otherId = Guid.Parse "0A1B2C3D-4E5F-4A6B-8C7D-9E0F1A2B3C4D"
    // Canonical lowercase GUID keys; Primary sorts first, extras by ascending canonical key.
    Assert.Equal("", mapIdKey Primary)
    Assert.Equal("b7f3a0c1-2d4e-4f60-8a91-c2d3e4f50617", mapIdKey (Extra extraId))
    let ordered = [ Extra otherId; Extra extraId; Primary ] |> List.sortWith compareMapIds
    Assert.Equal<PaintMapId list>([ Primary; Extra otherId; Extra extraId ], ordered)
    Assert.Equal("Primary", mapIdName Primary)
    Assert.Equal("Extra b7f3a0c1-2d4e-4f60-8a91-c2d3e4f50617", mapIdName (Extra extraId))
    // PaintSource identity is its map identity and channel.
    let a = { Map = Primary; Channel = Red }
    let b = { Map = Extra extraId; Channel = Red }
    Assert.Equal(a, { Map = Primary; Channel = Red })
    Assert.NotEqual(a, b)
    Assert.NotEqual(a, { Map = Primary; Channel = Blue })
    Assert.Equal(3, Set.ofList [ a; b; { Map = Primary; Channel = Blue }; a ] |> Set.count)
    // Sparse per-map paint: missing maps read zero, updates leave other entries untouched.
    let mapA = mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] allBlendRoles
    let mapB = mapWith 1 1 [| 0uy; 0uy; 60uy; 0uy |] (rolesOf Independent Independent Independent Independent)
    let sparse : PaintSet = Map.ofList [ Primary, Painted mapA; Extra extraId, Painted mapB ]
    Assert.True(samePaint (Some (Painted mapA)) (Map.tryFind Primary sparse))
    Assert.Equal(None, Map.tryFind (Extra otherId) sparse)
    let updated = Map.add (Extra otherId) (Painted mapA) sparse
    Assert.Equal(3, Map.count updated)
    Assert.True(samePaint (Some (Painted mapB)) (Map.tryFind (Extra extraId) updated))
    let removed = Map.remove (Extra extraId) updated
    Assert.False(removed.ContainsKey (Extra extraId))
    Assert.True(samePaint (Some (Painted mapA)) (Map.tryFind Primary removed))
