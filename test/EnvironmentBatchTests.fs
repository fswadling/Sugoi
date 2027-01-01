module EnvironmentBatchTests

// The static instancing batch, asserted headlessly: the count -> start-offset arithmetic and the
// per-submesh identity keying, plus the dirty/gather contract and the buffer growth. A zero device is
// safe for `gather` because the prop/part paths only read render data and the instance buffer's
// `ensure` creates zero handles and allocates the CPU staging array; no GPU command is submitted.

open System
open System.Collections.Generic
open System.Numerics
open System.Runtime.InteropServices
open Xunit
open EnvironmentBatch
open EnvironmentAsset
open Entity
open GameplayState
open TestSupport
open Zone


let private gatherStatic (device: Gpu.Device) (zone: Zone.Zone) (frustum: Camera.Frustum voption) (cameraPos: Vector3) : bool =
    Zone.gatherStatic device zone frustum cameraPos PaintStore.emptyLayeredView

let private register (lookup: Dictionary<struct (nativeint * Surface.Technique * bool * string * string * string * nativeint), int>) (next: int) (vertexBuffer: nativeint) (technique: Surface.Technique) (mirrored: bool) (resource: string) (layeredKey: string) (paintKey: string) : int =
    EnvironmentBatch.register lookup next vertexBuffer technique mirrored resource layeredKey paintKey 0n

[<Fact>]
let ``planOffsets gives start offsets, total, and non-empty group count`` () =
    let counts = [| 2; 0; 3 |]
    let starts = Array.zeroCreate 3
    let struct (total, groups) = planOffsets counts starts 3
    Assert.Equal(0, starts.[0])
    Assert.Equal(2, starts.[1])
    Assert.Equal(2, starts.[2])
    Assert.Equal(5, total)
    Assert.Equal(2, groups)

[<Fact>]
let ``planOffsets handles an empty scene`` () =
    let starts = Array.zeroCreate 0
    let struct (total, groups) = planOffsets [||] starts 0
    Assert.Equal(0, total)
    Assert.Equal(0, groups)

[<Fact>]
let ``register keys on submesh identity and facing class, not index`` () =
    // Two assets can both use submesh index 0; their uploaded buffers differ, so
    // they must land in different groups, while a repeat identity reuses its slot.
    let lookup = Dictionary<struct (nativeint * Surface.Technique * bool * string * string * string * nativeint), int>()
    let assetA = 1000n
    let assetB = 2000n
    Assert.Equal(0, register lookup 0 assetA Surface.StaticPbr false "" "" "")
    Assert.Equal(1, register lookup 1 assetB Surface.StaticPbr false "" "" "")
    Assert.Equal(0, register lookup 2 assetA Surface.StaticPbr false "" "" "")
    Assert.Equal(2, register lookup 2 assetA Surface.StaticPbr true "" "" "")

[<Fact>]
let ``texture groups key by resource while tile sizes share a group`` () =
    let lookup = Dictionary<struct (nativeint * Surface.Technique * bool * string * string * string * nativeint), int>()
    let buffer = 1000n
    Assert.Equal(0, register lookup 0 buffer Surface.StaticTexturePbr false "Meadow" "" "")
    Assert.Equal(0, register lookup 1 buffer Surface.StaticTexturePbr false "Meadow" "" "")
    Assert.Equal(1, register lookup 1 buffer Surface.StaticTexturePbr false "Path" "" "")
    Assert.Equal(2, register lookup 2 buffer Surface.StaticDiagnostic false "Meadow" "" "")
    Assert.Equal(3, register lookup 3 buffer Surface.StaticTexturePbr true "Meadow" "" "")

// ── the dirty/gather contract (F-11) ──

[<Fact>]
let ``a clean batch performs no gather and no upload for a thousand frames`` () =
    let _, _, zone = populatedClassroom ()
    // The first gather is the one that builds the scene.
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.False(zone.Batch.Dirty)
    let draws = zone.Batch.DrawCalls
    let instances = zone.Batch.InstanceCount

    let mutable gathers = 0
    let mutable uploads = 0
    let frame () =
        if gatherStatic 0n zone ValueNone Vector3.Zero then
            gathers <- gathers + 1
            uploads <- uploads + 1 // the caller uploads only when gather returned true

    for _ in 1 .. 1000 do frame ()

    Assert.Equal(0, gathers)
    Assert.Equal(0, uploads)
    Assert.Equal(draws, zone.Batch.DrawCalls)
    Assert.Equal(instances, zone.Batch.InstanceCount)
    Assert.False(zone.Batch.Dirty)

[<Fact>]
let ``a clean gather allocates nothing`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        if gatherStatic 0n zone ValueNone Vector3.Zero then failwith "a clean batch gathered")

[<Fact>]
let ``markDirty makes the next gather rebuild`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.False(zone.Batch.Dirty)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)

// ── environment switching (F-05) ──

/// An environment whose single submesh has the given uploaded-buffer identity, so a switch is visible
/// in the batch's lookup.
let private environmentWithMesh (id: string) (vertexBuffer: nativeint) : EnvironmentAsset =
    let submesh =
        { triangleSubmesh () with
            Mesh = { Unchecked.defaultof<StaticMesh.StaticMesh> with VertexBuffer = vertexBuffer } }
    residentAsset id [| submesh |] [| environmentPart "wall" 0 1 |]

[<Fact>]
let ``switching environments resets the batch, so no previous registration survives`` () =
    let assets =
        managerWith [] []
            [ "a", environmentWithMesh "a" 1n
              "b", environmentWithMesh "b" 2n ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state

    do installLinked zone state.Physics assets "a" "a" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (1n, Surface.StaticPbr, false, "", "", "", 0n)))
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (1n, Surface.StaticPbr, true, "", "", "", 0n)))
    Assert.Equal(2, zone.Batch.Registry.Count)

    do installLinked zone state.Physics assets "b" "b" |> ignore
    // Adding a layer reset the batch (clearing the registry and lookup) before activating the incoming one.
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(0, zone.Batch.Registry.Count)
    Assert.Equal(0, zone.Batch.Lookup.Count)

    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(4, zone.Batch.Registry.Count)
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (1n, Surface.StaticPbr, false, "", "", "", 0n)))
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (2n, Surface.StaticPbr, false, "", "", "", 0n)))

[<Fact>]
let ``reset clears every derived count and forces a gather`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.Registry.Count > 0)
    Assert.True(zone.Batch.DrawCalls > 0)

    reset zone.Batch
    Assert.Equal(0, zone.Batch.Registry.Count)
    Assert.Equal(0, zone.Batch.Lookup.Count)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)

// ── buffer growth (F-25) ──

[<Fact>]
let ``the instance buffer grows geometrically rather than per added prop`` () =
    let assets, state, zone = populatedClassroom ()
    let buffer () = zone.Batch.Instances
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    // One crate prop plus the room's one part: the first allocation is still at least four.
    Assert.Equal(4, (buffer ()).Capacity)
    Assert.Equal(4 * InstanceBuffer.stride, (buffer ()).Staging.Length)

    // Six instances (five more crates) exceed four, so the buffer doubles to eight.
    for i in 1 .. 4 do
        do ignore (spawnProp zone state.Physics assets (entity (sprintf "crate%d" i)) "crate")
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(8, (buffer ()).Capacity)

    // A seventh instance fits the existing capacity: no reallocation.
    do ignore (spawnProp zone state.Physics assets (entity "crate5") "crate")
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(8, (buffer ()).Capacity)

// ── spec 113 frustum filtering ──

let private subWithIdentity (vertexBuffer : nativeint) : LoadedSubmesh =
    { triangleSubmesh () with Mesh = { Unchecked.defaultof<StaticMesh.StaticMesh> with VertexBuffer = vertexBuffer } }

let private partAt (name : string) (submeshIndex : int) (position : Vector3) : EnvironmentPart =
    { Name = name
      HierarchyPath = name
      World = Matrix4x4.CreateTranslation position
      Bounds = bounds
      SubmeshIndex = submeshIndex
      SubmeshCount = 1 }

let private cameraFrustum (position : Vector3) (target : Vector3) : Camera.Frustum voption =
    let c = Camera.create position target
    ValueSome (Camera.frustum (Camera.viewProjection c))

/// 400 identical single-submesh objects: 100 centred at z = -5 and 300 clearly outside (x = 50).
let private manyPartsScene () : Assets.AssetManager * GameplayState.GameplayState * Zone.Zone =
    let parts =
        [| for i in 0 .. 399 do
             if i < 100 then
                 let dx = float32 (i % 10) * 0.1f - 0.45f
                 let dy = float32 (i / 10) * 0.1f - 0.45f
                 yield partAt (sprintf "p%d" i) 0 (Vector3(dx, dy, -5.5f))
             else
                 yield partAt (sprintf "p%d" i) 0 (Vector3(50.0f, 0.0f, -5.0f)) |]
    let assets = managerWith [] [] [ "many", residentAsset "many" [| triangleSubmesh () |] parts ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "many" "many" |> ignore
    assets, state, zone

[<Fact>]
let ``frustum filtering keeps 100 of 400 identical parts in one shared draw with 75 percent fewer triangles`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(400, zone.Batch.PartEligible)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(400, zone.Batch.SubmittedTriangles)
    Assert.Equal(400, zone.Batch.Instances.Capacity)

    Assert.True(gatherStatic 0n zone frustum Vector3.Zero)
    Assert.Equal(400, zone.Batch.PartEligible)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.Equal(300, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(100, zone.Batch.InstanceCount)
    Assert.Equal(100, zone.Batch.SubmittedTriangles)
    Assert.Equal(400, zone.Batch.Instances.Capacity)

[<Fact>]
let ``facing away from all static objects draws nothing and returning rebuilds`` () =
    let _, _, zone = manyPartsScene ()
    let lookAway = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))
    let lookBack = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone lookAway Vector3.Zero)
    Assert.Equal(400, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.PartRetained)
    Assert.Equal(400, zone.Batch.PartCulled)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    Assert.True(gatherStatic 0n zone lookBack Vector3.Zero)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(100, zone.Batch.SubmittedTriangles)

