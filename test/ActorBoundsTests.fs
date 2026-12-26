module ActorBoundsTests

// Conservative actor bounds (spec 113): per-joint bind boxes from weights/morph margins, posed
// world bounds via current skinning matrices, outline expansion, uncertainty and zero allocations.
open System
open System.Numerics
open Xunit
open Iqm
open Actor
open ActorBounds
open TestSupport

let private joint name parent (translate : Vector3) : Iqm.Joint =
    { Name = name; Parent = parent; Translate = translate; Rotate = Quaternion.Identity; Scale = Vector3.One }

let private model
    (positions : float32 array)
    (joints : Iqm.Joint array)
    (blendIndices : byte array option)
    (blendWeights : byte array option) : Iqm.Model =
    { Meshes = [||]
      Positions = positions
      Normals = None
      Uvs = None
      BlendIndices = blendIndices
      BlendWeights = blendWeights
      Triangles = [||]
      Joints = joints
      Poses = [||]
      Anims = [||]
      FrameChannels = [||]
      NumFrameChannels = 0
      PoseChannelOffsets = [||] }

/// Two vertices, one rigidly on each joint: v0 at origin joined to joint 0, v1 at +X joined to joint 1.
let private twoJointModel () : Iqm.Model =
    model
        [| 0.0f; 0.0f; 0.0f; 1.0f; 0.0f; 0.0f |]
        [| joint "root" -1 Vector3.Zero; joint "child" 0 (Vector3(1.0f, 0.0f, 0.0f)) |]
        (Some [| 0uy; 0uy; 0uy; 0uy; 1uy; 0uy; 0uy; 0uy |])
        (Some [| 255uy; 0uy; 0uy; 0uy; 255uy; 0uy; 0uy; 0uy |])

let private poseWith (m : Iqm.Model) (matrices : Matrix4x4 array) : PoseFrame =
    let pose = Actor.createPoseFrame m
    for j in 0 .. matrices.Length - 1 do
        pose.Skinning.[j] <- matrices.[j]
    pose

let private getBounds (pre : Precomputed) (pose : PoseFrame) (posedModel : Matrix4x4) (outline : float32) : Gltf.Bounds =
    match ActorBounds.worldBounds pre pose posedModel outline with
    | ValueSome b -> b
    | ValueNone -> failwith "expected a certain actor bound"

[<Fact>]
let ``precompute builds per-joint bind boxes and posed bounds union them`` () =
    let m = twoJointModel ()
    let pre = ActorBounds.precompute m None
    Assert.True(pre.Certain)
    Assert.Equal(2, pre.JointBounds.Length)
    let pose = poseWith m [| Matrix4x4.Identity; Matrix4x4.CreateTranslation(1.0f, 2.0f, 3.0f) |]
    let b = getBounds pre pose Matrix4x4.Identity 0.0f
    assertVec3 1e-4f Vector3.Zero b.Min
    assertVec3 1e-4f (Vector3(2.0f, 2.0f, 3.0f)) b.Max

[<Fact>]
let ``posed bound follows a rotated limb and differs from the rest bound`` () =
    let m = twoJointModel ()
    let pre = ActorBounds.precompute m None
    let rest = poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]
    let restBounds = getBounds pre rest Matrix4x4.Identity 0.0f
    assertVec3 1e-4f (Vector3(1.0f, 0.0f, 0.0f)) restBounds.Max
    let rotated = poseWith m [| Matrix4x4.Identity; Matrix4x4.CreateRotationZ(MathF.PI / 2.0f) |]
    let posedBounds = getBounds pre rotated Matrix4x4.Identity 0.0f
    // v1 (1,0,0) rotated 90 degrees around Z is (0,1,0).
    assertVec3 1e-4f (Vector3(0.0f, 1.0f, 0.0f)) posedBounds.Max
    Assert.False(restBounds.Max = posedBounds.Max)
    // A non-uniform posed model (scale 2,2,2 then translate x=1) is conservative.
    let scaled = getBounds pre (poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]) (Matrix4x4.CreateScale(2.0f) * Matrix4x4.CreateTranslation(1.0f, 0.0f, 0.0f)) 0.0f
    assertVec3 1e-4f (Vector3(1.0f, 0.0f, 0.0f)) scaled.Min
    assertVec3 1e-4f (Vector3(3.0f, 0.0f, 0.0f)) scaled.Max

