module ActorTests

open System
open System.Numerics
open Xunit
open Iqm
open Actor
open SlotMap
open TestSupport

// Build a minimal model record without going through the binary parser.
let private model (positions: float32 array) (normals: float32 array option) (joints: Joint array) (poses: Pose array) (anims: Anim array) : Iqm.Model =
    { Meshes = [||]
      Positions = positions
      Normals = normals
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = joints
      Poses = poses
      Anims = anims
      FrameChannels = [||]
      NumFrameChannels = 0
      PoseChannelOffsets = Array.zeroCreate poses.Length }

let private rootJoint =
    { Name = "root"
      Parent = -1
      Translate = Vector3.Zero
      Rotate = Quaternion.Identity
      Scale = Vector3.One }

// A one-joint model with a single animated channel (translate.x): frame 0 = 1,
// frame 1 = 3, so sampling blends 1 -> 3 across the two frames.
let private translationModel () : Iqm.Model =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3.Zero
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let channelScale = Array.zeroCreate 10
    channelScale.[0] <- 1.0f
    let poseData =
        { Parent = -1
          ChannelMask = 1
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = channelScale }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 2; FrameRate = 24.0f; Loop = true }
    { Meshes = [||]
      Positions = [| 0.0f; 0.0f; 0.0f |]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [| joint |]
      Poses = [| poseData |]
      Anims = [| anim |]
      FrameChannels = [| 1us; 3us |]
      NumFrameChannels = 1
      PoseChannelOffsets = [| 0 |] }

[<Fact>]
let ``createModel computes the inverse bind for a root joint`` () =
    let m = model [| 0.0f; 0.0f; 0.0f |] None [| rootJoint |] [||] [||]
    let am = Actor.createModel m
    Assert.Equal(1, am.InverseBind.Length)
    Assert.Equal(Matrix4x4.Identity, am.InverseBind.[0])

[<Fact>]
let ``samplePose with no channels yields the bind-pose local`` () =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3(1.0f, 2.0f, 3.0f)
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let poseData =
        { Parent = -1
          ChannelMask = 0
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = Array.zeroCreate 10 }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let m = model [| 0.0f; 0.0f; 0.0f |] None [| joint |] [| poseData |] [| anim |]
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    Actor.samplePose am 0 0.0f true pose
    Assert.Equal(1.0f, pose.Local.[0].M41)
    Assert.Equal(2.0f, pose.Local.[0].M42)
    Assert.Equal(3.0f, pose.Local.[0].M43)

[<Fact>]
let ``samplePose writes the skinning matrix as inverseBind * world`` () =
    // Root with a pure +2 X translation: world = T(+2), inverseBind = T(-2),
    // so skinning = T(-2) * T(+2) = identity.
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3(2.0f, 0.0f, 0.0f)
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let poseData =
        { Parent = -1
          ChannelMask = 0
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = Array.zeroCreate 10 }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let m = model [| 0.0f; 0.0f; 0.0f |] None [| joint |] [| poseData |] [| anim |]
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    Actor.samplePose am 0 0.0f true pose
    Assert.Equal(1.0f, pose.Skinning.[0].M11)
    Assert.Equal(0.0f, pose.Skinning.[0].M41)

[<Fact>]
let ``advance loops a looping animation`` () =
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 10; FrameRate = 10.0f; Loop = true }
    let m = model [| 0.0f; 0.0f; 0.0f |] None [||] [||] [| anim |]
    let am = Actor.createModel m
    let slot = { AnimIndex = 0; Frame = 9.5f; PlaybackFps = 10.0f; Weight = 1.0f; Loop = true; Enabled = true }
    let advanced = Actor.advance am slot 0.1f
    Assert.Equal(0.5f, advanced.Frame)

// ── Refactor guards: sampled output and allocation ──

[<Fact>]
let ``samplePose blends an active channel across frames`` () =
    let m = translationModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m

    do Actor.samplePose am 0 0.0f true pose
    Assert.Equal(1.0f, pose.Local.[0].M41)
    do Actor.samplePose am 0 0.5f true pose
    Assert.Equal(2.0f, pose.Local.[0].M41)
    do Actor.samplePose am 0 1.0f true pose
    Assert.Equal(3.0f, pose.Local.[0].M41)

    // Root with an identity bind pose: skinning equals the world matrix.
    Assert.Equal(pose.World.[0].M41, pose.Skinning.[0].M41)

[<Fact>]
let ``samplePose holds the last frame for a non-looping clip`` () =
    let m = translationModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    do Actor.samplePose am 0 1.0f false pose
    Assert.Equal(3.0f, pose.Local.[0].M41)

[<Fact>]
let ``samplePose composes the local transform as scale * rotation * translation`` () =
    let t = Vector3(1.0f, 2.0f, 3.0f)
    let r = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f)
    let s = Vector3(2.0f, 0.5f, 4.0f)
    let joint = { Name = "root"; Parent = -1; Translate = t; Rotate = r; Scale = s }
    let poseData =
        { Parent = -1
          ChannelMask = 0
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = Array.zeroCreate 10 }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let m = model [| 0.0f; 0.0f; 0.0f |] None [| joint |] [| poseData |] [| anim |]
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    do Actor.samplePose am 0 0.0f true pose

    // Row-vector S * R * T; the refactor writes T's row directly and must match.
    let expected =
        Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t)
    Assert.Equal(expected, pose.Local.[0])