[<Fact>]
let ``clean camera membership reuse allocates nothing and uploads nothing`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum Vector3.Zero)
    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        if gatherStatic 0n zone frustum Vector3.Zero then failwith "a clean filtered batch gathered")
    Assert.Equal(100, zone.Batch.PartRetained)

[<Fact>]
let ``a membership-changing camera sweep across two groups reuses full-scene capacity and allocates nothing`` () =
    let partA = partAt "a" 0 (Vector3(-0.5f, -0.5f, -5.5f))
    let partB = partAt "b" 1 (Vector3(-0.5f, -0.5f, 4.5f))
    let asset = residentAsset "two-groups" [| subWithIdentity 11n; subWithIdentity 12n |] [| partA; partB |]
    let assets = managerWith [] [] [ "two-groups", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "two-groups" "two-groups" |> ignore
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let back = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))

    Assert.True(gatherStatic 0n zone front Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.DrawCalls)
    let capacity = zone.Batch.Instances.Capacity
    Assert.True(capacity >= 2, sprintf "full-scene capacity expected >= 2, got %d" capacity)

    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        let mutable i = 0
        if gatherStatic 0n zone front Vector3.Zero then ()
        while i < 2 do
            let changed = gatherStatic 0n zone (if i % 2 = 0 then back else front) Vector3.Zero
            if not changed then failwith "membership change did not rebuild"
            i <- i + 1)
    Assert.Equal(capacity, zone.Batch.Instances.Capacity)
    Assert.Equal(1, zone.Batch.InstanceCount)

[<Fact>]
let ``an equal-count membership swap rebuilds with the new object selected`` () =
    let partA = partAt "a" 0 (Vector3(-0.5f, -0.5f, -5.5f))
    let partB = partAt "b" 1 (Vector3(-0.5f, -0.5f, 4.5f))
    let asset = residentAsset "two-groups" [| subWithIdentity 21n; subWithIdentity 22n |] [| partA; partB |]
    let assets = managerWith [] [] [ "two-groups", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "two-groups" "two-groups" |> ignore
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let back = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))
    Assert.True(gatherStatic 0n zone front Vector3.Zero)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.True(gatherStatic 0n zone back Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.False(gatherStatic 0n zone back Vector3.Zero)

[<Fact>]
let ``same-slot prop replacement marked dirty rebuilds`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let first = spawnProp zone state.Physics assets (entity "first") "crate"
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PropRetained)
    let index = first.Index
    removeProp zone state.Physics first
    let second = spawnProp zone state.Physics assets (entity "second") "crate"
    Assert.Equal(index, second.Index)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PropEligible)
    Assert.Equal(1, zone.Batch.PropRetained)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(1, zone.Batch.InstanceCount)

