module GrassBatchTests

open System
open System.Numerics
open Xunit
open Grass
open GrassBatch

let private plane (size: float32) =
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    positions, uvs, indices

let private submesh (positions: float32 array) (uvs: float32 array) (indices: int array) : EnvironmentAsset.LoadedSubmesh =
    { Positions = positions
      Normals = Array.zeroCreate positions.Length
      Uvs = uvs
      Indices = indices
      MaterialIndex = 0
      Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>
      Material = Unchecked.defaultof<Texture.Material>
      Bounds = { Min = Vector3.Zero; Max = Vector3(10.0f, 0.0f, 10.0f) } }

let private source (key: string) (transform: Matrix4x4) (effect: Grass.GrassEffect) : GrassBatch.GrassSource =
    let positions, uvs, indices = plane 10.0f
    { Key = key
      Transform = transform
      GeometryRevision = 1UL
      Submesh = submesh positions uvs indices
      Technique = Surface.StaticLayeredPbr
      LayeredKey = "GrassShader"
      PaintKey = ""
      Effect = effect
      Footprint = Vector4(0.0f, 0.0f, 10.0f, 10.0f)
      PaintMap = None }

[<Fact>]
let ``sync builds bounded lazy patches within caps and settles with zero churn`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let sources = [| source "p" Matrix4x4.Identity effect |]
    let mutable firstBuild = 0
    GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    firstBuild <- batch.PatchesBuilt
    Assert.True(batch.PatchesBuilt <= MaxPatchesBuiltPerFrame)
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let builtAfter = batch.PatchesBuilt
    let evictionsAfter = batch.Evictions
    Assert.True(batch.ResidentPatches > 0)
    Assert.True(batch.ZoneBytes <= GrassZonePatchBudgetBytes)
    // Stationary camera within budget: no further builds or evictions.
    GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(builtAfter, batch.PatchesBuilt)
    Assert.Equal(evictionsAfter, batch.Evictions)
    Assert.True(firstBuild > 0)

[<Fact>]
let ``zero density is skipped without generating any roots`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 0.0f }
    GrassBatch.sync IntPtr.Zero batch [| source "zero" Matrix4x4.Identity effect |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.PatchesBuilt)
    Assert.Equal(0, batch.RootsBuilt)

