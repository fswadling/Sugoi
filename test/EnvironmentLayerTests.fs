module EnvironmentLayerTests

// Pure layer helpers (spec 114): placement validation/composition, part lookup validation and the
// aggregate zone status projection. Device-free, no window and no physics world.

open System
open System.Numerics
open Xunit
open Entity
open SlotMap
open TestSupport

let private identityTransform = transformIdentity

let private layerWith (name: string) (assetId: string) (placement: Transform) (settings: LayerSettings) (state: LayerState) : EnvironmentLayer =
    { Id = 1u
      Name = name
      AssetId = assetId
      Placement = placement
      Settings = settings
      Link = Linked
      PartEpoch = 1u
      Parts = SlotMap<Prop>(4u)
      SourceRevision = 0UL
      State = state
      Wanted = EnvironmentLayer.initialWanted settings
      ProximityDwellSeconds = 0.0f }

let private withPart (name: string) (submeshIndex: int) (submeshCount: int) : SlotMap<Prop> =
    let map = SlotMap<Prop>(4u)
    let prop =
        { State =
            { Base = entity name
              AssetId = None
              SubmeshIndex = submeshIndex
              SubmeshCount = submeshCount }
          Physics = None
          Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender> }
    map.Add prop |> ignore
    map

// ── validatePlacement (FR-003) ──

[<Fact>]
let ``a finite positive uniform placement is accepted`` () =
    Assert.Equal(Ok (), EnvironmentLayer.validatePlacement identityTransform)
    let placed =
        { Position = Vector3(1.0f, 2.0f, 3.0f)
          Rotation = Quaternion.CreateFromYawPitchRoll(0.5f, 0.25f, 0.75f)
          Scale = Vector3(2.0f, 2.0f, 2.0f) }
    Assert.Equal(Ok (), EnvironmentLayer.validatePlacement placed)

[<Fact>]
let ``non-finite position rotation or scale is refused with a reason`` () =
    let position = { identityTransform with Position = Vector3(Single.NaN, 0.0f, 0.0f) }
    let rotation = { identityTransform with Rotation = Quaternion(Single.PositiveInfinity, 0.0f, 0.0f, 1.0f) }
    let scale = { identityTransform with Scale = Vector3(1.0f, Single.NaN, 1.0f) }
    for (label, value) in [ "position", position; "rotation", rotation; "scale", scale ] do
        match EnvironmentLayer.validatePlacement value with
        | Ok () -> Assert.Fail(sprintf "expected a non-finite %s refusal" label)
        | Error reason ->
            Assert.Contains(label, reason)

[<Fact>]
let ``non-positive scale is refused with a reason`` () =
    for scale in [ 0.0f; -1.0f ] do
        let placement = { identityTransform with Scale = Vector3(scale, scale, scale) }
        match EnvironmentLayer.validatePlacement placement with
        | Ok () -> Assert.Fail(sprintf "expected scale %f to be refused" scale)
        | Error reason -> Assert.Contains("positive", reason)

[<Fact>]
let ``non-uniform scale is refused with a reason`` () =
    let placement = { identityTransform with Scale = Vector3(1.0f, 2.0f, 1.0f) }
    match EnvironmentLayer.validatePlacement placement with
    | Ok () -> Assert.Fail "expected non-uniform scale to be refused"
    | Error reason -> Assert.Contains("uniform", reason)

// ── placementMatrix ──

[<Fact>]
let ``placementMatrix composes translation rotation and uniform scale about the asset origin`` () =
    let placement =
        { Position = Vector3(4.0f, 5.0f, 6.0f)
          Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f)
          Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let layer = layerWith "room" "room" placement defaultLayerSettings Active
    let matrix = EnvironmentLayer.placementMatrix layer
    let point = Vector3(1.0f, 0.0f, 0.0f)
    let placed = Vector3.Transform(point, matrix)
    let expected = Vector3.Transform(point, Entity.modelMatrix placement)
    assertVec3 0.0001f expected placed
    Assert.Equal(placement.Position, Vector3(matrix.M41, matrix.M42, matrix.M43))