[<Fact>]
let ``toggling culling off and on rebuilds once per transition then stays clean`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum Vector3.Zero)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(gatherStatic 0n zone frustum Vector3.Zero)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.False(gatherStatic 0n zone frustum Vector3.Zero)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)

[<Fact>]
let ``an empty scene has zero counts and zero draws`` () =
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum Vector3.Zero)
    Assert.Equal(0, zone.Batch.PropEligible)
    Assert.Equal(0, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    Assert.False(gatherStatic 0n zone frustum Vector3.Zero)

// ── spec 114 multi-layer gather, culling, hidden layers and zero allocations ──

let private instanceFloats (batch: EnvironmentBatch) (index: int) : float32 array =
    let span = MemoryMarshal.Cast<byte, float32>(batch.Instances.Staging.AsSpan(index * InstanceBuffer.stride, 64))
    span.ToArray()

let private singlePartAsset (id: string) (vertexBuffer: nativeint) (z: float32) : EnvironmentAsset =
    let part = partAt "part" 0 (Vector3(0.0f, 0.0f, z))
    residentAsset id [| subWithIdentity vertexBuffer |] [| part |]

let private multiLayerRig () : Assets.AssetManager * GameplayState.GameplayState * Zone.Zone =
    let assets =
        managerWith [] []
            [ "a", singlePartAsset "a" 31n -5.0f
              "b", singlePartAsset "b" 32n -5.0f ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    assets, state, zone

[<Fact>]
let ``two layers with different placements render independent instances and culling follows placement`` () =
    let assets, state, zone = multiLayerRig ()
    let firstId = installLinked zone state.Physics assets "a" "first"
    let secondId = installLinked zone state.Physics assets "a" "second"
    let thirdId = installLinked zone state.Physics assets "b" "third"
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(3, zone.Batch.PartEligible)
    Assert.Equal(3, zone.Batch.PartRetained)
    Assert.Equal(3, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.DrawCalls) // a's two layers share one group, b another
    let firstInstance = instanceFloats zone.Batch 0
    Assert.Equal(-5.0f, firstInstance.[14]) // z=-5, same as the second layer

    let placed = { transformIdentity with Position = Vector3(1.0f, 0.0f, 0.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    do Zone.setLayerPlacement zone state.Physics assets firstId placed
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let movedInstance = instanceFloats zone.Batch 0
    Assert.Equal(1.0f, movedInstance.[12])
    Assert.Equal(-10.0f, movedInstance.[14])
    Assert.Equal(2.0f, movedInstance.[0]) // uniform layer scale in the model matrix
    Assert.Equal(-5.0f, (instanceFloats zone.Batch 1).[14])
    Assert.Equal(-5.0f, (instanceFloats zone.Batch 2).[14])
    Assert.Equal(transformIdentity, (Zone.tryLayer zone secondId).Value.Placement)
    Assert.Equal(transformIdentity, (Zone.tryLayer zone thirdId).Value.Placement)

    // A layer moved behind the camera is culled; the other two remain eligible and retained.
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    ignore (gatherStatic 0n zone front Vector3.Zero)
    Assert.Equal(3, zone.Batch.PartRetained)
    let behind = { transformIdentity with Position = Vector3(0.0f, 0.0f, 20.0f) }
    do Zone.setLayerPlacement zone state.Physics assets firstId behind
    Assert.True(gatherStatic 0n zone front Vector3.Zero)
    Assert.Equal(3, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.PartCulled)
    Assert.Equal(2, zone.Batch.InstanceCount)

[<Fact>]
let ``hiding a layer excludes it from eligible retained counts draw calls and instances then restores`` () =
    let assets, state, zone = multiLayerRig ()
    let firstId = installLinked zone state.Physics assets "a" "first"
    do installLinked zone state.Physics assets "b" "second" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.InstanceCount)

    do Zone.setLayerSettings zone state.Physics assets firstId { TestSupport.testLayerSettings with Visible = false }
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone firstId).Value.State)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartEligible)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(1, zone.Batch.SubmittedTriangles)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)

    do Zone.setLayerSettings zone state.Physics assets firstId TestSupport.testLayerSettings
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.DrawCalls)

[<Fact>]
let ``a clean multi-layer camera sweep returns false and allocates nothing`` () =
    let assets, state, zone = multiLayerRig ()
    do installLinked zone state.Physics assets "a" "first" |> ignore
    do installLinked zone state.Physics assets "b" "second" |> ignore
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let shifted = cameraFrustum (Vector3(0.1f, 0.0f, 0.0f)) (Vector3(0.1f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone front Vector3.Zero)
    TestSupport.assertAllocatesNothing 50 600 (fun () ->
        let mutable i = 0
        while i < 2 do
            let frustum = if i % 2 = 0 then front else shifted
            if gatherStatic 0n zone frustum Vector3.Zero then failwith "a clean multi-layer sweep gathered"
            i <- i + 1)

[<Fact>]
let ``reset clears layer snapshots and every aggregate counter`` () =
    let assets, state, zone = multiLayerRig ()
    do installLinked zone state.Physics assets "a" "first" |> ignore
    do installLinked zone state.Physics assets "b" "second" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.LayerSnapshots.Count > 0)
    reset zone.Batch
    Assert.Equal(0, zone.Batch.LayerSnapshots.Count)
    Assert.Equal(0, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PropEligible)
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartRetained)

[<Fact>]
let ``seventeen layers survive removing the middle and adding a replacement with zero-allocation traversal`` () =
    let assetList =
        [ for i in 0 .. 17 -> sprintf "layer-asset-%d" i, singlePartAsset (sprintf "layer-asset-%d" i) (nativeint (100 + i)) -5.0f ]
    let assets = managerWith [] [] assetList
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    for i in 0 .. 16 do
        let id = installLinked zone state.Physics assets (sprintf "layer-asset-%d" i) (sprintf "layer-%d" i)
        let placed = { transformIdentity with Position = Vector3(float32 i * 0.1f, 0.0f, 0.0f) }
        do Zone.setLayerPlacement zone state.Physics assets id placed
    Assert.Equal(17, zone.LayerCount)
    let survivors =
        [ for i in 0 .. zone.LayerCount - 1 do
            if i <> 8 then
                let layer = zone.Layers.[i]
                yield layer.Id, layer.PartEpoch, layer.Placement, partRef layer.PartEpoch 0u 0u ]
    let middleId = zone.Layers.[8].Id
    do Zone.removeLayer zone state.Physics middleId |> ignore
    let replacement = Zone.createLayer zone "layer-asset-17" "layer-17"
    do Zone.installLayer zone state.Physics assets replacement
    Assert.Equal(17, zone.LayerCount)
    for (id, epoch, placement, reference) in survivors do
        match Zone.tryLayer zone id with
        | ValueSome layer ->
            Assert.Equal(epoch, layer.PartEpoch)
            Assert.Equal(placement, layer.Placement)
        | ValueNone -> Assert.Fail(sprintf "surviving layer %d disappeared" id)
        Assert.True(Zone.isAlive zone reference)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    TestSupport.assertAllocatesNothing 20 600 (fun () ->
        if gatherStatic 0n zone ValueNone Vector3.Zero then failwith "a clean seventeen-layer gather allocated or rebuilt")

// ── spec 116 transparency: split, ordering, culling, stats, reset and allocation ──

let private subWithMode (vertexBuffer: nativeint) (mode: Gltf.AlphaMode) : LoadedSubmesh =
    let baseSub = triangleSubmesh ()
    { baseSub with
        Mesh = { Unchecked.defaultof<StaticMesh.StaticMesh> with VertexBuffer = vertexBuffer }
        Material = { baseSub.Material with AlphaMode = mode } }

let private mixedAsset (id: string) : EnvironmentAsset =
    let part =
        { Name = "mix"
          HierarchyPath = "mix"
          World = Matrix4x4.Identity
          Bounds = bounds
          SubmeshIndex = 0
          SubmeshCount = 2 }
    residentAsset id [| subWithMode 101n Gltf.Opaque; subWithMode 102n Gltf.Blend |] [| part |]

let private transparentPanesAsset () : EnvironmentAsset =
    let parts =
        [| partAt "far" 0 (Vector3(0.0f, 0.0f, -5.0f))
           partAt "near" 0 (Vector3(0.0f, 0.0f, -1.0f)) |]
    residentAsset "panes" [| subWithMode 111n Gltf.Blend |] parts

let private transparentSingleAsset () : EnvironmentAsset =
    let part = partAt "pane" 0 (Vector3(0.0f, 0.0f, -5.0f))
    residentAsset "pane" [| subWithMode 121n Gltf.Blend |] [| part |]

let private transparentItem (slot: int) (center: Vector3) : TransparentInstance =
    { Slot = slot
      World = Matrix4x4.Identity
      Normal = Matrix4x4.Identity
      Center = center
      Data = Surface.emptyInstanceData }

let private paneSelection (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : Surface.PartSurface =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Assignments =
        { Whole = Some (TestSupport.withInside inside (TestSupport.testAssignment "SchoolGlass"))
          Slots = [||] } }

let private glassAssetWithHandles (id: string) (vertexBuffer: nativeint) (indexBuffer: nativeint) : EnvironmentAsset =
    let baseSub = subWithMode vertexBuffer Gltf.Blend
    let mesh =
        { Unchecked.defaultof<StaticMesh.StaticMesh> with
            VertexBuffer = vertexBuffer
            IndexBuffer = indexBuffer }
    let part =
        { Name = "pane"
          HierarchyPath = "pane"
          World = Matrix4x4.Identity
          Bounds = bounds
          SubmeshIndex = 0
          SubmeshCount = 1 }
    residentAsset id [| { baseSub with Mesh = mesh } |] [| part |]

[<Fact>]
let ``editable source replacement drops stale draw groups when vertex handles are reused`` () =
    let assets = managerWith [] [] [ "glass", glassAssetWithHandles "glass" 901n 11n ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = installLinked zone state.Physics assets "glass" "glass"
    do Zone.setLayerLink zone state.Physics layerId Editable
    let settings = { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 Vector3.UnitZ |] }
    do Zone.setLayerSettings zone state.Physics assets layerId settings
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let firstSlot = zone.Batch.Lookup.[struct (901n, Surface.StaticWindowPbr, false, "", "", "", 0n)]
    Assert.Equal<nativeint>(11n, zone.Batch.Registry.[firstSlot].Submesh.Mesh.IndexBuffer)

    // The new revision reuses the vertex-buffer handle but supplies a different index buffer.
    assets.Environments.["glass"] <- glassAssetWithHandles "glass" 901n 22n
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let secondSlot = zone.Batch.Lookup.[struct (901n, Surface.StaticWindowPbr, false, "", "", "", 0n)]
    Assert.Equal<nativeint>(22n, zone.Batch.Registry.[secondSlot].Submesh.Mesh.IndexBuffer)
    Assert.True((zone.Batch.Registry |> Seq.forall (fun group -> group.Submesh.Mesh.IndexBuffer = 22n)))

type TransparentInstance with
    member x.FadeEnabled = x.Data.Data0.W > 0.5f
    member x.FadeMin = Vector3(x.Data.Data0.X, x.Data.Data0.Y, x.Data.Data0.Z)
    member x.FadeMax = Vector3(x.Data.Data1.X, x.Data.Data1.Y, x.Data.Data1.Z)
    member x.FadeInside = Vector3(x.Data.Data2.X, x.Data.Data2.Y, x.Data.Data2.Z)
    member x.FadeKey = x.Data

let private fadeFloats (staging: byte array) (index: int) : float32 array =
    MemoryMarshal.Cast<byte, float32>(staging.AsSpan(index * InstanceBuffer.stride + 112, 48)).ToArray()

let private assertDisabledFade (staging: byte array) (index: int) : unit =
    for value in fadeFloats staging index do Assert.Equal(0.0f, value)

let private assertEnabledFade (staging: byte array) (index: int) (inside: Vector3) : unit =
    let fade = fadeFloats staging index
    Assert.Equal(0.0f, fade.[0])
    Assert.Equal(0.0f, fade.[1])
    Assert.Equal(0.0f, fade.[2])
    Assert.Equal(1.0f, fade.[3])
    Assert.Equal(1.0f, fade.[4])
    Assert.Equal(1.0f, fade.[5])
    Assert.Equal(1.0f, fade.[6])
    Assert.Equal(inside.X, fade.[8])
    Assert.Equal(inside.Y, fade.[9])
    Assert.Equal(inside.Z, fade.[10])

[<Fact>]
let ``blended submeshes split from opaque groups and count as transparent draws`` () =
    let assets = managerWith [] [] [ "mix", mixedAsset "mix" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "mix" "mix" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(4, zone.Batch.Registry.Count)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(1, zone.Batch.TransparentCount)
    Assert.Equal(1, zone.Batch.TransparentDrawCalls)
    Assert.Equal(2, zone.Batch.DrawCalls)
    Assert.Equal(2, zone.Batch.SubmittedTriangles)
    let opaqueSlot = zone.Batch.Lookup.[struct (101n, Surface.StaticPbr, false, "", "", "", 0n)]
    let transparentSlot = zone.Batch.Lookup.[struct (102n, Surface.StaticPbr, false, "", "", "", 0n)]
    Assert.Equal(1, zone.Batch.Counts.[opaqueSlot])
    Assert.Equal(0, zone.Batch.Counts.[transparentSlot])
    Assert.True(zone.Batch.TransparentItems.Length >= 1)
    Assert.Equal(transparentSlot, zone.Batch.TransparentItems.[0].Slot)

[<Fact>]
let ``sortTransparent orders far to near stably and reports whether order changed`` () =
    let items =
        [| transparentItem 1 (Vector3(0.0f, 0.0f, -1.0f))
           transparentItem 2 (Vector3(0.0f, 0.0f, -5.0f))
           transparentItem 1 (Vector3(0.0f, 0.0f, -3.0f)) |]
    Assert.True(sortTransparent items 3 Vector3.Zero)
    Assert.Equal(2, items.[0].Slot)
    Assert.Equal(-3.0f, items.[1].Center.Z)
    Assert.Equal(-1.0f, items.[2].Center.Z)
    Assert.False(sortTransparent items 3 Vector3.Zero)
    let ties =
        [| transparentItem 10 (Vector3(0.0f, 0.0f, -2.0f))
           transparentItem 20 (Vector3(0.0f, 0.0f, -2.0f)) |]
    Assert.False(sortTransparent ties 2 Vector3.Zero)
    Assert.Equal(10, ties.[0].Slot)
    Assert.Equal(20, ties.[1].Slot)

[<Fact>]
let ``camera movement reorders transparent instances without touching opaque upload state`` () =
    let assets = managerWith [] [] [ "panes", transparentPanesAsset () ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "panes" "panes" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.TransparentCount)
    Assert.Equal(1, zone.Batch.TransparentDrawCalls)
    Assert.Equal(-5.0f, zone.Batch.TransparentItems.[0].Center.Z)
    Assert.Equal(-1.0f, zone.Batch.TransparentItems.[1].Center.Z)
    // Simulate the caller's upload clearing the flags.
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)
    // Looking from the other side reverses the back-to-front order.
    Assert.True(gatherStatic 0n zone ValueNone (Vector3(0.0f, 0.0f, -10.0f)))
    Assert.Equal(-1.0f, zone.Batch.TransparentItems.[0].Center.Z)
    Assert.Equal(-5.0f, zone.Batch.TransparentItems.[1].Center.Z)
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.True(zone.Batch.TransparentUploadDirty)
    zone.Batch.TransparentUploadDirty <- false
    // A camera move that keeps the order does no upload work.
    Assert.False(gatherStatic 0n zone ValueNone (Vector3(0.0f, 0.0f, -9.0f)))
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)

[<Fact>]
let ``transparent instances are excluded by frustum culling and hidden layers`` () =
    let assets = managerWith [] [] [ "pane", transparentSingleAsset () ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = installLinked zone state.Physics assets "pane" "pane"
    let lookAway = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))
    Assert.True(gatherStatic 0n zone lookAway Vector3.Zero)
    Assert.Equal(0, zone.Batch.TransparentCount)
    Assert.Equal(0, zone.Batch.TransparentDrawCalls)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    Assert.Equal(1, zone.Batch.TransparentDrawCalls)
    do Zone.setLayerSettings zone state.Physics assets layerId { TestSupport.testLayerSettings with Visible = false }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.TransparentCount)
    Assert.Equal(0, zone.Batch.TransparentDrawCalls)
    Assert.Equal(0, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)

[<Fact>]
let ``mask and opaque submeshes stay on the opaque path`` () =
    let part = partAt "cut" 0 (Vector3(0.0f, 0.0f, -5.0f))
    let assets = managerWith [] [] [ "cut", residentAsset "cut" [| subWithMode 131n Gltf.Mask |] [| part |] ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "cut" "cut" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.TransparentCount)
    Assert.Equal(0, zone.Batch.TransparentDrawCalls)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(1, zone.Batch.SubmittedTriangles)

[<Fact>]
let ``transparent clean frames and camera reordering allocate nothing and reset clears state`` () =
    let assets = managerWith [] [] [ "panes", transparentPanesAsset () ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "panes" "panes" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let camA = Vector3.Zero
    let camB = Vector3(0.0f, 0.0f, -10.0f)
    TestSupport.assertAllocatesNothing 20 200 (fun () ->
        ignore (gatherStatic 0n zone ValueNone camA)
        ignore (gatherStatic 0n zone ValueNone camB))
    reset zone.Batch
    Assert.Equal(0, zone.Batch.TransparentCount)
    Assert.Equal(0, zone.Batch.TransparentDrawCalls)
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.TransparentCount)

[<Fact>]
let ``environment release and reload clears and restores transparent state`` () =
    let asset = transparentSingleAsset ()
    let assets = managerWith [] [] [ "pane", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "pane" "pane" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    let original = asset.Residency
    asset.Residency <- EnvironmentAsset.Loading
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.TransparentCount)
    Assert.Equal(0, zone.Batch.TransparentDrawCalls)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    asset.Residency <- original
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    Assert.Equal(1, zone.Batch.TransparentDrawCalls)

[<Fact>]
let ``opaque-only scene clean camera movement does no work and sets no upload flags`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    let mutable i = 0
    TestSupport.assertAllocatesNothing 20 200 (fun () ->
        let camera = if i % 2 = 0 then Vector3.Zero else Vector3(1.0f, 0.0f, 0.0f)
        i <- i + 1
        if gatherStatic 0n zone ValueNone camera then failwith "an opaque-only camera move gathered")
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)
    Assert.Equal(0, zone.Batch.TransparentCount)

