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
      PartMotions = Map.empty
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
              SubmeshCount = submeshCount
              Surfaces = Surface.emptyAssignments; Paints = Map.empty }
          Physics = None
          Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
          Runtime = noPartRuntimePose }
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
    let layer = layerWith "room" "room" placement TestSupport.testLayerSettings Active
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
    let hidden = layerWith "hidden" "a" identityTransform { TestSupport.testLayerSettings with Visible = false } Active
    let noCollision = layerWith "nocollision" "b" identityTransform { TestSupport.testLayerSettings with Collision = false } Active
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ hidden; noCollision ])

[<Fact>]
let ``one active and one loading is loading in either array order then ready when both finish`` () =
    let active = layerWith "a" "a" identityTransform TestSupport.testLayerSettings Active
    let loading = layerWith "b" "b" identityTransform TestSupport.testLayerSettings Loading
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ active; loading ])
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading; active ])
    let doneLayer = { loading with State = Active }
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [ active; doneLayer ])

[<Fact>]
let ``a failed or incompatible layer reports each affected layer with zone layer source and reason`` () =
    let active = layerWith "live" "live" identityTransform TestSupport.testLayerSettings Active
    let failed = layerWith "broken" "broken-asset" identityTransform TestSupport.testLayerSettings (Failed "load exploded")
    let incompatible = layerWith "edited" "edit-asset" identityTransform TestSupport.testLayerSettings (Incompatible "part missing")
    let loading = layerWith "pending" "pending-asset" identityTransform TestSupport.testLayerSettings Loading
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
    let active = layerWith "a" "a" identityTransform TestSupport.testLayerSettings Active
    let unloaded = layerWith "b" "b" identityTransform TestSupport.testLayerSettings Unloaded
    Assert.Equal(EnvironmentLayer.EnvironmentUnloaded, statusOf [ active; unloaded ])

[<Fact>]
let ``removing a failed layer with a loading one leaves loading and removing the last is ready`` () =
    let failed = layerWith "failed" "broken" identityTransform TestSupport.testLayerSettings (Failed "boom")
    let loading = layerWith "loading" "pending" identityTransform TestSupport.testLayerSettings Loading
    match statusOf [ failed; loading ] with
    | EnvironmentLayer.EnvironmentFailed failures -> Assert.Equal(1, List.length failures)
    | other -> Assert.Fail(sprintf "expected Failed, got %A" other)
    Assert.Equal(EnvironmentLayer.EnvironmentLoading, statusOf [ loading ])
    Assert.Equal(EnvironmentLayer.EnvironmentReady, statusOf [])

// ── Unloaded layers: labels, status and count (spec 117 US2) ──

let private disabled = { TestSupport.testLayerSettings with Streaming = Manual false }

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
        let layer = layerWith "room" "room" identityTransform TestSupport.testLayerSettings state
        Assert.Equal(expected, EnvironmentLayer.stateLabel layer)

[<Fact>]
let ``zoneStatus ignores intentionally unloaded layers in every state`` () =
    let active = layerWith "live" "live" identityTransform TestSupport.testLayerSettings Active
    let loading = layerWith "pending" "pending" identityTransform TestSupport.testLayerSettings Loading
    let failed = layerWith "broken" "broken" identityTransform TestSupport.testLayerSettings (Failed "boom")
    let parked = layerWith "parked" "parked" identityTransform TestSupport.testLayerSettings Unloaded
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
    let active = layerWith "a" "a" identityTransform TestSupport.testLayerSettings Active
    let notYet = layerWith "b" "b" identityTransform TestSupport.testLayerSettings Unloaded
    let off = layerWith "c" "c" identityTransform disabled Unloaded
    let offActive = layerWith "d" "d" identityTransform disabled Active
    Assert.Equal(2, countOf [ active; notYet; off; offActive ])

// ── Streaming modes, proximity math and readouts (spec 118) ──

let private proximityLayer (settings: LayerProximity) (wanted: bool) (state: LayerState) : EnvironmentLayer =
    let layer = layerWith "room" "room" identityTransform { TestSupport.testLayerSettings with Streaming = Proximity settings } state
    { layer with Wanted = wanted; ProximityDwellSeconds = 0.0f }

[<Fact>]
let ``defaults are Manual loaded and the default proximity thresholds`` () =
    Assert.Equal(Manual true, TestSupport.testLayerSettings.Streaming)
    Assert.Equal({ LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }, defaultLayerProximity)
    Assert.True(EnvironmentLayer.initialWanted TestSupport.testLayerSettings)
    Assert.False(EnvironmentLayer.initialWanted { TestSupport.testLayerSettings with Streaming = Manual false })
    Assert.False(EnvironmentLayer.initialWanted { TestSupport.testLayerSettings with Streaming = Proximity defaultLayerProximity })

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
    let layer = layerWith "room" "room" placement TestSupport.testLayerSettings Active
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
    let manualOff = { TestSupport.testLayerSettings with Streaming = Manual false }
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
        let manual = layerWith "room" "room" identityTransform TestSupport.testLayerSettings state
        Assert.Equal(expected, EnvironmentLayer.stateLabel manual)