// ── validateParts ──

[<Fact>]
let ``validateParts accepts live parts whose submesh ranges resolve in the asset`` () =
    let asset = roomAsset ()
    let parts = withPart "wall" 0 1
    Assert.Equal(Ok (), EnvironmentLayer.validateParts asset parts)

[<Fact>]
let ``validateParts refuses a missing range and names the part and asset`` () =
    let asset = roomAsset ()
    let parts = withPart "ghost" 2 1
    match EnvironmentLayer.validateParts asset parts with
    | Ok () -> Assert.Fail "expected a missing part range to be refused"
    | Error reason ->
        Assert.Contains("ghost", reason)
        Assert.Contains("room", reason)
        Assert.Contains("2", reason)

[<Fact>]
let ``validateParts ignores dead slots and accepts an empty map`` () =
    let asset = roomAsset ()
    let parts = SlotMap<Prop>(4u)
    let handle = parts.Add(part "wall")
    do parts.Remove(handle, None)
    Assert.Equal(Ok (), EnvironmentLayer.validateParts asset parts)

// ── zoneStatus truth table (FR-015, SC-007) ──

let private statusOf (layers: EnvironmentLayer list) : EnvironmentLayer.ZoneEnvironmentStatus =
    let array = Array.ofList layers
    EnvironmentLayer.zoneStatus "room" array array.Length

[<Fact>]
let ``zero layers is ready`` () =
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [])

[<Fact>]
let ``all active layers are ready including hidden and collision-disabled`` () =
    let hidden = layerWith "hidden" "a" identityTransform { defaultLayerSettings with Visible = false } Active
    let noCollision = layerWith "nocollision" "b" identityTransform { defaultLayerSettings with Collision = false } Active
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ hidden; noCollision ])

[<Fact>]
let ``one active and one loading is loading in either array order then ready when both finish`` () =
    let active = layerWith "a" "a" identityTransform defaultLayerSettings Active
    let loading = layerWith "b" "b" identityTransform defaultLayerSettings Loading
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ active; loading ])
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading; active ])
    let doneLayer = { loading with State = Active }
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ active; doneLayer ])

[<Fact>]
let ``a failed or incompatible layer reports each affected layer with zone layer source and reason`` () =
    let active = layerWith "live" "live" identityTransform defaultLayerSettings Active
    let failed = layerWith "broken" "broken-asset" identityTransform defaultLayerSettings (Failed "load exploded")
    let incompatible = layerWith "edited" "edit-asset" identityTransform defaultLayerSettings (Incompatible "part missing")
    let loading = layerWith "pending" "pending-asset" identityTransform defaultLayerSettings Loading
    match statusOf [ active; failed; incompatible; loading ] with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(2, List.length failures)
        let first = failures.[0]
        Assert.Equal("room", first.Zone)
        Assert.Equal("broken", first.Layer)
        Assert.Equal("broken-asset", first.Source)
        Assert.Equal("load exploded", first.Reason)
        let second = failures.[1]
        Assert.Equal("edited", second.Layer)
        Assert.Equal("edit-asset", second.Source)
        Assert.Equal("part missing", second.Reason)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)

[<Fact>]
let ``active plus unloaded is unloaded`` () =
    let active = layerWith "a" "a" identityTransform defaultLayerSettings Active
    let unloaded = layerWith "b" "b" identityTransform defaultLayerSettings Unloaded
    Assert.Equal(EnvironmentLayer.EnvironmentUnloaded, statusOf [ active; unloaded ])