[<Fact>]
let ``an unloaded layer is excluded from batch counts and re-enable restores it`` () =
    let assets, state, zone = multiLayerRig ()
    let firstId = installLinked zone state.Physics assets "a" "first"
    do installLinked zone state.Physics assets "b" "second" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.DrawCalls)

    do Zone.setLayerSettings zone state.Physics assets firstId { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartEligible)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(1, zone.Batch.SubmittedTriangles)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)

    do Zone.setLayerSettings zone state.Physics assets firstId TestSupport.testLayerSettings
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.PartRetained)
    Assert.Equal(2, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.DrawCalls)

[<Fact>]
let ``a proximity-unwanted layer is excluded from batch counts and restores on re-entry without touching siblings`` () =
    let assets, state, zone = multiLayerRig ()
    let firstId = installLinked zone state.Physics assets "a" "first"
    do installLinked zone state.Physics assets "b" "second" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    let first = (Zone.tryLayer zone firstId).Value
    let proxied = { first.Settings with Streaming = Proximity { LoadDistance = 1.0f; UnloadDistance = 2.0f; DwellSeconds = 0.0f } }
    do Zone.setLayerSettings zone state.Physics assets firstId proxied
    zone.Layers.[0] <- { (Zone.tryLayer zone firstId).Value with Wanted = false; ProximityDwellSeconds = 0.0f }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartEligible)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(2u, zone.Layers.[0].Parts.Count + zone.Layers.[1].Parts.Count)
    Assert.Equal(LayerState.Active, (Zone.tryLayer zone (zone.Layers.[1].Id)).Value.State)

    zone.Layers.[0] <- { (Zone.tryLayer zone firstId).Value with Wanted = true }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.PartEligible)
    Assert.Equal(2, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.DrawCalls)