[<Fact>]
let ``zoneStatus skips non-wanted proximity layers and reports failures only when wanted`` () =
    let active = layerWith "live" "live" identityTransform TestSupport.testLayerSettings Active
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

// ── part surface validation and fade math (specs 120/123) ──

let private flatPaneBounds : Gltf.Bounds =
    { Min = Vector3(-0.5f, -0.5f, 0.0f); Max = Vector3(0.5f, 0.5f, 0.0f) }

let private insideNegZ = Vector3(0.0f, 0.0f, -1.0f)

let private testLibrary : ShaderLibrary.ShaderLibrary =
    ([ { ShaderLibrary.Name = "Standard"; Program = Surface.defaultStandard }
       { Name = "Standard2"; Program = Surface.defaultStandard }
       { Name = "SchoolGlass"; Program = TestSupport.windowProgram insideNegZ }
       { Name = "SchoolGlass2"; Program = TestSupport.windowProgram insideNegZ } ] : ShaderLibrary.ShaderDefinition list)
    |> ShaderLibrary.ofList
    |> function Ok library -> library | Error reason -> failwith reason

let private texturedProgram (tileMetres: float32) : Surface.Program =
    let ground = TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = tileMetres }) Map.empty [||] None None
    TestSupport.standardProgram ground

let private shader (name: string) : Surface.StaticAssignment = Surface.staticShaderOnly name
let private withInside (inside: Vector3) (assignment: Surface.StaticAssignment) =
    { assignment with Overrides = { Inside = Some inside } }
let private layerForSurfaces (name: string) =
    layerWith name name transformIdentity { TestSupport.testLayerSettings with Shader = shader "Standard" } Active

let private partSurfaceAt (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : Surface.PartSurface =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Assignments =
        { Whole = Some (withInside inside (shader "SchoolGlass"))
          Slots = [||] } }

[<Fact>]
let ``validatePartSurfaces accepts valid entries and refuses malformed ones`` () =
    Assert.Equal(Ok (), Surface.validatePartSurfaces [| partSurfaceAt "window" 0 1 insideNegZ |])
    Assert.Equal(Ok (), Surface.validatePartSurfaces [||])
    let invalid =
        [ "empty name", partSurfaceAt "" 0 1 insideNegZ
          "negative index", partSurfaceAt "window" -1 1 insideNegZ
          "zero count", partSurfaceAt "window" 0 0 insideNegZ
          "zero inside", partSurfaceAt "window" 0 1 Vector3.Zero
          "nan inside", partSurfaceAt "window" 0 1 (Vector3(Single.NaN, 0.0f, -1.0f)) ]
    for (label, surface) in invalid do
        let validation = Surface.validatePartSurfaces [| surface |]
        match validation with
        | Ok () -> Assert.Fail(sprintf "expected %s to be refused" label)
        | Error _ -> ()
    let duplicate = Surface.validatePartSurfaces [| partSurfaceAt "window" 0 1 insideNegZ; partSurfaceAt "window" 0 1 insideNegZ |]
    match duplicate with
    | Ok () -> Assert.Fail "expected duplicate keys to be refused"
    | Error reason -> Assert.Contains("duplicated", reason)

[<Fact>]
let ``paneFadeFactor is near inside and beyond thresholds and smooth in between`` () =
    let bounds = flatPaneBounds
    let inside = insideNegZ
    let fadeAt z = EnvironmentLayer.paneFadeFactor (Vector3(0.0f, 0.0f, z)) Matrix4x4.Identity bounds inside
    Assert.Equal(0.0f, fadeAt 0.0f)
    Assert.Equal(0.0f, fadeAt -5.0f)       // inside
    Assert.Equal(0.0f, fadeAt 6.0f)
    Assert.Equal(0.0f, fadeAt 5.0f)
    Assert.Equal(1.0f, fadeAt 7.0f)
    Assert.Equal(1.0f, fadeAt 8.0f)
    Assert.Equal(0.5f, fadeAt 6.5f, 6)

[<Fact>]
let ``outside 0.1 m samples rise monotonically from 18 to 100 percent and agree on return`` () =
    let bounds = flatPaneBounds
    let inside = insideNegZ
    let at distance = EnvironmentLayer.effectiveOpacity 0.18f (EnvironmentLayer.paneFadeFactor (Vector3(0.0f, 0.0f, distance)) Matrix4x4.Identity bounds inside)
    let forward = [| for i in 0 .. 10 -> at (6.0f + float32 i * 0.1f) |]
    Assert.Equal(0.18f, forward.[0], 4)
    Assert.Equal(1.0f, forward.[10], 4)
    for i in 1 .. 10 do
        Assert.True(forward.[i] > forward.[i - 1], sprintf "sample %d did not increase" i)
    let backward = [| for i in 10 .. -1 .. 0 -> at (6.0f + float32 i * 0.1f) |]
    for i in 0 .. 10 do
        Assert.True(abs (forward.[i] - backward.[10 - i]) <= 0.01f)
    // Inside stays at the authored near opacity at the same sampled distances.
    for i in 0 .. 10 do
        let d = 6.0f + float32 i * 0.1f
        let insideValue = EnvironmentLayer.effectiveOpacity 0.18f (EnvironmentLayer.paneFadeFactor (Vector3(0.0f, 0.0f, -d)) Matrix4x4.Identity bounds inside)
        Assert.Equal(0.18f, insideValue, 4)

