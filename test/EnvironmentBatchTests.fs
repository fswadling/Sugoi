module EnvironmentBatchTests

// The static instancing batch, asserted headlessly: the count -> start-offset arithmetic and the
// per-submesh identity keying, plus the dirty/gather contract and the buffer growth. A zero device is
// safe for `gather` because the prop/part paths only read render data and the instance buffer's
// `ensure` creates zero handles and allocates the CPU staging array; no GPU command is submitted.

open System
open System.Collections.Generic
open System.Numerics
open Xunit
open EnvironmentBatch
open EnvironmentAsset
open GameplayState
open TestSupport
open Zone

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
let ``register keys on submesh identity, not index`` () =
    // Two assets can both use submesh index 0; their uploaded buffers differ, so
    // they must land in different groups, while a repeat identity reuses its slot.
    let lookup = Dictionary<nativeint, int>()
    let assetA = 1000n
    let assetB = 2000n
    Assert.Equal(0, register lookup 0 assetA)
    Assert.Equal(1, register lookup 1 assetB)
    Assert.Equal(0, register lookup 2 assetA)

// ── the dirty/gather contract (F-11) ──

[<Fact>]
let ``a clean batch performs no gather and no upload for a thousand frames`` () =
    let _, _, zone = populatedClassroom ()
    // The first gather is the one that builds the scene.
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.False(zone.Batch.Dirty)
    let draws = zone.Batch.DrawCalls
    let instances = zone.Batch.InstanceCount

    let mutable gathers = 0
    let mutable uploads = 0
    let frame () =
        if gatherStatic 0n zone ValueNone then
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
    Assert.True(gatherStatic 0n zone ValueNone)
    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        if gatherStatic 0n zone ValueNone then failwith "a clean batch gathered")

[<Fact>]
let ``markDirty makes the next gather rebuild`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone)
    markDirty zone.Batch
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.False(zone.Batch.Dirty)
    Assert.False(gatherStatic 0n zone ValueNone)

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
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state

    do loadEnvironment zone state.Physics assets "a" |> ignore
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.True(zone.Batch.Lookup.ContainsKey 1n)
    Assert.Equal(1, zone.Batch.Registry.Count)

    do loadEnvironment zone state.Physics assets "b" |> ignore
    // The swap reset the batch (clearing the registry and lookup) before activating the incoming one.
    Assert.True(zone.Batch.Dirty)
    Assert.Equal(0, zone.Batch.Registry.Count)
    Assert.Equal(0, zone.Batch.Lookup.Count)

    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(1, zone.Batch.Registry.Count)
    Assert.False(zone.Batch.Lookup.ContainsKey 1n)
    Assert.True(zone.Batch.Lookup.ContainsKey 2n)

[<Fact>]
let ``reset clears every derived count and forces a gather`` () =
    let _, _, zone = populatedClassroom ()
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.True(zone.Batch.Registry.Count > 0)
    Assert.True(zone.Batch.DrawCalls > 0)

    reset zone.Batch
    Assert.Equal(0, zone.Batch.Registry.Count)
    Assert.Equal(0, zone.Batch.Lookup.Count)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.True(zone.Batch.Dirty)
    Assert.True(gatherStatic 0n zone ValueNone)

// ── buffer growth (F-25) ──

[<Fact>]
let ``the instance buffer grows geometrically rather than per added prop`` () =
    let assets, state, zone = populatedClassroom ()
    let buffer () = zone.Batch.Instances
    Assert.True(gatherStatic 0n zone ValueNone)
    // One crate prop plus the room's one part: the first allocation is still at least four.
    Assert.Equal(4, (buffer ()).Capacity)
    Assert.Equal(4 * InstanceBuffer.stride, (buffer ()).Staging.Length)

    // Six instances (five more crates) exceed four, so the buffer doubles to eight.
    for i in 1 .. 4 do
        do ignore (spawnProp zone state.Physics assets (entity (sprintf "crate%d" i)) "crate")
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(8, (buffer ()).Capacity)

    // A seventh instance fits the existing capacity: no reallocation.
    do ignore (spawnProp zone state.Physics assets (entity "crate5") "crate")
    Assert.True(gatherStatic 0n zone ValueNone)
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
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state
    do loadEnvironment zone state.Physics assets "many" |> ignore
    assets, state, zone

[<Fact>]
let ``frustum filtering keeps 100 of 400 identical parts in one shared draw with 75 percent fewer triangles`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(400, zone.Batch.PartEligible)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(400, zone.Batch.SubmittedTriangles)
    Assert.Equal(400, zone.Batch.Instances.Capacity)

    Assert.True(gatherStatic 0n zone frustum)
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
    Assert.True(gatherStatic 0n zone lookAway)
    Assert.Equal(400, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.PartRetained)
    Assert.Equal(400, zone.Batch.PartCulled)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    Assert.True(gatherStatic 0n zone lookBack)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(100, zone.Batch.SubmittedTriangles)