[<Fact>]
let ``a mixed loaded and unloaded seventeen-layer zone gathers cleanly with no allocations`` () =
    let assetList =
        [ for i in 0 .. 16 ->
            let id = if i % 2 = 0 then sprintf "live-%d" i else sprintf "parked-%d" i
            let asset = singlePartAsset id (nativeint (200 + i)) -5.0f
            id, (if i % 2 = 0 then asset else { asset with Residency = EnvironmentAsset.NotLoaded }) ]
    let assets = managerWith [] [] assetList
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    for i in 0 .. 16 do
        let assetId = if i % 2 = 0 then sprintf "live-%d" i else sprintf "parked-%d" i
        let baseLayer = Zone.createLayer zone assetId (sprintf "layer-%d" i)
        let layer =
            { baseLayer with
                Placement = { transformIdentity with Position = Vector3(float32 i * 0.1f, 0.0f, 0.0f) }
                Settings = if i % 2 = 0 then TestSupport.testLayerSettings else { TestSupport.testLayerSettings with Streaming = Manual false } }
        do Zone.installLayer zone state.Physics assets layer
    Assert.Equal(17, zone.LayerCount)
    Assert.Equal(8, Zone.unloadedLayerCount zone)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(9, zone.Batch.PartEligible)
    Assert.Equal(9, zone.Batch.InstanceCount)
    TestSupport.assertAllocatesNothing 50 600 (fun () ->
        if gatherStatic 0n zone ValueNone Vector3.Zero then failwith "a clean mixed-layer gather ran")
    for _ in 1 .. 600 do
        if gatherStatic 0n zone ValueNone Vector3.Zero then failwith "a clean mixed-layer gather ran"
    for i in 1 .. 2 .. 16 do
        Assert.Equal(EnvironmentAsset.NotLoaded, assets.Environments.[sprintf "parked-%d" i].Residency)
    Assert.True(assets.Pool.IsNone)

// ── spec 119 facing and sidedness grouping ──

let private subWithSide (vertexBuffer: nativeint) (doubleSided: bool) : LoadedSubmesh =
    let baseSub = triangleSubmesh ()
    { baseSub with
        Mesh = { Unchecked.defaultof<StaticMesh.StaticMesh> with VertexBuffer = vertexBuffer }
        Material = { baseSub.Material with DoubleSided = doubleSided } }

let private sideAsset (id: string) (vertexBuffer: nativeint) (doubleSided: bool) : EnvironmentAsset =
    residentAsset id [| subWithSide vertexBuffer doubleSided |] [| environmentPart "wall" 0 1 |]

let private setLayerPlacementForTest (zone: Zone.Zone) (layerId: uint32) (placement: Transform) : unit =
    let mutable found = false
    for i in 0 .. zone.LayerCount - 1 do
        if zone.Layers.[i].Id = layerId then
            zone.Layers.[i] <- { zone.Layers.[i] with Placement = placement }
            found <- true
    if not found then failwithf "test: layer %d not found" layerId

[<Fact>]
let ``reversesOrientation detects mirrored, twice-mirrored and collapsed matrices`` () =
    let mirror = Matrix4x4.CreateScale(-1.0f, 1.0f, 1.0f)
    Assert.True(reversesOrientation mirror)
    Assert.False(reversesOrientation (mirror * mirror))
    Assert.False(reversesOrientation (Matrix4x4.CreateScale(0.0f, 1.0f, 1.0f)))
    Assert.False(reversesOrientation Matrix4x4.Identity)

[<Fact>]
let ``single-sided materials split normal and mirrored facing groups`` () =
    let assets = managerWith [] [] [ "side", sideAsset "side" 501n false ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "side" "side" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let normal = struct (501n, Surface.StaticPbr, false, "", "", "", 0n)
    let mirrored = struct (501n, Surface.StaticPbr, true, "", "", "", 0n)
    Assert.Equal(2, zone.Batch.Registry.Count)
    Assert.True(zone.Batch.Lookup.ContainsKey normal)
    Assert.True(zone.Batch.Lookup.ContainsKey mirrored)
    Assert.Equal(1, zone.Batch.Counts.[zone.Batch.Lookup.[normal]])
    Assert.Equal(0, zone.Batch.Counts.[zone.Batch.Lookup.[mirrored]])
    Assert.Equal(1, zone.Batch.DrawCalls)

    setLayerPlacementForTest zone zone.Layers.[0].Id { transformIdentity with Scale = Vector3(-1.0f, 1.0f, 1.0f) }
    EnvironmentBatch.markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.Counts.[zone.Batch.Lookup.[normal]])
    Assert.Equal(1, zone.Batch.Counts.[zone.Batch.Lookup.[mirrored]])
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.True(zone.Batch.Registry.[zone.Batch.Lookup.[mirrored]].Mirrored)

[<Fact>]
let ``double-sided materials stay in one unmirrored group when placed mirrored`` () =
    let assets = managerWith [] [] [ "both", sideAsset "both" 502n true ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "both" "both" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.Registry.Count)
    Assert.False(zone.Batch.Lookup.ContainsKey (struct (502n, Surface.StaticPbr, true, "", "", "", 0n)))
    Assert.Equal(1, zone.Batch.Counts.[zone.Batch.Lookup.[struct (502n, Surface.StaticPbr, false, "", "", "", 0n)]])

    setLayerPlacementForTest zone zone.Layers.[0].Id { transformIdentity with Scale = Vector3(-1.0f, 1.0f, 1.0f) }
    EnvironmentBatch.markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.Registry.Count)
    Assert.Equal(1, zone.Batch.Counts.[zone.Batch.Lookup.[struct (502n, Surface.StaticPbr, false, "", "", "", 0n)]])
    Assert.False(zone.Batch.Lookup.ContainsKey (struct (502n, Surface.StaticPbr, true, "", "", "", 0n)))
    Assert.Equal(1, zone.Batch.DrawCalls)