[<Fact>]
let ``inside includes the pane plane and flipping the inside direction swaps the sides`` () =
    let bounds : Gltf.Bounds = { Min = Vector3(-2.0f, -2.0f, 0.0f); Max = Vector3(2.0f, 2.0f, 0.0f) }
    let inside = Vector3.UnitZ
    let outsideCam = Vector3(0.0f, 0.0f, 8.0f)
    let insideCam = Vector3(0.0f, 0.0f, -8.0f)
    Assert.Equal(0.0f, EnvironmentLayer.paneFadeFactor outsideCam Matrix4x4.Identity bounds inside)
    Assert.Equal(1.0f, EnvironmentLayer.paneFadeFactor insideCam Matrix4x4.Identity bounds inside)
    // On the plane (dot = 0) counts as inside even far from the pane centre.
    Assert.Equal(0.0f, EnvironmentLayer.paneFadeFactor (Vector3(10.0f, 0.0f, 0.0f)) Matrix4x4.Identity bounds inside)
    // Flipping swaps which side is inside.
    Assert.Equal(1.0f, EnvironmentLayer.paneFadeFactor outsideCam Matrix4x4.Identity bounds -inside)
    Assert.Equal(0.0f, EnvironmentLayer.paneFadeFactor insideCam Matrix4x4.Identity bounds -inside)

[<Fact>]
let ``paneFadeFactor follows oriented and translated bounds and a wide pane from the side`` () =
    let world =
        Matrix4x4.CreateRotationY(0.7f)
        * Matrix4x4.CreateRotationX(-0.25f)
        * Matrix4x4.CreateTranslation(Vector3(3.0f, 1.0f, -2.0f))
    let outsideDir =
        let insideWorld = Vector3.TransformNormal(insideNegZ, Gpu.normalMatrix world)
        -Vector3.Normalize insideWorld
    let center = Vector3.Transform((flatPaneBounds.Min + flatPaneBounds.Max) * 0.5f, world)
    let fade = EnvironmentLayer.paneFadeFactor (center + outsideDir * 6.5f) world flatPaneBounds insideNegZ
    Assert.Equal(0.5f, fade, 5)
    let insideFade = EnvironmentLayer.paneFadeFactor (center - outsideDir * 8.0f) world flatPaneBounds insideNegZ
    Assert.Equal(0.0f, insideFade)
    // Beside a wide pane its centre is 8 m away, but the nearest surface is about 1 m away.
    let wide : Gltf.Bounds = { Min = Vector3(-5.0f, -0.5f, 0.0f); Max = Vector3(5.0f, 0.5f, 0.0f) }
    let side = EnvironmentLayer.paneFadeFactor (Vector3(6.0f, 0.0f, 0.05f)) Matrix4x4.Identity wide insideNegZ
    Assert.Equal(0.0f, side, 4)
    let centre = EnvironmentLayer.paneFadeFactor (Vector3(0.0f, 0.0f, 8.0f)) Matrix4x4.Identity wide insideNegZ
    Assert.Equal(1.0f, centre)

[<Fact>]
let ``proposeInsideDirection chooses the thin axis toward room bounds and flips with the room side`` () =
    let paneW = 2.0f
    let world = Matrix4x4.CreateTranslation(Vector3(0.0f, 0.0f, 5.0f))
    let roomOnNegativeZ : Gltf.Bounds = { Min = Vector3(-1.0f, -1.0f, -1.0f); Max = Vector3(1.0f, 1.0f, 1.0f) }
    let roomOnPositiveZ : Gltf.Bounds = { Min = Vector3(-1.0f, -1.0f, 9.0f); Max = Vector3(1.0f, 1.0f, 11.0f) }
    match EnvironmentLayer.proposeInsideDirection flatPaneBounds world (ValueSome roomOnNegativeZ) with
    | ValueSome dir -> assertVec3 0.0001f -Vector3.UnitZ dir
    | ValueNone -> Assert.Fail "expected a proposed inside direction"
    match EnvironmentLayer.proposeInsideDirection flatPaneBounds world (ValueSome roomOnPositiveZ) with
    | ValueSome dir -> assertVec3 0.0001f Vector3.UnitZ dir
    | ValueNone -> Assert.Fail "expected a proposed inside direction"
    match EnvironmentLayer.proposeInsideDirection flatPaneBounds world (ValueSome { Min = Vector3(-paneW, -paneW, -1.0f); Max = Vector3(paneW, paneW, 1.0f) }) with
    | ValueSome dir -> assertVec3 0.0001f -Vector3.UnitZ dir
    | ValueNone -> Assert.Fail "expected a proposed inside direction"
    match EnvironmentLayer.proposeInsideDirection flatPaneBounds world ValueNone with
    | ValueSome dir -> assertVec3 0.0001f Vector3.UnitZ dir
    | ValueNone -> Assert.Fail "expected the positive-axis fallback"
    let inverted : Gltf.Bounds = { Min = Vector3.One; Max = Vector3.Zero }
    Assert.Equal(ValueNone, EnvironmentLayer.proposeInsideDirection inverted world ValueNone)