[<Fact>]
let ``translation and rigid rotation reuse resident patches without rebuild`` () =
    let batch = GrassBatch.create ()
    let effect = defaultEffect
    let mutable src = source "p" Matrix4x4.Identity effect
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let built = batch.PatchesBuilt
    let evictions = batch.Evictions
    src <- { src with Transform = Matrix4x4.CreateRotationY(0.5f) * Matrix4x4.CreateTranslation(12.0f, 0.0f, 3.0f) }
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    // Same resident keys remain, no directory/root rebuild.
    Assert.Equal(built, batch.PatchesBuilt)
    Assert.True(batch.Evictions >= evictions)
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``removing a source releases directories and resident patches`` () =
    let batch = GrassBatch.create ()
    GrassBatch.sync IntPtr.Zero batch [| source "p" Matrix4x4.Identity defaultEffect |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    GrassBatch.sync IntPtr.Zero batch [||] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Empty(batch.Directories)
    Assert.Equal(0L, batch.ZoneBytes)

[<Fact>]
let ``eviction and re-admission regenerate byte-identical roots`` () =
    let batch = GrassBatch.create ()
    let sources = [| source "p" Matrix4x4.Identity defaultEffect |]
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let snapshotRoots () =
        batch.Residents.Values
        |> Seq.map (fun p ->
            let directory = batch.Directories.[p.SourceKey].Directory
            p.Key, Grass.generatePatchRoots directory directory.Patches.[p.PatchIndex])
        |> Seq.sortBy fst
        |> Seq.toArray
    let firstRoots = snapshotRoots ()
    GrassBatch.release IntPtr.Zero batch
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let again = snapshotRoots ()
    Assert.Equal(firstRoots.Length, again.Length)
    for i in 0 .. firstRoots.Length - 1 do
        Assert.Equal(fst firstRoots.[i], fst again.[i])
        Assert.Equal<GrassRootRecord[]>(snd firstRoots.[i], snd again.[i])

[<Fact>]
let ``steady state sync allocates nothing`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let sources = [| source "p" Matrix4x4.Identity effect |]
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.Settled)
    let before = GC.GetAllocatedBytesForCurrentThread ()
    for _ in 1 .. 10 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let allocated = GC.GetAllocatedBytesForCurrentThread () - before
    Assert.Equal(0L, allocated)

[<Fact>]
let ``moving camera with unchanged residency allocates nothing`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let src = { source "p" (Matrix4x4.CreateTranslation(0.0f, 0.0f, 10.0f)) effect with Footprint = Vector4(0.0f, 10.0f, 10.0f, 10.0f) }
    let sources = [| src |]
    let positions = Array.init 8 (fun i -> Vector3(5.0f + float32 i * 0.1f, 8.0f, -12.0f + float32 i * 0.2f))
    let frustums =
        positions
        |> Array.map (fun position ->
            let camera = Camera.create position (Vector3(5.0f, 0.0f, 15.0f))
            ValueSome (Camera.frustum (Camera.viewProjection camera)))
    for _ in 1 .. 3 do
        for i in 0 .. positions.Length - 1 do
            GrassBatch.sync IntPtr.Zero batch sources positions.[i] frustums.[i] High defaultWind None None
    Assert.True(batch.Settled)
    Assert.True(batch.ResidentPatches > 0)
    Assert.Equal(batch.DesiredCount, batch.ResidentPatches)
    let desired = batch.DesiredCount
    let residents = batch.ResidentPatches
    let before = GC.GetAllocatedBytesForCurrentThread ()
    for _ in 1 .. 4 do
        for i in 0 .. positions.Length - 1 do
            GrassBatch.sync IntPtr.Zero batch sources positions.[i] frustums.[i] High defaultWind None None
    let allocated = GC.GetAllocatedBytesForCurrentThread () - before
    Assert.Equal(residents, batch.ResidentPatches)
    Assert.Equal(desired, batch.DesiredCount)
    Assert.Equal(0L, allocated)

[<Fact>]
let ``translation and rotation refresh resident model matrix and world bounds without rebuilding roots`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let mutable src = source "p" Matrix4x4.Identity effect
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    let built = batch.PatchesBuilt
    let rootsBefore = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    let moved = Matrix4x4.CreateRotationY(0.5f) * Matrix4x4.CreateTranslation(30.0f, 0.0f, 12.0f)
    src <- { src with Transform = moved }
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(built, batch.PatchesBuilt)
    for patch in batch.Residents.Values do
        Assert.Equal(moved, patch.Transform)
        let local = Grass.transformBounds moved patch.LocalBounds
        Assert.True(patch.WorldBounds.Min.X <= local.Min.X && patch.WorldBounds.Max.X >= local.Max.X)
    let rootsAfter = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    Assert.Equal(rootsBefore.Length, rootsAfter.Length)
    for i in 0 .. rootsBefore.Length - 1 do
        Assert.Equal<string>(fst rootsBefore.[i], fst rootsAfter.[i])
        Assert.Equal<uint16 array>(snd rootsBefore.[i], snd rootsAfter.[i])

[<Fact>]
let ``a contrast edit refreshes resident patch effects without rebuilding roots`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let src = source "p" Matrix4x4.Identity effect
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True batch.Settled
    Assert.True(batch.ResidentPatches > 0)
    let built = batch.PatchesBuilt
    let rootsBefore = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    let contrast =
        { defaultContrast with
            ClumpContrast = SplatMap.ConstantValue 0.5f
            WarmTint = Vector3(0.9f, 0.7f, 0.4f)
            Shading = { defaultShading with LeafGain = SplatMap.ConstantValue 4.0f; SlopeBias = SplatMap.ConstantValue 6.0f } }
    let edited = { src with Effect = { effect with Contrast = contrast } }
    GrassBatch.sync IntPtr.Zero batch [| edited |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(built, batch.PatchesBuilt)
    Assert.True(batch.ResidentPatches > 0)
    for patch in batch.Residents.Values do
        Assert.Equal(contrast, patch.Effect.Contrast)
    let rootsAfter = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    Assert.Equal(rootsBefore.Length, rootsAfter.Length)
    for i in 0 .. rootsBefore.Length - 1 do
        Assert.Equal<string>(fst rootsBefore.[i], fst rootsAfter.[i])
        Assert.Equal<uint16 array>(snd rootsBefore.[i], snd rootsAfter.[i])

[<Fact>]
let ``patch world bounds cover the maximum varied, curved and wind-driven blade reach`` () =
    let batch = GrassBatch.create ()
    let effect =
        { defaultEffect with
            Density = SplatMap.ConstantValue 400.0f
            Height = SplatMap.ConstantValue 2.0f
            Width = SplatMap.ConstantValue 0.05f
            Curvature = SplatMap.ConstantValue 1.0f
            Variation = SplatMap.ConstantValue 1.0f
            WindResponse = SplatMap.ConstantValue 1.0f }
    let wind = { defaultWind with Strength = 1.0f }
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| source "p" Matrix4x4.Identity effect |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High wind None None
    Assert.True(batch.ResidentPatches > 0)
    // Shader maxima: height x (1 + 0.4 x variation), curvature 0.45 of blade height, wind and
    // flutter 0.30 of blade height x strength, and half width x (1 + 0.3 x variation) x 1.5 (LOD thinning).
    let bladeHeight = 2.0f * 1.4f
    let reach = bladeHeight + bladeHeight * 0.45f + 0.30f * bladeHeight + 0.05f * 1.3f * 1.5f
    for patch in batch.Residents.Values do
        let local = Grass.transformBounds Matrix4x4.Identity patch.LocalBounds
        Assert.True(patch.WorldBounds.Max.Y >= local.Max.Y + reach - 1e-4f)
        Assert.True(patch.WorldBounds.Min.X <= local.Min.X - reach + 1e-4f)

[<Fact>]
let ``temporary budget blocked directories retry when budget becomes available`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let sources = [| source "p" Matrix4x4.Identity effect |]
    // Occupy nearly all of the zone budget so the directory estimate cannot fit.
    batch.ZoneBytes <- GrassZonePatchBudgetBytes - 1024L
    GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    match batch.Directories.TryGetValue "p" with
    | true, entry ->
        match entry.Failure with
        | Some (BudgetBlocked _) -> ()
        | _ -> Assert.Fail "expected BudgetBlocked directory failure"
    | _ -> Assert.Fail "directory entry missing"
    // Budget frees (another zone unloads): the unchanged source retries automatically.
    batch.ZoneBytes <- 0L
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``painted zero coverage patches are skipped without generating roots`` () =
    let batch = GrassBatch.create ()
    let zeros : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 1; Height = 1
          Weights = [| 0uy; 0uy; 0uy; 0uy |]; Roles = SplatMap.allBlendRoles }
    let nonZero = { zeros with Weights = [| 255uy; 0uy; 0uy; 0uy |] }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map" }
    GrassBatch.sync IntPtr.Zero batch [| { src with PaintMap = Some zeros } |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.PatchesBuilt)
    GrassBatch.release IntPtr.Zero batch
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| { src with PaintMap = Some nonZero } |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``descending painted density skips fully painted patches like empty ascending channels`` () =
    let emptyMap : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 1; Height = 1
          Weights = [| 0uy; 0uy; 0uy; 0uy |]; Roles = SplatMap.allBlendRoles }
    let painted = { emptyMap with Weights = [| 255uy; 0uy; 0uy; 0uy |] }
    let partial = { emptyMap with Weights = [| 128uy; 0uy; 0uy; 0uy |] }
    let ascending = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let descending = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 400.0f, 0.0f) }
    let src effect map = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    // Bare ground from an empty ascending channel.
    GrassBatch.sync IntPtr.Zero batch [| src ascending emptyMap |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.PatchesBuilt)
    let bareBytes = batch.ZoneBytes
    // Bare ground from a fully painted descending (grass-removing) channel costs the same budget.
    GrassBatch.release IntPtr.Zero batch
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src descending painted |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.PatchesBuilt)
    Assert.Equal(0, batch.RootsBuilt)
    Assert.Equal(bareBytes, batch.ZoneBytes)
    // Partial paint still leaves grass where the binding evaluates above zero.
    GrassBatch.release IntPtr.Zero batch
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src descending partial |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``painted grass outside range or frustum never scans coverage`` () =
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = Array.create 16 255uy; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    // Far beyond the maximum grass range: rejected before any paint inspection.
    for _ in 1 .. 3 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 500.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.CoverageScans)
    // In range but facing away from the patch: frustum rejection also skips inspection.
    let away = Camera.frustum (Camera.viewProjection (Camera.create (Vector3(5.0f, 5.0f, -5.0f)) (Vector3(5.0f, 5.0f, -15.0f))))
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, -5.0f)) (ValueSome away) High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.CoverageScans)

[<Fact>]
let ``painted grass coverage is cached across camera movement`` () =
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = Array.create 16 255uy; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    let positions = [| Vector3(5.0f, 5.0f, 5.0f); Vector3(2.0f, 5.0f, 2.0f); Vector3(8.0f, 6.0f, 8.0f); Vector3(5.0f, 9.0f, 1.0f) |]
    for _ in 1 .. 4 do
        for position in positions do
            GrassBatch.sync IntPtr.Zero batch [| src |] position ValueNone High defaultWind None None
    let scans = batch.CoverageScans
    Assert.True(scans > 0)
    Assert.Equal(batch.DesiredCount, batch.ResidentPatches)
    // Moving the camera re-plans residency every frame but reuses the cached coverage ranges.
    for _ in 1 .. 4 do
        for position in positions do
            GrassBatch.sync IntPtr.Zero batch [| src |] position ValueNone High defaultWind None None
    Assert.Equal(scans, batch.CoverageScans)
    Assert.Equal(batch.DesiredCount, batch.ResidentPatches)

[<Fact>]
let ``in-place paint edits rescan only the painted region`` () =
    let weights = Array.create<byte> 16 0uy
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = weights; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let patches = batch.Directories.["p"].Directory.Patches.Length
    Assert.Equal(patches, batch.CoverageScans)
    Assert.Equal(0, batch.ResidentPatches)
    // A live stroke mutates the map in place and reports the painted world region; only the
    // cached patch it covers is rescanned.
    Array.fill weights 0 weights.Length 255uy
    GrassBatch.notePaintChange batch (1 <<< SplatMap.channelIndex SplatMap.Red) "p" -1.0f -1.0f 1.0f 1.0f
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    Assert.Equal(patches + 1, batch.CoverageScans)
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``blend paint invalidation covers competing blend channels`` () =
    let weights = Array.init 16 (fun i -> if i % 4 = 0 then 255uy else 0uy)
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = weights; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 400.0f, 0.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let patches = batch.Directories.["p"].Directory.Patches.Length
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(patches, batch.CoverageScans)
    // Painting green with Blend roles re-scales red away, so the red-bound inverted density turns
    // positive; the invalidation covers every Blend channel, not only the painted one.
    for i in 0 .. 3 do
        let offset = i * 4
        weights.[offset] <- 0uy
        weights.[offset + 1] <- 255uy
    GrassBatch.notePaintChange batch 15 "p" -1.0f -1.0f 1.0f 1.0f
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    Assert.Equal(patches + 1, batch.CoverageScans)
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``independent channel paint does not invalidate other cached channels`` () =
    let weights = Array.init 16 (fun i -> if i % 4 = 0 then 255uy else 0uy)
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = weights; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 400.0f, 0.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let patches = batch.Directories.["p"].Directory.Patches.Length
    Assert.Equal(patches, batch.CoverageScans)
    Assert.Equal(0, batch.ResidentPatches)
    // An Independent blue edit leaves red untouched, so the cached red coverage stays valid.
    for i in 0 .. 3 do
        weights.[i * 4 + 2] <- 200uy
    GrassBatch.notePaintChange batch (1 <<< SplatMap.channelIndex SplatMap.Blue) "p" -1.0f -1.0f 1.0f 1.0f
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    Assert.Equal(patches, batch.CoverageScans)
    Assert.Equal(0, batch.ResidentPatches)

[<Fact>]
let ``tilted placement brush prioritisation matches local patch bounds`` () =
    let size = 64.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let src =
        { Key = "tilted|0"
          Transform = Matrix4x4.CreateRotationX(MathF.PI / 6.0f)
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let batch = GrassBatch.create ()
    let camera = Vector3(32.0f, 60.0f, 32.0f)
    // Local region over the corner patch only: tilt and local height must not hide the match.
    let region : GrassBounds = { Min = Vector3(-1.0f, -1.0e9f, -1.0f); Max = Vector3(1.0f, 1.0e9f, 1.0f) }
    GrassBatch.syncWithBrush IntPtr.Zero batch [| src |] camera ValueNone High defaultWind (Some "tilted") (Some region) (Some (Vector3(0.0f, 0.0f, 0.0f)))
    let interactive = batch.Candidates |> Seq.filter (fun candidate -> candidate.Interactive) |> Seq.toArray
    Assert.Equal(1, interactive.Length)
    Assert.Equal(0, interactive.[0].Patch.CellX)
    Assert.Equal(0, interactive.[0].Patch.CellZ)
    Assert.True(batch.PatchesBuilt > 0)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``draft paint copies preserve cached coverage until edited`` () =
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = 2; Height = 2
          Weights = Array.create 16 255uy; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let mutable src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let patches = batch.Directories.["p"].Directory.Patches.Length
    let residents = batch.ResidentPatches
    Assert.Equal(patches, batch.CoverageScans)
    Assert.True(residents > 0)
    // Starting a stroke copies the committed map into a new draft instance with identical weights.
    let draft = { map with Weights = Array.copy map.Weights }
    GrassBatch.notePaintCopy batch map draft
    src <- { src with PaintMap = Some draft }
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    Assert.Equal(patches, batch.CoverageScans)
    Assert.Equal(residents, batch.ResidentPatches)
    // A genuine map replacement still invalidates every cached range.
    let replacement = { map with Weights = Array.copy map.Weights }
    src <- { src with PaintMap = Some replacement }
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    Assert.Equal(patches * 2, batch.CoverageScans)

[<Fact>]
let ``paint edits near a patch boundary invalidate the filtering neighbour`` () =
    let width = 20
    let weights = Array.create<byte> (width * width * 4) 0uy
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = width; Height = width
          Weights = weights; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "p" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let patches = batch.Directories.["p"].Directory.Patches.Length
    Assert.Equal(patches, batch.CoverageScans)
    Assert.Equal(0, batch.ResidentPatches)
    // Paint one texel at x 8.5..9.0 beyond the 8 m patch boundary. Coverage inspection includes a
    // one-texel bilinear margin, so the neighbour patch's cached coverage must be invalidated too.
    let ix, iz = 17, 2
    weights.[(iz * width + ix) * 4] <- 255uy
    let texel = 10.0f / float32 width
    GrassBatch.notePaintChange batch (1 <<< SplatMap.channelIndex SplatMap.Red) "p"
        (float32 (ix - 1) * texel) (float32 (iz - 1) * texel) (float32 (ix + 2) * texel) (float32 (iz + 2) * texel)
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 5.0f, 5.0f)) ValueNone High defaultWind None None
    let corner = batch.Directories.["p"].Directory.Patches |> Array.find (fun patch -> patch.CellX = 0 && patch.CellY = 0 && patch.CellZ = 0)
    Assert.True(batch.Residents.ContainsKey (struct ("p", corner.Index)))

[<Fact>]
let ``sync records directory and patch build latency for benchmark reporting`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    for _ in 1 .. 5 do
        GrassBatch.sync IntPtr.Zero batch [| source "p" Matrix4x4.Identity effect |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    Assert.True(batch.DirectoryBuildMs > 0.0f)
    Assert.True(batch.PatchBuildMs > 0.0f)

[<Fact>]
let ``turning the camera refreshes residency at the same camera position`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let src = { source "meadow" (Matrix4x4.CreateTranslation(0.0f, 0.0f, 10.0f)) effect with Footprint = Vector4(0.0f, 10.0f, 10.0f, 10.0f) }
    let camera pos target = Camera.frustum (Camera.viewProjection (Camera.create pos target))
    let away = camera (Vector3(5.0f, 1.7f, 0.0f)) (Vector3(5.0f, 1.7f, -10.0f))
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 1.7f, 0.0f)) (ValueSome away) High defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.True(batch.Settled)
    let towards = camera (Vector3(5.0f, 1.7f, 0.0f)) (Vector3(5.0f, 1.7f, 10.0f))
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(5.0f, 1.7f, 0.0f)) (ValueSome towards) High defaultWind None None
    Assert.True(batch.PatchesBuilt > 0)
    Assert.True(batch.ResidentPatches > 0)

[<Fact>]
let ``editing grass appearance refreshes resident patches without rebuilding roots`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f; Height = SplatMap.ConstantValue 0.4f }
    let mutable src = source "appearance" Matrix4x4.Identity effect
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    let built = batch.PatchesBuilt
    let rootsBefore = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    let edited = { effect with Height = SplatMap.ConstantValue 1.5f; Width = SplatMap.ConstantValue 0.12f; Curvature = SplatMap.ConstantValue 0.6f; Variation = SplatMap.ConstantValue 0.9f; ColourMode = Grass.Tinted; Tint = Vector3(0.7f, 0.8f, 0.6f); WindResponse = SplatMap.ConstantValue 0.4f }
    src <- { src with Effect = edited }
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(built, batch.PatchesBuilt)
    for patch in batch.Residents.Values do
        Assert.Equal(edited, patch.Effect)
    let rootsAfter = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    for i in 0 .. rootsBefore.Length - 1 do
        Assert.Equal<string>(fst rootsBefore.[i], fst rootsAfter.[i])
        Assert.Equal<uint16 array>(snd rootsBefore.[i], snd rootsAfter.[i])

[<Fact>]
let ``switching techniques refreshes resident technique without rebuilding roots`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let mutable src = { source "pipeline" Matrix4x4.Identity effect with Technique = Surface.StaticLayeredPbr }
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    for patch in batch.Residents.Values do Assert.Equal(Surface.StaticLayeredPbr, patch.Technique)
    let built = batch.PatchesBuilt
    let lookups = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    src <- { src with Technique = Surface.StaticDiagnostic }
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(built, batch.PatchesBuilt)
    for patch in batch.Residents.Values do Assert.Equal(Surface.StaticDiagnostic, patch.Technique)
    let after = batch.Residents.Values |> Seq.map (fun p -> p.Key, p.Lookup) |> Seq.sortBy fst |> Seq.toArray
    for i in 0 .. lookups.Length - 1 do Assert.Equal<uint16 array>(snd lookups.[i], snd after.[i])

[<Fact>]
let ``small density edits retain the candidate lattice and resident patches`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let mutable src = source "density" Matrix4x4.Identity effect
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    let residents = batch.ResidentPatches
    let built = batch.PatchesBuilt
    let evictions = batch.Evictions
    let capacity = batch.Residents.Values |> Seq.head |> fun p -> p.MaxDensity
    src <- { src with Effect = { effect with Density = SplatMap.ConstantValue 101.0f } }
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(residents, batch.ResidentPatches)
    Assert.Equal(built, batch.PatchesBuilt)
    Assert.Equal(evictions, batch.Evictions)
    for patch in batch.Residents.Values do Assert.Equal(capacity, patch.MaxDensity)

[<Fact>]
let ``increasing density beyond the lattice rung extends it without evicting resident patches`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let mutable src = source "grow" Matrix4x4.Identity effect
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    let residents = batch.ResidentPatches
    let evictions = batch.Evictions
    src <- { src with Effect = { effect with Density = SplatMap.ConstantValue 200.0f } }
    for _ in 1 .. 4 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(residents, batch.ResidentPatches)
    Assert.Equal(evictions, batch.Evictions)
    Assert.Equal(400.0f, batch.Directories.["grow"].Directory.MaxDensity)
    for patch in batch.Residents.Values do Assert.Equal(250.0f, patch.MaxDensity)

[<Fact>]
let ``painted density keeps roots on every patch segment split from a descriptor`` () =
    let positions = [| 0.0f; 0.0f; 0.0f; 7.0f; 0.0f; 0.0f; 7.0f; 0.0f; 7.0f; 0.0f; 0.0f; 7.0f;
                       0.0f; 0.1f; 0.0f; 7.0f; 0.1f; 0.0f; 7.0f; 0.1f; 7.0f; 0.0f; 0.1f; 7.0f |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 2; 1; 0; 3; 2; 4; 6; 5; 4; 7; 6 |]
    let map : SplatMap.Map = { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 7.0f; ExtentZ = 7.0f; Width = 1; Height = 1; Weights = [| 255uy; 0uy; 0uy; 0uy |]; Roles = SplatMap.allBlendRoles }
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src =
        { Key = "split"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(7.0f, 0.1f, 7.0f) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = "map"
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, 7.0f, 7.0f)
          PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 4 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(3.5f, 5.0f, 3.5f)) ValueNone High defaultWind None None
    Assert.Equal(2, batch.ResidentPatches)
    let roots = batch.Residents.Values |> Seq.sumBy (fun p -> p.RootCount)
    Assert.Equal(39200, roots)

[<Fact>]
let ``rotation perturbations reuse the directory without eviction`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let mutable src = source "rot" Matrix4x4.Identity effect
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.ResidentPatches > 0)
    let built = batch.PatchesBuilt
    let evictions = batch.Evictions
    let entryBefore = batch.Directories.["rot"]
    for step in 0 .. 119 do
        let angle = float32 step * (2.0f * MathF.PI / 120.0f)
        src <- { src with Transform = Matrix4x4.CreateRotationY(angle) }
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(built, batch.PatchesBuilt)
    Assert.Equal(evictions, batch.Evictions)
    Assert.Same(entryBefore, batch.Directories.["rot"])

[<Fact>]
let ``small painted patches between coarse sample points are not skipped`` () =
    let width = 64
    let height = 64
    let paintSquare (map: SplatMap.Map) =
        for py in 27 .. 31 do
            for px in 27 .. 31 do
                map.Weights.[(py * width + px) * 4] <- 255uy
        map
    let plan : SplatMap.MapPlan = { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 10.0f; ExtentZ = 10.0f; Width = width; Height = height; Density = 1.0f; Reduced = false }
    let map = paintSquare (SplatMap.createMap plan)
    let effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
    let src = { source "paint" Matrix4x4.Identity effect with PaintKey = "map"; PaintMap = Some map }
    let batch = GrassBatch.create ()
    for _ in 1 .. 6 do
        GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.True(batch.PatchesBuilt > 0)
    Assert.True(batch.ResidentPatches > 0)
    let zero = SplatMap.createMap plan
    let empty = GrassBatch.create ()
    GrassBatch.sync IntPtr.Zero empty [| { src with PaintMap = Some zero } |] (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    Assert.Equal(0, empty.PatchesBuilt)

[<Fact>]
let ``resident patch bytes are not counted twice in desired set admission`` () =
    let size = 104.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let src =
        { Key = "big"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let directory = Grass.createDirectoryWithDensity "big" Matrix4x4.Identity 1UL positions uvs indices 400.0f
    Assert.Equal(169, directory.Patches.Length)
    for patch in directory.Patches do Assert.InRange(patch.RootCount, 25590, 25610)
    let batch = GrassBatch.create ()
    for patch in directory.Patches do
        let bytes = int64 patch.RootCount * 16L + int64 patch.RootCount * 2L + 256L
        let keyString = sprintf "big|%d" patch.Index
        let resident =
            { Key = keyString
              SourceKey = "big"
              PatchIndex = patch.Index
              RootCount = patch.RootCount
              Lookup = [||]
              RootBuffer = IntPtr.Zero
              Bytes = bytes
              MaxDensity = 400.0f
              LocalBounds = patch.LocalBounds
              Technique = Surface.StaticLayeredPbr
              LayeredKey = "G"
              PaintKey = ""
              BindingKey = ("G", "")
              Effect = effect
              Footprint = src.Footprint
              Material = Unchecked.defaultof<Texture.Material>
              Transform = Matrix4x4.Identity
              WorldBounds = { Min = patch.LocalBounds.Min; Max = patch.LocalBounds.Max }
              DrawData = Unchecked.defaultof<GrassRender.GrassDrawData>
              DrawValid = false
              DrawEffect = effect
              DrawArrayKey = ""
              DrawImportedBase = false
              DrawLayerTile = null }
        batch.Residents.[struct ("big", patch.Index)] <- resident
        batch.ZoneBytes <- batch.ZoneBytes + bytes
    // All 169 patches fit in the zone budget (~74 MiB of ~128 MiB); planning must not count the
    // already-resident copies twice and evict them.
    GrassBatch.sync IntPtr.Zero batch [| src |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone High defaultWind None None
    Assert.Equal(directory.Patches.Length, batch.DesiredCount)
    Assert.Equal(directory.Patches.Length, batch.ResidentPatches)
    Assert.Equal(0, batch.Evictions)
    batch.Residents.Clear()
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``pending brush patches retain brush-distance ordering after release`` () =
    let size = 72.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
    let src =
        { Key = "pendingBrush|0"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let batch = GrassBatch.create ()
    let camera = Vector3(62.0f, 5.0f, 62.0f)
    let brushPoint = Vector3(3.3f, 0.0f, 5.7f)
    let fullBounds : GrassBounds = { Min = Vector3(-1.0f, -1.0f, -1.0f); Max = Vector3(size + 1.0f, 5.0f, size + 1.0f) }
    GrassBatch.syncWithBrush IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind (Some "pendingBrush") (Some fullBounds) (Some brushPoint)
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.ResidentPatches)
    // Release: pending patches must keep their brush-distance ordering, not fall back to camera order.
    GrassBatch.syncWithBrush IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind None None None
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame * 2, batch.ResidentPatches)
    let directory = batch.Directories.["pendingBrush|0"].Directory
    let pad =
        let height = Grass.maxBindingValue effect.Height
        let width = Grass.maxBindingValue effect.Width
        let curvature = Grass.maxBindingValue effect.Curvature
        let wind = defaultWind.Strength * Grass.maxBindingValue effect.WindResponse
        height * 1.2f + curvature * height * 0.5f + width + wind * height * 0.3f
    let padV = Vector3(pad, pad, pad)
    let brushDistance (patch: GrassPatchDescriptor) =
        let minV = patch.WorldBounds.Min - padV
        let maxV = patch.WorldBounds.Max + padV
        let dx = max 0.0f (max (minV.X - brushPoint.X) (brushPoint.X - maxV.X))
        let dy = max 0.0f (max (minV.Y - brushPoint.Y) (brushPoint.Y - maxV.Y))
        let dz = max 0.0f (max (minV.Z - brushPoint.Z) (brushPoint.Z - maxV.Z))
        MathF.Sqrt(dx * dx + dy * dy + dz * dz)
    let mutable maxResident = 0.0f
    let mutable minMissing = Single.MaxValue
    for patch in directory.Patches do
        let key = struct ("pendingBrush|0", patch.Index)
        let distance = brushDistance patch
        if batch.Residents.ContainsKey key then maxResident <- max maxResident distance
        else minMissing <- min minMissing distance
    Assert.True(minMissing < Single.MaxValue)
    Assert.True(maxResident <= minMissing + 0.01f)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``active brush patches are ordered by distance from the latest brush position`` () =
    let size = 64.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let src =
        { Key = "brushOrder|0"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let batch = GrassBatch.create ()
    let camera = Vector3(62.0f, 5.0f, 62.0f)
    let fullBounds : GrassBounds = { Min = Vector3(-1.0f, -1.0f, -1.0f); Max = Vector3(size + 1.0f, 5.0f, size + 1.0f) }
    GrassBatch.syncWithBrush IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind (Some "brushOrder") (Some fullBounds) (Some (Vector3(4.0f, 0.0f, 4.0f)))
    let directory = batch.Directories.["brushOrder|0"].Directory
    let corner = directory.Patches |> Array.find (fun patch -> patch.CellX = 0 && patch.CellY = 0 && patch.CellZ = 0)
    Assert.True(batch.Residents.ContainsKey (struct ("brushOrder|0", corner.Index)))
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.PatchesBuilt)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``active brush intersections outrank retained pending brush work`` () =
    let planeSource key (size: float32) (transform: Matrix4x4) : GrassBatch.GrassSource =
        let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
        let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
        let indices = [| 0; 1; 2; 0; 2; 3 |]
        { Key = key
          Transform = transform
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let near = planeSource "near|0" 72.0f Matrix4x4.Identity
    let far = planeSource "far|0" 8.0f (Matrix4x4.CreateTranslation(0.0f, 0.0f, 96.0f))
    let batch = GrassBatch.create ()
    let camera = Vector3(36.0f, 5.0f, 36.0f)
    let nearBounds : GrassBounds = { Min = Vector3(-1.0f, -1.0f, -1.0f); Max = Vector3(73.0f, 5.0f, 73.0f) }
    GrassBatch.sync IntPtr.Zero batch [| near |] camera ValueNone Ultra defaultWind (Some "near") (Some nearBounds)
    Assert.True(batch.ResidentPatches > 0)
    Assert.True(batch.ResidentPatches <= MaxInteractivePatchesBuiltPerFrame)
    // A new stroke on a distant surface must generate in its own frame despite pending near work.
    let farBounds : GrassBounds = { Min = Vector3(-1.0f, -1.0f, 95.0f); Max = Vector3(9.0f, 5.0f, 105.0f) }
    GrassBatch.sync IntPtr.Zero batch [| near; far |] camera ValueNone Ultra defaultWind (Some "far") (Some farBounds)
    Assert.True(batch.Residents.ContainsKey (struct ("far|0", 0)))
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``brush priority is retained after stroke release until affected patches generate`` () =
    let size = 72.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let src =
        { Key = "target|0"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { defaultEffect with Density = SplatMap.ConstantValue 100.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let batch = GrassBatch.create ()
    let camera = Vector3(size * 0.5f, 5.0f, size * 0.5f)
    let brushBounds : GrassBounds = { Min = Vector3(-1.0f, -1.0f, -1.0f); Max = Vector3(size + 1.0f, 5.0f, size + 1.0f) }
    GrassBatch.sync IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind (Some "target") (Some brushBounds)
    let total = batch.Directories.["target|0"].Directory.Patches.Length
    Assert.True(total > MaxInteractivePatchesBuiltPerFrame * 2)
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.PatchesBuilt)
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.ResidentPatches)
    // Releasing the mouse keeps the affected patches in the interactive tier until generated.
    GrassBatch.sync IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind None None
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame * 2, batch.ResidentPatches)
    GrassBatch.sync IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind None None
    Assert.Equal(total, batch.ResidentPatches)
    GrassBatch.sync IntPtr.Zero batch [| src |] camera ValueNone Ultra defaultWind None None
    Assert.True(batch.Settled)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``density channel switch activates newly eligible patches interactively`` () =
    let size = 64.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let map : SplatMap.Map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = size; ExtentZ = size; Width = 1; Height = 1
          Weights = [| 0uy; 255uy; 0uy; 0uy |]; Roles = SplatMap.allBlendRoles }
    let red =
        { Key = "channel"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = "map"
          Effect = { defaultEffect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, 0.0f, 400.0f) }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = Some map }
    let green = { red with Effect = { red.Effect with Density = SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Green, 0.0f, 400.0f) } }
    let batch = GrassBatch.create ()
    for _ in 1 .. 3 do
        GrassBatch.sync IntPtr.Zero batch [| red |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone Ultra defaultWind None None
    Assert.Equal(0, batch.ResidentPatches)
    Assert.Equal(0, batch.PatchesBuilt)
    // Switching to the painted channel makes the surface eligible without changing max density.
    GrassBatch.sync IntPtr.Zero batch [| green |] (Vector3(size * 0.5f, 5.0f, size * 0.5f)) ValueNone Ultra defaultWind None None
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.PatchesBuilt)
    Assert.Equal(MaxInteractivePatchesBuiltPerFrame, batch.ResidentPatches)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``directory byte estimate includes full descriptor stride`` () =
    let size = 10.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let dir = Grass.createDirectory "d" Matrix4x4.Identity 1UL positions uvs indices
    Assert.True(dir.EstimatedBytes >= int64 dir.ClippedTriangles.Length * 192L)