[<Fact>]
let ``mirrored collapsed and ordinary instances of one mesh keep independent facing`` () =
    let assets = managerWith [] [] [ "side", sideAsset "side" 503n false ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "side" "normal" |> ignore
    let mirroredId = installLinked zone state.Physics assets "side" "mirrored"
    let collapsedId = installLinked zone state.Physics assets "side" "collapsed"
    setLayerPlacementForTest zone mirroredId { transformIdentity with Scale = Vector3(-1.0f, 1.0f, 1.0f) }
    setLayerPlacementForTest zone collapsedId { transformIdentity with Scale = Vector3(0.0f, 1.0f, 1.0f) }
    EnvironmentBatch.markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    let normal = struct (503n, Surface.StaticPbr, false, "", "", "", 0n)
    let mirrored = struct (503n, Surface.StaticPbr, true, "", "", "", 0n)
    Assert.Equal(2, zone.Batch.Registry.Count)
    Assert.Equal(2, zone.Batch.Counts.[zone.Batch.Lookup.[normal]])
    Assert.Equal(1, zone.Batch.Counts.[zone.Batch.Lookup.[mirrored]])
    Assert.Equal(2, zone.Batch.DrawCalls)
    Assert.Equal(3, zone.Batch.InstanceCount)

[<Fact>]
let ``single-sided transparent normal and mirrored instances stay sorted and draw separate runs`` () =
    let asset = residentAsset "pane" [| subWithMode 601n Gltf.Blend |] [| partAt "pane" 0 Vector3.Zero |]
    let assets = managerWith [] [] [ "pane", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let farId = installLinked zone state.Physics assets "pane" "far"
    let nearId = installLinked zone state.Physics assets "pane" "near"
    setLayerPlacementForTest zone farId { transformIdentity with Position = Vector3(0.0f, 0.0f, -5.0f) }
    setLayerPlacementForTest zone nearId { transformIdentity with Position = Vector3(0.0f, 0.0f, -1.0f); Scale = Vector3(-1.0f, 1.0f, 1.0f) }
    EnvironmentBatch.markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.TransparentCount)
    Assert.Equal(2, zone.Batch.TransparentDrawCalls)
    Assert.Equal(2, zone.Batch.DrawCalls)
    Assert.Equal(2, zone.Batch.Registry.Count)
    let farSlot = zone.Batch.Lookup.[struct (601n, Surface.StaticPbr, false, "", "", "", 0n)]
    let nearSlot = zone.Batch.Lookup.[struct (601n, Surface.StaticPbr, true, "", "", "", 0n)]
    Assert.Equal(farSlot, zone.Batch.TransparentItems.[0].Slot)
    Assert.Equal(nearSlot, zone.Batch.TransparentItems.[1].Slot)
    Assert.Equal(-5.0f, zone.Batch.TransparentItems.[0].Center.Z)
    Assert.Equal(-1.0f, zone.Batch.TransparentItems.[1].Center.Z)

// ── spec 120 window fade: pane parameters, selection updates and camera-motion cost ──

let private paneAsset (id: string) : EnvironmentAsset =
    let part = partAt "pane" 0 (Vector3(0.0f, 0.0f, -5.0f))
    residentAsset id [| subWithMode 701n Gltf.Blend |] [| part |]

let private paneLayer (zone: Zone.Zone) (state: GameplayState.GameplayState) (assets: Assets.AssetManager) (assetId: string) (name: string) : uint32 =
    installLinked zone state.Physics assets assetId name

[<Fact>]
let ``a selected pane enables fade only on its blend submesh and leaves opaque frame and unselected glass disabled`` () =
    let mixedPart =
        { Name = "mix"
          HierarchyPath = "mix"
          World = Matrix4x4.CreateTranslation(Vector3(0.0f, 0.0f, -5.0f))
          Bounds = bounds
          SubmeshIndex = 0
          SubmeshCount = 2 }
    let otherPart = partAt "plain" 2 (Vector3(0.0f, 0.0f, -3.0f))
    let asset =
        residentAsset "mix"
            [| subWithMode 101n Gltf.Opaque; subWithMode 102n Gltf.Blend; subWithMode 103n Gltf.Blend |]
            [| mixedPart; otherPart |]
    let assets = managerWith [] [] [ "mix", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = installLinked zone state.Physics assets "mix" "mix"
    let inside = Vector3.UnitZ
    do Zone.setLayerSettings zone state.Physics assets layerId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "mix" 0 2 inside |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(2, zone.Batch.TransparentCount)
    // The opaque frame keeps disabled fade parameters.
    assertDisabledFade zone.Batch.Instances.Staging 0
    let mutable enabled = 0
    for i in 0 .. zone.Batch.TransparentCount - 1 do
        let item = zone.Batch.TransparentItems.[i]
        if item.FadeEnabled then
            enabled <- enabled + 1
            Assert.Equal(bounds.Min, item.FadeMin)
            Assert.Equal(bounds.Max, item.FadeMax)
            Assert.Equal(inside, item.FadeInside)
            assertEnabledFade zone.Batch.TransparentBuffer.Staging i inside
        else
            assertDisabledFade zone.Batch.TransparentBuffer.Staging i
    Assert.Equal(1, enabled)

[<Fact>]
let ``unselected glass and standalone glass props receive disabled fade parameters`` () =
    let asset = residentAsset "glass" [| subWithMode 104n Gltf.Blend |] [| partAt "other" 0 (Vector3(0.0f, 0.0f, -4.0f)) |]
    let propAsset = residentAsset "glassprop" [| subWithMode 105n Gltf.Blend |] [||]
    let assets = managerWith [] [ "glassprop", propAsset ] [ "glass", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "glass" "glass" |> ignore
    do spawnProp zone state.Physics assets (entity "glass prop") "glassprop" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.TransparentCount)
    for i in 0 .. zone.Batch.TransparentCount - 1 do
        Assert.False(zone.Batch.TransparentItems.[i].FadeEnabled)
        assertDisabledFade zone.Batch.TransparentBuffer.Staging i

[<Fact>]
let ``toggling and clearing a pane selection dirties the batch and rewrites staging`` () =
    let assets = managerWith [] [] [ "pane", paneAsset "pane" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = paneLayer zone state assets "pane" "pane"
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    Assert.False(zone.Batch.TransparentItems.[0].FadeEnabled)
    assertDisabledFade zone.Batch.TransparentBuffer.Staging 0
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false

    let inside = Vector3(0.0f, 0.0f, -1.0f)
    let selected = { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 inside |] }
    do Zone.setLayerSettings zone state.Physics assets layerId selected
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.TransparentUploadDirty)
    let item = zone.Batch.TransparentItems.[0]
    Assert.True(item.FadeEnabled)
    Assert.Equal(inside, item.FadeInside)
    Assert.Equal(bounds.Min, item.FadeMin)
    Assert.Equal(bounds.Max, item.FadeMax)
    assertEnabledFade zone.Batch.TransparentBuffer.Staging 0 inside

    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    do Zone.setLayerSettings zone state.Physics assets layerId selected
    Assert.False(zone.Batch.Dirty)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)

    do Zone.setLayerSettings zone state.Physics assets layerId TestSupport.testLayerSettings
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.TransparentUploadDirty)
    Assert.False(zone.Batch.TransparentItems.[0].FadeEnabled)
    assertDisabledFade zone.Batch.TransparentBuffer.Staging 0