[<Fact>]
let ``morph margins expand the bind boxes conservatively per vertex`` () =
    let m = twoJointModel ()
    let margins = [| Vector3(1.0f, 0.0f, 0.0f); Vector3(0.0f, 2.0f, 0.0f) |]
    let pre = ActorBounds.precompute m (Some margins)
    Assert.True(pre.Certain)
    let pose = poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]
    let b = getBounds pre pose Matrix4x4.Identity 0.0f
    assertVec3 1e-4f (Vector3(-1.0f, -2.0f, 0.0f)) b.Min
    assertVec3 1e-4f (Vector3(1.0f, 2.0f, 0.0f)) b.Max

[<Fact>]
let ``outline expansion covers every world direction`` () =
    let m = twoJointModel ()
    let pre = ActorBounds.precompute m None
    let pose = poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]
    let width = 0.25f
    let b = getBounds pre pose Matrix4x4.Identity width
    assertVec3 1e-4f (Vector3(-width, -width, -width)) b.Min
    assertVec3 1e-4f (Vector3(1.0f + width, width, width)) b.Max

[<Fact>]
let ``invalid weights and empty or out-of-range models are uncertain never culled`` () =
    let frustum = ValueSome (Camera.frustum (Camera.viewProjection (Camera.create Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f)))))
    let checkUncertain (m : Iqm.Model) =
        let pre = ActorBounds.precompute m None
        Assert.False(pre.Certain)
        let pose = Actor.createPoseFrame m
        Assert.Equal(ValueNone, ActorBounds.worldBounds pre pose Matrix4x4.Identity 0.0f)
        Assert.Equal(Culling.RetainUncertain, Culling.decideActor frustum pre pose Matrix4x4.Identity 0.0f)
    // Missing blend arrays.
    checkUncertain (model [| 0.0f; 0.0f; 0.0f |] [| joint "j" -1 Vector3.Zero |] None None)
    // All-zero weights.
    checkUncertain (model [| 0.0f; 0.0f; 0.0f |] [| joint "j" -1 Vector3.Zero |] (Some [| 0uy; 0uy; 0uy; 0uy |]) (Some [| 0uy; 0uy; 0uy; 0uy |]))
    // Non-normalised weights.
    checkUncertain (model [| 0.0f; 0.0f; 0.0f |] [| joint "j" -1 Vector3.Zero |] (Some [| 0uy; 0uy; 0uy; 0uy |]) (Some [| 128uy; 0uy; 0uy; 0uy |]))
    // Joint index out of range.
    checkUncertain (model [| 0.0f; 0.0f; 0.0f |] [| joint "j" -1 Vector3.Zero |] (Some [| 5uy; 0uy; 0uy; 0uy |]) (Some [| 255uy; 0uy; 0uy; 0uy |]))
    // Empty model.
    checkUncertain (model [||] [| joint "j" -1 Vector3.Zero |] (Some [||]) (Some [||]))

[<Fact>]
let ``a non-finite pose yields no bound`` () =
    let m = twoJointModel ()
    let pre = ActorBounds.precompute m None
    let pose = poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]
    pose.Skinning.[0].M11 <- Single.NaN
    Assert.Equal(ValueNone, ActorBounds.worldBounds pre pose Matrix4x4.Identity 0.0f)
    Assert.Equal(Culling.RetainUncertain, Culling.decideActor (ValueSome (Camera.frustum (Camera.viewProjection (Camera.create Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f)))))) pre pose Matrix4x4.Identity 0.0f)

[<Fact>]
let ``frustum actor decisions and bounds allocate nothing across changing cameras and poses`` () =
    let m = twoJointModel ()
    let pre = ActorBounds.precompute m None
    let poseA = poseWith m [| Matrix4x4.Identity; Matrix4x4.Identity |]
    let poseB = poseWith m [| Matrix4x4.Identity; Matrix4x4.CreateRotationZ(0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.2f, 0.0f) |]
    let camA = Camera.create Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let camB = Camera.create (Vector3(1.0f, 0.0f, 2.0f)) (Vector3(1.0f, 0.0f, 0.0f))
    let mutable sink = Culling.Retain
    let mutable boundsSink = ValueNone
    TestSupport.assertAllocatesNothing 100 1000 (fun () ->
        let mutable i = 0
        while i < 2 do
            let cam = if i = 0 then camA else camB
            let pose = if i = 0 then poseA else poseB
            let f = Camera.frustum (Camera.viewProjection cam)
            sink <- Culling.decideActor (ValueSome f) pre pose Matrix4x4.Identity ActorRender.outlineWidth
            boundsSink <- ActorBounds.worldBounds pre pose Matrix4x4.Identity ActorRender.outlineWidth
            i <- i + 1)
    Assert.Equal(Culling.Retain, sink)
    Assert.True(boundsSink.IsSome)