[<Fact>]
let ``samplePose is a no-op with no frames and with no joints`` () =
    let poseData =
        { Parent = -1
          ChannelMask = 0
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = Array.zeroCreate 10 }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 0; FrameRate = 24.0f; Loop = true }

    // Zero frames: the sampler returns before writing anything.
    let noFrames = model [| 0.0f; 0.0f; 0.0f |] None [| rootJoint |] [| poseData |] [| anim |]
    let am = Actor.createModel noFrames
    let pose = Actor.createPoseFrame noFrames
    let before = pose.Local.[0]
    do Actor.samplePose am 0 0.0f true pose
    Assert.Equal(before, pose.Local.[0])

    // Zero joints: nothing to iterate.
    let noJoints = model [| 0.0f; 0.0f; 0.0f |] None [||] [||] [| anim |]
    let am2 = Actor.createModel noJoints
    let pose2 = Actor.createPoseFrame noJoints
    do Actor.samplePose am2 0 0.0f true pose2
    Assert.Equal(0, pose2.Local.Length)

[<Fact>]
let ``samplePose allocates nothing per frame`` () =
    let m = translationModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m

    let mutable frame = 0
    TestSupport.assertAllocatesNothing 100 1000 (fun () ->
        Actor.samplePose am 0 (float32 frame * 0.01f) true pose
        frame <- frame + 1)

// ── Multi-slot blending (spec 036) ──

// Two translation clips on one joint, sharing a frame channel: clip "a" blends 1 -> 3
// across frames 0..1, clip "b" blends 5 -> 7 across frames 2..3.
let private twoClipModel () : Iqm.Model =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3.Zero
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let channelScale = Array.zeroCreate 10
    channelScale.[0] <- 1.0f
    let poseData =
        { Parent = -1
          ChannelMask = 1
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = channelScale }
    let a = { Name = "a"; FirstFrame = 0; NumFrames = 2; FrameRate = 24.0f; Loop = true }
    let b = { Name = "b"; FirstFrame = 2; NumFrames = 2; FrameRate = 24.0f; Loop = true }
    { Meshes = [||]
      Positions = [| 0.0f; 0.0f; 0.0f |]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [| joint |]
      Poses = [| poseData |]
      Anims = [| a; b |]
      FrameChannels = [| 1us; 3us; 5us; 7us |]
      NumFrameChannels = 1
      PoseChannelOffsets = [| 0 |] }

// The same joint, with `count` clips all referencing frame 0 — for the capacity test.
let private manyClipModel (count: int) : Iqm.Model =
    let baseModel = twoClipModel ()
    { baseModel with
        Anims = Array.init count (fun i -> { Name = sprintf "clip%d" i; FirstFrame = 0; NumFrames = 2; FrameRate = 24.0f; Loop = true }) }

let private slotOf (animIndex: int) (frame: float32) (weight: float32) (fps: float32) : AnimationSlot =
    { AnimIndex = animIndex
      Frame = frame
      PlaybackFps = fps
      Weight = weight
      Loop = true
      Enabled = true }

let private slotMap (slots: AnimationSlot list) : SlotMap<AnimationSlot> =
    let map = SlotMap<AnimationSlot>(8u)
    for s in slots do map.Add s |> ignore
    map

[<Fact>]
let ``blendPose of two clips at equal weight is the per-joint midpoint`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    // clip a at frame 0 translates x = 1; clip b at frame 0 translates x = 5; halfway = 3.
    let slots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 1.0f 24.0f ]
    do Actor.blendPose am slots.Slots pose
    Assert.Equal(3.0f, pose.Local.[0].M41)

[<Fact>]
let ``blendPose of one clip at weight 1 equals samplePose`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let blended = Actor.createPoseFrame m
    let sampled = Actor.createPoseFrame m
    let slots = slotMap [ slotOf 1 0.5f 1.0f 24.0f ]
    do Actor.blendPose am slots.Slots blended
    do Actor.samplePose am 1 0.5f true sampled
    Assert.Equal(sampled.Local.[0], blended.Local.[0])
    Assert.Equal(sampled.World.[0], blended.World.[0])
    Assert.Equal(sampled.Skinning.[0], blended.Skinning.[0])

[<Fact>]
let ``blendPose precomputes each slot's wrapped frame window`` () =
    // F-23: the frame window (f0, f1, blend) is per slot, once per blend. A looping clock past its
    // last frame must wrap exactly as `samplePose` does.
    let m = twoClipModel ()
    let am = Actor.createModel m
    let blended = Actor.createPoseFrame m
    let sampled = Actor.createPoseFrame m
    // Clip b is two frames (5 -> 7); a clock at 1.5 loops to 0.5, halfway between them.
    let slots = slotMap [ slotOf 1 1.5f 1.0f 24.0f ]
    do Actor.blendPose am slots.Slots blended
    do Actor.samplePose am 1 0.5f true sampled
    Assert.Equal(sampled.Local.[0], blended.Local.[0])
    Assert.Equal(6.0f, blended.Local.[0].M41)

[<Fact>]
let ``blendPose weights are relative`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let half = Actor.createPoseFrame m
    let full = Actor.createPoseFrame m
    let halfSlots = slotMap [ slotOf 0 0.0f 0.5f 24.0f; slotOf 1 0.0f 0.5f 24.0f ]
    let fullSlots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 1.0f 24.0f ]
    do Actor.blendPose am halfSlots.Slots half
    do Actor.blendPose am fullSlots.Slots full
    Assert.Equal(half.Local.[0].M41, full.Local.[0].M41)

[<Fact>]
let ``blendPose with no contributing clip poses the bind pose`` () =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3(1.0f, 2.0f, 3.0f)
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let poseData =
        { Parent = -1
          ChannelMask = 0
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = Array.zeroCreate 10 }
    let anim = { Name = "idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let m = model [| 0.0f; 0.0f; 0.0f |] None [| joint |] [| poseData |] [| anim |]
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m

    // An empty set.
    let empty = SlotMap<AnimationSlot>(8u)
    do Actor.blendPose am empty.Slots pose
    Assert.Equal(1.0f, pose.Local.[0].M41)
    Assert.Equal(2.0f, pose.Local.[0].M42)
    Assert.Equal(3.0f, pose.Local.[0].M43)

    // A held clip at weight 0 contributes nothing, so the bind pose stands.
    let zeroed = slotMap [ slotOf 0 0.0f 0.0f 24.0f ]
    do Actor.blendPose am zeroed.Slots pose
    Assert.Equal(1.0f, pose.Local.[0].M41)

[<Fact>]
let ``blendPose allocates nothing per frame`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    let slots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 1.0f 24.0f ]

    TestSupport.assertAllocatesNothing 100 1000 (fun () -> Actor.blendPose am slots.Slots pose)