[<Fact>]
let ``removing a failed layer with a loading one leaves loading and removing the last is ready`` () =
    let failed = layerWith "failed" "broken" identityTransform defaultLayerSettings (Failed "boom")
    let loading = layerWith "loading" "pending" identityTransform defaultLayerSettings Loading
    match statusOf [ failed; loading ] with
    | EnvironmentLayer.EnvironmentFailed failures -> Assert.Equal(1, List.length failures)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading ])
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [])

// ── Unloaded layers: labels, status and count (spec 117 US2) ──

let private disabled = { defaultLayerSettings with Streaming = Manual false }

let private countOf (layers: EnvironmentLayer list) : int =
    let array = Array.ofList layers
    EnvironmentLayer.unloadedCount array array.Length

[<Fact>]
let ``stateLabel marks an intentionally unloaded layer Unloaded (disabled) in any state`` () =
    for state in [ Unloaded; Loading; Active; Failed "boom"; Incompatible "missing" ] do
        let layer = layerWith "room" "room" identityTransform disabled state
        Assert.Equal("Unloaded (disabled)", EnvironmentLayer.stateLabel layer)
    let labels =
        [ Active, "Resident"
          Unloaded, "Unloaded"
          Loading, "Loading"
          Failed "boom", "Failed: boom"
          Incompatible "missing", "Incompatible: missing" ]
    for (state, expected) in labels do
        let layer = layerWith "room" "room" identityTransform defaultLayerSettings state
        Assert.Equal(expected, EnvironmentLayer.stateLabel layer)

[<Fact>]
let ``zoneStatus ignores intentionally unloaded layers in every state`` () =
    let active = layerWith "live" "live" identityTransform defaultLayerSettings Active
    let loading = layerWith "pending" "pending" identityTransform defaultLayerSettings Loading
    let failed = layerWith "broken" "broken" identityTransform defaultLayerSettings (Failed "boom")
    let parked = layerWith "parked" "parked" identityTransform defaultLayerSettings Unloaded
    let offActive = layerWith "off-active" "off-a" identityTransform disabled Active
    let offLoading = layerWith "off-loading" "off-l" identityTransform disabled Loading
    let offFailed = layerWith "off-broken" "off-f" identityTransform disabled (Failed "boom")
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ active; offActive ])
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading; offActive ])
    Assert.Equal(EnvironmentLayer.EnvironmentUnloaded, statusOf [ parked; offActive ])
    match statusOf [ active; failed; offFailed ] with
    | EnvironmentLayer.EnvironmentFailed failures ->
        Assert.Equal(1, List.length failures)
        Assert.Equal("broken", failures.[0].Layer)
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ offActive; offLoading; offFailed ])
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading; offLoading ])

[<Fact>]
let ``unloadedCount counts only intentionally unloaded layers`` () =
    Assert.Equal(0, countOf [])
    let active = layerWith "a" "a" identityTransform defaultLayerSettings Active
    let notYet = layerWith "b" "b" identityTransform defaultLayerSettings Unloaded
    let off = layerWith "c" "c" identityTransform disabled Unloaded
    let offActive = layerWith "d" "d" identityTransform disabled Active
    Assert.Equal(2, countOf [ active; notYet; off; offActive ])

// ── Streaming modes, proximity math and readouts (spec 118) ──

let private proximityLayer (settings: LayerProximity) (wanted: bool) (state: LayerState) : EnvironmentLayer =
    let layer = layerWith "room" "room" identityTransform { defaultLayerSettings with Streaming = Proximity settings } state
    { layer with Wanted = wanted; ProximityDwellSeconds = 0.0f }

[<Fact>]
let ``defaults are Manual loaded and the default proximity thresholds`` () =
    Assert.Equal(Manual true, defaultLayerSettings.Streaming)
    Assert.Equal({ LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }, defaultLayerProximity)
    Assert.True(EnvironmentLayer.initialWanted defaultLayerSettings)
    Assert.False(EnvironmentLayer.initialWanted { defaultLayerSettings with Streaming = Manual false })
    Assert.False(EnvironmentLayer.initialWanted { defaultLayerSettings with Streaming = Proximity defaultLayerProximity })