[<Fact>]
let ``transparent reordering preserves fade parameters with their items`` () =
    let parts =
        [| partAt "far" 0 (Vector3(0.0f, 0.0f, -5.0f))
           partAt "near" 0 (Vector3(0.0f, 0.0f, -1.0f)) |]
    let asset = residentAsset "panes" [| subWithMode 111n Gltf.Blend |] parts
    let assets = managerWith [] [] [ "panes", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = installLinked zone state.Physics assets "panes" "panes"
    let inside = Vector3.UnitZ
    do Zone.setLayerSettings zone state.Physics assets layerId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "far" 0 1 inside |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(-5.0f, zone.Batch.TransparentItems.[0].Center.Z)
    Assert.True(zone.Batch.TransparentItems.[0].FadeEnabled)
    Assert.False(zone.Batch.TransparentItems.[1].FadeEnabled)
    // Looking from the opposite side reverses the order; fade parameters follow their instance.
    Assert.True(gatherStatic 0n zone ValueNone (Vector3(0.0f, 0.0f, -10.0f)))
    Assert.Equal(-1.0f, zone.Batch.TransparentItems.[0].Center.Z)
    Assert.False(zone.Batch.TransparentItems.[0].FadeEnabled)
    Assert.Equal(-5.0f, zone.Batch.TransparentItems.[1].Center.Z)
    Assert.True(zone.Batch.TransparentItems.[1].FadeEnabled)
    assertDisabledFade zone.Batch.TransparentBuffer.Staging 0
    assertEnabledFade zone.Batch.TransparentBuffer.Staging 1 inside

[<Fact>]
let ``clean fixed camera rebuilds and uploads nothing with a selected pane`` () =
    let assets = managerWith [] [] [ "pane", paneAsset "pane" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = paneLayer zone state assets "pane" "pane"
    do Zone.setLayerSettings zone state.Physics assets layerId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 Vector3.UnitZ |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    let before = Array.copy zone.Batch.TransparentBuffer.Staging
    let fadeBefore = zone.Batch.TransparentItems.[0].FadeKey
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.False(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)
    Assert.Equal(before, zone.Batch.TransparentBuffer.Staging)
    Assert.Equal(fadeBefore, zone.Batch.TransparentItems.[0].FadeKey)

[<Fact>]
let ``warmed camera motion keeps fade parameters unchanged and allocates nothing over 600 frames`` () =
    let assets = managerWith [] [] [ "pane", paneAsset "pane" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = paneLayer zone state assets "pane" "pane"
    let inside = Vector3.UnitZ
    do Zone.setLayerSettings zone state.Physics assets layerId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 inside |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    zone.Batch.OpaqueUploadDirty <- false
    zone.Batch.TransparentUploadDirty <- false
    let fadeBefore = zone.Batch.TransparentItems.[0].FadeKey
    let stagingBefore = fadeFloats zone.Batch.TransparentBuffer.Staging 0
    let mutable frame = 0
    TestSupport.assertAllocatesNothing 50 600 (fun () ->
        let camera = Vector3(float32 (frame % 10) * 0.1f, 0.0f, float32 (frame % 5) * 0.2f)
        frame <- frame + 1
        if gatherStatic 0n zone ValueNone camera then failwith "a camera-only move gathered")
    Assert.False(zone.Batch.OpaqueUploadDirty)
    Assert.False(zone.Batch.TransparentUploadDirty)
    Assert.Equal(fadeBefore, zone.Batch.TransparentItems.[0].FadeKey)
    let stagingAfter = fadeFloats zone.Batch.TransparentBuffer.Staging 0
    Assert.Equal<float32 array>(stagingBefore, stagingAfter)

[<Fact>]
let ``opposite inside directions share one compatible draw group and keep their own vectors`` () =
    let assets = managerWith [] [] [ "pane", paneAsset "pane" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let firstId = installLinked zone state.Physics assets "pane" "first"
    let secondId = installLinked zone state.Physics assets "pane" "second"
    do Zone.setLayerSettings zone state.Physics assets firstId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 Vector3.UnitZ |] }
    do Zone.setLayerSettings zone state.Physics assets secondId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 -Vector3.UnitZ |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(2, zone.Batch.TransparentCount)
    Assert.Equal(1, zone.Batch.TransparentDrawCalls)
    Assert.Equal(zone.Batch.TransparentItems.[0].Slot, zone.Batch.TransparentItems.[1].Slot)
    let insides = [ for i in 0 .. 1 -> zone.Batch.TransparentItems.[i].FadeInside ]
    Assert.True(insides |> List.exists ((=) Vector3.UnitZ))
    Assert.True(insides |> List.exists ((=) -Vector3.UnitZ))
    let slot = zone.Batch.TransparentItems.[0].Slot
    Assert.Equal(Surface.StaticWindowPbr, zone.Batch.Registry.[slot].Technique)

[<Fact>]
let ``invalid bounds keep the window technique but suppress the fade`` () =
    let invalidPart =
        { Name = "pane"
          HierarchyPath = "pane"
          World = Matrix4x4.CreateTranslation(Vector3(0.0f, 0.0f, -5.0f))
          Bounds = { Min = Vector3.One; Max = Vector3.Zero }
          SubmeshIndex = 0
          SubmeshCount = 1 }
    let asset = residentAsset "bad" [| subWithMode 711n Gltf.Blend |] [| invalidPart |]
    let assets = managerWith [] [] [ "bad", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let layerId = installLinked zone state.Physics assets "bad" "bad"
    do Zone.setLayerSettings zone state.Physics assets layerId
        { TestSupport.testLayerSettings with PartSurfaces = [| paneSelection "pane" 0 1 Vector3.UnitZ |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    let item = zone.Batch.TransparentItems.[0]
    Assert.False(item.FadeEnabled)
    Assert.Equal(Surface.StaticWindowPbr, zone.Batch.Registry.[item.Slot].Technique)
    assertDisabledFade zone.Batch.TransparentBuffer.Staging 0

[<Fact>]
let ``an imported finish with no fade modifier stays on the ordinary PBR technique`` () =
    let baseSub = triangleSubmesh ()
    let sub =
        { baseSub with
            Mesh = { Unchecked.defaultof<StaticMesh.StaticMesh> with VertexBuffer = 721n }
            Material = { baseSub.Material with AlphaMode = Gltf.Blend; PaneFinish = Some (Vector4(1.0f, 0.0f, 0.0f, 0.2f)) } }
    let asset = residentAsset "finish" [| sub |] [| partAt "pane" 0 (Vector3(0.0f, 0.0f, -5.0f)) |]
    let assets = managerWith [] [] [ "finish", asset ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    do installLinked zone state.Physics assets "finish" "finish" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.TransparentCount)
    Assert.False(zone.Batch.TransparentItems.[0].FadeEnabled)
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (721n, Surface.StaticPbr, false, "", "", "", 0n)))
    Assert.False(zone.Batch.Lookup.ContainsKey (struct (721n, Surface.StaticWindowPbr, false, "", "", "", 0n)))
    assertDisabledFade zone.Batch.TransparentBuffer.Staging 0

[<Fact>]
let ``different surface techniques split draw groups on the same mesh`` () =
    let assets = managerWith [] [] [ "pane", paneAsset "pane" ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let pbrId = installLinked zone state.Physics assets "pane" "pbr"
    let fadeId = installLinked zone state.Physics assets "pane" "fade"
    let inside = Vector3.UnitZ
    let pbr : Surface.PartSurface =
        { Name = "pane"
          SubmeshIndex = 0
          SubmeshCount = 1
          Assignments = { Whole = Some (TestSupport.testAssignment "Standard"); Slots = [||] } }
    let fade = paneSelection "pane" 0 1 inside
    do Zone.setLayerSettings zone state.Physics assets pbrId { TestSupport.testLayerSettings with PartSurfaces = [| pbr |] }
    do Zone.setLayerSettings zone state.Physics assets fadeId { TestSupport.testLayerSettings with PartSurfaces = [| fade |] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (701n, Surface.StaticWindowPbr, false, "", "", "", 0n)))
    Assert.True(zone.Batch.Lookup.ContainsKey (struct (701n, Surface.StaticPbr, false, "", "", "", 0n)))
    Assert.Equal(2, zone.Batch.TransparentCount)
    Assert.Equal(2, zone.Batch.TransparentDrawCalls)
    Assert.NotEqual(zone.Batch.TransparentItems.[0].Slot, zone.Batch.TransparentItems.[1].Slot)

[<Fact>]
let ``an A B A transparent order stays three runs`` () =
    let assetA = residentAsset "a" [| subWithMode 811n Gltf.Blend |] [| partAt "pane" 0 Vector3.Zero |]
    let assetB = residentAsset "b" [| subWithMode 812n Gltf.Blend |] [| partAt "pane" 0 Vector3.Zero |]
    let assets = managerWith [] [] [ "a", assetA; "b", assetB ]
    let state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let farId = installLinked zone state.Physics assets "a" "far"
    let midId = installLinked zone state.Physics assets "b" "mid"
    let nearId = installLinked zone state.Physics assets "a" "near"
    setLayerPlacementForTest zone farId { transformIdentity with Position = Vector3(0.0f, 0.0f, -5.0f) }
    setLayerPlacementForTest zone midId { transformIdentity with Position = Vector3(0.0f, 0.0f, -3.0f) }
    setLayerPlacementForTest zone nearId { transformIdentity with Position = Vector3(0.0f, 0.0f, -1.0f) }
    EnvironmentBatch.markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(3, zone.Batch.TransparentCount)
    Assert.Equal(3, zone.Batch.TransparentDrawCalls)
    let items = zone.Batch.TransparentItems
    Assert.Equal(items.[0].Slot, items.[2].Slot)
    Assert.NotEqual(items.[0].Slot, items.[1].Slot)
    Assert.Equal(-5.0f, items.[0].Center.Z)
    Assert.Equal(-3.0f, items.[1].Center.Z)
    Assert.Equal(-1.0f, items.[2].Center.Z)

// ── spec 126 texture surfaces: transforms and layer lifecycle (FR-005, FR-007) ──

let private texturedLibrary () : ShaderLibrary.ShaderLibrary =
    let definition : ShaderLibrary.ShaderDefinition =
        { ShaderLibrary.Name = "Textured"
          Program =
            TestSupport.standardProgram
                (TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = 1.5f }) Map.empty [||] None None) }
    match ShaderLibrary.tryAddDefinition definition ShaderLibrary.empty with
    | Ok value -> value
    | Error reason -> failwith reason

let private texturedSettings : LayerSettings =
    { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "Textured" }

let private texturedLayerScene () : Assets.AssetManager * GameplayState.GameplayState * Zone.Zone * EnvironmentLayer =
    let asset = residentAsset "lawn" [| subWithIdentity 31n |] [| partAt "lawn" 0 (Vector3(0.0f, 0.0f, -5.0f)) |]
    let assets = managerWith [] [] [ "lawn", asset ]
    let mutable state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    let library = texturedLibrary ()
    state.Shaders <- library
    zone.Library <- library
    let layer = { Zone.createLayer zone "lawn" "lawn" with Settings = texturedSettings }
    do Zone.installLayer zone state.Physics assets layer
    assets, state, zone, layer

let private texturedSlot (zone: Zone.Zone) : int =
    let mutable found = -1
    for i in 0 .. zone.Batch.Registry.Count - 1 do
        let group = zone.Batch.Registry.[i]
        if group.Technique = Surface.StaticTexturePbr && group.Resource = "Meadow" && not group.Mirrored then found <- i
    if found < 0 then failwith "expected a textured draw group"
    found

let private assertTexturedGroup (zone: Zone.Zone) (slot: int) : unit =
    let group = zone.Batch.Registry.[slot]
    Assert.Equal(Surface.StaticTexturePbr, group.Technique)
    Assert.Equal("Meadow", group.Resource)
    Assert.Equal(1, zone.Batch.Counts.[slot])

let private assertTextureTile (batch: EnvironmentBatch) (index: int) (tile: float32) : unit =
    let floats = fadeFloats batch.Instances.Staging index
    Assert.Equal(tile, floats.[0])
    Assert.Equal(0.0f, floats.[1])
    Assert.Equal(0.0f, floats.[2])
    Assert.Equal(0.0f, floats.[3])

[<Fact>]
let ``textured prop movement rotation and non-uniform scale retain the texture group and tile size`` () =
    let library = texturedLibrary ()
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let mutable state = stateWithZone (TestSupport.newZone ())
    let zone = activeZone state
    state.Shaders <- library
    zone.Library <- library
    let assignment : Surface.Assignments = { Whole = Some (TestSupport.testAssignment "Textured"); Slots = [||] }
    let propState (transform: Transform) : PropState =
        { Base = { entity "lawn" with Transform = transform }
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 0
          Surfaces = assignment; Paints = Map.empty }
    let ref = Zone.spawnPropState zone state.Physics assets (propState { transformIdentity with Position = Vector3(0.0f, 0.0f, -5.0f) })
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.Equal(1, zone.Batch.DrawCalls)
    let initialSlot = texturedSlot zone
    assertTexturedGroup zone initialSlot
    assertTextureTile zone.Batch 0 1.5f

    let moved =
        { Position = Vector3(2.0f, 1.0f, -7.0f)
          Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)
          Scale = Vector3(2.0f, 3.0f, 4.0f) }
    do Zone.setTransform zone state.Physics ref moved
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(initialSlot, texturedSlot zone)
    assertTexturedGroup zone initialSlot
    assertTextureTile zone.Batch 0 1.5f
    let floats = instanceFloats zone.Batch 0
    let expected = Entity.modelMatrix moved
    Assert.Equal(expected.M11, floats.[0], 4)
    Assert.Equal(expected.M12, floats.[1], 4)
    Assert.Equal(expected.M13, floats.[2], 4)
    Assert.Equal(expected.M21, floats.[4], 4)
    Assert.Equal(expected.M22, floats.[5], 4)
    Assert.Equal(expected.M23, floats.[6], 4)
    Assert.Equal(expected.M31, floats.[8], 4)
    Assert.Equal(expected.M32, floats.[9], 4)
    Assert.Equal(expected.M33, floats.[10], 4)
    Assert.Equal(expected.M41, floats.[12], 4)
    Assert.Equal(expected.M42, floats.[13], 4)
    Assert.Equal(expected.M43, floats.[14], 4)