[<Fact>]
let ``moving camera over symmetrical patches allocates nothing`` () =
    let batch = GrassBatch.create ()
    let size = 16.0f
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3 |]
    let src =
        { Key = "symmetric"
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let sources = [| src |]
    let cameraPositions = Array.init 8 (fun i -> Vector3(8.0f, 5.0f + float32 i * 0.1f, 8.0f))
    for _ in 1 .. 3 do
        for i in 0 .. cameraPositions.Length - 1 do
            GrassBatch.sync IntPtr.Zero batch sources cameraPositions.[i] ValueNone Ultra defaultWind None None
    Assert.True(batch.Settled)
    Assert.Equal(4, batch.ResidentPatches)
    Assert.Equal(batch.DesiredCount, batch.ResidentPatches)
    let before = GC.GetAllocatedBytesForCurrentThread ()
    for _ in 1 .. 4 do
        for i in 0 .. cameraPositions.Length - 1 do
            GrassBatch.sync IntPtr.Zero batch sources cameraPositions.[i] ValueNone Ultra defaultWind None None
    let allocated = GC.GetAllocatedBytesForCurrentThread () - before
    Assert.Equal(4, batch.ResidentPatches)
    Assert.Equal(0L, allocated)

[<Fact>]
let ``density decrease with a newly active grass surface stays within the zone budget`` () =
    let bigSource key size effect =
        let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
        let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
        let indices = [| 0; 1; 2; 0; 2; 3 |]
        { Key = key
          Transform = Matrix4x4.Identity
          GeometryRevision = 1UL
          Submesh = { Positions = positions; Normals = Array.zeroCreate positions.Length; Uvs = uvs; Indices = indices; MaterialIndex = 0; Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>; Material = Unchecked.defaultof<Texture.Material>; Bounds = { Min = Vector3.Zero; Max = Vector3(size, 0.0f, size) } }
          Technique = Surface.StaticLayeredPbr
          LayeredKey = "G"
          PaintKey = ""
          Effect = effect
          Footprint = Vector4(0.0f, 0.0f, size, size)
          PaintMap = None }
    let batch = GrassBatch.create ()
    let meadow = bigSource "meadow" 128.0f { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let lawnOff = bigSource "lawn" 64.0f { defaultEffect with Density = SplatMap.ConstantValue 0.0f }
    let camera = Vector3(64.0f, 5.0f, 64.0f)
    for _ in 1 .. 280 do
        GrassBatch.sync IntPtr.Zero batch [| meadow; lawnOff |] camera ValueNone Ultra defaultWind None None
    Assert.Equal(256, batch.ResidentPatches)
    Assert.True(batch.Settled)
    let reduced = { meadow with Effect = { meadow.Effect with Density = SplatMap.ConstantValue 100.0f } }
    let lawnOn = { lawnOff with Effect = { lawnOff.Effect with Density = SplatMap.ConstantValue 400.0f } }
    for _ in 1 .. 40 do
        GrassBatch.sync IntPtr.Zero batch [| reduced; lawnOn |] camera ValueNone Ultra defaultWind None None
        Assert.True(batch.ZoneBytes <= GrassZonePatchBudgetBytes)
    Assert.Equal(0, batch.Evictions)
    Assert.True(batch.PatchesBuilt > 256)
    GrassBatch.release IntPtr.Zero batch

[<Fact>]
let ``directory failures are reported once through diagnostics and discard retained geometry`` () =
    let batch = GrassBatch.create ()
    let effect = { defaultEffect with Density = SplatMap.ConstantValue 400.0f }
    let sources = [| source "diagBudget" Matrix4x4.Identity effect |]
    batch.ZoneBytes <- GrassZonePatchBudgetBytes - 1024L
    for _ in 1 .. 3 do
        GrassBatch.sync IntPtr.Zero batch sources (Vector3(0.0f, 5.0f, 0.0f)) ValueNone High defaultWind None None
    let reports = Diagnostics.recent () |> List.filter (fun report -> report.Message.Contains "diagBudget")
    Assert.Single reports |> ignore
    Assert.Equal(1, reports.[0].Count)
    Assert.Contains("grass:", reports.[0].Message)
    match batch.Directories.TryGetValue "diagBudget" with
    | true, entry ->
        Assert.Equal(0, entry.Directory.ClippedTriangles.Length)
        Assert.Equal(0, entry.Directory.TriangleHashes.Length)
        Assert.Equal(0, entry.Directory.Patches.Length)
        Assert.True(entry.Directory.EstimatedBytes > 0L)
    | _ -> Assert.Fail "directory entry missing"
    batch.ZoneBytes <- 0L
    GrassBatch.release IntPtr.Zero batch