[<Fact>]
let ``clean camera membership reuse allocates nothing and uploads nothing`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum)
    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        if gatherStatic 0n zone frustum then failwith "a clean filtered batch gathered")
    Assert.Equal(100, zone.Batch.PartRetained)

[<Fact>]
let ``a membership-changing camera sweep across two groups reuses full-scene capacity and allocates nothing`` () =
    let partA = partAt "a" 0 (Vector3(-0.5f, -0.5f, -5.5f))
    let partB = partAt "b" 1 (Vector3(-0.5f, -0.5f, 4.5f))
    let asset = residentAsset "two-groups" [| subWithIdentity 11n; subWithIdentity 12n |] [| partA; partB |]
    let assets = managerWith [] [] [ "two-groups", asset ]
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state
    do loadEnvironment zone state.Physics assets "two-groups" |> ignore
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let back = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))

    Assert.True(gatherStatic 0n zone front)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.DrawCalls)
    let capacity = zone.Batch.Instances.Capacity
    Assert.True(capacity >= 2, sprintf "full-scene capacity expected >= 2, got %d" capacity)

    TestSupport.assertAllocatesNothing 50 1000 (fun () ->
        let mutable i = 0
        if gatherStatic 0n zone front then ()
        while i < 2 do
            let changed = gatherStatic 0n zone (if i % 2 = 0 then back else front)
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
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state
    do loadEnvironment zone state.Physics assets "two-groups" |> ignore
    let front = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let back = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, 1.0f))
    Assert.True(gatherStatic 0n zone front)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.True(gatherStatic 0n zone back)
    Assert.Equal(1, zone.Batch.PartRetained)
    Assert.Equal(1, zone.Batch.PartCulled)
    Assert.Equal(1, zone.Batch.InstanceCount)
    Assert.False(gatherStatic 0n zone back)

[<Fact>]
let ``same-slot prop replacement marked dirty rebuilds`` () =
    let assets = managerWith [] [ "crate", crateAsset () ] []
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state
    let first = spawnProp zone state.Physics assets (entity "first") "crate"
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(1, zone.Batch.PropRetained)
    let index = first.Index
    removeProp zone state.Physics first
    let second = spawnProp zone state.Physics assets (entity "second") "crate"
    Assert.Equal(index, second.Index)
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(1, zone.Batch.PropEligible)
    Assert.Equal(1, zone.Batch.PropRetained)
    Assert.Equal(1, zone.Batch.DrawCalls)
    Assert.Equal(1, zone.Batch.InstanceCount)

[<Fact>]
let ``toggling culling off and on rebuilds once per transition then stays clean`` () =
    let _, _, zone = manyPartsScene ()
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.Equal(0, zone.Batch.PartCulled)
    Assert.False(gatherStatic 0n zone ValueNone)
    Assert.True(gatherStatic 0n zone frustum)
    Assert.Equal(100, zone.Batch.PartRetained)
    Assert.False(gatherStatic 0n zone frustum)
    Assert.True(gatherStatic 0n zone ValueNone)
    Assert.Equal(400, zone.Batch.PartRetained)
    Assert.False(gatherStatic 0n zone ValueNone)

[<Fact>]
let ``an empty scene has zero counts and zero draws`` () =
    let state = stateWithZone (Zone.create ())
    let zone = activeZone state
    let frustum = cameraFrustum Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    Assert.True(gatherStatic 0n zone frustum)
    Assert.Equal(0, zone.Batch.PropEligible)
    Assert.Equal(0, zone.Batch.PartEligible)
    Assert.Equal(0, zone.Batch.DrawCalls)
    Assert.Equal(0, zone.Batch.InstanceCount)
    Assert.Equal(0, zone.Batch.SubmittedTriangles)
    Assert.False(gatherStatic 0n zone frustum)
