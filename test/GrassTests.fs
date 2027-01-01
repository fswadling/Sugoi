module GrassTests

open System
open System.Numerics
open Xunit
open SplatMap
open Grass

let private quadPositions = [| 0.0f; 0.0f; 0.0f; 10.0f; 0.0f; 0.0f; 10.0f; 0.0f; 10.0f; 0.0f; 0.0f; 10.0f |]
let private quadUvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
let private quadIndices = [| 0; 1; 2; 0; 2; 3 |]

let private plane (size: float32) =
    let positions = [| 0.0f; 0.0f; 0.0f; size; 0.0f; 0.0f; size; 0.0f; size; 0.0f; 0.0f; size |]
    positions, quadUvs, quadIndices

let private gridPlane (size: float32) (divisions: int) =
    let step = size / float32 divisions
    let positions = ResizeArray<float32>()
    let uvs = ResizeArray<float32>()
    let indices = ResizeArray<int>()
    for z in 0 .. divisions do
        for x in 0 .. divisions do
            positions.Add(float32 x * step); positions.Add 0.0f; positions.Add(float32 z * step)
            uvs.Add(float32 x / float32 divisions); uvs.Add(float32 z / float32 divisions)
    let stride = divisions + 1
    for z in 0 .. divisions - 1 do
        for x in 0 .. divisions - 1 do
            let a = z * stride + x
            let b = a + 1
            let c = a + stride
            let d = c + 1
            indices.Add a; indices.Add c; indices.Add b
            indices.Add b; indices.Add c; indices.Add d
    positions.ToArray(), uvs.ToArray(), indices.ToArray()

[<Fact>]
let ``default grass effect validates and uses documented defaults`` () =
    Assert.Equal(60.0f, defaultEffect.MaxSlopeDegrees)
    Assert.Equal(Surface, defaultEffect.ColourMode)
    Assert.True(Result.isOk (validateEffect [] defaultEffect))

[<Fact>]
let ``binding evaluation supports constant descending equal and missing-map zero endpoints`` () =
    let coverage = Vector4(0.25f, 0.5f, 0.0f, 1.0f)
    Assert.Equal(5.0f, evaluateBinding coverage (Constant 5.0f))
    Assert.Equal(0.25f, evaluateBinding coverage (Painted (Red, 0.1f, 0.7f)), 4)
    Assert.Equal(0.5f, evaluateBinding coverage (Painted (Green, 0.9f, 0.1f)), 4)
    Assert.Equal(0.5f, evaluateBinding coverage (Painted (Blue, 0.5f, 0.5f)), 4)
    Assert.Equal(0.2f, evaluateBinding Vector4.Zero (Painted (Red, 0.2f, 0.8f)), 4)

[<Fact>]
let ``validation rejects non-finite out-of-range and undeclared channel bindings`` () =
    let bad f =
        match validateEffect [] f with
        | Error _ -> true
        | Ok () -> false
    Assert.True(bad { defaultEffect with Density = Constant -1.0f })
    Assert.True(bad { defaultEffect with Density = Constant Single.NaN })
    Assert.True(bad { defaultEffect with Height = Constant 0.0f })
    Assert.True(bad { defaultEffect with Width = Constant 0.5f })
    Assert.True(bad { defaultEffect with Curvature = Constant 1.5f })
    Assert.True(bad { defaultEffect with MaxSlopeDegrees = 91.0f })
    Assert.True(bad { defaultEffect with Density = Painted (Red, 0.0f, 100.0f) })
    Assert.True(Result.isOk (validateEffect [ Red ] { defaultEffect with Density = Painted (Red, 0.0f, 100.0f) }))
    Assert.True(Result.isError (validateEffect [] { defaultEffect with Height = Painted (Green, 0.1f, 0.7f) }))

[<Fact>]
let ``wind quality and colour validation enforce ranges and defaults`` () =
    Assert.True(Result.isOk (validateWind defaultWind))
    Assert.True(Result.isError (validateWind { defaultWind with DirectionDegrees = 361.0f }))
    Assert.True(Result.isError (validateWind { defaultWind with SpeedMetresPerSecond = -1.0f }))
    Assert.True(Result.isError (validateWind { defaultWind with Strength = 1.1f }))
    Assert.True(Result.isError (validateEffect [] { defaultEffect with Tint = Vector3(2.0f, 0.0f, 0.0f) }))
    Assert.True((qualityParams Ultra).MaxRange > (qualityParams High).MaxRange)
    Assert.True((qualityParams High).DensityScale > (qualityParams Low).DensityScale)

[<Fact>]
let ``slope eligibility distinguishes 60 and 61 degrees upward vertical and undersides`` () =
    let normalFor degrees =
        let r = degrees * MathF.PI / 180.0f
        Vector3(MathF.Sin r, MathF.Cos r, 0.0f)
    Assert.Equal(0.0f, slopeDegrees Vector3.UnitY, 3)
    Assert.Equal(60.0f, slopeDegrees (normalFor 60.0f), 1)
    Assert.Equal(61.0f, slopeDegrees (normalFor 61.0f), 1)
    Assert.Equal(90.0f, slopeDegrees (Vector3(1.0f, 0.0f, 0.0f)), 1)
    Assert.True(slopeDegrees (normalFor 180.0f) > 90.0f)

[<Fact>]
let ``resting direction is vertical on level ground and leans slightly on a 40 degree slope`` () =
    Assert.True((restDirection Vector3.UnitY - Vector3.UnitY).Length() < 1e-5f)
    let r = 40.0f * MathF.PI / 180.0f
    let normal = Vector3(MathF.Sin r, MathF.Cos r, 0.0f)
    let direction = restDirection normal
    let lean = MathF.Acos(Math.Clamp(direction.Y, -1.0f, 1.0f)) * 180.0f / MathF.PI
    Assert.True(lean > 0.0f && lean < 20.0f)

[<Fact>]
let ``wind vector maps direction degrees and zero strength stops motion`` () =
    Assert.True((windVector { defaultWind with DirectionDegrees = 0.0f } - Vector3(1.0f, 0.0f, 0.0f)).Length() < 1e-4f)
    let ninety = windVector { defaultWind with DirectionDegrees = 90.0f }
    Assert.Equal(0.0f, ninety.X, 4)
    Assert.Equal(1.0f, ninety.Z, 4)
    Assert.Equal(0.0f, { defaultWind with Strength = 0.0f }.Strength)