[<Fact>]
let ``unresolvedPartSurfaces reports missing and non-glass parts and keeps valid ones`` () =
    let blendSub =
        { triangleSubmesh () with
            Material = { opaqueMaterial () with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "room" [| blendSub |] [| environmentPart "pane" 0 1 |]
    let parts = withPart "pane" 0 1
    let layer = layerForSurfaces "glass"
    Assert.Empty(SurfaceResolver.unresolvedPartSurfaces testLibrary layer asset parts)
    let missingLayer = { layer with Settings = { layer.Settings with PartSurfaces = [| partSurfaceAt "other" 0 1 insideNegZ |] } }
    let missing = SurfaceResolver.unresolvedPartSurfaces testLibrary missingLayer asset parts
    Assert.Equal(1, missing.Length)
    Assert.Contains("matching", snd missing.[0])
    Assert.Contains("Shader 'SchoolGlass'", snd missing.[0])
    let opaqueAsset = residentAsset "opaque" [| triangleSubmesh () |] [| environmentPart "frame" 0 1 |]
    let opaqueLayer = { layer with Settings = { layer.Settings with PartSurfaces = [| partSurfaceAt "frame" 0 1 insideNegZ |] } }
    let noGlass = SurfaceResolver.unresolvedPartSurfaces testLibrary opaqueLayer opaqueAsset (withPart "frame" 0 1)
    Assert.Equal(1, noGlass.Length)
    Assert.Contains("glass", snd noGlass.[0])

[<Fact>]
let ``linked layers defer surface validation until their source layout materialises`` () =
    let pending = layerWith "glass" "glass" transformIdentity TestSupport.testLayerSettings Unloaded
    Assert.True(EnvironmentLayer.partLayoutPending pending)
    Assert.False(EnvironmentLayer.partLayoutPending { pending with SourceRevision = 1UL })
    Assert.False(EnvironmentLayer.partLayoutPending { pending with Link = Editable })

// ── surface resolution and eligibility (spec 123) ──

let private modeSub (materialIndex: int) (mode: Gltf.AlphaMode) : EnvironmentAsset.LoadedSubmesh =
    let baseSub = triangleSubmesh ()
    { baseSub with
        MaterialIndex = materialIndex
        Material = { baseSub.Material with AlphaMode = mode } }

let private rendererFor (asset: EnvironmentAsset.EnvironmentAsset) (submeshCount: int) : EnvironmentRender.EnvironmentRender =
    EnvironmentRender.create asset Quaternion.Identity 0 submeshCount (EnvironmentAsset.bounds asset)

let private fadeWhole (_inside: Vector3) : Surface.Assignments =
    { Whole = Some (shader "SchoolGlass")
      Slots = [||] }

let private fadeSlot (slot: int) (inside: Vector3) : Surface.Assignments =
    { Whole = None
      Slots = [| { Surface.MaterialIndex = slot; Assignment = withInside inside (shader "SchoolGlass") } |] }

[<Fact>]
let ``fade eligibility requires a blended submesh in the target or slot`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |] [| environmentPart "mix" 0 2 |]
    let renderer = rendererFor asset 2
    let inside = Vector3.UnitZ
    Assert.Equal(Ok (), SurfaceResolver.validateEligibility testLibrary None renderer Surface.emptyAssignments (fadeWhole inside))
    Assert.Equal(Ok (), SurfaceResolver.validateEligibility testLibrary None renderer Surface.emptyAssignments (fadeSlot 3 inside))
    let opaqueSlot = SurfaceResolver.validateEligibility testLibrary None renderer Surface.emptyAssignments (fadeSlot 4 inside)
    match opaqueSlot with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected the opaque slot fade to be rejected"

    let opaque = residentAsset "opaque" [| modeSub 0 Gltf.Opaque |] [| environmentPart "wall" 0 1 |]
    let opaqueRenderer = rendererFor opaque 1
    let opaqueTarget = SurfaceResolver.validateEligibility testLibrary None opaqueRenderer Surface.emptyAssignments (fadeWhole inside)
    match opaqueTarget with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected a fade on an opaque target to be rejected"

[<Fact>]
let ``resolution drops the fade on non-blended submeshes and suppresses it on invalid bounds`` () =
    let subs = [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |]
    let inside = insideNegZ
    let mixed = SurfaceResolver.resolvePropSlice testLibrary (fadeWhole inside) bounds subs 0 2
    Assert.Equal(Surface.StaticWindowPbr, mixed.[0].Technique)
    Assert.Equal(1.0f, mixed.[0].InstanceData.Data0.W)
    Assert.Equal(Vector4(inside, 0.0f), mixed.[0].InstanceData.Data2)
    Assert.Equal(Surface.StaticPbr, mixed.[1].Technique)
    Assert.Equal({ Surface.emptyResolved with Technique = Surface.StaticPbr }, mixed.[1])

    let invalidBounds : Gltf.Bounds = { Min = Vector3.One; Max = Vector3.Zero }
    let invalid = SurfaceResolver.resolvePropSlice testLibrary (fadeWhole inside) invalidBounds [| modeSub 3 Gltf.Blend |] 0 1
    Assert.Equal(Surface.StaticWindowPbr, invalid.[0].Technique)
    Assert.Equal(0.0f, invalid.[0].InstanceData.Data0.W)

    let celAssignments : Surface.Assignments = { Whole = Some (shader "SchoolGlass2"); Slots = [||] }
    let celMixed = SurfaceResolver.resolvePropSlice testLibrary celAssignments bounds subs 0 2
    Assert.Equal(Surface.StaticWindowPbr, celMixed.[0].Technique)
    Assert.Equal(Surface.StaticPbr, celMixed.[1].Technique)
    let unassigned = SurfaceResolver.resolvePropSlice testLibrary Surface.emptyAssignments bounds subs 0 2
    Assert.Empty(unassigned)

[<Fact>]
let ``a slot assignment applies to every primitive sharing its source material`` () =
    let subs = [| modeSub 3 Gltf.Blend; modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |]
    let inside = insideNegZ
    let resolved = SurfaceResolver.resolvePartSlice testLibrary (shader "Standard") None (fadeSlot 3 inside) bounds subs 0 3
    Assert.Equal(Surface.StaticWindowPbr, resolved.[0].Technique)
    Assert.Equal(Surface.StaticWindowPbr, resolved.[1].Technique)
    Assert.Equal(Vector4(inside, 0.0f), resolved.[1].InstanceData.Data2)
    Assert.Equal(Surface.StaticPbr, resolved.[2].Technique)
    Assert.Equal({ Surface.emptyResolved with Technique = Surface.StaticPbr }, resolved.[2])
    let celAssignments : Surface.Assignments = { Whole = None; Slots = [| { Surface.MaterialIndex = 3; Assignment = shader "SchoolGlass2" } |] }
    let celResolved = SurfaceResolver.resolvePartSlice testLibrary (shader "Standard") None celAssignments bounds subs 0 3
    Assert.Equal(Surface.StaticWindowPbr, celResolved.[0].Technique)
    Assert.Equal(Surface.StaticWindowPbr, celResolved.[1].Technique)
    Assert.Equal(Surface.StaticPbr, celResolved.[2].Technique)

[<Fact>]
let ``effectiveProgram omits a fade on opaque or missing material slots`` () =
    let subs = [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |]
    let asset = residentAsset "mix" subs [| environmentPart "door" 0 2 |]
    let renderer = rendererFor asset 2
    let fade = TestSupport.windowProgram Vector3.UnitZ
    let plain = Surface.defaultStandard
    Assert.Equal(fade, SurfaceResolver.effectiveProgram (Some 3) renderer fade)
    Assert.Equal(plain, SurfaceResolver.effectiveProgram (Some 4) renderer fade)
    Assert.Equal(plain, SurfaceResolver.effectiveProgram (Some 5) renderer fade)
    Assert.Equal(fade, SurfaceResolver.effectiveProgram None renderer fade)

[<Fact>]
let ``existing unresolved slot fades do not block unrelated edits or removal`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend |] [| environmentPart "mix" 0 1 |]
    let renderer = rendererFor asset 1
    let inside = insideNegZ
    let slot3 : Surface.SlotAssignment = { MaterialIndex = 3; Assignment = withInside inside (shader "SchoolGlass") }
    let slot5 : Surface.SlotAssignment = { MaterialIndex = 5; Assignment = withInside inside (shader "SchoolGlass") }
    let previous : Surface.Assignments = { Whole = None; Slots = [| slot3; slot5 |] }
    let afterRemoving3 : Surface.Assignments = { Whole = None; Slots = [| slot5 |] }
    let afterRemoving5 : Surface.Assignments = { Whole = None; Slots = [| slot3 |] }
    Assert.Equal(Ok (), SurfaceResolver.validateEligibility testLibrary None renderer previous afterRemoving3)
    Assert.Equal(Ok (), SurfaceResolver.validateEligibility testLibrary None renderer previous afterRemoving5)
    let introduced : Surface.Assignments = { Whole = None; Slots = [| slot5 |] }
    // A missing material slot is unavailable geometry: its fade is deferred, not refused.
    Assert.Equal(Ok (), SurfaceResolver.validateEligibility testLibrary None renderer Surface.emptyAssignments introduced)

[<Fact>]
let ``an explicit fading slot on an opaque material is rejected even when the parent fades`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |] [| environmentPart "door" 0 2 |]
    let renderer = rendererFor asset 2
    let parent = Some (shader "SchoolGlass")
    let slot : Surface.Assignments =
        { Whole = None
          Slots = [| { MaterialIndex = 4; Assignment = shader "SchoolGlass2" } |] }
    match SurfaceResolver.validateAssignmentsFor testLibrary parent false renderer Surface.emptyAssignments slot with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an explicit fade on an opaque slot to be rejected despite an inherited parent fade"
    let opaque = residentAsset "opaque" [| modeSub 4 Gltf.Opaque |] [| environmentPart "frame" 0 1 |]
    let opaqueRenderer = rendererFor opaque 1
    let whole : Surface.Assignments = { Whole = Some (shader "SchoolGlass2"); Slots = [||] }
    match SurfaceResolver.validateAssignmentsFor testLibrary parent false opaqueRenderer Surface.emptyAssignments whole with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an explicit whole fade on an opaque part to be rejected despite an inherited parent fade"

[<Fact>]
let ``whole-scope fade eligibility excludes independently selected material slots`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |] [| environmentPart "door" 0 2 |]
    let renderer = rendererFor asset 2
    let assignments : Surface.Assignments =
        { Whole = Some (shader "SchoolGlass")
          Slots = [| { MaterialIndex = 3; Assignment = shader "Standard2" } |] }
    match SurfaceResolver.validateEligibility testLibrary None renderer Surface.emptyAssignments assignments with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an independently selected glass slot to be excluded from whole eligibility"
    match SurfaceResolver.validateTargetEligibility testLibrary None false renderer assignments with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected a known target with only independent glass to reject the whole fade"

