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
      State = state }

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

let private disabled = { defaultLayerSettings with Loaded = false }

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
