module PartMotionTests

// Pure part-motion validation and pose math (spec 122): definitions, target poses, interpolation,
// runtime effective transform, unresolved names, and the allocation-free idle advance path.

open Xunit
open System
open System.Diagnostics
open System.Numerics
open Entity
open TestSupport

let private closed =
    { Position = Vector3(1.0f, 2.0f, 3.0f)
      Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.25f)
      Scale = Vector3(2.0f, 3.0f, 4.0f) }

let private nearVec (expected: Vector3) (actual: Vector3) =
    Assert.True(Vector3.Distance(expected, actual) < 1e-4f, sprintf "expected %A, got %A" expected actual)

[<Fact>]
let ``validate accepts valid slide and swing definitions and rejects invalid ones`` () =
    Assert.Equal(Ok (), PartMotion.validate PartMotion.defaultSlide)
    Assert.Equal(Ok (), PartMotion.validate PartMotion.defaultSwing)
    Assert.Equal(Ok (), PartMotion.validate (Slide (Vector3(0.92f, 0.0f, 0.0f))))
    Assert.Equal(Ok (), PartMotion.validate (Swing(Vector3.UnitY, 179.0f)))
    Assert.Equal(Ok (), PartMotion.validate (Swing(Vector3.UnitY, -179.0f)))

    let invalid =
        [ Slide Vector3.Zero
          Slide (Vector3(Single.NaN, 0.0f, 0.0f))
          Slide (Vector3(Single.PositiveInfinity, 0.0f, 0.0f))
          Swing(Vector3.Zero, 90.0f)
          Swing(Vector3(Single.NaN, 1.0f, 0.0f), 90.0f)
          Swing(Vector3.UnitY, 0.0f)
          Swing(Vector3.UnitY, 180.0f)
          Swing(Vector3.UnitY, -180.0f)
          Swing(Vector3.UnitY, Single.NaN)
          Swing(Vector3.UnitY, Single.PositiveInfinity) ]
    for definition in invalid do
        match PartMotion.validate definition with
        | Error _ -> ()
        | Ok () -> Assert.Fail(sprintf "expected %A to be rejected" definition)

[<Fact>]
let ``defaults are a unit X slide and a positive Y ninety degree swing`` () =
    match PartMotion.defaultSlide with
    | Slide offset -> nearVec Vector3.UnitX offset
    | _ -> Assert.Fail "defaultSlide must be a slide"
    match PartMotion.defaultSwing with
    | Swing (axis, degrees) ->
        nearVec Vector3.UnitY axis
        Assert.Equal(90.0f, degrees)
    | _ -> Assert.Fail "defaultSwing must be a swing"

[<Fact>]
let ``clamp01 confines values and leaves values inside unchanged`` () =
    Assert.Equal(0.0, PartMotion.clamp01 -2.0)
    Assert.Equal(0.0, PartMotion.clamp01 0.0)
    Assert.Equal(0.5, PartMotion.clamp01 0.5)
    Assert.Equal(1.0, PartMotion.clamp01 1.0)
    Assert.Equal(1.0, PartMotion.clamp01 4.0)

[<Fact>]
let ``slide target is exact at openness zero and one and leaves rotation and scale untouched`` () =
    let definition = Slide (Vector3(4.0f, -2.0f, 0.5f))
    let at0 = PartMotion.targetPose closed definition 0.0
    Assert.True(PartMotion.sameTransform closed at0)
    let atHalf = PartMotion.targetPose closed definition 0.5
    nearVec (closed.Position + Vector3(2.0f, -1.0f, 0.25f)) atHalf.Position
    Assert.Equal(closed.Rotation, atHalf.Rotation)
    Assert.Equal(closed.Scale, atHalf.Scale)
    let at1 = PartMotion.targetPose closed definition 1.0
    nearVec (closed.Position + Vector3(4.0f, -2.0f, 0.5f)) at1.Position
    Assert.Equal(closed.Rotation, at1.Rotation)
    Assert.Equal(closed.Scale, at1.Scale)

[<Fact>]
let ``swing target is exact at openness zero and one and leaves position and scale untouched`` () =
    let definition = Swing(Vector3.UnitY, 90.0f)
    let at0 = PartMotion.targetPose closed definition 0.0
    Assert.True(PartMotion.sameTransform closed at0)
    let atHalf = PartMotion.targetPose closed definition 0.5
    nearVec closed.Position atHalf.Position
    Assert.Equal(closed.Scale, atHalf.Scale)
    let expectedHalf = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4.0f) * closed.Rotation
    Assert.True(abs (Quaternion.Dot(expectedHalf, atHalf.Rotation)) > 0.9999f)
    let at1 = PartMotion.targetPose closed definition 1.0
    nearVec closed.Position at1.Position
    Assert.Equal(closed.Scale, at1.Scale)
    let expectedFull = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f) * closed.Rotation
    Assert.True(abs (Quaternion.Dot(expectedFull, at1.Rotation)) > 0.9999f)