[<Fact>]
let ``textured layer visibility toggle and unload reload retain the texture binding`` () =
    let assets, state, zone, layer = texturedLayerScene ()
    let layerId = layer.Id
    let key = struct (31n, Surface.StaticTexturePbr, false, "Meadow", "", "", 0n)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.True(zone.Batch.Lookup.ContainsKey key)
    assertTexturedGroup zone zone.Batch.Lookup.[key]
    assertTextureTile zone.Batch 0 1.5f

    do Zone.setLayerSettings zone state.Physics assets layerId { texturedSettings with Visible = false }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.DrawCalls)

    do Zone.setLayerSettings zone state.Physics assets layerId texturedSettings
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.True(zone.Batch.Lookup.ContainsKey key)
    assertTexturedGroup zone zone.Batch.Lookup.[key]
    assertTextureTile zone.Batch 0 1.5f

    do Zone.setLayerSettings zone state.Physics assets layerId { texturedSettings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(0, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.InstanceCount)

    do Zone.setLayerSettings zone state.Physics assets layerId texturedSettings
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics assets
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.True(zone.Batch.Lookup.ContainsKey key)
    assertTexturedGroup zone zone.Batch.Lookup.[key]
    assertTextureTile zone.Batch 0 1.5f

[<Fact>]
let ``switching zones retains textured layer bindings and appearance`` () =
    let assets, initial, zone, _ = texturedLayerScene ()
    let mutable state = initial
    let shared = headlessSharedWith assets
    let key = struct (31n, Surface.StaticTexturePbr, false, "Meadow", "", "", 0n)
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.Lookup.ContainsKey key)
    assertTextureTile zone.Batch 0 1.5f

    do GameplayState.addZone shared &state "Other"
    let other = activeZone state
    let otherLayer = { Zone.createLayer other "lawn" "lawn-other" with Settings = texturedSettings }
    do Zone.installLayer other state.Physics assets otherLayer
    Assert.True(gatherStatic 0n other ValueNone Vector3.Zero)
    Assert.True(other.Batch.Lookup.ContainsKey key)
    assertTexturedGroup other other.Batch.Lookup.[key]
    assertTextureTile other.Batch 0 1.5f

    do GameplayState.switchZone shared &state GameplayState.startZone
    let returned = activeZone state
    Assert.True(obj.ReferenceEquals(zone, returned))
    ignore (gatherStatic 0n returned ValueNone Vector3.Zero)
    Assert.Equal(1, returned.Batch.PartRetained)
    Assert.True(returned.Batch.Lookup.ContainsKey key)
    assertTexturedGroup returned returned.Batch.Lookup.[key]
    assertTextureTile returned.Batch 0 1.5f

[<Fact>]
let ``no-map layered bindings group on the layered technique while inactive definitions use the base shortcut`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let inactive =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            None None
    let active = { inactive with Roughness = Some (SplatMap.ConstantValue 0.7f) }
    let library =
        TestSupport.addLayeredDefinition "Active" (TestSupport.standardProgram active) ShaderLibrary.empty
        |> TestSupport.addLayeredDefinition "Inactive" (TestSupport.standardProgram inactive)
    zone.Library <- library
    state.Shaders <- library
    let activeRef = Zone.spawnProp zone state.Physics assets (entity "active") "crate"
    do Zone.setPropSurfaces zone activeRef { Whole = Some (testAssignment "Active"); Slots = [||] }
    let inactiveRef = Zone.spawnProp zone state.Physics assets (entity "inactive") "crate"
    do Zone.setPropSurfaces zone inactiveRef { Whole = Some (testAssignment "Inactive"); Slots = [||] }
    Assert.True(gatherStatic 0n zone ValueNone Vector3.Zero)
    Assert.True(zone.Batch.Registry |> Seq.exists (fun group ->
        group.Technique = Surface.StaticLayeredPbr && group.LayeredKey = "Active" && group.PaintKey = ""))
    Assert.True(zone.Batch.Registry |> Seq.exists (fun group ->
        group.Technique = Surface.StaticPbr && group.LayeredKey = "" && group.PaintKey = ""))
    Assert.False(zone.Batch.Registry |> Seq.exists (fun group -> group.LayeredKey = "Inactive"))
    let activeProp = zone.Props.Get { Index = activeRef.Index; Generation = activeRef.Generation }
    let inactiveProp = zone.Props.Get { Index = inactiveRef.Index; Generation = inactiveRef.Generation }
    Assert.Equal(Surface.StaticLayeredPbr, activeProp.Renderer.Slice.[0].Technique)
    Assert.Equal("", activeProp.Renderer.Slice.[0].PaintKey)
    Assert.Equal(Surface.StaticPbr, inactiveProp.Renderer.Slice.[0].Technique)
    Assert.Equal("", inactiveProp.Renderer.Slice.[0].PaintKey)