// ── Slot set algebra (spec 036, US2) ──

[<Fact>]
let ``setSlotWeight adds a clip and clamps the weight`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let slots = SlotMap<AnimationSlot>(8u)

    do Actor.setSlotWeight am slots 1 2.0f
    Assert.Equal(1u, slots.Count)
    Assert.Equal(1, slots.Slots.[0].Value.AnimIndex)
    Assert.True(slots.Slots.[0].Value.Enabled)
    Assert.Equal(1.0f, slots.Slots.[0].Value.Weight)

    // Setting the same clip again adjusts it rather than adding a second slot.
    do Actor.setSlotWeight am slots 1 -3.0f
    Assert.Equal(1u, slots.Count)
    Assert.Equal(0.0f, slots.Slots.[0].Value.Weight)

[<Fact>]
let ``a zero weight keeps the slot but removes its contribution`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    let slots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 0.0f 24.0f ]
    do Actor.blendPose am slots.Slots pose
    Assert.Equal(1.0f, pose.Local.[0].M41)
    Assert.Equal(2u, slots.Count)

[<Fact>]
let ``removeSlot frees the clip's slot and is a no-op when absent`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let slots = SlotMap<AnimationSlot>(8u)
    do Actor.setSlotWeight am slots 0 1.0f
    do Actor.setSlotWeight am slots 1 1.0f
    Assert.Equal(2u, slots.Count)
    do Actor.removeSlot slots 0
    Assert.Equal(1u, slots.Count)
    do Actor.removeSlot slots 0
    Assert.Equal(1u, slots.Count)

[<Fact>]
let ``setSlotWeight raises for a clip index outside the asset`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let slots = SlotMap<AnimationSlot>(8u)
    Assert.Throws<System.Exception>(fun () -> Actor.setSlotWeight am slots 9 1.0f) |> ignore

[<Fact>]
let ``setSlotWeight raises when the set is full`` () =
    let m = manyClipModel 9
    let am = Actor.createModel m
    let slots = SlotMap<AnimationSlot>(8u)
    for i in 0 .. 7 do Actor.setSlotWeight am slots i 1.0f
    let mutable raised = false
    try
        Actor.setSlotWeight am slots 8 1.0f
    with :? System.InvalidOperationException ->
        raised <- true
    Assert.True(raised)

// ── Per-slot clocks (spec 036, US4) ──

[<Fact>]
let ``advanceSlotsInPlace advances each enabled slot by its own rate`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let disabled = { slotOf 0 0.0f 1.0f 10.0f with Enabled = false }
    let slots = slotMap [ slotOf 0 0.0f 1.0f 10.0f; slotOf 1 0.0f 1.0f 5.0f; disabled ]
    do Actor.advanceSlotsInPlace am slots.Slots 0.1f
    Assert.Equal(1.0f, slots.Slots.[0].Value.Frame)
    Assert.Equal(0.5f, slots.Slots.[1].Value.Frame)
    Assert.Equal(0.0f, slots.Slots.[2].Value.Frame)