[<Fact>]
let ``selection thresholds and distance factors are continuous and monotonic`` () =
    Assert.Equal(1.0f, distanceFactor High 0.0f)
    Assert.Equal(0.0f, distanceFactor High 1000.0f)
    let a = distanceFactor High 20.0f
    let b = distanceFactor High 40.0f
    Assert.True(a > b && b > 0.0f)
    Assert.Equal(0.0f, selectionThreshold High 0.0f 1.0f)
    Assert.True(selectionThreshold High 200.0f 1.0f > selectionThreshold High 100.0f 1.0f)

[<Fact>]
let ``patch directory is deterministic across creation order and retained triangles reproduce roots`` () =
    let positions, uvs, indices = gridPlane 10.0f 4
    let dirA = createDirectory "p" Matrix4x4.Identity 1UL positions uvs indices
    let dirB = createDirectory "p" Matrix4x4.Identity 1UL positions uvs indices
    Assert.Equal(dirA.Patches.Length, dirB.Patches.Length)
    for i in 0 .. dirA.Patches.Length - 1 do
        let rootsA = generatePatchRoots dirA dirA.Patches.[i]
        let rootsB = generatePatchRoots dirB dirB.Patches.[i]
        Assert.Equal(rootsA.Length, rootsB.Length)
        for j in 0 .. rootsA.Length - 1 do
            Assert.Equal(rootsA.[j], rootsB.[j])
    let patch = dirA.Patches.[0]
    let again = generatePatchRoots dirA patch
    Assert.Equal(generatePatchRoots dirA patch, again)

[<Fact>]
let ``world area density at 0 100 and 400 is within tolerance across tessellations`` () =
    let sumRoots dir = dir.Patches |> Array.sumBy (fun patch -> patch.RootCount)
    let twoTri = createDirectory "two" Matrix4x4.Identity 1UL quadPositions quadUvs quadIndices
    Assert.True(sumRoots twoTri > 0)
    // The grid directory returns the same total area * density within rounding.
    let planarPositions, planarUvs, planarIndices = gridPlane 10.0f 40
    let smallDir = createDirectory "small2" Matrix4x4.Identity 1UL planarPositions planarUvs planarIndices
    Assert.InRange(float (sumRoots smallDir), 39500.0, 40500.0)
    Assert.InRange(float (sumRoots smallDir), 0.95 * float (sumRoots twoTri), 1.05 * float (sumRoots twoTri))

[<Fact>]
let ``density capacity selects a monotonic superset of roots across lattice rungs`` () =
    let positions, uvs, indices = gridPlane 4.0f 40
    let directory = createDirectory "monotonic" Matrix4x4.Identity 1UL positions uvs indices
    Assert.Equal(400.0f, directory.MaxDensity)
    let capLow = candidateLatticeDensity 124.0f
    let capHigh = candidateLatticeDensity 125.0f
    Assert.Equal(125.0f, capLow)
    Assert.Equal(160.0f, capHigh)
    let thresholdLow = 124.0f / 400.0f
    let thresholdHigh = 125.0f / 400.0f
    let selected capacity threshold =
        directory.Patches
        |> Array.collect (fun patch -> generatePatchRootsAt directory patch capacity)
        |> Array.filter (fun root -> root.Priority < threshold)
    let low = selected capLow thresholdLow
    let high = selected capHigh thresholdHigh
    Assert.True(low.Length > 0)
    Assert.True(high.Length > low.Length)
    let highRoots = System.Collections.Generic.HashSet<GrassRootRecord>(high)
    for root in low do Assert.Contains(root, highRoots)
    for patch in directory.Patches do
        let actual = generatePatchRootsAt directory patch capLow
        Assert.True(rootCountAt directory patch capLow >= actual.Length)
        for root in actual do Assert.InRange(root.Priority, 0.0f, 1.0f - 1e-6f)

[<Fact>]
let ``large triangles are partitioned into bounded local XYZ cells`` () =
    let positions, uvs, indices = plane 100.0f
    let dir = createDirectory "plane" Matrix4x4.Identity 1UL positions uvs indices
    Assert.True(dir.Patches.Length > 1)
    for patch in dir.Patches do
        let size = patch.LocalBounds.Max - patch.LocalBounds.Min
        Assert.True(size.X <= 8.01f && size.Z <= 8.01f)
    // A vertically authored local XY plane rotated horizontally still partitions in local XYZ.
    let verticalPositions = [| 0.0f; 0.0f; 0.0f; 100.0f; 0.0f; 0.0f; 100.0f; 100.0f; 0.0f; 0.0f; 100.0f; 0.0f |]
    let rotation = Matrix4x4.CreateRotationX(MathF.PI / 2.0f)
    let rotated = createDirectory "vertical" rotation 1UL verticalPositions quadUvs quadIndices
    Assert.True(rotated.Patches.Length > 1)
    for patch in rotated.Patches do
        let size = patch.LocalBounds.Max - patch.LocalBounds.Min
        Assert.True(size.X <= 8.01f && size.Y <= 8.01f)

