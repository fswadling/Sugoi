module ViewportTests

// The reference grid's visibility is the viewport's, gated on editing (spec 093): these assert, with no
// window, that `Viewport.drawGrid` builds the grid while editing, empties it while playing, and restores
// it unchanged when the editor is re-entered. The device-free `DebugDraw` below supplies only the CPU
// accumulator the grid writes into (`Data`/`Count`); its GPU handles are never dereferenced on this path
// (the `test/TestSupport.fs` device-free-fixture precedent).

open System.Numerics
open Xunit
open Entity
open TestSupport

// The grid's own accumulator, without a device. `Data` is generously larger than the grid's ~5,600 floats;
// the accumulator's exact floats-per-vertex stride is private to `render/DebugDraw.fs`, so it is not mirrored.
let private gridDraw () : DebugDraw.DebugDraw =
    { Device = Unchecked.defaultof<_>
      Pipeline = Unchecked.defaultof<_>
      VertexShader = Unchecked.defaultof<_>
      FragmentShader = Unchecked.defaultof<_>
      VertexBuffer = Unchecked.defaultof<_>
      TransferBuffer = Unchecked.defaultof<_>
      Bindings = Unchecked.defaultof<_>
      Data = Array.zeroCreate 65536
      StagingBytes = Unchecked.defaultof<_>
      UniformBytes = Unchecked.defaultof<_>
      BufferCapacity = 0
      Count = 0 }

[<Fact>]
let ``debug draw accumulator grows past the initial capacity instead of overflowing`` () =
    let mutable dd =
        { gridDraw () with
            Data = Array.zeroCreate 7
            StagingBytes = Array.zeroCreate 28 }
    let color : DebugDraw.Color = { R = 1.0f; G = 1.0f; B = 1.0f; A = 1.0f }
    // 40,000 lines = 80,000 vertices, beyond the original 65,536-vertex fixed capacity.
    for i in 1 .. 40000 do
        DebugDraw.line &dd Vector3.Zero (Vector3(float32 i, 0.0f, 0.0f)) color
    Assert.Equal(80000, dd.Count)
    Assert.True(dd.Data.Length >= 80000 * 7)
    Assert.Equal(float32 40000, dd.Data.[(80000 - 1) * 7])

let private newState (debugDraw: DebugDraw.DebugDraw) : GameplayState.GameplayState =
    GameplayState.create
        debugDraw
        (Unchecked.defaultof<DebugDraw.DebugDraw>)
        (Unchecked.defaultof<Ui.Ui>)
        (Unchecked.defaultof<Skydome.Skydome>)

[<Fact>]
let ``entering play empties the reference grid`` () =
    let mutable state = newState (gridDraw ())
    state.Editing <- true
    Viewport.drawGrid &state
    Assert.True(state.DebugDraw.Count > 0, "the grid should be built while editing")
    state.Editing <- false
    Viewport.drawGrid &state
    Assert.Equal(0, state.DebugDraw.Count)

[<Fact>]
let ``the reference grid matches the pre-feature grid while editing`` () =
    // The grid the editor drew before this feature: the same build, from an empty accumulator.
    let mutable referenceDraw = DebugDraw.clear (gridDraw ())
    DebugDraw.drawGrid &referenceDraw
    let reference = referenceDraw

    // A fresh state (the editor is active by default).
    let mutable fresh = newState (gridDraw ())
    Viewport.drawGrid &fresh
    Assert.Equal(reference.Count, fresh.DebugDraw.Count)
    Assert.True(Array.forall2 (=) reference.Data fresh.DebugDraw.Data, "the fresh grid must match the reference")

    // And a state just returned from play: the grid is restored, byte-for-byte.
    let mutable state = newState (gridDraw ())
    state.Editing <- false
    Viewport.drawGrid &state
    state.Editing <- true
    Viewport.drawGrid &state
    Assert.Equal(reference.Count, state.DebugDraw.Count)
    Assert.True(Array.forall2 (=) reference.Data state.DebugDraw.Data, "the restored grid must match the reference")

// ── layer markers and picking (spec 114 US1) ──

let private layerState () : Assets.AssetManager * GameplayState.GameplayState * Zone.Zone * EntityRef =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let zone = TestSupport.newZone ()
    let mutable state = newState (gridDraw ())
    state.Zones.[GameplayState.startZone] <- zone
    let layerId = installLinked zone state.Physics assets "room" "room"
    let layer = (Zone.tryLayer zone layerId).Value
    assets, state, zone, partRef layer.PartEpoch 0u 0u

let private xRay (x: float32) : Raycast.Ray =
    { Origin = Vector3(x - 1.0f, 0.5f, 0.5f); Dir = Vector3.UnitX }

let private zRay (x: float32) : Raycast.Ray =
    { Origin = Vector3(x, 0.5f, -1.0f); Dir = Vector3.UnitZ }