[<Fact>]
let ``advanceSlotsInPlace advances a zero-weight slot`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let slots = slotMap [ slotOf 0 0.0f 0.0f 10.0f ]
    do Actor.advanceSlotsInPlace am slots.Slots 0.1f
    Assert.Equal(1.0f, slots.Slots.[0].Value.Frame)

[<Fact>]
let ``advanceSlotsInPlace wraps a looping slot and holds a non-looping one`` () =
    let m = twoClipModel ()
    let am = Actor.createModel m
    let holding = { slotOf 1 1.5f 1.0f 10.0f with Loop = false }
    let slots = slotMap [ slotOf 0 1.5f 1.0f 10.0f; holding ]
    do Actor.advanceSlotsInPlace am slots.Slots 0.1f
    Assert.Equal(0.5f, slots.Slots.[0].Value.Frame)
    Assert.Equal(1.0f, slots.Slots.[1].Value.Frame)

// ── Scale and rotation midpoints (spec 036, SC-001 / FR-003) ──

// One joint whose clip overrides scale.x only: clip "a" scales x = 1, clip "b" x = 3.
let private scaleModel () : Iqm.Model =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3.Zero
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let channelScale = Array.zeroCreate 10
    channelScale.[7] <- 1.0f / 16384.0f            // sx
    let poseData =
        { Parent = -1
          ChannelMask = 1 <<< 7
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = channelScale }
    let a = { Name = "a"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let b = { Name = "b"; FirstFrame = 1; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    { Meshes = [||]
      Positions = [| 0.0f; 0.0f; 0.0f |]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [| joint |]
      Poses = [| poseData |]
      Anims = [| a; b |]
      FrameChannels = [| 16384us; 49152us |]
      NumFrameChannels = 1
      PoseChannelOffsets = [| 0 |] }

// One joint whose clip overrides the Y rotation only: clip "a" is the identity rotation,
// clip "b" is a pi rotation about Y — their equal-weight blend is a pi/2 rotation about Y.
let private rotationModel () : Iqm.Model =
    let joint =
        { Name = "root"
          Parent = -1
          Translate = Vector3.Zero
          Rotate = Quaternion.Identity
          Scale = Vector3.One }
    let channelScale = Array.zeroCreate 10
    channelScale.[4] <- 1.0f / 16384.0f            // ry
    channelScale.[6] <- 1.0f / 16384.0f            // rw
    let poseData =
        { Parent = -1
          ChannelMask = (1 <<< 4) ||| (1 <<< 6)
          ChannelOffset = Array.zeroCreate 10
          ChannelScale = channelScale }
    let a = { Name = "a"; FirstFrame = 0; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    let b = { Name = "b"; FirstFrame = 1; NumFrames = 1; FrameRate = 24.0f; Loop = true }
    { Meshes = [||]
      Positions = [| 0.0f; 0.0f; 0.0f |]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [| joint |]
      Poses = [| poseData |]
      Anims = [| a; b |]
      FrameChannels = [| 0us; 16384us; 16384us; 0us |]
      NumFrameChannels = 2
      PoseChannelOffsets = [| 0 |] }

[<Fact>]
let ``blendPose of two clips at equal weight is the scale midpoint`` () =
    let m = scaleModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    // clip a scales x = 1, clip b x = 3; translation 0 and rotation identity throughout.
    let slots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 1.0f 24.0f ]
    do Actor.blendPose am slots.Slots pose
    Assert.Equal(Matrix4x4.CreateScale(Vector3(2.0f, 1.0f, 1.0f)), pose.Local.[0])

[<Fact>]
let ``blendPose of two clips at equal weight is the rotation midpoint`` () =
    let m = rotationModel ()
    let am = Actor.createModel m
    let pose = Actor.createPoseFrame m
    // clip a is the identity rotation, clip b a pi rotation about Y; the midpoint is pi/2 about Y.
    let slots = slotMap [ slotOf 0 0.0f 1.0f 24.0f; slotOf 1 0.0f 1.0f 24.0f ]
    do Actor.blendPose am slots.Slots pose
    let expectedRotation = Quaternion.Slerp(Quaternion.Identity, Quaternion(0.0f, 1.0f, 0.0f, 0.0f), 0.5f)
    let expected = Matrix4x4.CreateScale(Vector3.One) * Matrix4x4.CreateFromQuaternion(expectedRotation)
    Assert.Equal(expected, pose.Local.[0])

// ── Morph loader (spec 037, US1) ──

// A two-morph manifest over a six-vertex mesh. "Raise" covers vertices 1..2 and carries no
// normal deltas; "Nod" covers vertices 3..5 and carries them, from a separate run.
let private morphManifestText =
    """[[Version 1] [Data "m.bin"] [Morphs [
        [[Name "Raise"] [Targets [[[FirstVertex 1] [VertexCount 2] [HasNormalDeltas false] [PositionOffset 0] [NormalOffset 0]]]]]
        [[Name "Nod"] [Targets [[[FirstVertex 3] [VertexCount 3] [HasNormalDeltas true] [PositionOffset 6] [NormalOffset 15]]]]]
    ]]]"""

// Twenty-four floats, one per index, so every packed sample names itself.
let private morphData : float32 array = Array.init 24 (fun i -> float32 i)

[<Fact>]
let ``parseMorphManifest reads the version, the data file and each morph's targets`` () =
    let manifest = ActorAsset.parseMorphManifest morphManifestText
    Assert.Equal(1, manifest.Version)
    Assert.Equal("m.bin", manifest.Data)
    Assert.Equal(2, manifest.Morphs.Length)
    Assert.Equal("Raise", manifest.Morphs.[0].Name)
    Assert.Equal(1, manifest.Morphs.[0].Targets.Length)
    Assert.Equal(1, manifest.Morphs.[0].Targets.[0].FirstVertex)
    Assert.Equal(2, manifest.Morphs.[0].Targets.[0].VertexCount)
    Assert.False(manifest.Morphs.[0].Targets.[0].HasNormalDeltas)
    Assert.Equal("Nod", manifest.Morphs.[1].Name)
    Assert.True(manifest.Morphs.[1].Targets.[0].HasNormalDeltas)
    Assert.Equal(15, manifest.Morphs.[1].Targets.[0].NormalOffset)

[<Fact>]
let ``parseMorphManifest raises on an unknown version`` () =
    let text = morphManifestText.Replace("[Version 1]", "[Version 2]")
    Assert.Throws<System.Exception>(fun () -> ActorAsset.parseMorphManifest text |> ignore) |> ignore

[<Fact>]
let ``parseMorphManifest raises on a malformed document`` () =
    Assert.ThrowsAny<System.Exception>(fun () -> ActorAsset.parseMorphManifest "[[Version 1]" |> ignore) |> ignore

[<Fact>]
let ``usableMorphs drops a morph that describes no targets`` () =
    let text = "[[Version 1] [Data \"m.bin\"] [Morphs [[[Name \"Empty\"] [Targets []]] [[Name \"Raise\"] [Targets [[[FirstVertex 0] [VertexCount 1] [HasNormalDeltas false] [PositionOffset 0] [NormalOffset 0]]]]]]]]"
    let manifest = ActorAsset.parseMorphManifest text
    let usable = ActorAsset.usableMorphs manifest
    Assert.Equal(1, usable.Length)
    Assert.Equal("Raise", usable.[0].Name)

[<Fact>]
let ``buildMorphDeltas places each target's offsets in the dense per-vertex layout`` () =
    let manifest = ActorAsset.parseMorphManifest morphManifestText
    let deltas = ActorAsset.buildMorphDeltas manifest.Morphs morphData 6
    // six vertices x two morphs x (a vec4 position + a vec4 normal).
    Assert.Equal(6 * 2 * 8, deltas.Length)
    // "Raise" (morph 0) covers vertices 1..2: positions from data[0..5] at (v * 2 + 0) * 8,
    // and the normal sample is zero because it carries none.
    Assert.Equal(0.0f, deltas.[(1 * 2 + 0) * 8 + 0])
    Assert.Equal(1.0f, deltas.[(1 * 2 + 0) * 8 + 1])
    Assert.Equal(2.0f, deltas.[(1 * 2 + 0) * 8 + 2])
    Assert.Equal(0.0f, deltas.[(1 * 2 + 0) * 8 + 4])
    Assert.Equal(3.0f, deltas.[(2 * 2 + 0) * 8 + 0])
    // "Nod" (morph 1) covers vertices 3..5: positions from data[6..14], normals from data[15..23].
    Assert.Equal(6.0f, deltas.[(3 * 2 + 1) * 8 + 0])
    Assert.Equal(15.0f, deltas.[(3 * 2 + 1) * 8 + 4])
    Assert.Equal(9.0f, deltas.[(4 * 2 + 1) * 8 + 0])
    Assert.Equal(12.0f, deltas.[(5 * 2 + 1) * 8 + 0])

[<Fact>]
let ``buildMorphDeltas leaves every sample a target does not cover at zero`` () =
    let manifest = ActorAsset.parseMorphManifest morphManifestText
    let deltas = ActorAsset.buildMorphDeltas manifest.Morphs morphData 6
    // vertex 0 is covered by neither morph; vertex 1 is covered by "Raise" alone.
    for i in 0 .. 7 do Assert.Equal(0.0f, deltas.[(0 * 2 + 0) * 8 + i])
    for i in 0 .. 7 do Assert.Equal(0.0f, deltas.[(0 * 2 + 1) * 8 + i])
    for i in 0 .. 7 do Assert.Equal(0.0f, deltas.[(1 * 2 + 1) * 8 + i])

[<Fact>]
let ``buildMorphDeltas raises for a target that runs past the vertex count`` () =
    let manifest = ActorAsset.parseMorphManifest morphManifestText
    Assert.Throws<System.Exception>(fun () -> ActorAsset.buildMorphDeltas manifest.Morphs morphData 5 |> ignore) |> ignore

[<Fact>]
let ``buildMorphDeltas raises for a data file too short for the offsets named`` () =
    let manifest = ActorAsset.parseMorphManifest morphManifestText
    // sixteen floats carry every position, but "Nod"'s normals run to float 17.
    Assert.Throws<System.Exception>(fun () -> ActorAsset.buildMorphDeltas manifest.Morphs (Array.zeroCreate 16) 6 |> ignore) |> ignore

[<Fact>]
let ``buildMorphDeltas raises for more morphs than the vertex stage can weigh`` () =
    let target : ActorAsset.MorphTarget =
        { ActorAsset.FirstVertex = 0
          ActorAsset.VertexCount = 1
          ActorAsset.HasNormalDeltas = false
          ActorAsset.PositionOffset = 0
          ActorAsset.NormalOffset = 0 }
    let morphs =
        Array.init (Gpu.MorphsMax + 1) (fun i ->
            { ActorAsset.Name = sprintf "m%d" i
              ActorAsset.Targets = [| target |] })
    Assert.Throws<System.Exception>(fun () -> ActorAsset.buildMorphDeltas morphs (Array.zeroCreate 3) 1 |> ignore) |> ignore

// ── Morph weight algebra (spec 037, US2) ──

let private morphSlots () = SlotMap<MorphSlot>(uint Gpu.MorphsMax)

[<Fact>]
let ``setMorphWeight adds a morph and clamps the weight`` () =
    let slots = morphSlots ()
    do Actor.setMorphWeight slots 4 1 2.0f
    Assert.Equal(1u, slots.Count)
    Assert.Equal(1, slots.Slots.[0].Value.MorphIndex)
    Assert.Equal(1.0f, slots.Slots.[0].Value.Weight)

    // Setting the same morph again adjusts it rather than adding a second slot.
    do Actor.setMorphWeight slots 4 1 -3.0f
    Assert.Equal(1u, slots.Count)
    Assert.Equal(0.0f, slots.Slots.[0].Value.Weight)

[<Fact>]
let ``removeMorph frees the morph's slot and is a no-op when absent`` () =
    let slots = morphSlots ()
    do Actor.setMorphWeight slots 4 0 1.0f
    do Actor.setMorphWeight slots 4 1 1.0f
    Assert.Equal(2u, slots.Count)
    do Actor.removeMorph slots 0
    Assert.Equal(1u, slots.Count)
    do Actor.removeMorph slots 0
    Assert.Equal(1u, slots.Count)

[<Fact>]
let ``setMorphWeight raises for a morph index outside the asset`` () =
    let slots = morphSlots ()
    Assert.Throws<System.Exception>(fun () -> Actor.setMorphWeight slots 4 4 1.0f) |> ignore

[<Fact>]
let ``setMorphWeight raises when the set is full`` () =
    let slots = morphSlots ()
    for i in 0 .. Gpu.MorphsMax - 1 do Actor.setMorphWeight slots (Gpu.MorphsMax + 1) i 1.0f
    let mutable raised = false
    try
        Actor.setMorphWeight slots (Gpu.MorphsMax + 1) Gpu.MorphsMax 1.0f
    with :? System.InvalidOperationException ->
        raised <- true
    Assert.True(raised)

[<Fact>]
let ``packMorphWeights with no morphs held pushes zeros and a zero count`` () =
    let bytes = Array.zeroCreate<byte> 48
    let slots = morphSlots ()
    do Actor.packMorphWeights slots.Slots 0 Gpu.MorphsMax bytes
    let floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    for i in 0 .. floats.Length - 1 do Assert.Equal(0.0f, floats.[i])

[<Fact>]
let ``packMorphWeights places each weight at its morph index and the count after them`` () =
    let bytes = Array.zeroCreate<byte> 48
    let slots = morphSlots ()
    // Held out of index order, so a payload built in slot order would misplace them.
    do Actor.setMorphWeight slots 4 2 0.5f
    do Actor.setMorphWeight slots 4 0 1.0f
    do Actor.packMorphWeights slots.Slots 4 Gpu.MorphsMax bytes
    let floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    Assert.Equal(1.0f, floats.[0])
    Assert.Equal(0.0f, floats.[1])
    Assert.Equal(0.5f, floats.[2])
    Assert.Equal(0.0f, floats.[3])
    Assert.Equal(4.0f, floats.[Gpu.MorphsMax])

// ── playClip fallback (spec 080, US1) ──

// An actor asset carrying `m`'s clips but no GPU mesh: `playClip` reads only the model and the id.
let private assetOf (id: string) (m: Iqm.Model) : ActorAsset.ActorAsset =
    { Id = id
      Name = id
      ModelPath = ""
      Bounds = { Min = Vector3.Zero; Max = Vector3.One }
      Mesh = Unchecked.defaultof<Mesh.Mesh>
      Model = Actor.createModel m
      Morphs = None
      Portraits = None; SwayChains = [||] }

let private renderOf (asset: ActorAsset.ActorAsset) (slots: SlotMap<AnimationSlot>) : ActorRender.ActorRender =
    { Unchecked.defaultof<ActorRender.ActorRender> with Asset = asset; AnimationSlots = slots }

[<Fact>]
let ``playClip holds the pose and does not raise when the asset lacks the clip`` () =
    let mutable r = renderOf (assetOf "poor" (twoClipModel ())) (slotMap [ slotOf 0 0.0f 1.0f 24.0f ])
    // "Jog"/"Idle" are not among the asset's clips ("a", "b"): the held clip stays put rather than raising.
    do ActorRender.playClip &r "Jog"
    Assert.Equal(Some 1.0f, ActorRender.tryClipWeight &r "a")

[<Fact>]
let ``playClip switches to a clip the asset defines`` () =
    let mutable r = renderOf (assetOf "ok" (twoClipModel ())) (slotMap [ slotOf 0 0.0f 1.0f 24.0f ])
    do ActorRender.playClip &r "b"
    Assert.Equal(Some 1.0f, ActorRender.tryClipWeight &r "b")
    Assert.Equal(Some 0.0f, ActorRender.tryClipWeight &r "a")

[<Fact>]
let ``playClip skips the resolve and rewrite for an unchanged locomotion clip`` () =
    // F-29: the player calls this every play frame with the same name. A repeat must not reset the
    // weights, so a later weight edit survives the next frame.
    let mutable r = renderOf (assetOf "ok" (twoClipModel ())) (slotMap [ slotOf 0 0.0f 1.0f 24.0f ])
    do ActorRender.playClip &r "b"
    do ActorRender.setClipWeight &r "b" 0.25f
    do ActorRender.playClip &r "b"
    Assert.Equal(Some 0.25f, ActorRender.tryClipWeight &r "b")
    // A different clip still takes the slow path: the target is full and the old clip zeroed.
    do ActorRender.playClip &r "a"
    Assert.Equal(Some 1.0f, ActorRender.tryClipWeight &r "a")
    Assert.Equal(Some 0.0f, ActorRender.tryClipWeight &r "b")

[<Fact>]
let ``playClip reports a missing clip once per distinct name`` () =
    let mutable r = renderOf (assetOf "poor" (twoClipModel ())) (slotMap [ slotOf 0 0.0f 1.0f 24.0f ])
    do ActorRender.playClip &r "Jog"
    Assert.Equal("Jog", r.LastMissing)   // the first miss is remembered ...
    do ActorRender.playClip &r "Jog"
    Assert.Equal("Jog", r.LastMissing)   // ... so a repeat does not report again (FR-013)
    do ActorRender.playClip &r "a"
    Assert.Equal("", r.LastMissing)      // a clip the asset has clears the guard

[<Fact>]
let ``modelMatrix equals scale * rotation * translation`` () =
    // F-31: the translation row is written directly instead of composing a third matrix. The result
    // must be the same matrix as the full product, up to floating-point rounding.
    let transform =
        { Entity.transformIdentity with
            Position = Vector3(1.0f, 2.0f, 3.0f)
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f)
            Scale = Vector3(2.0f, 3.0f, 4.0f) }
    let expected =
        Matrix4x4.CreateScale transform.Scale
        * Matrix4x4.CreateFromQuaternion transform.Rotation
        * Matrix4x4.CreateTranslation transform.Position
    Assert.Equal<Matrix4x4>(expected, Entity.modelMatrix transform)

[<Fact>]
let ``simulate caches the posed model and its normal matrix for draw to reuse`` () =
    // F-22: the draw path reads these two fields instead of recomputing the posed model (or its
    // normal matrix) inside `draw`/`outline`.
    let mutable r = ActorRender.create 0n (TestSupport.actorAsset "aiko")
    let model = Entity.modelMatrix { Entity.transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f) }
    do ActorRender.simulate &r 0.0f false model Quaternion.Identity

    // The up-axis fix has no translation, so the posed model keeps the entity's translation.
    Assert.Equal(1.0f, r.PosedModel.M41)
    Assert.Equal(2.0f, r.PosedModel.M42)
    Assert.Equal(3.0f, r.PosedModel.M43)
    Assert.Equal(Gpu.normalMatrix r.PosedModel, r.NormalMatrix)

[<Fact>]
let ``automatic morphs share the skeletal window and normalize with silent clips`` () =
    let m = createModel (model [||] None [||] [||] correctiveClips)
    let slots = SlotMap<AnimationSlot>(8u)
    slots.Add({ createSlot m.Model 0 true with Weight = 0.75f }) |> ignore
    slots.Add({ createSlot m.Model 1 false with Frame = 0.5f; Weight = 0.25f }) |> ignore
    let tracks = Some { AutomaticCount = 2; Samples = [| [|0f;0f|]; [|0f;1f;1f;1f|] |] }
    let output = Array.zeroCreate 2
    let pose = createPoseFrame m.Model
    let sample () = blendWithMorphs m slots.Slots pose tracks output
    sample ()
    Assert.Equal(0.125f,output.[0])
    Assert.Equal(0.25f,output.[1])
    assertAllocatesNothing 100 1000 sample
    removeSlot slots 1
    sample ()
    Assert.Equal(0f,output.[1])

[<Fact>]
let ``v2 resolves complete local blocks and rejects stale or invalid companions`` () =
    let text, iqm, bytes = correctivePair ()
    let _, animated = ActorAsset.readCompanion text
    let doc = Option.get animated
    let load d b = ActorAsset.resolvePlayback d iqm correctiveClips 1 b
    Assert.Equal<float32>([|0f;1f|],(load doc bytes).Samples.[1])
    let reject d b = Assert.ThrowsAny<Exception>(fun () -> load d b |> ignore) |> ignore
    reject {doc with AutomaticCount = 0} bytes
    reject {doc with IqmSha256 = ""} bytes
    reject {doc with Clips = Array.rev doc.Clips} bytes
    reject {doc with Clips = [|doc.Clips.[0]; {doc.Clips.[1] with SampleOffset = 3}|]} bytes
    reject {doc with Morphs = Array.append doc.Morphs doc.Morphs} bytes
    for value in [Single.NaN; Single.PositiveInfinity; -1f; 1.1f] do
        let bad = Array.copy bytes
        BitConverter.GetBytes(value).CopyTo(bad,20)
        reject doc bad
        reject {doc with DataSha256 = ActorAsset.digest bad} bad

[<Fact>]
let ``correction frames wrap clamp and reactivate in full and cropped clips`` () =
    for offset in [0;19] do
        let clip = { correctiveClips.[1] with NumFrames = 72 - offset }
        let m = createModel (model [||] None [||] [||] [|clip|])
        let slots = SlotMap<AnimationSlot>(8u)
        slots.Add(createSlot m.Model 0 false) |> ignore
        let data = Array.zeroCreate clip.NumFrames
        data.[26-offset] <- 0.513381f
        data.[clip.NumFrames-1] <- 1f
        let tracks = Some { AutomaticCount = 1; Samples = [|data|] }
        let output = [|0f|]
        let pose = createPoseFrame m.Model
        let check frame enabled loop expected =
            let span = slots.Slots
            span.[0].Value <- { span.[0].Value with Frame = frame; Enabled = enabled; Loop = loop }
            blendWithMorphs m span pose tracks output
            Assert.Equal<float32>(expected,output.[0])
        check 99f true false 1f
        check (float32 clip.NumFrames - 0.5f) true true 0.5f
        check 0f false false 0f
        check (float32 (26-offset)) true false 0.513381f

[<Fact>]
let ``cast fixtures reproduce seated reference using real IQM playback when requested`` () =
    match Environment.GetEnvironmentVariable "SUGOI_MORPH_FIXTURES" with
    | null | "" -> ()
    | root ->
    let reference = IO.Path.Combine(__SOURCE_DIRECTORY__, "../specs/106-animated-morph-targets/seated-reference.csv")
    let rows = IO.File.ReadAllLines reference |> Array.skip 1 |> Array.map (fun line -> line.Split ',')
    Assert.Equal(1352, rows.Length)
    for actor in ["Akane"; "Rei"; "Mari"; "Natsuki"] do
        let path name = IO.Path.Combine(root,actor,name)
        let iqm = path (actor + ".iqm")
        let m = Iqm.load iqm
        let _, companion = ActorAsset.readCompanion (IO.File.ReadAllText(path (actor.ToLowerInvariant()+".morphs")))
        let doc = Option.get companion
        let playback = ActorAsset.resolvePlayback doc (IO.File.ReadAllBytes iqm) m.Anims (m.Positions.Length/3) (IO.File.ReadAllBytes(path doc.Data))
        let output = Array.zeroCreate playback.AutomaticCount
        let model = createModel m
        let pose = createPoseFrame m
        let seen = Collections.Generic.HashSet<string * int>()
        for row in rows do
            if row.[0] = actor then
                let name = actor + " | " + row.[1]
                let index = m.Anims |> Array.findIndex (fun a -> a.Name = name)
                let frame = int row.[3]
                Assert.InRange(frame,0,m.Anims.[index].NumFrames-1)
                Assert.True(seen.Add((name,frame)))
                let slots = SlotMap<AnimationSlot>(8u)
                slots.Add({createSlot m index false with Frame = float32 frame}) |> ignore
                blendWithMorphs model slots.Slots pose (Some playback) output
                for weight in output do
                    Assert.InRange(abs(weight - Single.Parse(row.[4],Globalization.CultureInfo.InvariantCulture)),0f,0.0001f)
        Assert.Equal(338,seen.Count)

[<Fact>]
let ``renderers isolate corrections and reserve the automatic prefix`` () =
    let asset = mixedAsset ()
    let mutable a = ActorRender.create 0n asset
    let mutable b = ActorRender.create 0n asset
    Assert.Equal(0.4f,a.AutomaticWeights.[0])
    a.AnimationSlots.Slots.[0].Value.Weight <- 0f
    ActorRender.simulate &a 0f false Matrix4x4.Identity Quaternion.Identity
    Assert.Equal(0f,a.AutomaticWeights.[0])
    Assert.Equal(0.4f,b.AutomaticWeights.[0])
    ActorRender.setMorphWeight &b "Smile" 2f
    Assert.Equal(Some 1f,ActorRender.tryMorphWeight &b "Smile")
    ActorRender.removeMorph &b "Smile"
    Assert.Equal(Some 0f,ActorRender.tryMorphWeight &b "Smile")
    Assert.ThrowsAny<Exception>(fun () -> ActorRender.setMorphWeight &b "Fit" 0f) |> ignore
    Assert.ThrowsAny<Exception>(fun () -> ActorRender.removeMorph &b "Fit") |> ignore

[<Fact>]
let ``mixed simulation and packing reuse the original payload across paused and live frames`` () =
    let mutable r = ActorRender.create 0n (mixedAsset ())
    ActorRender.setMorphWeight &r "Smile" 0.7f
    let simulate () =
        ActorRender.simulate &r 0f false Matrix4x4.Identity Quaternion.Identity
        packCombinedWeights r.MorphSlots.Slots 2 Gpu.MorphsMax r.MorphWeightBytes r.AutomaticWeights
    assertAllocatesNothing 100 1000 simulate
    Assert.Equal(48,r.MorphWeightBytes.Length)
    Assert.Equal(0.4f,BitConverter.ToSingle(r.MorphWeightBytes,0))
    Assert.Equal(0.7f,BitConverter.ToSingle(r.MorphWeightBytes,4))
    Assert.Equal(2f,BitConverter.ToSingle(r.MorphWeightBytes,32))
    setSlotWeight r.Asset.Model r.AnimationSlots 0 0f
    setSlotWeight r.Asset.Model r.AnimationSlots 1 0f
    ActorRender.simulate &r (0.5f / 24f) true Matrix4x4.Identity Quaternion.Identity
    Assert.Equal(0f,r.AutomaticWeights.[0])
    setSlotWeight r.Asset.Model r.AnimationSlots 1 1f
    simulate ()
    Assert.Equal(0.5f,r.AutomaticWeights.[0])

[<Fact>]
let ``automatic corrections follow the whole seated sequence and normalized slot order`` () =
    let clips =
        [| for i,name in Array.indexed [|"Idle";"SitDown";"SitIdle";"StandUp"|] ->
               {correctiveClips.[1] with Name = name; FirstFrame = 3*i; NumFrames = 3} |]
    let m = createModel (model [||] None [||] [||] clips)
    let tracks = Some {AutomaticCount = 1; Samples = [|[|0f;0f;0f|];[|0f;0.4f;1f|];[|1f;1f;1f|];[|1f;0.6f;0f|]|]}
    let out = [|0f|]
    let pose = createPoseFrame m.Model
    let sample input expected =
        let slots = slotMap input
        blendWithMorphs m slots.Slots pose tracks out
        Assert.Equal<float32>(expected,out.[0])
    for i,f,w in [(1,0f,0f);(1,0.5f,0.2f);(1,1f,0.4f);(1,2f,1f);(2,2.75f,1f);(3,2f,0f)] do
        sample [slotOf i f 1f 24f] w
    let slots = [slotOf 0 0f 3f 24f; slotOf 2 1f 1f 24f]
    sample slots 0.25f
    sample (List.rev slots) 0.25f
    sample [] 0f

[<Fact>]
let ``changing only the animated version cannot turn corrections into manual controls`` () =
    let text,_,_ = correctivePair ()
    let downgraded = text.Replace("[Version 2]", "[Version 1]")
    let error = Assert.ThrowsAny<Exception>(fun () -> ActorAsset.readCompanion downgraded |> ignore)
    Assert.Contains("v1", error.Message)
    Assert.Contains("v2", error.Message)
    Assert.Contains("IqmSha256", error.Message)

[<Theory>]
[<InlineData("AutomaticCount")>]
[<InlineData("Clips")>]
[<InlineData("IqmSha256")>]
[<InlineData("DataSha256")>]
[<InlineData("VertexCount")>]
let ``v2 fields are reserved only at the manifest root`` (field: string) =
    let valid = morphManifestText.Replace("Raise",field)
    let header, playback = ActorAsset.readCompanion valid
    Assert.True(playback.IsNone)
    Assert.Equal(field, header.Morphs.[0].Name)
    let invalid = valid.Insert(valid.Length-1, sprintf " [%s 0]" field)
    let error = Assert.ThrowsAny<Exception>(fun () -> ActorAsset.readCompanion invalid |> ignore)
    Assert.Contains(field,error.Message)
    Assert.ThrowsAny<Exception>(fun () -> ActorAsset.parseMorphManifest invalid |> ignore) |> ignore

[<Theory>]
[<InlineData("Index 0")>]
[<InlineData("FirstFrame 0")>]
[<InlineData("PositionOffset 0")>]
[<InlineData("FirstVertex 0")>]
[<InlineData("HasNormalDeltas false")>]
[<InlineData("Name \"Fit\"")>]
[<InlineData("Data \"m.bin\"")>]
[<InlineData("Version 2")>]
let ``animated fields cannot silently default when absent`` (entry: string) =
    let text,_,_ = correctivePair ()
    let bad = text.Replace("[" + entry + "]","")
    Assert.NotEqual<string>(text,bad)
    let error = Assert.ThrowsAny<Exception>(fun () -> ActorAsset.readCompanion bad |> ignore)
    Assert.Contains("missing",error.Message)
    Assert.Contains(entry.Split(' ').[0],error.Message)

[<Theory>]
[<InlineData("Version", "2", "99")>]
[<InlineData("Index", "0", "1")>]
[<InlineData("PositionOffset", "0", "3")>]
[<InlineData("Name", "\"Fit\"", "\"Other\"")>]
let ``duplicate fields fail in either order within a record`` (field: string) (value: string) (other: string) =
    let text,_,_ = correctivePair ()
    let entry = sprintf "[%s %s]" field
    let original, conflict = entry value, entry other
    for replacement in [original + conflict; conflict + original; original + original] do
        let bad = text.Replace(original,replacement)
        let error = Assert.ThrowsAny<Exception>(fun () -> ActorAsset.readCompanion bad |> ignore)
        Assert.Contains("duplicate",error.Message)
        Assert.Contains(field,error.Message)

[<Fact>]
let ``a target needs its normal offset only when normals are present`` () =
    let text,_,_ = correctivePair ()
    let noOffset = text.Replace("[NormalOffset 0]","")
    let _, playback = ActorAsset.readCompanion noOffset
    Assert.True(playback.IsSome)
    let bad = noOffset.Replace("HasNormalDeltas false","HasNormalDeltas true")
    let error = Assert.ThrowsAny<Exception>(fun () -> ActorAsset.readCompanion bad |> ignore)
    Assert.Contains("NormalOffset",error.Message)