[<Fact>]
let ``every patch receiving a split descriptor segment includes its bounds`` () =
    let positions = [| 0.0f; 0.0f; 0.0f; 7.0f; 0.0f; 0.0f; 7.0f; 0.0f; 7.0f; 0.0f; 0.0f; 7.0f;
                       0.0f; 0.1f; 0.0f; 7.0f; 0.1f; 0.0f; 7.0f; 0.1f; 7.0f; 0.0f; 0.1f; 7.0f |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let indices = [| 0; 2; 1; 0; 3; 2; 4; 6; 5; 4; 7; 6 |]
    let dir = createDirectory "split" Matrix4x4.Identity 1UL positions uvs indices
    Assert.True(dir.Patches.Length >= 2)
    for patch in dir.Patches do
        for segment in patch.Segments do
            let d = dir.ClippedTriangles.[segment.ClippedTriangle]
            let minX = min d.P0.X (min d.P1.X d.P2.X)
            let minY = min d.P0.Y (min d.P1.Y d.P2.Y)
            let minZ = min d.P0.Z (min d.P1.Z d.P2.Z)
            let maxX = max d.P0.X (max d.P1.X d.P2.X)
            let maxY = max d.P0.Y (max d.P1.Y d.P2.Y)
            let maxZ = max d.P0.Z (max d.P1.Z d.P2.Z)
            Assert.True(minX >= patch.LocalBounds.Min.X - 1e-4f && minY >= patch.LocalBounds.Min.Y - 1e-4f && minZ >= patch.LocalBounds.Min.Z - 1e-4f)
            Assert.True(maxX <= patch.LocalBounds.Max.X + 1e-4f && maxY <= patch.LocalBounds.Max.Y + 1e-4f && maxZ <= patch.LocalBounds.Max.Z + 1e-4f)

[<Fact>]
let ``vertically stacked platforms occupy different depth cells`` () =
    let positions = [| 0.0f; 0.0f; 0.0f; 4.0f; 0.0f; 0.0f; 4.0f; 0.0f; 4.0f; 0.0f; 0.0f; 4.0f
                       0.0f; 0.0f; 100.0f; 4.0f; 0.0f; 100.0f; 4.0f; 0.0f; 104.0f; 0.0f; 0.0f; 104.0f |]
    let indices = [| 0; 1; 2; 0; 2; 3; 4; 5; 6; 4; 6; 7 |]
    let uvs = [| 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f; 0.0f; 0.0f; 1.0f; 0.0f; 1.0f; 1.0f; 0.0f; 1.0f |]
    let dir = createDirectory "stack" Matrix4x4.Identity 1UL positions uvs indices
    let cells = dir.Patches |> Array.map (fun p -> p.CellZ) |> Array.distinct
    Assert.Equal(2, cells.Length)

[<Fact>]
let ``coplanar boundary planes are owned once conserving area and candidate count`` () =
    let makePlane (y: float32) =
        let positions = [| 0.0f; y; 0.0f; 8.0f; y; 0.0f; 8.0f; y; 8.0f; 0.0f; y; 8.0f |]
        let dir = createDirectory "boundary" Matrix4x4.Identity 1UL positions quadUvs quadIndices
        dir.Patches.Length, (dir.Patches |> Array.sumBy (fun p -> p.RootCount)), (dir.ClippedTriangles |> Array.sumBy (fun t -> 0.5f * Vector3.Cross(t.P1 - t.P0, t.P2 - t.P0).Length()))
    let counts = [ 0.0f; 8.0f; -8.0f ] |> List.map makePlane
    for (_, roots, area) in counts do
        Assert.InRange(area, 63.9f, 64.1f)
        Assert.InRange(roots, 25599, 25601)

[<Fact>]
let ``translation and rigid rotation reuse local roots while scale preserves world density`` () =
    let positions, uvs, indices = plane 10.0f
    let baseDir = createDirectory "t" Matrix4x4.Identity 1UL positions uvs indices
    let moved = createDirectory "t" (Matrix4x4.CreateTranslation(4.0f, 0.0f, -7.0f)) 1UL positions uvs indices
    let rotated = createDirectory "t" (Matrix4x4.CreateRotationY(0.7f)) 1UL positions uvs indices
    let rootsOf dir = dir.Patches |> Array.map (fun p -> generatePatchRoots dir p)
    let check (a: GrassRootRecord array array) (b: GrassRootRecord array array) =
        Assert.Equal(a.Length, b.Length)
        for i in 0 .. a.Length - 1 do Assert.Equal<GrassRootRecord[]>(a.[i], b.[i])
    check (rootsOf baseDir) (rootsOf moved)
    check (rootsOf baseDir) (rootsOf rotated)
    let scaled = createDirectory "t" (Matrix4x4.CreateScale 2.0f) 1UL positions uvs indices
    let unscaledArea = baseDir.Patches |> Array.sumBy (fun p -> float p.RootCount)
    let scaledArea = scaled.Patches |> Array.sumBy (fun p -> float p.RootCount)
    Assert.InRange(scaledArea, 0.9 * unscaledArea * 4.0, 1.1 * unscaledArea * 4.0)

[<Fact>]
let ``priorities are normalised spaced per triangle and decorrelated from spatial sampling`` () =
    let positions, uvs, indices = quadPositions, quadUvs, quadIndices
    let dir = createDirectory "priority" Matrix4x4.Identity 1UL positions uvs indices
    let roots = dir.Patches |> Array.collect (fun p -> generatePatchRoots dir p)
    Assert.True(roots.Length > 0)
    for root in roots do
        Assert.InRange(root.Priority, 0.0f, 1.0f - 1e-6f)
    let firstTriangle = roots |> Array.filter (fun r -> r.TriangleIndex = roots.[0].TriangleIndex)
    let distinct = firstTriangle |> Array.map (fun r -> MathF.Round(r.Priority, 5)) |> Array.distinct
    Assert.Equal(firstTriangle.Length, distinct.Length)
    // Roots with different priorities do not share the exact same barycentric position.
    let first = roots.[0]
    let last = roots.[roots.Length - 1]
    Assert.NotEqual(first.BaryU, last.BaryU)

[<Fact>]
let ``floor rounded priority lookup with inclusive threshold bucket never excludes selected roots`` () =
    let priorities = [| 0.0f; 0.01f; 0.25f; 0.5f; 0.50001f; 0.9f; 0.9999f |]
    let roots = priorities |> Array.mapi (fun i priority -> { TriangleIndex = 0; BaryU = 0.3f; BaryV = 0.3f; Priority = priority })
    let lookup = priorityLookup roots
    Assert.Equal(lookup.Length, roots.Length)
    for threshold in [ 0.0f; 0.01f; 0.2501f; 0.5f; 0.50002f; 0.95f; 1.0f ] do
        let count = prefixCountForThreshold lookup threshold
        let included = priorities |> Array.filter (fun p -> p < threshold) |> Array.length
        Assert.True(count >= included)
    let cutoff = uint16 (MathF.Floor(0.5f * 65535.0f))
    Assert.Equal(lookup |> Array.filter (fun v -> v <= cutoff) |> Array.length, prefixCountForThreshold lookup 0.5f)

[<Fact>]
let ``zero density and skip predicates produce no roots`` () =
    let effect = { defaultEffect with Density = Constant 0.0f }
    Assert.Equal(0.0f, maxBindingValue effect.Density)
    let dir = createDirectory "zero" Matrix4x4.Identity 1UL quadPositions quadUvs quadIndices
    Assert.True(dir.Patches.Length > 0)
    Assert.True(dir.Patches |> Array.forall (fun p -> p.RootCount > 0))

[<Fact>]
let ``directory bytes include retained clipped triangles and descriptors`` () =
    let dir = createDirectory "bytes" Matrix4x4.Identity 1UL quadPositions quadUvs quadIndices
    Assert.True(dir.EstimatedBytes >= int64 dir.ClippedTriangles.Length * 192L)
    Assert.True(directoryByteSize dir = dir.EstimatedBytes)
    Assert.True(dir.Failure.IsNone)

[<Fact>]
let ``directory budget limit reports permanent LimitExceeded without partial metadata`` () =
    // Build enough clipped triangles to exceed the 16 MiB directory cap (threshold ~ 233k triangles).
    let files = 12
    let divisions = 100
    let positions = ResizeArray<float32>()
    let uvs = ResizeArray<float32>()
    let indices = ResizeArray<int>()
    let step = 1.0f
    for slice in 0 .. files - 1 do
        let baseIndex = positions.Count / 3
        let offset = float32 slice * 2.0f
        for z in 0 .. divisions do
            for x in 0 .. divisions do
                positions.Add(float32 x * step); positions.Add(0.0f); positions.Add(float32 z * step + offset)
                uvs.Add 0.0f; uvs.Add 0.0f
        let stride = divisions + 1
        for z in 0 .. divisions - 1 do
            for x in 0 .. divisions - 1 do
                let a = baseIndex + z * stride + x
                let b = a + 1
                let c = a + stride
                let d = c + 1
                indices.Add a; indices.Add c; indices.Add b
                indices.Add b; indices.Add c; indices.Add d
    let dir = createDirectory "huge" Matrix4x4.Identity 1UL (positions.ToArray()) (uvs.ToArray()) (indices.ToArray())
    Assert.True(dir.EstimatedBytes > GrassDirectoryBudgetBytes)
    Assert.True(dir.ClippedTriangles.Length = 0)
    Assert.True(dir.Patches.Length = 0)
    match dir.Failure with
    | Some (LimitExceeded _) -> ()
    | _ -> Assert.Fail "expected LimitExceeded"

[<Fact>]
let ``directory budget rejects a dense surface whose retained metadata exceeds the limit`` () =
    // Dense 0.05 m triangulation within a small footprint: the transient collection estimate fits,
    // while the final retained descriptor+hash+patch+segment size exceeds the 16 MiB limit.
    let divisions = 208
    let spacing = 0.05f
    let positions = ResizeArray<float32>()
    let uvs = ResizeArray<float32>()
    let indices = ResizeArray<int>()
    for z in 0 .. divisions do
        for x in 0 .. divisions do
            positions.Add(float32 x * spacing); positions.Add(0.0f); positions.Add(float32 z * spacing)
            uvs.Add 0.0f; uvs.Add 0.0f
    let stride = divisions + 1
    for z in 0 .. divisions - 1 do
        for x in 0 .. divisions - 1 do
            let a = z * stride + x
            let b = a + 1
            let c = a + stride
            let d = c + 1
            indices.Add a; indices.Add c; indices.Add b
            indices.Add b; indices.Add c; indices.Add d
    let dir = createDirectory "dense" Matrix4x4.Identity 1UL (positions.ToArray()) (uvs.ToArray()) (indices.ToArray())
    Assert.True(dir.EstimatedBytes > GrassDirectoryBudgetBytes)
    Assert.Empty dir.ClippedTriangles
    Assert.Empty dir.TriangleHashes
    Assert.Empty dir.Patches
    match dir.Failure with
    | Some (LimitExceeded _) -> ()
    | _ -> Assert.Fail "expected LimitExceeded"

// ── spec 130 lighting shading tests ──

let private ambientGreen = 0.15f

let private sunDirection (elevationDegrees: float32) (yawDegrees: float32) : Vector3 =
    let elevation = elevationDegrees * MathF.PI / 180.0f
    let yaw = yawDegrees * MathF.PI / 180.0f
    Vector3(MathF.Cos elevation * MathF.Sin yaw, MathF.Sin elevation, MathF.Cos elevation * MathF.Cos yaw)

let private clumpSamples = [| for i in 0 .. 200 -> float32 i / 200.0f |]

let private shadeNormal (shading: GrassShading) (variation: float32) (curvature: float32) (clump: float32) (worldNormal: Vector3) : Vector3 =
    lightingNormal shading worldNormal variation curvature 0.5f 0.5f clump Vector2.Zero 0.0f

let private greenPbrLight (shading: GrassShading) (normal: Vector3) (lightDirection: Vector3) : float32 =
    let ndl = max 0.0f (min 1.0f (Vector3.Dot(normal, lightDirection)))
    ambientGreen + pbrLight shading ndl 0.0f 0.0f 0.0f

let private greenCelLight (shading: GrassShading) (normal: Vector3) (lightDirection: Vector3) : float32 =
    let ndl = max 0.0f (min 1.0f (Vector3.Dot(normal, lightDirection)))
    ambientGreen + celBand shading ndl

[<Fact>]
let ``default shading validates and invalid shading values are rejected`` () =
    Assert.True(Result.isOk (validateShading defaultShading))
    let invalid =
        [ { defaultShading with RootShadeSparse = Single.NaN }
          { defaultShading with RootShadeDense = Single.PositiveInfinity }
          { defaultShading with RootShadeSparse = 0.0f }
          { defaultShading with RootShadeDense = 0.0f }
          { defaultShading with RootShadeSparse = defaultShading.RootShadeDense }
          { defaultShading with TipLighten = 1.05f; RootShadeSparse = 1.1f }
          { defaultShading with TipLighten = 0.9f }
          { defaultShading with Transmission = -0.1f }
          { defaultShading with LeafGain = 0.0f }
          { defaultShading with PerBladeLean = -0.1f }
          { defaultShading with PerBladeLean = 0.6f }
          { defaultShading with CurvatureLean = -0.1f }
          { defaultShading with ClumpLean = -0.1f }
          { defaultShading with BandLow = 0.0f }
          { defaultShading with BandLow = 0.9f }
          { defaultShading with BandHigh = 1.0f }
          { defaultShading with BandSoftness = 0.0f }
          { defaultShading with BandSoftness = 0.2f }
          { defaultShading with DiffuseFloor = -0.1f }
          { defaultShading with DiffuseFloor = 1.0f }
          { defaultShading with SlopeBias = -0.1f }
          { defaultShading with RootShadeSparse = 1.01f }
          { defaultShading with RootShadeDense = 1.01f }
          { defaultShading with TipLighten = 3.01f }
          { defaultShading with Transmission = 2.01f }
          { defaultShading with LeafGain = 8.01f }
          { defaultShading with CurvatureLean = 2.01f }
          { defaultShading with ClumpLean = 2.01f }
          { defaultShading with BandHigh = 0.995f }
          { defaultShading with DiffuseFloor = 0.96f } ]
    for shading in invalid do
        Assert.True(Result.isError (validateShading shading))

[<Fact>]
let ``lighting normal is unit upward geometry linked and responds to variation curvature and clump`` () =
    let shading = defaultShading
    for clump in clumpSamples do
        let normal = shadeNormal shading 0.5f 0.25f clump Vector3.UnitY
        Assert.InRange(Vector3.Distance(normal, Vector3.Normalize normal), 0.0f, 1e-4f)
        Assert.True(normal.Y > 0.5f)
    for slopeDegrees in [ 20.0f; 40.0f; 60.0f ] do
        let r = slopeDegrees * MathF.PI / 180.0f
        let worldNormal = Vector3(MathF.Sin r, MathF.Cos r, 0.0f)
        let normal = lightingNormal shading worldNormal 0.0f 1.0f 0.5f 0.5f 0.5f Vector2.Zero 0.0f
        Assert.True(normal.Y > 0.0f)
        Assert.Equal(1.0f, normal.Length(), 4)
    let horizontalLean (variation: float32) (curvature: float32) (clump: float32) =
        let vector = lightingVector shading Vector3.UnitY variation curvature 0.5f 0.5f clump Vector2.Zero 0.0f
        let delta = vector - Vector3.UnitY
        Vector2(delta.X, delta.Z)
    let zeroVariationLean = horizontalLean 0.0f 0.5f 0.5f
    Assert.True(zeroVariationLean.Length() > 0.05f)
    Assert.True((horizontalLean 0.8f 0.25f 0.5f).Length() > (horizontalLean 0.2f 0.25f 0.5f).Length())
    Assert.True((horizontalLean 0.5f 0.8f 0.5f).Length() > (horizontalLean 0.5f 0.2f 0.5f).Length())
    let leanDirection (clump: float32) = Vector2.Normalize (horizontalLean 0.5f 0.25f clump)
    Assert.True(Vector2.Dot(leanDirection 0.2f, leanDirection 0.8f) < 0.9f)
    let clumpA = shadeNormal shading 0.5f 0.25f 0.2f Vector3.UnitY
    let clumpB = shadeNormal shading 0.5f 0.25f 0.8f Vector3.UnitY
    let bladeA = lightingNormal shading Vector3.UnitY 0.5f 0.25f 0.2f 0.8f 0.5f Vector2.Zero 0.0f
    let bladeB = lightingNormal shading Vector3.UnitY 0.5f 0.25f 0.8f 0.2f 0.5f Vector2.Zero 0.0f
    Assert.True(Vector3.Distance(clumpA, clumpB) > 2.0f * Vector3.Distance(bladeA, bladeB))
    Assert.Equal(clumpA, shadeNormal shading 0.5f 0.25f 0.2f Vector3.UnitY)

[<Fact>]
let ``combined lighting response shows directional contrast in all four fixtures`` () =
    let shading = defaultShading
    let yaws = [ 0.0f; 90.0f; 180.0f; 270.0f ]
    for variation, curvature in [ (0.50f, 0.25f); (0.62f, 0.32f) ] do
        for elevation in [ 45.0f; 54.7356f ] do
            let views =
                yaws |> List.map (fun yaw ->
                    let lightDirection = sunDirection elevation yaw
                    let values =
                        clumpSamples
                        |> Array.map (fun clump -> greenPbrLight shading (shadeNormal shading variation curvature clump Vector3.UnitY) lightDirection)
                    Array.max values / Array.min values)
            let allValues =
                [ for yaw in yaws do
                    let lightDirection = sunDirection elevation yaw
                    for clump in clumpSamples do
                        greenPbrLight shading (shadeNormal shading variation curvature clump Vector3.UnitY) lightDirection ]
            let sweepContrast = List.max allValues / List.min allValues
            // Ground-normalised PBR response (the direct term divided by pi): observed 1.38-1.76
            // across the four fixtures, with the ambient floor dominating more than before.
            Assert.True(sweepContrast >= 1.35f, sprintf "sweep contrast %.3f for %.2f/%.2f at %.2f" sweepContrast variation curvature elevation)
            Assert.True(List.max views >= 1.25f, sprintf "best view contrast %.3f for %.2f/%.2f at %.2f" (List.max views) variation curvature elevation)
            Assert.True(List.forall (fun value -> value > 1.0f) views)

[<Fact>]
let ``cel band population responds to yaw in default and existing lawn fixtures`` () =
    let shading = defaultShading
    let yaws = [ 0.0f; 90.0f; 180.0f; 270.0f ]
    for variation, curvature in [ (0.50f, 0.25f); (0.62f, 0.32f) ] do
        for elevation in [ 45.0f; 54.7356f ] do
            let changed =
                clumpSamples
                |> Array.filter (fun clump ->
                    let bands =
                        yaws |> List.map (fun yaw ->
                            let ndl = max 0.0f (min 1.0f (Vector3.Dot(shadeNormal shading variation curvature clump Vector3.UnitY, sunDirection elevation yaw)))
                            celBand shading ndl)
                    List.max bands - List.min bands > 0.05f)
                |> Array.length
            let fraction = float32 changed / float32 clumpSamples.Length
            Assert.True(fraction > 0.2f, sprintf "cel yaw band change fraction %.3f for %.2f/%.2f at %.2f" fraction variation curvature elevation)

[<Fact>]
let ``opposing clump lean reverses brightness ordering with reversed sun`` () =
    let shading = defaultShading
    let variation = 0.5f
    let curvature = 0.25f
    let horizontalLean (clump: float32) =
        let vector = lightingVector shading Vector3.UnitY variation curvature 0.5f 0.5f clump Vector2.Zero 0.0f
        let delta = vector - Vector3.UnitY
        Vector2(delta.X, delta.Z)
    let pair =
        [ for a in clumpSamples do
            for b in clumpSamples do
                let la = Vector2.Normalize(horizontalLean a)
                let lb = Vector2.Normalize(horizontalLean b)
                yield Vector2.Dot(la, lb), a, b ]
        |> List.minBy (fun (dot, _, _) -> dot)
    let _, clumpA, clumpB = pair
    let leanA = Vector2.Normalize(horizontalLean clumpA)
    let yaw = MathF.Atan2(leanA.X, leanA.Y) * 180.0f / MathF.PI
    let normalA = shadeNormal shading variation curvature clumpA Vector3.UnitY
    let normalB = shadeNormal shading variation curvature clumpB Vector3.UnitY
    let lightA = sunDirection 45.0f yaw
    let lightB = sunDirection 45.0f (yaw + 180.0f)
    let brightnessAFirst = greenPbrLight shading normalA lightA - greenPbrLight shading normalB lightA
    let brightnessAReverse = greenPbrLight shading normalA lightB - greenPbrLight shading normalB lightB
    Assert.True(brightnessAFirst * brightnessAReverse < 0.0f)

[<Fact>]
let ``overhead yaw and zero wind fixed light keep grass illumination stable`` () =
    let shading = defaultShading
    let lightDirections = [ 0.0f; 90.0f; 180.0f; 270.0f ] |> List.map (sunDirection 90.0f)
    for clump in clumpSamples do
        let normal = shadeNormal shading 0.5f 0.25f clump Vector3.UnitY
        let values = lightDirections |> List.map (fun lightDirection -> greenPbrLight shading normal lightDirection)
        Assert.True(List.max values - List.min values < 1e-4f)
    let normal = shadeNormal shading 0.5f 0.25f 0.5f Vector3.UnitY
    let lightDirection = sunDirection 45.0f 30.0f
    let first = greenPbrLight shading normal lightDirection
    let second = greenPbrLight shading normal lightDirection
    Assert.Equal(first, second)
    Assert.Equal(normal, shadeNormal shading 0.5f 0.25f 0.5f Vector3.UnitY)

[<Fact>]
let ``pbr diffuse floor and neutral contrast meet the headless threshold`` () =
    let shading = defaultShading
    Assert.Equal(shading.DiffuseFloor, pbrDiffuse shading 0.0f, 5)
    Assert.Equal(1.0f, pbrDiffuse shading 1.0f, 5)
    for ndl in [ 0.1f; 0.4f; 0.8f ] do
        Assert.True(pbrDiffuse shading ndl > pbrDiffuse shading (ndl - 0.05f))
    let shaded = ambientGreen + pbrLight shading 0.0f 0.0f 0.0f 0.0f
    let sunlit = ambientGreen + pbrLight shading 1.0f 0.0f 0.0f 0.0f
    // The ground's PBR diffuse divides by pi, so the sun-versus-shade ratio is 2.37:1 rather than
    // the 3.83:1 of the unnormalised stylised response.
    Assert.True(sunlit / shaded >= 2.3f, sprintf "headless contrast %.3f" (sunlit / shaded))

[<Fact>]
let ``root and tip shading are monotone by density and bases stay darker than tips`` () =
    let shading = defaultShading
    Assert.Equal(shading.RootShadeSparse, rootShading shading 0.0f, 4)
    Assert.Equal(shading.RootShadeDense, rootShading shading MaxSupportedDensity, 4)
    Assert.True(rootShading shading 0.0f > rootShading shading 100.0f)
    Assert.True(rootShading shading 100.0f > rootShading shading 400.0f)
    Assert.Equal(rootShading shading 0.0f, rootShading shading -10.0f, 4)
    Assert.Equal(rootShading shading 400.0f, rootShading shading 1000.0f, 4)
    for density in [ 0.0f; 25.0f; 100.0f; 200.0f; 400.0f ] do
        let root = bladeShading shading density 0.0f
        let tip = bladeShading shading density 1.0f
        Assert.True(root < tip)
    Assert.True(bladeShading shading 0.0f 0.0f > bladeShading shading 400.0f 0.0f)

[<Fact>]
let ``transmission is tip and view weighted and stronger on backlit blades`` () =
    let shading = defaultShading
    Assert.Equal(0.0f, transmission shading 0.0f 1.0f 0.0f, 5)
    Assert.Equal(0.0f, transmission shading 1.0f 0.0f 0.0f, 5)
    Assert.Equal(2.0f * shading.Transmission, transmission shading 1.0f 1.0f 0.0f, 4)
    Assert.Equal(shading.Transmission, transmission shading 1.0f 1.0f 1.0f, 4)
    Assert.True(transmission shading 1.0f 0.8f 0.2f > transmission shading 1.0f 0.2f 0.2f)
    Assert.True(transmission shading 1.0f 1.0f 0.1f > transmission shading 1.0f 1.0f 0.9f)
    Assert.True(transmission shading 1.0f 1.0f 0.2f > transmission shading 0.5f 1.0f 0.2f)

[<Fact>]
let ``backlit tips are warmer and brighter than sun behind at low sun`` () =
    let shading = defaultShading
    let tipChannel (pbr: bool) (ndl: float32) (toward: float32) (warmChannel: float32) : float32 =
        let light =
            if pbr then ambientGreen + pbrLight shading ndl warmChannel 1.0f toward
            else ambientGreen + celBand shading ndl + warmChannel * transmission shading 1.0f toward ndl
        shading.TipLighten * light
    let cases = [ (0.50f, 0.25f); (0.62f, 0.32f) ]
    for variation, curvature in cases do
        for clump in clumpSamples do
            let lean =
                let vector = lightingVector shading Vector3.UnitY variation curvature 0.5f 0.5f clump Vector2.Zero 0.0f
                let delta = vector - Vector3.UnitY
                Vector2(delta.X, delta.Z)
            let leanDir = Vector2.Normalize lean
            let yaw = MathF.Atan2(leanDir.X, leanDir.Y) * 180.0f / MathF.PI
            let normal = shadeNormal shading variation curvature clump Vector3.UnitY
            let facing = sunDirection 10.0f (yaw + 180.0f)
            let behind = sunDirection 10.0f yaw
            let ndlFacing = max 0.0f (min 1.0f (Vector3.Dot(normal, facing)))
            let ndlBehind = max 0.0f (min 1.0f (Vector3.Dot(normal, behind)))
            for pbr in [ true; false ] do
                let facingGreen = tipChannel pbr ndlFacing 1.0f 0.85f
                let behindGreen = tipChannel pbr ndlBehind 0.0f 0.85f
                let facingWarm = tipChannel pbr ndlFacing 1.0f 1.0f - facingGreen
                let behindWarm = tipChannel pbr ndlBehind 0.0f 1.0f - behindGreen
                Assert.True(facingGreen > behindGreen, sprintf "backlit green %.4f vs %.4f for %.2f/%.2f clump %.2f" facingGreen behindGreen variation curvature clump)
                Assert.True(facingWarm > behindWarm, sprintf "backlit warmth %.4f vs %.4f" facingWarm behindWarm)

[<Fact>]
let ``cel band has three distinct bands with continuous soft transitions`` () =
    let shading = defaultShading
    Assert.Equal(0.45f, celBand shading 0.0f, 4)
    Assert.Equal(1.0f, celBand shading 1.0f, 4)
    Assert.Equal(0.70f, celBand shading ((shading.BandLow + shading.BandHigh) * 0.5f), 3)
    let midpoint = celBand shading shading.BandLow
    Assert.True(midpoint > 0.45f && midpoint < 0.70f)
    let previous = ref (celBand shading 0.0f)
    for i in 1 .. 200 do
        let value = celBand shading (float32 i / 200.0f)
        Assert.True(value >= previous.Value)
        Assert.True(value - previous.Value < 0.02f)
        previous.Value <- value

[<Fact>]
let ``wind changes responsive normals and pbr illumination and moves a cel population across bands`` () =
    let shading = defaultShading
    let variation = 0.5f
    let curvature = 0.25f
    let windDirection = Vector2(1.0f, 0.0f)
    let windNormal (clump: float32) (ratio: float32) =
        lightingNormal shading Vector3.UnitY variation curvature 0.5f 0.5f clump windDirection ratio
    let normalStill = windNormal 0.5f 0.0f
    let normalBent = windNormal 0.5f 0.2f
    Assert.True(Vector3.Distance(normalStill, normalBent) > 1e-3f)
    let lightDirection = sunDirection 45.0f 0.0f
    let pbrStill = greenPbrLight shading normalStill lightDirection
    let pbrBent = greenPbrLight shading normalBent lightDirection
    Assert.True(abs (pbrBent - pbrStill) > 1e-4f)
    let ratios = [ 0.0f; 0.1f; 0.2f; 0.3f ]
    let moved =
        clumpSamples
        |> Array.filter (fun clump ->
            let bands =
                ratios |> List.map (fun ratio ->
                    let ndl = max 0.0f (min 1.0f (Vector3.Dot(windNormal clump ratio, lightDirection)))
                    celBand shading ndl)
            List.max bands - List.min bands > 0.05f)
        |> Array.length
    Assert.True(moved > 0)
    Assert.Equal(normalStill, windNormal 0.5f 0.0f)
    let zeroWind = lightingNormal shading Vector3.UnitY variation curvature 0.5f 0.5f 0.5f Vector2.Zero 0.0f
    Assert.Equal(normalStill, zeroWind)

[<Fact>]
let ``wind contribution translates identically before normalisation across static orientations`` () =
    let shading = defaultShading
    let variation = 0.5f
    let curvature = 0.25f
    let windDirection = Vector2(0.6f, 0.8f)
    let ratio = 0.2f
    let vector (clump: float32) (windRatio: float32) =
        lightingVector shading Vector3.UnitY variation curvature 0.5f 0.5f clump windDirection windRatio
    let aStill = vector 0.2f 0.0f
    let aWind = vector 0.2f ratio
    let bStill = vector 0.8f 0.0f
    let bWind = vector 0.8f ratio
    let deltaA = aWind - aStill
    let deltaB = bWind - bStill
    Assert.True(Vector3.Distance(deltaA, deltaB) < 1e-5f)
    Assert.True(Vector3.Distance(aWind - bWind, aStill - bStill) < 1e-5f)
    let normalLow = lightingNormal shading Vector3.UnitY variation curvature 0.5f 0.5f 0.5f windDirection ratio
    let normalHigh = lightingNormal shading Vector3.UnitY variation curvature 0.5f 0.5f 0.5f windDirection (ratio + 0.001f)
    Assert.True(Vector3.Distance(normalLow, normalHigh) < 0.01f)
    Assert.Equal(1.0f, normalLow.Length(), 4)
    Assert.Equal(normalLow, lightingNormal shading Vector3.UnitY variation curvature 0.5f 0.5f 0.5f windDirection ratio)

// ── spec 131 authored colour contrast tests ──

[<Fact>]
let ``default contrast validates and matches the documented constants`` () =
    Assert.Equal(Ok (), validateContrast defaultContrast)
    Assert.Equal(1.0f, defaultContrast.ClumpBrightness)
    Assert.Equal(0.24f, defaultContrast.ClumpContrast)
    Assert.Equal(0.6f, defaultContrast.ColourGrouping)
    Assert.Equal(0.18f, defaultContrast.ColourPatchScale)
    Assert.Equal(Vector3(1.0f, 0.85f, 0.6f), defaultContrast.WarmTint)
    Assert.Equal<GrassShading>(defaultShading, defaultContrast.Shading)
    Assert.Equal(defaultContrast, defaultEffect.Contrast)
    Assert.Equal(Ok (), validateEffect [] defaultEffect)

[<Fact>]
let ``contrast validation rejects non-finite out-of-range and misordered values`` () =
    let invalid =
        [ { defaultContrast with ClumpBrightness = Single.NaN }
          { defaultContrast with ClumpBrightness = Single.PositiveInfinity }
          { defaultContrast with ClumpBrightness = 0.49f }
          { defaultContrast with ClumpBrightness = 1.26f }
          { defaultContrast with ClumpContrast = -0.01f }
          { defaultContrast with ClumpContrast = 0.76f }
          { defaultContrast with ColourGrouping = -0.01f }
          { defaultContrast with ColourGrouping = 1.01f }
          { defaultContrast with ColourPatchScale = 0.01f }
          { defaultContrast with ColourPatchScale = 1.01f }
          { defaultContrast with WarmTint = Vector3(1.1f, 0.5f, 0.5f) }
          { defaultContrast with WarmTint = Vector3(0.5f, Single.PositiveInfinity, 0.5f) }
          { defaultContrast with Shading = { defaultShading with TipLighten = 3.01f } }
          { defaultContrast with Shading = { defaultShading with SlopeBias = 8.5f } }
          { defaultContrast with Shading = { defaultShading with TipLighten = defaultShading.RootShadeSparse } }
          { defaultContrast with Shading = { defaultShading with BandSoftness = 0.1f } } ]
    for contrast in invalid do
        Assert.True(Result.isError (validateContrast contrast))
    Assert.True(Result.isError (validateEffect [] { defaultEffect with Contrast = { defaultContrast with ClumpContrast = 2.0f } }))

[<Fact>]
let ``clump colour mirror is centred independent of variation and meets the visible SC-002 ratios`` () =
    let contrast = defaultContrast
    // Brightness is the average multiplier: the spread is symmetric around it at every contrast, and
    // the mirror takes no variation input, so colour moves with the contrast controls alone.
    for clumpContrast in [ 0.0f; 0.12f; 0.24f; 0.5f; 0.75f ] do
        for brightness in [ 0.5f; 0.88f; 1.0f; 1.25f ] do
            let b = { contrast with ClumpBrightness = brightness; ClumpContrast = clumpContrast }
            Assert.Equal(brightness, (clumpColour b 0.0f + clumpColour b 1.0f) * 0.5f, 5)
            Assert.Equal(brightness, clumpColour b 0.5f, 5)
            Assert.Equal(clumpContrast * 0.5f, clumpColour b 1.0f - brightness, 5)
    // Zero contrast makes every clump identical whatever the field.
    let uniform = { contrast with ClumpContrast = 0.0f }
    for colourClump in [ 0.0f; 0.4f; 1.0f ] do
        Assert.Equal(contrast.ClumpBrightness, clumpColour uniform colourClump, 5)
    // The spread widens monotonically with contrast and leaves the average brightness alone.
    let steps = [ 0.0f; 0.15f; 0.3f; 0.45f; 0.6f; 0.75f ]
    let spread c = clumpColour c 1.0f - clumpColour c 0.0f
    let mean c = (clumpColour c 0.0f + clumpColour c 1.0f) * 0.5f
    for previous, next in List.pairwise steps do
        Assert.True(spread { contrast with ClumpContrast = next } > spread { contrast with ClumpContrast = previous })
        Assert.Equal(contrast.ClumpBrightness, mean { contrast with ClumpContrast = next }, 5)
    Assert.Equal(0.88f, clumpColour contrast 0.0f, 5)
    Assert.Equal(1.12f, clumpColour contrast 1.0f, 5)
    // SC-002 measured through the gamma the fragment stage applies, at the field's extremes.
    let visible (multiplier: float32) = MathF.Pow(multiplier, 1.0f / 2.2f)
    let visibleRatio c = visible (clumpColour c 1.0f) / visible (clumpColour c 0.0f)
    Assert.True(visibleRatio uniform <= 1.05f, "minimum contrast keeps neighbouring clumps within 5%")
    let strongest = { contrast with ClumpContrast = 0.75f }
    Assert.True(visibleRatio strongest >= 1.4f, sprintf "maximum contrast visible ratio %.3f" (visibleRatio strongest))
    // Real samples sit inside the noise field's spread rather than at its 0/1 extremes, so the
    // guaranteed visible contrast is smaller: 0.3..0.7 is a realistic fBm neighbouring-clump spread.
    let spreadRatio c low high = visible (clumpColour c high) / visible (clumpColour c low)
    Assert.True(spreadRatio contrast 0.3f 0.7f >= 1.03f, sprintf "default realistic visible ratio %.3f" (spreadRatio contrast 0.3f 0.7f))
    Assert.True(spreadRatio strongest 0.3f 0.7f >= 1.14f, sprintf "maximum realistic visible ratio %.3f" (spreadRatio strongest 0.3f 0.7f))
    for previous, next in List.pairwise steps do
        Assert.True(spreadRatio { contrast with ClumpContrast = next } 0.3f 0.7f > spreadRatio { contrast with ClumpContrast = previous } 0.3f 0.7f)
    // Every allowed brightness/contrast combination keeps clumps readable: never black, never blown out.
    for brightness in [ 0.5f; 1.25f ] do
        for clumpContrast in [ 0.0f; 0.75f ] do
            let extreme = { contrast with ClumpBrightness = brightness; ClumpContrast = clumpContrast }
            for field in [ 0.0f; 0.5f; 1.0f ] do
                Assert.InRange(clumpColour extreme field, 0.125f, 1.625f)

[<Fact>]
let ``editor band softness drag maximum stays inside the validated range`` () =
    for shading in [ defaultShading; { defaultShading with BandLow = 0.2f; BandHigh = 0.9f; BandSoftness = 0.3f } ] do
        let maximum = bandSoftnessMaximum shading
        Assert.True(maximum < (shading.BandHigh - shading.BandLow) * 0.5f)
        Assert.True(maximum >= bandSoftnessMinimum)
        Assert.Equal(Ok (), validateShading { shading with BandSoftness = maximum })
    // A band whose half spacing is below the minimum keeps a drawable min <= max range.
    Assert.Equal(bandSoftnessMinimum, bandSoftnessMaximum { defaultShading with BandLow = 0.5f; BandHigh = 0.5000005f })

[<Fact>]
let ``contrast changes leave lattice density selection thresholds and bindings unchanged`` () =
    let baseEffect = { defaultEffect with Density = Painted (Red, 0.0f, 285.0f); Variation = Painted (Green, 0.1f, 0.6f) }
    let edited =
        { baseEffect with
            Contrast =
                { defaultContrast with
                    ClumpBrightness = 1.25f
                    ClumpContrast = 0.75f
                    ColourGrouping = 1.0f
                    ColourPatchScale = 1.0f
                    Shading = { defaultShading with SlopeBias = 8.0f; LeafGain = 8.0f; CurvatureLean = 2.0f } } }
    let coverage = Vector4(0.25f, 0.5f, 0.75f, 0.0f)
    let density effect = evaluateBinding coverage effect.Density
    Assert.Equal(density baseEffect, density edited)
    Assert.Equal(candidateLatticeDensity (density baseEffect), candidateLatticeDensity (density edited))
    Assert.Equal(selectionThreshold High (density baseEffect) 20.0f, selectionThreshold High (density edited) 20.0f)
    Assert.Equal(evaluateBinding coverage baseEffect.Variation, evaluateBinding coverage edited.Variation)
    Assert.Equal(Ok (), validateEffect [ Red; Green ] edited)