[<Fact>]
let ``validateProximity accepts valid values and rejects negative non-finite and inverted margins`` () =
    Assert.Equal(Ok (), EnvironmentLayer.validateProximity defaultLayerProximity)
    Assert.Equal(Ok (), EnvironmentLayer.validateProximity { LoadDistance = 0.0f; UnloadDistance = 0.0f; DwellSeconds = 0.0f })
    let negativeLoad = { defaultLayerProximity with LoadDistance = -1.0f }
    let negativeUnload = { defaultLayerProximity with UnloadDistance = -1.0f }
    let negativeDwell = { defaultLayerProximity with DwellSeconds = -1.0f }
    let nanLoad = { defaultLayerProximity with LoadDistance = Single.NaN }
    let infiniteDwell = { defaultLayerProximity with DwellSeconds = Single.PositiveInfinity }
    let inverted = { defaultLayerProximity with LoadDistance = 12.0f; UnloadDistance = 8.0f }
    for (label, value, expected) in
        [ "load distance", negativeLoad, "load distance"
          "unload distance", negativeUnload, "unload distance"
          "dwell seconds", negativeDwell, "dwell seconds" ] do
        match EnvironmentLayer.validateProximity value with
        | Ok () -> Assert.Fail(sprintf "expected negative %s to be refused" label)
        | Error reason -> Assert.Contains(expected, reason)
    for value in [ nanLoad; infiniteDwell ] do
        match EnvironmentLayer.validateProximity value with
        | Ok () -> Assert.Fail "expected a non-finite value to be refused"
        | Error reason -> Assert.Contains("finite", reason)
    match EnvironmentLayer.validateProximity inverted with
    | Ok () -> Assert.Fail "expected unload < load to be refused"
    | Error reason ->
        Assert.Contains("unload distance", reason)
        Assert.Contains("load distance", reason)

[<Fact>]
let ``worldBounds transforms source bounds by orientation and layer placement`` () =
    let source : Gltf.Bounds = { Min = Vector3(0.0f, 0.0f, 0.0f); Max = Vector3(2.0f, 1.0f, 1.0f) }
    let orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)
    let asset = { roomAsset () with Orientation = orientation; LocalBounds = Some source }
    let placement =
        { Position = Vector3(5.0f, 3.0f, 0.0f)
          Rotation = Quaternion.Identity
          Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let layer = layerWith "room" "room" placement defaultLayerSettings Active
    let actual = EnvironmentLayer.worldBounds layer asset
    let matrix = Matrix4x4.CreateFromQuaternion orientation * Entity.modelMatrix placement
    let expected = Gltf.transformBounds matrix source
    Assert.Equal(ValueSome expected, actual)
    Assert.Equal(ValueNone, EnvironmentLayer.worldBounds layer { asset with LocalBounds = None })

[<Fact>]
let ``distanceSquaredToBounds measures 3D distance to the nearest point with inside at zero`` () =
    let box : Gltf.Bounds = { Min = Vector3(0.0f, 0.0f, 0.0f); Max = Vector3(2.0f, 2.0f, 2.0f) }
    Assert.Equal(0.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(1.0f, 1.0f, 1.0f)) box)
    Assert.Equal(0.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(0.0f, 2.0f, 2.0f)) box)
    Assert.Equal(4.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(4.0f, 1.0f, 1.0f)) box)
    Assert.Equal(2.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(3.0f, 3.0f, 1.0f)) box)
    Assert.Equal(4.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(1.0f, 4.0f, 1.0f)) box)
    Assert.Equal(13.0f, EnvironmentLayer.distanceSquaredToBounds (Vector3(-3.0f, 4.0f, 1.0f)) box)