[<Fact>]
let ``only unresolvable selections receive the diagnostic technique while inherited scopes and parameter overrides resolve`` () =
    let subs = [| modeSub 3 Gltf.Blend |]
    let layerFade = withInside insideNegZ (shader "SchoolGlass")
    let inheriting = SurfaceResolver.resolvePartSlice testLibrary layerFade None Surface.emptyAssignments bounds subs 0 1
    Assert.Equal(Surface.StaticWindowPbr, inheriting.[0].Technique)
    let overrideOnly : Surface.Assignments =
        { Whole = Some (withInside Vector3.UnitX Surface.emptyStaticAssignment); Slots = [||] }
    let overridden = SurfaceResolver.resolvePartSlice testLibrary layerFade overrideOnly.Whole overrideOnly bounds subs 0 1
    Assert.Equal(Surface.StaticWindowPbr, overridden.[0].Technique)
    Assert.Equal(Vector4(Vector3.UnitX, 0.0f), overridden.[0].InstanceData.Data2)
    let unknown : Surface.Assignments = { Whole = Some (shader "Unknown"); Slots = [||] }
    let unresolved = SurfaceResolver.resolvePartSlice testLibrary layerFade unknown.Whole unknown bounds subs 0 1
    Assert.Equal(Surface.StaticDiagnostic, unresolved.[0].Technique)
    let unselectedParent = SurfaceResolver.resolvePartSlice testLibrary Surface.emptyStaticAssignment None Surface.emptyAssignments bounds subs 0 1
    Assert.Equal(Surface.StaticDiagnostic, unselectedParent.[0].Technique)