[<Fact>]
let ``markers and picking use the layer placement and hidden layers are excluded`` () =
    let assets, initial, zone, partRefValue = layerState ()
    let mutable state = initial
    let layerId = zone.Layers.[0].Id
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.True(state.GizmoDraw.Count > 0)
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state (zRay 0.5f))

    do Zone.setLayerPlacement zone state.Physics assets layerId { transformIdentity with Position = Vector3(10.0f, 0.0f, 0.0f) }
    Assert.Equal(None, Viewport.pick assets state.Physics state (zRay 0.5f))
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state (zRay 10.5f))

    do Zone.setLayerSettings zone state.Physics assets layerId { TestSupport.testLayerSettings with Visible = false }
    Assert.Equal(None, Viewport.pick assets state.Physics state (zRay 10.5f))
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.Equal(0, state.GizmoDraw.Count)

[<Fact>]
let ``a visible collision-disabled layer stays pickable with no bodies while a hidden collision-enabled layer keeps its body but cannot be picked`` () =
    let assets, initial, zone, partRefValue = layerState ()
    let mutable state = initial
    let layerId = zone.Layers.[0].Id
    do Zone.setLayerSettings zone state.Physics assets layerId { TestSupport.testLayerSettings with Collision = false }
    Assert.Equal(0, zone.BodyToEntity.Count)
    Assert.True((Zone.tryLayer zone layerId).Value.Parts.Get { Index = 0u; Generation = 0u } |> fun p -> p.Physics.IsNone)
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state (xRay 0.0f))

    do Zone.setLayerSettings zone state.Physics assets layerId TestSupport.testLayerSettings
    Assert.Equal(1, zone.BodyToEntity.Count)
    do Zone.setLayerSettings zone state.Physics assets layerId { TestSupport.testLayerSettings with Visible = false }
    Assert.Equal(1, zone.BodyToEntity.Count) // hidden collision-enabled bodies remain in physics
    Assert.Equal(None, Viewport.pick assets state.Physics state (xRay 0.0f))

[<Fact>]
let ``picking and markers skip an unloaded layer and include it again on re-enable`` () =
    let assets, initial, zone, partRefValue = layerState ()
    let mutable state = initial
    let layerId = zone.Layers.[0].Id
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.True(state.GizmoDraw.Count > 0)
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state (zRay 0.5f))

    do Zone.setLayerSettings zone state.Physics assets layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.Equal(None, Viewport.pick assets state.Physics state (zRay 0.5f))
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.Equal(0, state.GizmoDraw.Count)

    do Zone.setLayerSettings zone state.Physics assets layerId TestSupport.testLayerSettings
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state (zRay 0.5f))
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.True(state.GizmoDraw.Count > 0)

[<Fact>]
let ``picking a single-sided surface matches from both sides`` () =
    let assets, state, _, partRefValue = layerState ()
    let back = zRay 0.5f
    let front : Raycast.Ray = { Origin = Vector3(0.5f, 0.5f, 1.0f); Dir = Vector3(0.0f, 0.0f, -1.0f) }
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state back)
    Assert.Equal(Some partRefValue, Viewport.pick assets state.Physics state front)

[<Fact>]
let ``picking and markers skip a proximity-unwanted layer while a sibling layer stays available`` () =
    let assets =
        managerWith [] []
            [ "room", roomAsset ()
              "twin", residentAsset "twin" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |] ]
    let zone = TestSupport.newZone ()
    let mutable state = newState (gridDraw ())
    state.Zones.[GameplayState.startZone] <- zone
    let firstId = installLinked zone state.Physics assets "room" "room"
    let secondId = installLinked zone state.Physics assets "twin" "twin"
    do Zone.setLayerPlacement zone state.Physics assets secondId { transformIdentity with Position = Vector3(10.0f, 0.0f, 0.0f) }
    let first = (Zone.tryLayer zone firstId).Value
    let firstRef = partRef first.PartEpoch 0u 0u
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    Assert.True(state.GizmoDraw.Count > 0)
    Assert.Equal(Some firstRef, Viewport.pick assets state.Physics state (zRay 0.5f))

    let proxied = { first.Settings with Streaming = Proximity { LoadDistance = 1.0f; UnloadDistance = 2.0f; DwellSeconds = 0.0f } }
    do Zone.setLayerSettings zone state.Physics assets firstId proxied
    zone.Layers.[0] <- { (Zone.tryLayer zone firstId).Value with Wanted = false; ProximityDwellSeconds = 0.0f }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.Equal(None, Viewport.pick assets state.Physics state (zRay 0.5f))
    state.GizmoDraw <- gridDraw ()
    Viewport.buildLines &state
    // The sibling layer's markers remain; the unwanted layer's marker is absent.
    Assert.True(state.GizmoDraw.Count > 0)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone (zone.Layers.[1].Id)).Value.State)

    zone.Layers.[0] <- { (Zone.tryLayer zone firstId).Value with Wanted = true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.Equal(Some firstRef, Viewport.pick assets state.Physics state (zRay 0.5f))