[<Fact>]
let ``interpolate is exact at both endpoints and blends in between`` () =
    let target = PartMotion.targetPose closed (Slide (Vector3(4.0f, 0.0f, 0.0f))) 1.0
    Assert.True(PartMotion.sameTransform closed (PartMotion.interpolate closed target 0.0f))
    Assert.True(PartMotion.sameTransform target (PartMotion.interpolate closed target 1.0f))
    let mid = PartMotion.interpolate closed target 0.5f
    nearVec (Vector3(3.0f, 2.0f, 3.0f)) mid.Position

[<Fact>]
let ``sameTransform compares the complete transform exactly`` () =
    Assert.True(PartMotion.sameTransform closed closed)
    let moved = { closed with Position = closed.Position + Vector3(0.001f, 0.0f, 0.0f) }
    Assert.False(PartMotion.sameTransform closed moved)
    let rotated = { closed with Rotation = Quaternion.Identity }
    Assert.False(PartMotion.sameTransform closed rotated)
    let scaled = { closed with Scale = closed.Scale * 2.0f }
    Assert.False(PartMotion.sameTransform closed scaled)

[<Fact>]
let ``unresolved reports stored names with no matching live part`` () =
    let motions : Map<string, PartMotionDefinition> =
        Map.ofList [ "wall", PartMotion.defaultSlide; "ghost", PartMotion.defaultSwing ]
    Assert.Equal<string[]>([| "ghost" |], PartMotion.unresolved motions [ "wall"; "other" ])
    Assert.Empty(PartMotion.unresolved Map.empty [ "wall" ])
    Assert.Equal<string[]>([| "ghost"; "wall" |], PartMotion.unresolved motions [])

[<Fact>]
let ``effectiveTransform prefers a runtime pose and otherwise uses the authored closed pose`` () =
    let prop = TestSupport.part "wall"
    Assert.True(PartMotion.sameTransform prop.State.Base.Transform (Entity.effectiveTransform prop))
    let pose = { prop.State.Base.Transform with Position = Vector3(9.0f, 8.0f, 7.0f) }
    let moving = { prop with Runtime = { HasPose = true; Pose = pose } }
    Assert.True(PartMotion.sameTransform pose (Entity.effectiveTransform moving))

// ── Performance: active motions scale with the active set, not the environment ──

let private activeMotionState (parts: int) (active: int) : Zone.Zone * Physics.World =
    let asset = residentAsset "many" [| triangleSubmesh () |] (Array.init parts (fun i -> environmentPart (sprintf "p%d" i) 0 1))
    let shared = headlessSharedWith (managerWith [] [] [ "many", asset ])
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    let definitions = Map.ofList [ for i in 0 .. active - 1 -> sprintf "p%d" i, PartMotion.defaultSlide ]
    let layer = installMotionLayer shared &state "many" "many" definitions
    ignore layer
    for i in 0 .. active - 1 do
        let name = sprintf "p%d" i
        let target = Zone.tryResolvePartMotion zone "many" name
        match target with
        | Error message -> failwith message
        | Ok target ->
            let openPose = PartMotion.targetPose target.ClosedPose target.Definition 1.0
            do Zone.beginPartMotion zone state.Physics target.Ref target.EffectivePose openPose 0.0 1e9 (uint64 (i + 1))
    zone, state.Physics

let private perMotionTickTime (parts: int) (active: int) (iterations: int) : float =
    let sample () =
        let zone, world = activeMotionState parts active
        for i in 1 .. 100 do Zone.advancePartMotions zone world (float i * 0.00001)
        let watch = Stopwatch.StartNew()
        let mutable now = 0.01
        for _ in 1 .. iterations do
            now <- now + 0.00001
            Zone.advancePartMotions zone world now
        watch.Stop()
        watch.Elapsed.TotalMilliseconds / float (max 1 active)
    List.min [ sample (); sample (); sample () ]

[<Fact>]
let ``advancing motions scales with active motions rather than zone parts`` () =
    // 32x more parts must not multiply per-motion cost: an advance walks the compact active
    // array, not the layer's part map.
    let smallZone = perMotionTickTime 16 8 10000
    let largeZone = perMotionTickTime 512 8 10000
    Assert.True(
        largeZone <= smallZone * 6.0 + 0.001,
        sprintf "motion advance cost grew with zone parts: %.4f ms/motion for 16 parts vs %.4f ms/motion for 512 parts" smallZone largeZone)

    // 16x more active motions costs linearly per motion, not quadratically.
    let fewActive = perMotionTickTime 64 4 20000
    let manyActive = perMotionTickTime 64 64 1250
    Assert.True(
        manyActive <= fewActive * 4.0 + 0.001,
        sprintf "per-motion advance cost grew with the active set: %.4f ms/motion for 4 active vs %.4f ms/motion for 64 active" fewActive manyActive)

[<Fact>]
let ``an idle motion advance touches nothing and leaves no active work`` () =
    let zone, world = activeMotionState 64 0
    zone.Batch.Dirty <- false
    do Zone.advancePartMotions zone world 0.5
    Assert.False zone.Batch.Dirty
    Assert.Equal(0, zone.ActiveMotionCount)
