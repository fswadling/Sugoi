module CullingTests

// Culling decisions (spec 113): a disabled frustum retains everything; a valid box outside a
// plane is culled; invalid/uncertain boxes are retained and reported.
open System.Numerics
open Xunit
open Culling

let private cubeFrustum () : Camera.Frustum =
    let plane nx ny nz offset : Camera.Plane = { Normal = Vector3(nx, ny, nz); Offset = offset }
    { Left = plane 1.0f 0.0f 0.0f 1.0f
      Right = plane -1.0f 0.0f 0.0f 1.0f
      Bottom = plane 0.0f 1.0f 0.0f 1.0f
      Top = plane 0.0f -1.0f 0.0f 1.0f
      Near = plane 0.0f 0.0f 1.0f 1.0f
      Far = plane 0.0f 0.0f -1.0f 1.0f }

let private box minV maxV : Gltf.Bounds = { Min = minV; Max = maxV }

[<Fact>]
let ``ValueNone retains every box without uncertainty`` () =
    Assert.Equal(Retain, decideBox ValueNone (box (Vector3(-100.0f)) (Vector3(-99.0f))))
    Assert.Equal(Retain, decideBox ValueNone (box (Vector3.Zero) (Vector3.One)))

[<Fact>]
let ``decideBox retains inside and touching boxes and culls clear outsiders`` () =
    let f = ValueSome (cubeFrustum ())
    Assert.Equal(Retain, decideBox f (box (Vector3(-0.5f)) (Vector3(0.5f))))
    Assert.Equal(Retain, decideBox f (box (Vector3(1.0f, -0.5f, -0.5f)) (Vector3(2.0f, 0.5f, 0.5f))))
    Assert.Equal(Cull, decideBox f (box (Vector3(2.0f)) (Vector3(3.0f))))

[<Fact>]
let ``decideBox retains invalid and non-finite boxes as uncertain`` () =
    let f = ValueSome (cubeFrustum ())
    Assert.Equal(RetainUncertain, decideBox f (box (Vector3(2.0f)) (Vector3(1.0f))))
    Assert.Equal(RetainUncertain, decideBox f (box (Vector3(System.Single.NaN)) (Vector3.One)))
    Assert.Equal(RetainUncertain, decideBox f (box (Vector3.Zero) (Vector3(System.Single.PositiveInfinity))))

// ── actor decisions (spec 113) ──

let private joint () : Iqm.Joint =
    { Name = "j"; Parent = -1; Translate = Vector3.Zero; Rotate = Quaternion.Identity; Scale = Vector3.One }

let private oneJointModel () : Iqm.Model =
    { Meshes = [||]
      Positions = [| 0.0f; 0.0f; 0.0f |]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [| joint () |]
      Poses = [||]
      Anims = [||]
      FrameChannels = [||]
      NumFrameChannels = 0
      PoseChannelOffsets = [||] }

let private precomputed (bounds : Gltf.Bounds) (certain : bool) : ActorBounds.Precomputed =
    { JointBounds = [| bounds |]; Certain = certain }

let private identityPose (m : Iqm.Model) : Actor.PoseFrame =
    let pose = Actor.createPoseFrame m
    if pose.Skinning.Length > 0 then pose.Skinning.[0] <- Matrix4x4.Identity
    pose

[<Fact>]
let ``decideActor retains when culling is off and classifies boxes inside and outside`` () =
    let m = oneJointModel ()
    let pose = identityPose m
    let inside = precomputed (box (Vector3(-0.5f)) (Vector3(0.5f))) true
    let outside = precomputed (box (Vector3(2.0f)) (Vector3(3.0f))) true
    Assert.Equal(Retain, decideActor ValueNone inside pose Matrix4x4.Identity 0.0f)
    let f = ValueSome (cubeFrustum ())
    Assert.Equal(Retain, decideActor f inside pose Matrix4x4.Identity 0.0f)
    Assert.Equal(Cull, decideActor f outside pose Matrix4x4.Identity 0.0f)

[<Fact>]
let ``decideActor keeps uncertain bounds and never culls them`` () =
    let m = oneJointModel ()
    let pose = identityPose m
    let f = ValueSome (cubeFrustum ())
    let uncertain = precomputed (box (Vector3(2.0f)) (Vector3(3.0f))) false
    Assert.Equal(RetainUncertain, decideActor f uncertain pose Matrix4x4.Identity 0.0f)
    let nanBox = precomputed (box (Vector3(2.0f)) (Vector3(3.0f))) true
    pose.Skinning.[0].M11 <- System.Single.NaN
    Assert.Equal(RetainUncertain, decideActor f nanBox pose Matrix4x4.Identity 0.0f)