[<Fact>]
let ``stepProximity loads resets dwell inside the band and unloads after the dwell expires`` () =
    let settings = { LoadDistance = 5.0f; UnloadDistance = 10.0f; DwellSeconds = 2.0f }
    let struct (wanted, dwell) = EnvironmentLayer.stepProximity settings 25.0f false 0.0f 0.1f
    Assert.True wanted
    Assert.Equal(0.0f, dwell)
    // Between load and unload margins a wanted layer stays wanted; an unwanted one stays unwanted.
    let struct (wantedBand, dwellBand) = EnvironmentLayer.stepProximity settings 64.0f true 1.5f 0.1f
    Assert.True wantedBand
    Assert.Equal(0.0f, dwellBand)
    let struct (unwantedBand, _) = EnvironmentLayer.stepProximity settings 64.0f false 0.0f 0.1f
    Assert.False unwantedBand
    // Outside the unload margin the dwell accumulates, then unloads when it expires.
    let struct (stillWanted, dwell1) = EnvironmentLayer.stepProximity settings 121.0f true 0.0f 1.0f
    Assert.True stillWanted
    Assert.Equal(1.0f, dwell1)
    let struct (unloaded, dwell2) = EnvironmentLayer.stepProximity settings 121.0f stillWanted dwell1 1.0f
    Assert.False unloaded
    Assert.Equal(0.0f, dwell2)
    // Re-entering within the unload margin resets an accumulated dwell.
    let struct (reentered, dwell3) = EnvironmentLayer.stepProximity settings 81.0f true 1.0f 0.5f
    Assert.True reentered
    Assert.Equal(0.0f, dwell3)
    // A zero dwell unloads on the first evaluation outside the unload margin.
    let immediate = { settings with DwellSeconds = 0.0f }
    let struct (zeroWanted, _) = EnvironmentLayer.stepProximity immediate 121.0f true 0.0f 0.0f
    Assert.False zeroWanted

[<Fact>]
let ``stateLabel distinguishes Manual disabled from Proximity out of range`` () =
    let manualOff = { defaultLayerSettings with Streaming = Manual false }
    for state in [ Unloaded; Loading; Active; Failed "boom"; Incompatible "missing" ] do
        let layer = layerWith "room" "room" identityTransform manualOff state
        Assert.Equal("Unloaded (disabled)", EnvironmentLayer.stateLabel layer)
    let outOfRange = proximityLayer defaultLayerProximity false Active
    Assert.Equal("Unloaded (proximity)", EnvironmentLayer.stateLabel outOfRange)
    let wantedStates =
        [ Active, "Resident"
          Unloaded, "Unloaded"
          Loading, "Loading"
          Failed "boom", "Failed: boom"
          Incompatible "missing", "Incompatible: missing" ]
    for (state, expected) in wantedStates do
        Assert.Equal(expected, EnvironmentLayer.stateLabel (proximityLayer defaultLayerProximity true state))
        let manual = layerWith "room" "room" identityTransform defaultLayerSettings state
        Assert.Equal(expected, EnvironmentLayer.stateLabel manual)

[<Fact>]
let ``zoneStatus skips non-wanted proximity layers and reports failures only when wanted`` () =
    let active = layerWith "live" "live" identityTransform defaultLayerSettings Active
    let parked = proximityLayer defaultLayerProximity false Unloaded
    let parkedFailed = proximityLayer defaultLayerProximity false (Failed "boom")
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ active; parked; parkedFailed ])
    let loading = proximityLayer defaultLayerProximity false Loading
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ active; loading; parked ])
    let wantedFailed = proximityLayer defaultLayerProximity true (Failed "boom")
    match statusOf [ active; wantedFailed ] with
    | EnvironmentLayer.EnvironmentFailed failures -> Assert.Equal([ "room" ], [ for f in failures -> f.Layer ])
    | other -> Assert.Fail(sprintf "expected EnvironmentFailed, got %A" other)
    Assert.Equal(2, countOf [ active; parked; parkedFailed; proximityLayer defaultLayerProximity true Active ])