[<Fact>]
let ``unresolvedPartSurfaces reports missing material slots carrying ordinary overrides too`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend |] [| environmentPart "pane" 0 1 |]
    let assignments : Surface.Assignments =
        { Whole = None
          Slots = [| { Surface.MaterialIndex = 5; Assignment = shader "Standard2" } |] }
    let surface : Surface.PartSurface =
        { Name = "pane"; SubmeshIndex = 0; SubmeshCount = 1; Assignments = assignments }
    let layer = { layerForSurfaces "elig" with Settings = { TestSupport.testLayerSettings with Shader = shader "Standard"; PartSurfaces = [| surface |] } }
    let unresolved = SurfaceResolver.unresolvedPartSurfaces testLibrary layer asset (withPart "pane" 0 1)
    Assert.Equal(1, unresolved.Length)
    Assert.Contains("not present", snd unresolved.[0])

[<Fact>]
let ``switching between fading definitions revalidates known geometry`` () =
    let opaque = residentAsset "opaque" [| modeSub 4 Gltf.Opaque |] [| environmentPart "frame" 0 1 |]
    let renderer = rendererFor opaque 1
    let previous : Surface.Assignments = { Whole = Some (shader "SchoolGlass"); Slots = [||] }
    let next : Surface.Assignments = { Whole = Some (shader "SchoolGlass2"); Slots = [||] }
    match SurfaceResolver.validateAssignmentsFor testLibrary None false renderer previous next with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected switching fade definitions on an opaque part to revalidate"
    match SurfaceResolver.validateAssignmentsFor testLibrary None true renderer previous next with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected switching fade definitions on an opaque prop to revalidate"

[<Fact>]
let ``deferred eligibility excludes independently selected children and accepts parameter-only overrides`` () =
    let asset = residentAsset "elig" [| modeSub 3 Gltf.Blend; modeSub 4 Gltf.Opaque |] [| environmentPart "door" 0 2 |]
    let parts = withPart "door" 0 2
    let independent : Surface.Assignments =
        { Whole = Some (shader "SchoolGlass")
          Slots = [| { Surface.MaterialIndex = 3; Assignment = shader "Standard" } |] }
    let independentSurface : Surface.PartSurface =
        { Name = "door"; SubmeshIndex = 0; SubmeshCount = 2; Assignments = independent }
    let layer = { layerForSurfaces "elig" with Settings = { TestSupport.testLayerSettings with PartSurfaces = [| independentSurface |] } }
    let rejected = SurfaceResolver.unresolvedPartSurfaces testLibrary layer asset parts
    Assert.Equal(1, rejected.Length)
    Assert.Contains("blended glass", snd rejected.[0])
    let overrideOnly : Surface.Assignments =
        { Whole = Some (shader "SchoolGlass")
          Slots = [| { Surface.MaterialIndex = 4; Assignment = withInside Vector3.UnitX Surface.emptyStaticAssignment } |] }
    let overrideSurface : Surface.PartSurface =
        { Name = "door"; SubmeshIndex = 0; SubmeshCount = 2; Assignments = overrideOnly }
    let acceptedLayer = { layer with Settings = { layer.Settings with PartSurfaces = [| overrideSurface |] } }
    Assert.Empty(SurfaceResolver.unresolvedPartSurfaces testLibrary acceptedLayer asset parts)

[<Fact>]
let ``texture surfaces resolve on opaque geometry and reject blended geometry`` () =
    let library = TestSupport.addLayeredDefinition "Textured" (texturedProgram 1.5f) ShaderLibrary.empty
    let assignments : Surface.Assignments = { Whole = Some (shader "Textured"); Slots = [||] }
    let subs = [| modeSub 0 Gltf.Opaque |]
    let resolved = SurfaceResolver.resolvePropSlice library assignments bounds subs 0 1
    Assert.Equal(Surface.StaticTexturePbr, resolved.[0].Technique)
    Assert.Equal("Meadow", resolved.[0].Resource)
    Assert.Equal(1.5f, resolved.[0].InstanceData.Data0.X)
    let blendedSub = modeSub 0 Gltf.Blend
    let blendedResolved = SurfaceResolver.resolvePropSlice library assignments bounds [| blendedSub |] 0 1
    Assert.Equal(Surface.StaticDiagnostic, blendedResolved.[0].Technique)
    let opaqueAsset = residentAsset "texture-opaque" subs [||]
    let opaqueRenderer = rendererFor opaqueAsset 1
    Assert.Equal(Ok (), SurfaceResolver.validateAssignmentsFor library None true opaqueRenderer Surface.emptyAssignments assignments)
    let blendedAsset = residentAsset "texture-blend" [| blendedSub |] [||]
    let blendedRenderer = rendererFor blendedAsset 1
    match SurfaceResolver.validateAssignmentsFor library None true blendedRenderer Surface.emptyAssignments assignments with
    | Error reason -> Assert.Contains("opaque static geometry", reason)
    | Ok () -> Assert.Fail "expected a texture surface on blended geometry to be rejected"

[<Fact>]
let ``texture layer resolution retains resource and tile across visibility and streaming settings`` () =
    let definition (name: string) (tile: float32) : ShaderLibrary.ShaderDefinition =
        { ShaderLibrary.Name = name; Program = texturedProgram tile }
    let library =
        ShaderLibrary.empty
        |> ShaderLibrary.tryAddDefinition (definition "TexturedPbr" 1.5f)
        |> Result.bind (ShaderLibrary.tryAddDefinition (definition "TexturedOther" 2.25f))
        |> function Ok value -> value | Error reason -> failwith reason
    let subs = [| modeSub 0 Gltf.Opaque |]
    let pbrSettings = { TestSupport.testLayerSettings with Shader = shader "TexturedPbr" }
    let parked = { pbrSettings with Visible = false; Streaming = Manual false }
    let pbrAssignments : Surface.Assignments = { Whole = Some (shader "TexturedPbr"); Slots = [||] }
    let pbrResolved = SurfaceResolver.resolvePartSlice library parked.Shader None pbrAssignments bounds subs 0 1
    Assert.Equal(Surface.StaticTexturePbr, pbrResolved.[0].Technique)
    Assert.Equal("Meadow", pbrResolved.[0].Resource)
    Assert.Equal(1.5f, pbrResolved.[0].InstanceData.Data0.X)
    let celAssignments : Surface.Assignments = { Whole = Some (shader "TexturedOther"); Slots = [||] }
    let celResolved = SurfaceResolver.resolvePartSlice library (shader "TexturedOther") None celAssignments bounds subs 0 1
    Assert.Equal(Surface.StaticTexturePbr, celResolved.[0].Technique)
    Assert.Equal("Meadow", celResolved.[0].Resource)
    Assert.Equal(2.25f, celResolved.[0].InstanceData.Data0.X)
    Assert.Equal(Ok (), SurfaceResolver.validateLayerEligibilityWith library parked.Shader [ (subs, 0, 1, Surface.emptyAssignments) ])
    let blended = [| modeSub 0 Gltf.Blend |]
    match SurfaceResolver.validateLayerEligibilityWith library parked.Shader [ (blended, 0, 1, Surface.emptyAssignments) ] with
    | Error reason -> Assert.Contains("opaque static geometry", reason)
    | Ok () -> Assert.Fail "expected a texture layer on blended geometry to be rejected"

[<Fact>]
let ``a layered ground emits its per-definition requirement pair`` () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.ConstantValue 0.7f))
            None
    let library =
        TestSupport.addLayeredDefinition "PbrL" (TestSupport.standardProgram surface) ShaderLibrary.empty
        |> TestSupport.addLayeredDefinition "LayeredL" (TestSupport.standardProgram surface)
    zone.Library <- library
    state.Shaders <- library
    let layerId = TestSupport.installLinked zone state.Physics assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    do Zone.setLayerSettings zone state.Physics assets layerId { layer.Settings with Shader = testAssignment "LayeredL" }
    let requirements = PaintRequirements.cached zone
    let layeredLayer = (Zone.tryLayer zone layerId).Value
    let mutable found = false
    layeredLayer.Parts.IteriAlive (fun _ _ part ->
        if not found then
            found <- true
            Assert.Equal(Surface.StaticLayeredPbr, part.Renderer.Slice.[0].Technique)
            Assert.Equal("LayeredL", part.Renderer.Slice.[0].LayeredKey))
    Assert.True(found)
    // Switching definitions creates the new layered requirement pair and refreshes.
    do Zone.setLayerSettings zone state.Physics assets layerId { layeredLayer.Settings with Shader = testAssignment "PbrL" }
    let after = PaintRequirements.cached zone
    Assert.False(obj.ReferenceEquals(requirements, after))
    Assert.Contains(struct ("PbrL", ""), after.Pairs)
    Assert.DoesNotContain(struct ("LayeredL", ""), after.Pairs)

[<Fact>]
let ``a damaged consumed map renders diagnostically while a damaged dormant map or plain ground renders normally`` () =
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap = { Id = extraId; Name = "Height"; Channels = { SplatMap.Red = Some "Density"; Green = None; Blue = None; Alpha = None } }
    let layeredGround : Surface.Ground =
        { TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.Explicit 0.8f, 0.2f)))
            None with
            ExtraMaps = [| extra |] }
    let library =
        ShaderLibrary.empty
        |> TestSupport.addLayeredDefinition "Layered" (TestSupport.standardProgram layeredGround)
        |> TestSupport.addLayeredDefinition "Plain" (TestSupport.standardProgram Surface.defaultGround)
    let renderer = rendererFor (TestSupport.crateAsset ()) 1
    let propState (shader: string) (paints: SplatMap.PaintSet) : PropState =
        { Base = entity "prop"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (TestSupport.testAssignment shader); Slots = [||] }
          Paints = paints }
    let reference : SplatMap.Reference =
        { Hash = String.replicate 64 "a"
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = SplatMap.allBlendRoles }
    let damaged = SplatMap.Damaged (reference, "payload is missing")
    let consumed = SurfaceResolver.propSliceWithKey library (propState "Layered" (Map.ofList [ SplatMap.Primary, damaged ])) renderer ""
    Assert.Equal(Surface.StaticDiagnostic, consumed.[0].Technique)
    let dormantRoles = TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent
    let extraDamaged = SplatMap.Damaged ({ reference with Roles = dormantRoles }, "dormant payload is missing")
    let dormant = SurfaceResolver.propSliceWithKey library (propState "Layered" (Map.ofList [ SplatMap.Extra extraId, extraDamaged ])) renderer ""
    Assert.Equal(Surface.StaticLayeredPbr, dormant.[0].Technique)
    let plain = SurfaceResolver.propSliceWithKey library (propState "Plain" (Map.ofList [ SplatMap.Primary, damaged ])) renderer ""
    Assert.Equal(Surface.StaticPbr, plain.[0].Technique)


[<Fact>]
let ``extra-only paint supplies the shared footprint for rendering`` () =
    let extraId = Guid.NewGuid()
    let extra : SplatMap.ExtraMap = { Id = extraId; Name = "Surface"; Channels = { SplatMap.Red = Some "Roughness"; Green = None; Blue = None; Alpha = None } }
    let extraSource : SplatMap.PaintSource = { Map = SplatMap.Extra extraId; Channel = SplatMap.Red }
    let ground : Surface.Ground =
        { Surface.defaultGround with
            ExtraMaps = [| extra |]
            Roughness = Some (SplatMap.PaintedValue (extraSource, Surface.Explicit 0.2f, 0.9f)) }
    let library =
        ShaderLibrary.empty
        |> TestSupport.addLayeredDefinition "Extra" (TestSupport.standardProgram ground)
    let renderer = rendererFor (TestSupport.crateAsset ()) 1
    let extraRoles =
        TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent
    let plan : SplatMap.MapPlan =
        { OriginX = 4.0f; OriginZ = -2.0f; ExtentX = 8.0f; ExtentZ = 6.0f; Width = 16; Height = 12; Density = 2.0f; Reduced = false }
    let map = SplatMap.createMapWithRoles plan extraRoles
    let state : PropState =
        { Base = entity "prop"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (TestSupport.testAssignment "Extra"); Slots = [||] }
          Paints = Map.ofList [ SplatMap.Extra extraId, SplatMap.Painted map ] }
    let resolved = SurfaceResolver.propSliceWithKey library state renderer "key"
    Assert.Equal(Surface.StaticLayeredPbr, resolved.[0].Technique)
    Assert.Equal("key", resolved.[0].PaintKey)
    Assert.Equal(Vector4(4.0f, -2.0f, 8.0f, 6.0f), resolved.[0].InstanceData.Data0)
